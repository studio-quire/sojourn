using System.Globalization;
using System.Text.Json.Nodes;
using LibreMetaverse;
using Microsoft.Extensions.Logging;
using Sojourn.Core;
using Sojourn.Render.World;

namespace Sojourn.Access;

/// <summary>
/// Building with her own hands (docs/access.md > M6; a 2009 editor design for blind builders):
/// the Build area, Control+B (the official viewer's Build key), on one prim at a time, or all of a linked object as the
/// official editor's Edit linked off has it ("all parts", where a linked object starts). Its command box takes the official
/// editor's tab names and settings as typed words ("object", "hollow 50", "face top", "fullbright on", "new box 2 metres
/// ahead", "undo"), so any setting is reachable without walking a menu; its settings list browses a tab, each setting a
/// row (Enter changes it, Right and Left step it); its faces list names faces by direction and picks the one Texture's
/// rows are for, or all sides. What only a viewer that knows where surfaces are can add: a new prim set down on what's
/// under the spot, and where a prim is said with what it rests on and touches, from the collision model and the prims'
/// boxes, no picture needed; faces come from the prim's own volume (BuildShapes), so they're named on a PC without the
/// renderer too. Every change goes through TesselBuild's ops (so undo covers it and the person's confirmation holds for
/// permissions, a sale, temporary and deleting), and is said back once the region shows it.
/// </summary>
public sealed partial class MainForm
{
    TabPage _buildPage = null!;
    LineBox _buildCommand = null!;
    ListView _buildRows = null!, _buildFaces = null!;
    ComboBox _buildTab = null!;
    UUID _buildId;
    int? _buildFace;
    /// <summary>Edit linked on: one part of a linked object is being edited, not all of it. The target's a part already
    /// when it's a child; this tells the root part alone from the whole object.</summary>
    bool _buildOnePart;
    bool _buildAllExplained, _buildPartExplained;
    Control? _beforeBuild;
    TabPage? _beforeBuildPage;
    List<FaceShape>? _buildShapes;
    UUID _buildShapesOf;
    string _buildShapesKey = "";
    string? _buildWhere;
    UUID _buildSelected;
    bool _buildIntroduced;
    readonly List<string> _buildHistory = new();
    int _buildHistoryAt;
    Dictionary<UUID, string>? _textureNames;
    long _textureNamesAt;
    readonly Dictionary<UUID, (string Key, int Count)> _partFaceCounts = new();

    /// <param name="Out">What taking it into her inventory does: "copy", "move" (no-copy, in an object of hers: it leaves
    /// the object) or "no" (the region won't give it to her).</param>
    sealed record ContentItem(UUID Id, string Name, string Type, bool? Running, string Out = "copy");

    ContextMenuStrip _contentMenu = null!;
    ContentItem? _contentMenuItem;

    /// <summary>What Space marked in the Content list (by item id), as in the inventory: what Delete and Copy into your
    /// inventory take, else the focused item. They belong to the prim being edited (another lets go of them) and to the
    /// list as last read (what's no longer inside is let go of); an action that took them unmarks them. Space marked
    /// rather than ran a script from one day, when the blind tester pressed it there to mark eleven sounds to take out.</summary>
    readonly HashSet<UUID> _contentMarked = new();

    /// <summary>What's inside a thing, its actions on the Applications key as Objects' and the inventory's are (the blind
    /// tester found how to delete her teleporter's old landmark only by pressing Enter on it): on the item the
    /// menu was opened on, whatever the list holds by the time she picks; Copy into your inventory and Delete on what's
    /// marked, if anything is, and saying so.</summary>
    void BuildContentMenu()
    {
        _contentMenu = new ContextMenuStrip { Name = "contentMenu", AccessibleName = "Actions" };
        ToolStripMenuItem Item(string text, Func<ContentItem, Task> act)
        {
            var i = new ToolStripMenuItem(text, null, (_, _) => { if (_contentMenuItem is { } c) _ = GuardedAsync(() => act(c), c.Name); });
            _contentMenu.Items.Add(i);
            return i;
        }
        var open = Item("&Open", OpenContentAsync);
        var run = Item("&Run", ContentRunAsync);
        var copyOne = Item("&Copy into your inventory", CopyChosenContentAsync);
        // (the viewer's Copy to Inventory, in its Open window: the blind tester copied thirteen sounds one by one)
        Item("Copy &all into your inventory", _ => CopyAllContentAsync());
        var paste = Item("&Paste what you copied", _ => PasteIntoContentAsync());
        paste.ShortcutKeyDisplayString = "Control+V";
        var delete = Item("De&lete", RemoveChosenContentAsync);
        var unmark = Item("&Unmark all", _ => { UnmarkContents(); Reader?.Answer("Nothing marked.", keep: false); return Task.CompletedTask; });
        _contentMenu.Opening += (_, e) =>
        {
            if ((_contentMenuItem = _buildRows.FocusedItem?.Tag as ContentItem) is not { } c) { e.Cancel = true; return; }
            open.Visible = c.Running != null || c.Type == "notecard";
            run.Visible = c.Running != null;
            run.Text = c.Running == true ? "Stop &running" : "Start &running";
            var marked = ContentMarked();
            // a no-copy item leaves the object: said before she picks it, as the viewer warns before moving one
            copyOne.Text = marked.Count switch
            {
                0 => c.Out == "move" ? "&Move into your inventory (it's no-copy)" : "&Copy into your inventory",
                1 => marked[0].Out == "move" ? "&Move the marked one into your inventory (it's no-copy)" : "&Copy the marked one into your inventory",
                var n => $"&Copy the {n} marked into your inventory",
            };
            delete.Text = marked.Count switch { 0 => "De&lete", 1 => "De&lete the marked one", var n => $"De&lete the {n} marked" };
            unmark.Visible = marked.Count > 0;
            paste.Visible = _invClip.Count > 0;
        };
        KeysOn(_contentMenu, ("&Open", "Enter"), ("De&lete", "Delete"));
        _buildRows.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Apps && e.KeyData != (Keys.Shift | Keys.F10) || _buildRows.FocusedItem?.Tag is not ContentItem) return;
            e.Handled = e.SuppressKeyPress = true;
            ShowListMenu(_buildRows, _contentMenu);
        };
        _buildRows.MouseUp += (_, e) => { if (e.Button == MouseButtons.Right && _buildRows.FocusedItem?.Tag is ContentItem) ShowListMenu(_buildRows, _contentMenu); };
    }

    string BuildTabName => BuildRows.Tabs[Math.Max(0, _buildTab.SelectedIndex)];

    void BuildBuild()
    {
        _buildPage = new TabPage("Build") { Name = "buildPage", AccessibleName = "Build" };
        _buildCommand = new LineBox { Name = "buildCommand", AccessibleName = "Build command", Dock = DockStyle.Fill };
        _buildRows = List("buildRows", "Settings");
        _buildFaces = List("buildFaces", "Faces");
        _buildTab = new ComboBox { Name = "buildTab", AccessibleName = "Tab", DropDownStyle = ComboBoxStyle.DropDownList, Width = 160 };
        _buildTab.Items.AddRange(BuildRows.Tabs);
        _buildTab.SelectedIndex = 1;   // Object: where, size, shape
        _buildTab.SelectedIndexChanged += (_, _) => _ = ShowBuildRowsAsync();

        _buildCommand.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && !e.Control && !e.Alt)
            {
                e.Handled = e.SuppressKeyPress = true;
                var text = _buildCommand.Text.Trim();
                if (text.Length == 0) { Answer("Type a command: help lists them."); return; }
                _buildCommand.Clear();
                _buildHistory.Remove(text);
                _buildHistory.Add(text);
                _buildHistoryAt = _buildHistory.Count;
                _ = BuildCommandAsync(text);
            }
            else if (e.Control && e.KeyCode is Keys.Up or Keys.Down && _buildHistory.Count > 0)
            {
                e.Handled = e.SuppressKeyPress = true;
                _buildHistoryAt = Math.Clamp(_buildHistoryAt + (e.KeyCode == Keys.Up ? -1 : 1), 0, _buildHistory.Count);
                _buildCommand.Text = _buildHistoryAt < _buildHistory.Count ? _buildHistory[_buildHistoryAt] : "";
                _buildCommand.SelectionStart = _buildCommand.Text.Length;
            }
        };
        _buildRows.KeyDown += (_, e) => BuildRowKey(e);
        BuildContentMenu();
        _buildFaces.SelectedIndexChanged += (_, _) =>
        {
            if (_buildFaces.FocusedItem is not { } it || !_buildFaces.Focused) return;
            var face = it.Tag as int?;
            if (face == _buildFace) return;
            _buildFace = face;
            if (BuildTabName == "Texture") _ = ShowBuildRowsAsync();
        };
        _buildFaces.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.Handled = e.SuppressKeyPress = true;
                _buildFace = _buildFaces.FocusedItem?.Tag as int?;
                if (_buildTab.SelectedIndex != 3) _buildTab.SelectedIndex = 3; else _ = ShowBuildRowsAsync();
                _buildRows.Focus();
            }
            else if (e.KeyCode == Keys.F5) { e.Handled = true; _ = ShowBuildFacesAsync(said: true); }
        };

        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 4 };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 65));
        t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 35));
        t.Controls.Add(new Label { Text = "Command", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        t.Controls.Add(_buildCommand, 1, 0);
        t.Controls.Add(_buildRows, 0, 1);
        t.SetColumnSpan(_buildRows, 2);
        t.Controls.Add(new Label { Text = "Tab", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
        t.Controls.Add(_buildTab, 1, 2);
        t.Controls.Add(_buildFaces, 0, 3);
        t.SetColumnSpan(_buildFaces, 2);
        _buildCommand.TabIndex = 0; _buildRows.TabIndex = 1; _buildTab.TabIndex = 2; _buildFaces.TabIndex = 3;
        _buildPage.Controls.Add(t);
        Fill(_buildRows, new(), "Nothing to edit yet: type new box, or choose something in Objects (Alt+7) and press Control+B.");
        Fill(_buildFaces, new(), "No faces: nothing to edit yet.");
        _areas.SelectedIndexChanged += (_, _) => _ = BuildSelectAsync();
    }

    // --- coming and going -------------------------------------------------------------------------------------------

    /// <summary>Control+B: the editor, on what's chosen where the focus is (an object, a part, a face; out in the world or
    /// worn by her, a HUD too, as the official viewer edits either), else what was edited last; the focus in its command
    /// box. Someone else's worn things aren't hers to edit.</summary>
    void GoBuild()
    {
        if (!_buildPage.ContainsFocus)
        {
            _beforeBuild = ActiveControl;
            _beforeBuildPage = _areas.SelectedTab;
        }
        (UUID Id, int? Face, bool OnePart)? picked = null;
        if (_objects.Focused && _objects.FocusedItem?.Tag is PersonOps.Thing t && t.WornBy == UUID.Zero) picked = (t.Id, null, false);
        else if (_parts.Focused && _parts.FocusedItem?.Tag is Linkset.Part p && (!p.Hud || WornByMe(p.Root))) picked = (p.Id, null, true);
        else if (_faces.Focused && _faces.FocusedItem?.Tag is FaceItem { Part.Hud: false } f) picked = (f.Part.Id, f.Face.Face, true);
        else if (_faces.Focused && _faces.FocusedItem?.Tag is HudFaceItem hf && WornByMe(hf.Part.Root)) picked = (hf.Part.Id, hf.Face, true);
        bool fresh = picked is { } pk && (pk.Id != _buildId || pk.OnePart != _buildOnePart);
        if (picked is { } pick) SetBuildTarget(pick.Id, pick.Face, pick.OnePart);
        GoArea(_buildPage);
        _ = GuardedAsync(() => BuildArrivedAsync(fresh), "the build editor");
    }

    void EditThing(UUID id, int? face = null, bool onePart = false)
    {
        if (!_buildPage.ContainsFocus) { _beforeBuild = ActiveControl; _beforeBuildPage = _areas.SelectedTab; }
        bool fresh = id != _buildId || onePart != _buildOnePart;
        SetBuildTarget(id, face, onePart);
        GoArea(_buildPage);
        _ = GuardedAsync(() => BuildArrivedAsync(fresh), "the build editor");
    }

    async Task BuildArrivedAsync(bool fresh)
    {
        var intro = _buildIntroduced ? "" : " Type a tab's name (general, object, features, texture, content), or a setting and its value; help lists the commands; Tab for the settings.";
        _buildIntroduced = true;
        if (BuildPrim() == null)
        {
            Answer("Build. Nothing to edit yet: new box makes one, or choose something in Objects (Alt+7) and press Control+B." + intro);
            return;
        }
        await ReadPartsAsync();
        if (fresh || _buildWhere == null) await BuildWhereAsync();
        await ShowBuildFacesAsync();
        await ShowBuildRowsAsync();
        Answer(BuildSummary() + intro);
    }

    /// <summary>Escape in the editor: back where Control+B came from.</summary>
    void BuildBack()
    {
        var page = _beforeBuildPage is { } p && p != _buildPage ? p : _chatPage;
        _areas.SelectedTab = page;
        var back = _beforeBuild is { IsDisposed: false, CanFocus: true } b && page.Contains(b) ? b : FirstControl(page);
        back?.Focus();
        FocusChanged();
    }

    /// <summary>The prim being edited is selected while the editor shows (as the viewer's edit tool selects it: the
    /// region then sends its properties as they change), and let go of when the person leaves the editor.</summary>
    async Task BuildSelectAsync()
    {
        if (Host?.Session.Online != true) return;
        var want = _areas.SelectedTab == _buildPage && BuildPrim() != null ? _buildId : UUID.Zero;
        if (want == _buildSelected) return;
        var was = _buildSelected;
        _buildSelected = want;
        if (was != UUID.Zero) await _ops.ReadAsync("TesselObjects", "deselect", new JsonObject { ["ids"] = new JsonArray(was.ToString()) });
        if (want != UUID.Zero) await _ops.ReadAsync("TesselObjects", "select", new JsonObject { ["ids"] = new JsonArray(want.ToString()), ["add"] = true });
    }

    /// <summary>What's edited next: a linked object's root means all of it, as the official editor's default, unless one
    /// part is asked for.</summary>
    void SetBuildTarget(UUID id, int? face = null, bool onePart = false)
    {
        if (id != _buildId) { _buildShapes = null; _buildShapesOf = UUID.Zero; _contentMarked.Clear(); }
        if (id != _buildId || onePart != _buildOnePart) _buildWhere = null;
        _buildId = id;
        _buildFace = face;
        _buildOnePart = onePart;
        _ = BuildSelectAsync();
    }

    /// <summary>The object's prims, root first, numbered as the editor numbers its parts.</summary>
    List<Primitive> BuildLinkset()
    {
        if (Host?.Session is not { } s || s.Region is not { } w || BuildPrim() is not { } p) return new();
        var root = s.Objects.RootOf(w, p);
        var ordered = new List<Primitive> { root };
        ordered.AddRange(s.Objects.Linkset(w, root).Where(x => x.LocalID != root.LocalID).OrderBy(x => x.LocalID));
        return ordered;
    }

    /// <summary>The parts' names and permissions, asked for where they aren't known yet.</summary>
    async Task ReadPartsAsync()
    {
        if (Host?.Session is not { } s || s.Region is not { } w) return;
        var missing = BuildLinkset().Where(x => x.Properties == null).ToList();
        if (missing.Count == 0) return;
        // (a worn object's names come by selecting it, as the edit tool's and the parts list's do)
        bool worn = s.Objects.IsAttachment(w, missing[0], out _, out _);
        try
        {
            if (worn) await s.Objects.FetchFullAsync(w, missing, TimeSpan.FromSeconds(3), CancellationToken.None);
            else await s.Objects.FetchAsync(w, missing, TimeSpan.FromSeconds(3), CancellationToken.None);
        }
        catch (Exception) { /* said as not known yet */ }
    }

    // --- what's being edited ----------------------------------------------------------------------------------------

    Primitive? BuildPrim() => _buildId != UUID.Zero && Host?.Session.Region is { } w ? w.PrimById(_buildId) : null;

    /// <summary>The prim as the editor reads it, or null when it's gone (or nothing is chosen).</summary>
    PrimLook? BuildLook()
    {
        if (Host?.Session is not { } s || s.Region is not { } w || BuildPrim() is not { } p) return null;
        var root = s.Objects.RootOf(w, p);
        var ordered = BuildLinkset();
        int number = Math.Max(1, ordered.FindIndex(x => x.LocalID == p.LocalID) + 1);
        var worn = WornPoint(root);
        var (pos, rot) = worn != null ? FromPoint(p, root) : (w.RegionPosition(p), w.RegionRotation(p));
        var shapes = BuildFaceShapes(p, pos, rot, worn != null);
        int count = shapes?.Count ?? Math.Max(1, s.Materials.FaceCount(p));
        string FaceName(int i) => shapes?.FirstOrDefault(f => f.Face == i) is { Area: > 0 } fs
            ? LowerFirst(FaceWordsFor(fs, worn)) : $"face {i}";
        string rootName = root.Properties?.Name is { Length: > 0 } rn ? rn : "the object";
        string own = p.Properties?.Name ?? "";
        string name = number == 1 ? (own.Length > 0 ? own : "the object")
            : Linkset.Unnamed(own, rootName) ? $"part {number} of {rootName}" : $"{own}, part {number} of {rootName}";
        string NameOf(UUID id) => s.Names.Complete(id, "someone not known yet");
        string GroupOf(UUID id) => s.State.Groups.TryGetValue(id, out var g) ? g.Name : "a group you're not in";
        var look = new PrimLook(p, s.State.PrimFlagsOf(p), number == 1, number, ordered.Count, name, rootName, pos, rot, count, FaceName, NameOf, GroupOf, TextureName)
            { Where = _buildWhere, RootPrim = root, WornOn = worn?.Point, OnHud = worn?.Hud == true };
        if (_buildOnePart || number != 1 || ordered.Count == 1) return look;
        // all of it: each part read in its own right, by number where faces are concerned
        var parts = ordered.Select((x, i) =>
        {
            if (i == 0) return look;
            var (xp, xr) = worn != null ? FromPoint(x, root) : (w.RegionPosition(x), w.RegionRotation(x));
            return new PrimLook(x, s.State.PrimFlagsOf(x), false, i + 1, ordered.Count,
                Linkset.Unnamed(x.Properties?.Name ?? "", rootName) ? $"part {i + 1} of {rootName}" : $"{x.Properties!.Name}, part {i + 1} of {rootName}",
                rootName, xp, xr, PartFaceCount(x), f => $"face {f}", NameOf, GroupOf, TextureName) { RootPrim = root, WornOn = worn?.Point, OnHud = worn?.Hud == true };
        }).ToList();
        return look with { Name = $"all {ordered.Count} parts of {rootName}", Parts = parts, Overall = OverallOf(parts) };
    }

    /// <summary>Where an object of hers is worn: its attachment point's name and whether it's a HUD's; null when it's out
    /// in the world.</summary>
    (string Point, bool Hud)? WornPoint(Primitive root) =>
        Host?.Session is { Region: { } w } s && s.Objects.IsAttachment(w, root, out _, out _)
            ? (Sojourn.Core.Agents.ObjectViews.AttachPointName((int)root.PrimData.AttachmentPoint), (int)root.PrimData.AttachmentPoint is >= 31 and <= 38)
            : null;

    /// <summary>A worn prim's place from where it's worn, as the official editor shows an attachment's (the viewer's
    /// getPositionEdit and getRotationEdit): the root's own offset from its attachment point, a part's through its root.</summary>
    static (LibreMetaverse.Vector3 Pos, LibreMetaverse.Quaternion Rot) FromPoint(Primitive p, Primitive root) =>
        p.LocalID == root.LocalID ? (root.Position, root.Rotation) : (root.Position + p.Position * root.Rotation, p.Rotation * root.Rotation);

    /// <summary>Whether what's being edited is something she wears.</summary>
    bool EditingWorn => BuildPrim() is { } p && Host?.Session is { Region: { } w } s && WornPoint(s.Objects.RootOf(w, p)) != null;

    /// <summary>A face in words: from where she is; on a HUD, as it faces on the screen; on something worn on the body, by
    /// number (its directions there turn with her joints, which aren't known without the 3D view).</summary>
    string FaceWordsFor(FaceShape f, (string Point, bool Hud)? worn) =>
        worn is not { } on ? Linkset.FaceWords(f, Eye()) : on.Hud ? Linkset.HudFaceWords(f) : $"Face {f.Face}";

    int PartFaceCount(Primitive x)
    {
        var key = ShapeKey(x);
        if (_partFaceCounts.TryGetValue(x.ID, out var known) && known.Key == key) return known.Count;
        int count = BuildShapes.Faces(x, default, System.Numerics.Quaternion.Identity)?.Count ?? Math.Max(1, Host?.Session.Materials.FaceCount(x) ?? 1);
        _partFaceCounts[x.ID] = (key, count);
        return count;
    }

    static string ShapeKey(Primitive p) => $"{p.Scale}{p.PrimData.profileCurve}{p.PrimData.PathCurve}{p.PrimData.ProfileBegin}{p.PrimData.ProfileEnd}{p.PrimData.PathBegin}"
        + $"{p.PrimData.PathEnd}{p.PrimData.ProfileHollow}{p.PrimData.PathTwist}{p.PrimData.PathScaleX}{p.PrimData.PathScaleY}";

    static BuildShapes.Box BoxOf(LibreMetaverse.Vector3 pos, LibreMetaverse.Quaternion q, LibreMetaverse.Vector3 scale) =>
        new(new(pos.X, pos.Y, pos.Z), new(q.X, q.Y, q.Z, q.W), new(scale.X / 2, scale.Y / 2, scale.Z / 2));

    /// <summary>How far all the parts reach east, north and up, end to end.</summary>
    static System.Numerics.Vector3 OverallOf(IEnumerable<PrimLook> parts)
    {
        var boxes = parts.Select(x => BoxOf(x.Pos, x.Rot, x.P.Scale)).ToList();
        float Span(System.Numerics.Vector3 axis) =>
            boxes.Max(b => System.Numerics.Vector3.Dot(b.Centre, axis) + b.Reach(axis)) - boxes.Min(b => System.Numerics.Vector3.Dot(b.Centre, axis) - b.Reach(axis));
        return new(Span(System.Numerics.Vector3.UnitX), Span(System.Numerics.Vector3.UnitY), Span(System.Numerics.Vector3.UnitZ));
    }

    static string LowerFirst(string s) => s.Length == 0 ? s : char.ToLowerInvariant(s[0]) + s[1..];

    /// <summary>The prim's faces by direction, from its own volume (no picture needed), or the renderer's for a mesh once
    /// it has drawn it; kept while the prim's shape, size and turn stay the same.</summary>
    List<FaceShape>? BuildFaceShapes(Primitive p, LibreMetaverse.Vector3 pos, LibreMetaverse.Quaternion rot, bool worn = false)
    {
        var key = $"{pos}{rot}{ShapeKey(p)}";
        if (_buildShapesOf == p.ID && _buildShapesKey == key && _buildShapes != null) return _buildShapes;
        var shapes = BuildShapes.Faces(p, new(pos.X, pos.Y, pos.Z), new(rot.X, rot.Y, rot.Z, rot.W));
        // (the renderer's are in the region's frame, not where it's worn: a worn mesh's faces go by number)
        if (shapes == null && !worn && _view != null && !ViewWords.Gone(_view))
        {
            // a mesh: the renderer's faces, if it has drawn it (asked in the background; known next time)
            var id = p.ID;
            _ = _view.FacesAsync(id).ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully && t.Result is { } set && id == _buildId) BeginInvoke(() =>
                {
                    _buildShapes = set.Faces.ToList();
                    _buildShapesOf = id;
                });
            });
        }
        if (shapes != null) { _buildShapes = shapes; _buildShapesOf = p.ID; _buildShapesKey = key; }
        return shapes ?? (_buildShapesOf == p.ID ? _buildShapes : null);
    }

    /// <summary>A texture's name from the person's inventory, by its picture's id (looked for once a minute at most).</summary>
    string? TextureName(UUID asset)
    {
        if (_textureNames == null || Environment.TickCount64 - _textureNamesAt > 60_000)
        {
            _textureNamesAt = Environment.TickCount64;
            var names = new Dictionary<UUID, string>();
            if (Store is { RootFolder: { } root } store)
                try
                {
                    Walk(store, root.UUID, "", UUID.Zero, CancellationToken.None, (n, _) =>
                    {
                        if (n is InventoryItem { AssetType: AssetType.Texture } it && it.AssetUUID != UUID.Zero) names.TryAdd(it.AssetUUID, it.Name);
                        return true;
                    });
                }
                catch (Exception) { /* a name is a nicety */ }
            _textureNames = names;
        }
        return _textureNames.TryGetValue(asset, out var name) ? name : null;
    }

    /// <summary>A texture typed by name: plywood, blank, transparent, an id, or a texture in the inventory (its own name
    /// first, then one with the words in it).</summary>
    (string? Id, string? Error) TextureFor(string words)
    {
        var w = words.Trim();
        if (w.ToLowerInvariant() is "plywood" or "blank" or "transparent" or "default") return (w.ToLowerInvariant(), null);
        if (UUID.TryParse(w, out _)) return (w, null);
        if (Store is not { RootFolder: { } root } store) return (null, "The inventory isn't loaded yet.");
        var found = new List<InventoryItem>();
        Walk(store, root.UUID, "", Host?.Session.Inventory.FolderFor(FolderType.Trash) ?? UUID.Zero, CancellationToken.None, (n, _) =>
        {
            if (n is InventoryItem { AssetType: AssetType.Texture } it && it.Name.Contains(w, StringComparison.OrdinalIgnoreCase)) found.Add(it);
            return found.Count < 50;
        });
        var hit = found.FirstOrDefault(i => i.Name.Equals(w, StringComparison.OrdinalIgnoreCase)) ?? found.FirstOrDefault();
        return hit == null ? (null, $"No texture called {w} in your inventory. Plywood, blank and transparent are always there.") : (hit.UUID.ToString(), null);
    }

    /// <summary>"Editing Table top, part 2 of Table: a box 1.2 by 0.8 by 0.05 metres; 2 metres, one o'clock; resting on
    /// Leg."</summary>
    string BuildSummary()
    {
        if (BuildLook() is not { } l) return "Nothing to edit: it isn't here any more.";
        var rights = l.Locked ? " It's locked: locked off frees it."
            : (l.Flags & PrimFlags.ObjectModify) != 0 ? "" : (l.Flags & PrimFlags.ObjectMove) != 0 ? " You may move it, not change it." : " It isn't yours to change.";
        // something worn: where it's worn, after its name, as Objects' and Parts' lists word it ("Pet, on Left Shoulder")
        var worn = l.WornOn is { } on ? $", worn on {on}" : "";
        var where = l.Worn ? "" : $"; {l.Where ?? _ops.Where(l.Pos) ?? "here"}";
        if (l.Parts is { } parts)
        {
            int may = parts.Count(x => (x.Flags & PrimFlags.ObjectModify) != 0);
            if (rights.Length == 0 && may < parts.Count) rights = $" You may change {may} of them.";
            return $"Editing {l.Name}{worn}: {BuildRows.N(l.Overall.X)} by {BuildRows.N(l.Overall.Y)} by {BuildRows.N(l.Overall.Z)} metres overall{where}.{rights}{AllExplained()}{WornExplained(l)}";
        }
        var size = $"{BuildRows.N(l.P.Scale.X)} by {BuildRows.N(l.P.Scale.Y)} by {BuildRows.N(l.P.Scale.Z)} metres";
        var scope = l.Count == 1 ? "" : l.IsRoot ? $", the root of {l.Count} parts, by itself (moving or turning it moves them all)" : ", this part only";
        var hint = "";
        if (l.Count > 1 && !_buildPartExplained)
        {
            _buildPartExplained = true;
            hint = " all parts edits all of it.";
        }
        return $"Editing {l.Name}{scope}{worn}: {ShapeWords(l)} {size}{where}.{rights}{hint}{WornExplained(l)}";
    }

    bool _buildWornExplained;

    /// <summary>What's different about something worn, the first time it's edited.</summary>
    string WornExplained(PrimLook l)
    {
        if (!l.Worn || _buildWornExplained) return "";
        _buildWornExplained = true;
        return $" Its position and rotation are from where it's worn, {l.WornOn}.";
    }

    /// <summary>A placement said back with where it is now: for something worn, its position says that already.</summary>
    string WhereAfter(PrimLook l) => l.Worn || _buildWhere is not { } wh ? "" : $" {Cap(wh)}.";

    /// <summary>What's only for things out in the world, said on something she wears (the official viewer has none of
    /// these for an attachment).</summary>
    static string WornOnly(PrimLook l, string what) => what switch
    {
        "move" => $"{Cap(l.RootName)} is worn, so it isn't moved around you: position 0 0 0.1 sets where it sits from {l.WornOn}, or position z 0.1 one of them.",
        "delete" => $"{Cap(l.RootName)} is worn, so it isn't deleted from here: Take off, in what you wear (Alt+Shift+7), puts it back in your inventory.",
        "take" => $"{Cap(l.RootName)} is worn, so it's in your inventory already: Take off, in what you wear (Alt+Shift+7), takes it off.",
        "duplicate" => "Something worn can't be duplicated: rez a copy from your inventory and edit that.",
        _ => "Something worn can't be linked or unlinked: take it off and rez it, and link it there.",
    };

    /// <summary>What all parts means, the first time it's met.</summary>
    string AllExplained()
    {
        if (_buildAllExplained) return "";
        _buildAllExplained = true;
        return " Moving, turning, scale, colours and textures go to every part; part 2, next or root picks one.";
    }

    static string ShapeWords(PrimLook l) => l.Shape switch
    {
        "mesh" => "a mesh part", "sculpt" => "a sculpted prim", "half-circle" => "a half sphere", "other" => "a prim",
        var s => (s[0] is 'a' or 'e' or 'i' or 'o' or 'u' ? "an " : "a ") + s,
    };

    // --- where it is, what it rests on and touches ------------------------------------------------------------------

    /// <summary>Where the prim is from the person, and what's under it and against it: "2 metres, one o'clock; resting
    /// on Floor; touching Wall". Under it from the collision model's rays down from its underside (its own shape below
    /// counts, a table's top under a cup); against it by the prims' boxes (exact for plain boxes, close for round or cut
    /// ones, said so). Nothing here needs a picture.</summary>
    async Task BuildWhereAsync()
    {
        _buildWhere = await WhereWordsAsync();
    }

    async Task<string?> WhereWordsAsync()
    {
        if (Host?.Session is not { } s || s.Region is not { } w || BuildPrim() is not { } p) return null;
        // something worn rests on and touches nothing: where it's worn is where it is
        if (WornPoint(s.Objects.RootOf(w, p)) is { } worn) return $"worn on {worn.Point}";
        var pos = w.RegionPosition(p);
        // one prim, or all of a linked object: what's under its lowest part and against any of them, its own parts aside
        var prims = BuildLook() is { Whole: true } ? BuildLinkset() : new List<Primitive> { p };
        var boxes = prims.Select(x => BoxOf(w.RegionPosition(x), w.RegionRotation(x), x.Scale)).ToList();
        var own = prims.Select(x => x.LocalID).ToHashSet();
        var box = boxes.MinBy(b => b.Bottom);
        var parts = new List<string>();
        if (_ops.Where(pos) is { } from) parts.Add(from);
        float bottom = box.Bottom;
        // under it: rays straight down from the middle of its underside and near its corners
        (float Gap, string What)? under = null;
        if (_rays != null)
        {
            var origins = new List<System.Numerics.Vector3> { new(box.Centre.X, box.Centre.Y, bottom + 0.03f) };
            foreach (var sx in new[] { -1, 1 })
                foreach (var sy in new[] { -1, 1 })
                {
                    var corner = box.Centre + box.Axis(0) * (sx * box.Half.X * 0.8f) + box.Axis(1) * (sy * box.Half.Y * 0.8f);
                    origins.Add(new(corner.X, corner.Y, bottom + 0.03f));
                }
            var rays = origins.Select(o => (o, -System.Numerics.Vector3.UnitZ, 64f)).ToList();
            if (await _rays.CollideManyAsync(rays, own) is { } batch)
            {
                var hits = batch.Hits.Where(h => h != null).Select(h => h!.Value).ToList();
                if (hits.Count > 0)
                {
                    var near = hits.MinBy(h => h.Distance);
                    under = (near.Distance - 0.03f, near.LocalId == 0 ? "the ground" : await PrimNameAsync(near.LocalId, p));
                }
            }
        }
        // the ground there (the collision model may not have the terrain, or nothing was under it)
        var g = await _ops.ReadAsync("TesselAgent", "ground", new JsonObject { ["points"] = new JsonArray(new JsonArray((double)box.Centre.X, (double)box.Centre.Y)) });
        double? ground = (g["heights"] as JsonArray)?.FirstOrDefault() is JsonValue hv && hv.TryGetValue<double>(out var gz) ? gz : null;
        if (under == null && ground is { } gd) under = ((float)(bottom - gd), "the ground");
        if (under is { } u)
        {
            if (u.Gap <= 0.03f && u.Gap >= -0.03f) parts.Add($"resting on {u.What}");
            else if (u.Gap > 0) parts.Add($"{Len(u.Gap)} above {u.What}");
        }
        if (ground is { } gr && bottom < gr - 0.03) parts.Add($"sunk {Len(gr - bottom)} into the ground");
        // against it: other prims' boxes (not avatars or anything worn)
        var near2 = w.Prims.Values.Where(x => !own.Contains(x.LocalID) && x.PrimData.PCode == PCode.Prim && !s.Objects.IsAttachment(w, x, out _, out _))
            .Select(x => (Prim: x, Box: BoxOf(w.RegionPosition(x), w.RegionRotation(x), x.Scale)))
            .Select(x => (x.Prim, Gap: boxes.Where(b => System.Numerics.Vector3.Distance(x.Box.Centre, b.Centre) < x.Box.Radius + b.Radius + 0.05f)
                .Select(b => BuildShapes.Gap(b, x.Box)).DefaultIfEmpty(float.MaxValue).Min()))
            .Where(x => x.Gap <= 0.01f).OrderBy(x => x.Gap).Take(6).ToList();
        if (near2.Count > 0)
        {
            var named = new List<string>();
            var into = new List<string>();
            bool rough = prims.Any(x => !BuildShapes.IsPlainBox(x));
            foreach (var (x, gap) in near2)
            {
                var n = await PrimNameAsync(x.LocalID, p);
                if (under is { } uu && uu.What == n && gap > -0.03f) continue;   // (said as what it rests on)
                rough |= !BuildShapes.IsPlainBox(x);
                if (!named.Contains(n)) named.Add(n);
                if (gap < -0.01f) into.Add($"{Len(-gap)} into {n}");
            }
            if (named.Count > 0) parts.Add((rough ? "close against " : "touching ") + Join(named) + (rough ? " (by the outer boxes)" : ""));
            parts.AddRange(into.Distinct());
        }
        return parts.Count == 0 ? null : string.Join("; ", parts);
    }

    /// <summary>"Leg, part 2 of Table" (named parts by name), "Table", or "another part of this object".</summary>
    async Task<string> PrimNameAsync(uint local, Primitive editing)
    {
        if (Host?.Session is not { } s || s.Region is not { } w || !w.Prims.TryGetValue(local, out var x)) return "something";
        var root = s.Objects.RootOf(w, x);
        if (x.Properties == null || root.Properties == null)
            try { await s.Objects.FetchAsync(w, new[] { x, root }.Distinct().ToList(), TimeSpan.FromSeconds(1.5), CancellationToken.None); } catch (Exception) { }
        string rootName = root.Properties?.Name is { Length: > 0 } rn ? rn : "an object";
        string own = x.Properties?.Name ?? "";
        bool same = s.Objects.RootOf(w, editing).LocalID == root.LocalID;
        if (x.LocalID == root.LocalID) return same ? "the root of this object" : rootName;
        if (!Linkset.Unnamed(own, rootName)) return same ? own : $"{own}, part of {rootName}";
        return same ? "another part of this object" : rootName;
    }

    static string Len(double m) => m < 1
        ? string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, Math.Round(m * 100))} centimetres")
        : string.Create(CultureInfo.InvariantCulture, $"{Math.Round(m, 1)} metres");

    // --- the lists ---------------------------------------------------------------------------------------------------

    /// <summary>The settings list for the tab chosen; rows that are still the same rows keep their place (only their words
    /// change), so a change while the person is in it doesn't move them.</summary>
    async Task ShowBuildRowsAsync(bool said = false)
    {
        int asked = ++_buildRowsAsked;
        var tab = BuildTabName;
        if (BuildLook() is not { } l)
        {
            _buildRows.AccessibleName = $"{tab} settings";
            Fill(_buildRows, new(), "Nothing to edit yet: type new box, or choose something in Objects (Alt+7) and press Control+B.");
            return;
        }
        List<(string Text, string Key, object Tag)> items;
        if (tab == "Content")
        {
            var contents = await ContentsAsync();
            // (another tab, another thing or a newer reading shown while these were on their way: they'd fill its list)
            if (asked != _buildRowsAsked) return;
            if (contents != null) _contentMarked.IntersectWith(contents.Select(c => c.Id));
            items = contents == null ? new() : contents.Select(c => (ContentRowWords(c), "item:" + c.Id, (object)c)).ToList();
            _buildRows.AccessibleName = (l.Whole ? $"Contents of the root of {l.RootName}" : $"Contents of {l.Name}") + (l.WornOn is { } on ? $", worn on {on}" : "");
            bool mayChange = (Host!.Session.State.PrimFlagsOf(l.P) & PrimFlags.ObjectModify) != 0;
            RowsInto(_buildRows, items, contents == null ? "Its contents couldn't be read."
                : mayChange ? "Nothing inside. add NAME puts an item from your inventory in."
                : "Nothing it shows you: what's inside a thing shows to those who may change it, or when it sells its contents.");
        }
        else
        {
            var face = tab == "Texture" ? _buildFace : null;
            items = BuildRows.For(l, tab, face).Select(r => (r.Words, r.Key, (object)r)).ToList();
            _buildRows.AccessibleName = tab == "Texture" ? $"Texture settings of {l.Name}, {(face is { } f ? l.FaceName(f) : "all sides")}" : $"{tab} settings of {l.Name}";
            RowsInto(_buildRows, items, "None.");
        }
        if (said) Answer(items.Count == 0 ? "None." : $"{items.Count} settings.");
    }

    int _buildRowsAsked;

    static void RowsInto(ListView list, List<(string Text, string Key, object Tag)> items, string empty)
    {
        if (items.Count > 0 && list.Items.Count == items.Count && items.Select((it, i) => list.Items[i].Name == it.Key).All(x => x))
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (list.Items[i].Text != items[i].Text) list.Items[i].Text = items[i].Text;
                list.Items[i].Tag = items[i].Tag;
            }
            return;
        }
        Fill(list, items, empty);
    }

    async Task ShowBuildFacesAsync(bool said = false)
    {
        if (BuildLook() is not { } l) { Fill(_buildFaces, new(), "No faces: nothing to edit yet."); return; }
        await Task.Yield();
        if (l.Whole)
        {
            _buildFaces.AccessibleName = $"Faces of {l.Name}";
            Fill(_buildFaces, new() { ($"All sides of all {l.Count} parts. Faces are each part's own: part 2, next or root picks one.", "all", null!) }, "No faces.");
            return;
        }
        var items = new List<(string Text, string Key, object Tag)> { ($"All sides ({(l.Faces == 1 ? "1 face" : $"{l.Faces} faces")})", "all", null!) };
        var shapes = _buildShapesOf == l.P.ID ? _buildShapes : null;
        (string, bool)? worn = l.WornOn is { } on ? (on, l.OnHud) : null;
        for (int i = 0; i < l.Faces; i++)
        {
            var words = shapes?.FirstOrDefault(f => f.Face == i) is { Area: > 0 } fs ? FaceWordsFor(fs, worn) : $"Face {i}";
            items.Add((words, i.ToString(CultureInfo.InvariantCulture), i));
        }
        if (l.Worn && !l.OnHud && l.Faces > 1) items[0] = (items[0].Text + "; on something worn on the body, faces go by number", "all", null!);
        else if (shapes == null && l.Faces > 1) items[0] = (items[0].Text + "; their directions aren't known without the 3D view (a mesh), so by number", "all", null!);
        _buildFaces.AccessibleName = $"Faces of {l.Name}";
        Fill(_buildFaces, items, "No faces.");
        var want = _buildFace is { } bf ? bf.ToString(CultureInfo.InvariantCulture) : "all";
        if (_buildFaces.Items[want] is { } sel && !_buildFaces.Focused) { sel.Selected = true; ReaderList.MakeCurrent(sel); }
        if (said) Answer(l.Faces == 1 ? "1 face." : $"{l.Faces} faces.");
    }

    // --- the settings list's keys ------------------------------------------------------------------------------------

    void BuildRowKey(KeyEventArgs e)
    {
        var item = _buildRows.FocusedItem;
        if (e.KeyCode == Keys.F5) { e.Handled = true; _ = RefreshBuildAsync(said: true); return; }
        if (e.KeyData == (Keys.Control | Keys.V) && BuildTabName == "Content")
        {
            e.Handled = e.SuppressKeyPress = true;
            _ = GuardedAsync(PasteIntoContentAsync, "paste");
            return;
        }
        if (item?.Tag is ContentItem c)
        {
            if (e.KeyCode == Keys.Enter) { e.Handled = e.SuppressKeyPress = true; _ = GuardedAsync(() => ContentEnterAsync(c), c.Name); }
            else if (e.KeyData == Keys.Space) { e.Handled = e.SuppressKeyPress = true; ToggleContentMark(item, c); }
            else if (e.KeyCode == Keys.Delete) { e.Handled = e.SuppressKeyPress = true; _ = GuardedAsync(() => RemoveChosenContentAsync(c), c.Name); }
            return;
        }
        if (item?.Tag is not BuildRow r || e.Control || e.Alt) return;
        switch (e.KeyCode)
        {
            case Keys.Enter: e.Handled = e.SuppressKeyPress = true; _ = GuardedAsync(() => EnterRowAsync(r), r.Label); break;
            case Keys.Space or Keys.Right: e.Handled = e.SuppressKeyPress = true; _ = GuardedAsync(() => StepRowAsync(r, e.Shift ? -1 : 1), r.Label); break;
            case Keys.Left: e.Handled = e.SuppressKeyPress = true; _ = GuardedAsync(() => StepRowAsync(r, -1), r.Label); break;
        }
    }

    async Task RefreshBuildAsync(bool said)
    {
        await ReadPartsAsync();
        await BuildWhereAsync();
        await ShowBuildFacesAsync();
        await ShowBuildRowsAsync(said);
    }

    /// <summary>Enter on a setting: a switch turned, a choice picked from its numbered list, anything else typed (the box
    /// opening with the value as it is).</summary>
    async Task EnterRowAsync(BuildRow r)
    {
        switch (r.Kind)
        {
            case RowKind.Info:
                if (r.Key == "where") { await BuildWhereAsync(); await ShowBuildRowsAsync(); Answer($"Where: {_buildWhere ?? "not known"}."); }
                else if (r.Key == "face") { _buildFaces.Focus(); }
                else Answer(r.Words + ".");
                return;
            case RowKind.Switch:
                await ApplyBuildAsync(r.Key, r.Value > 0 ? "off" : "on");
                return;
            case RowKind.Choice:
                ChoiceMenu(r);
                return;
        }
        var typed = Dialogs.Ask(this, r.Label, r.Ask, r.Now);
        if (typed == null) { Reader?.Answer("Not changed.", keep: false); return; }
        await ApplyBuildAsync(r.Key, typed);
    }

    /// <summary>A choice's numbered list (the 2009 design's numbered choices: shininess 0-3, bumpiness 0-17), the one it has
    /// checked; Enter takes one.</summary>
    void ChoiceMenu(BuildRow r)
    {
        var menu = new ContextMenuStrip { Name = "choiceMenu", AccessibleName = r.Label };
        for (int i = 0; i < r.Choices!.Length; i++)
        {
            var name = r.Choices[i];
            menu.Items.Add(new ToolStripMenuItem($"{i + r.First} {name}", null, (_, _) => _ = GuardedAsync(() => ApplyBuildAsync(r.Key, name), r.Label)) { Checked = i == r.Chosen });
        }
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        var at = _buildRows.FocusedItem?.Bounds ?? default;
        menu.Show(_buildRows, new Point(at.Left + 10, at.Bottom));
        Mnemonics.Fix(menu);
        if (r.Chosen >= 0 && r.Chosen < menu.Items.Count) menu.Items[r.Chosen].Select();
    }

    /// <summary>Right and Left: a number up or down by its step, a choice to the next or the one before, a switch turned.</summary>
    async Task StepRowAsync(BuildRow r, int dir)
    {
        switch (r.Kind)
        {
            case RowKind.Switch: await ApplyBuildAsync(r.Key, r.Value > 0 ? "off" : "on"); return;
            case RowKind.Choice when r.Choices is { Length: > 0 } ch:
                int i = r.Chosen < 0 ? 0 : ((r.Chosen + dir) % ch.Length + ch.Length) % ch.Length;
                await ApplyBuildAsync(r.Key, ch[i]);
                return;
            case RowKind.Number when r.Step > 0:
                var v = Math.Round((r.Value + dir * r.Step) / r.Step) * r.Step;
                await ApplyBuildAsync(r.Key, BuildRows.N(v, 4));
                return;
            default:
                Answer($"{r.Label}: Enter to type it.");
                return;
        }
    }

    // --- a change ----------------------------------------------------------------------------------------------------

    static readonly string[] Gated = { "next_perms", "everyone_perms", "group_perms", "sale" };

    /// <summary>A setting changed (a row or a typed command): through TesselBuild modify, the person's confirmation first
    /// for permissions, a sale or temporary; then said back as the region shows it.</summary>
    async Task ApplyBuildAsync(string key, string value)
    {
        if (key == "edit_linked") { await EditLinkedAsync(value); return; }
        if (key == "overall") { await ScaleAsync(value); return; }
        if (BuildLook() is not { } l) { Answer(NothingToEdit); return; }
        var face = BuildRows.TabOf(key) == "Texture" ? _buildFace : null;
        var (args, error) = BuildRows.Change(l, key, value, face, TextureFor);
        if (args == null)
        {
            if (BuildRows.WordsFor(key) is { } words) _buildAsked = (words, Environment.TickCount64);
            Answer(error ?? "Not changed.");
            return;
        }
        _buildAsked = null;
        // what keeps it safe, whichever part is being edited: every part of the object, as the Locked box on all of it
        if (key == "locked" && l.Count > 1)
        {
            var locked = args[0]["locked"];
            args = BuildLinkset().Select(x => new JsonObject { ["id"] = x.ID.ToString(), ["locked"] = locked?.DeepClone() }).ToList();
        }
        var before = BuildRows.Row(l, key, face)?.Words;
        if (!await ModifyAsync(args)) return;
        var after = await EchoAsync(key, face, before);
        bool placed = key.StartsWith("pos.") || key.StartsWith("size.") || key.StartsWith("rot.") || key is "type" or "cut" or "slice" or "hollow" or "taper";
        if (placed) await BuildWhereAsync();
        await ShowBuildRowsAsync();
        if (key.StartsWith("size.") || key.StartsWith("rot.") || key == "type") await ShowBuildFacesAsync();
        // (the light's own settings show only once it's on, so where they are is said then)
        var lightNext = key == "light" && BuildLook() is { LightOn: true } ? " Set it with light colour, intensity, light radius and falloff." : "";
        Answer(after == null ? $"Sent; Second Life hasn't shown the change yet. F5 reads the settings again."
            : $"{after}.{ScopeWords(l, key)}{(placed ? WhereAfter(l) : "")}{lightNext}");
    }

    /// <summary>Whether a change just said went to this part or all of it, where the setting's own words don't say.</summary>
    static string ScopeWords(PrimLook l, string key)
    {
        if (l.Count == 1) return "";
        if (key is "physical" or "temp" or "phantom" or "locked") return $" All {l.Count} parts.";
        if (key.StartsWith("pos.")) return l.IsRoot ? $" All {l.Count} parts moved with it." : " This part only.";
        if (key.StartsWith("rot.")) return l.IsRoot ? $" All {l.Count} parts turned round the root." : " This part only.";
        return l.Whole ? "" : " This part only.";
    }

    const string NothingToEdit = "Nothing to edit: new box makes one, or choose something in Objects (Alt+7) and press Control+B.";

    /// <summary>TesselBuild modify on the prim being edited (or the prim a set names), several sets as one undo step and
    /// one confirmation; a refusal said in the person's terms. False when it didn't go (refused, or cancelled at the
    /// confirmation).</summary>
    async Task<bool> ModifyAsync(List<JsonObject> sets)
    {
        foreach (var a in sets)
        {
            if (!a.ContainsKey("id")) a["id"] = _buildId.ToString();
            FromWhereWorn(a);
        }
        bool gate = sets.Any(a => a.Select(kv => kv.Key).Any(Gated.Contains) || a["temp"] is JsonValue tv && tv.TryGetValue<bool>(out var temp) && temp);
        var (op, args) = sets.Count == 1 ? ("modify", sets[0]) : ("modifyEach", new JsonObject { ["edits"] = new JsonArray(sets.ToArray<JsonNode>()) });
        var r = gate ? await ConfirmedAsync("TesselBuild", op, args) : await _ops.DoAsync("TesselBuild", op, args);
        if (r == null) return false;   // ("Cancelled." was said)
        if (PersonOps.Error(r) is { } e)
        {
            Answer(BuildLook() is { Locked: true } l ? $"{Cap(l.Name)} is locked, so that wasn't changed: locked off frees it." : $"Not changed: {Theirs(e)}");
            return false;
        }
        return true;
    }

    /// <summary>A worn prim's place as the editor reckons it (from where it's worn, BuildLook's frame) put as modify's
    /// own keys for it: a root's offset from its attachment point, a part's from its root. Out in the world, left as it is.</summary>
    void FromWhereWorn(JsonObject a)
    {
        if (Host?.Session is not { Region: { } w } s || !UUID.TryParse(a.Str("id"), out var id) || w.PrimById(id) is not { } p) return;
        var root = s.Objects.RootOf(w, p);
        if (WornPoint(root) == null) return;
        bool isRoot = root.LocalID == p.LocalID;
        if (a.Nums("pos") is { Length: 3 } pa)
        {
            var v = new LibreMetaverse.Vector3((float)pa[0], (float)pa[1], (float)pa[2]);
            if (!isRoot) v = (v - root.Position) * LibreMetaverse.Quaternion.Conjugate(root.Rotation);
            a.Remove("pos");
            a["local_pos"] = Xyz(v.X, v.Y, v.Z);
        }
        LibreMetaverse.Quaternion? q = null;
        if (a.Nums("rot") is { Length: 4 } ra) q = new LibreMetaverse.Quaternion((float)ra[0], (float)ra[1], (float)ra[2], (float)ra[3]);
        else if (a.Nums("rot_euler") is { Length: 3 } ea)   // (degrees, as BuildOps reads them)
            q = Sojourn.Core.Agents.BuildOps.FromDegrees(ea[0], ea[1], ea[2]);
        if (q is { } rq)
        {
            var local = LibreMetaverse.Quaternion.Normalize(isRoot ? rq : rq * LibreMetaverse.Quaternion.Conjugate(root.Rotation));
            a.Remove("rot");
            a.Remove("rot_euler");
            a["local_rot"] = new JsonArray((double)local.X, (double)local.Y, (double)local.Z, (double)local.W);
        }
    }

    /// <summary>The op's words are the assistant's ("I don't have modify rights"): said as the person's.</summary>
    static string Theirs(string e) => PersonOps.Words(e);

    /// <summary>The setting's words once the region shows them changed (up to 3 s), or null. On all of a linked object,
    /// once they've settled too, the parts' updates arriving one by one.</summary>
    async Task<string?> EchoAsync(string key, int? face, string? before)
    {
        bool whole = BuildLook() is { Whole: true };
        async Task RenewAsync()
        {
            if (Host?.Session is { } s && s.Region is { } w && BuildPrim() is { } p)
                try { await s.Objects.RenewAsync(w, whole || key == "locked" ? BuildLinkset() : new List<Primitive> { p }, TimeSpan.FromSeconds(3), CancellationToken.None); } catch (Exception) { }
        }
        bool inProperties = BuildRows.TabOf(key) == "General" || key == "locked";
        if (inProperties) await RenewAsync();
        string? seen = null;
        int same = 0;
        for (int i = 0; i < 30; i++)
        {
            if (BuildLook() is { } l && BuildRows.Row(l, key, face) is { } r && r.Words != before)
            {
                if (!whole) return r.Words;
                if (r.Words == seen && ++same >= 3) return seen;
                if (r.Words != seen) { seen = r.Words; same = 0; }
            }
            if (i == 20 && seen == null) return null;
            if (whole && inProperties && i % 5 == 4) await RenewAsync();
            await Task.Delay(150);
        }
        return seen;
    }

    // --- typed commands ----------------------------------------------------------------------------------------------

    // one command a line, to arrow through in a window (help, Build > Build commands): said whole as one answer, the
    // blind tester asked for it six times in her first quarter hour of building
    const string BuildHelp = """
        Build commands
        Tabs: general, object, features, texture, content. A tab's name lists its settings
        A setting and a value changes it: name Table top (or rename Table top), hollow 50, phantom on, material glass
        More settings: colour red, transparency 50, shininess 2, bump bricks, fullbright on, glow 0.3
        Light: light on, then light colour orange, intensity 0.8, light radius 5, falloff 0.75. transparency 100 makes the thing itself unseen, its light still shining
        A value alone sets the setting you just named: colour, then red
        Size 1 1 0.2, position z 25, rotation z 90. A setting's name alone says how it is
        Making one: new box, or new cylinder 2 metres ahead. It's set down on what's there, and you edit it
        Shapes: box, cylinder, prism, sphere, torus, tube, ring, cone, pyramid. type sphere, or sphere alone, changes the one you're editing; shapes lists them
        Faces: face top, face 2, face north. all sides: every face
        Moving: move a metre to my left, move by 20 cm up, move to 128 64 25
        Turning: turn 90 left, turn 45 around x. Sizing: scale 2 doubles every side
        where: where it is, what it rests on and touches. what: what it is. look: the assistant describes it
        Joining: link tunnel joins the object called tunnel to this one, which stays the root. link alone lists your objects to pick from. unlink takes a part out again
        All of a linked object: all parts, or edit linked off, where a linked object starts. Moving, turning, scale, colours and textures go to every part
        One part: part 2, part tunnel, edit tunnel, root, next, previous, or edit linked on. It's said which. parts lists them
        Always all of it: duplicate, delete, take, locked, physical, temporary, phantom
        Locked: lock, or locked on, keeps it from being moved or changed by a slip. unlock, or locked off, frees it
        Copying settings: copy from wall takes everything but its name and place, from an object or part of yours. copy colour from part 2. Any of shape, size, rotation, material, colour, texture, features
        In content: add NAME, remove NAME, copy NAME into your inventory. copy all: everything inside, into a new folder named for it at the top of your inventory
        Something you wear (Control+B on it in what you wear, Alt+Shift+7): position 0 0 0.1 and rotation are from where it's worn; turn 90 around z turns it there
        export: save what you're editing, all of it, to a file (export as dae, or xml): only what you made yourself. import: rebuild one from a file, 2 metres ahead
        undo, redo. done, or Escape, goes back
        """;

    static readonly string ShapesWords = "Shapes: box, cylinder, prism, sphere, torus, tube, ring, cone and pyramid. "
        + "new and a shape makes one; type and a shape changes the one you're editing.";

    /// <summary>The build commands in a window to arrow through, said as such.</summary>
    void ShowBuildHelp()
    {
        Answer("Build commands, in a window to arrow through. Escape closes it.");
        BeginInvoke(() => ShowText("Build commands", BuildHelp));
    }

    /// <summary>`//build WORDS` from any input: the editor's command, without going there.</summary>
    Task BuildWordsAsync(string words)
    {
        if (words.Trim().Length > 0) return BuildCommandAsync(words);
        GoBuild();
        return Task.CompletedTask;
    }

    /// <summary>A build command, its failure said and logged rather than lost with the task nobody awaits.</summary>
    Task BuildCommandAsync(string text) => GuardedAsync(() => BuildCommandCoreAsync(text), text);

    async Task GuardedAsync(Func<Task> act, string what)
    {
        try { await act(); }
        catch (Exception e)
        {
            Console.Error.WriteLine($"access: build: {what}: {e}");
            Answer($"That didn't work ({e.GetType().Name}: {e.Message}); it's in the log.");
        }
    }

    /// <summary>The words the box takes besides the settings (BuildRows.Words), for a mistyped one.</summary>
    static readonly string[] BuildVerbs =
    {
        "help", "shapes", "new", "edit", "done", "what", "where", "face", "move", "turn", "scale", "duplicate", "delete", "take",
        "link", "unlink", "part", "parts", "root", "next", "previous", "add", "paste", "remove", "copy", "undo", "redo", "look", "general", "object",
        "features", "texture", "content", "type", "size", "position", "rotation", "unlock", "all parts", "edit linked", "export", "import",
    };

    /// <summary>The setting she named alone, or gave a value it didn't take, and when: a value alone in the next two minutes
    /// is for it (the blind tester asked for colour, then typed red, and heard "Did you mean redo?").</summary>
    (string Words, long At)? _buildAsked;

    async Task BuildCommandCoreAsync(string text)
    {
        var t = text.Trim();
        // (what she types here, as the Say box's typed lines: her log of one day had only the answers)
        _ops.Session.Log.LogInformation("build box: {Words}", t);
        // a // command runs from here as from any box (the blind tester's //help here met "No build command")
        if (Commands.IsCommand(t)) { await _cmd.RunAsync(t); return; }
        // "rename Table top": the inventory's word for it, as she typed it
        if (t.StartsWith("rename ", StringComparison.OrdinalIgnoreCase)) t = "name " + t[7..].Trim();
        var lower = t.ToLowerInvariant();
        var sp = lower.IndexOf(' ');
        var verb = sp < 0 ? lower : lower[..sp];
        var rest = sp < 0 ? "" : t[(sp + 1)..].Trim();
        var tabIndex = Array.FindIndex(BuildRows.Tabs, x => x.Equals(verb, StringComparison.OrdinalIgnoreCase) || x.Equals(verb.TrimEnd('s'), StringComparison.OrdinalIgnoreCase));
        if (tabIndex >= 0 && rest.Length == 0) { await SayTabAsync(tabIndex); return; }
        switch (verb)
        {
            case "help" or "?" or "commands": ShowBuildHelp(); return;
            case "shapes" or "types" or "kinds": Answer(ShapesWords); return;
            case "new" or "make" or "create": await NewPrimAsync(rest); return;
            case "edit" when rest.StartsWith("linked", StringComparison.OrdinalIgnoreCase): await EditLinkedAsync(rest[6..]); return;
            case "edit" when rest.Length > 0: await EditNamedAsync(rest); return;
            case "edit": GoBuild(); return;
            case "done" or "close" or "exit": BuildBack(); return;
            case "import": await ImportWordsAsync(rest); return;
            case "export" when rest.Length == 0 || rest.StartsWith("as ", StringComparison.OrdinalIgnoreCase): await ExportWordsAsync(rest); return;
        }
        if (BuildLook() is not { } l) { Answer(NothingToEdit); return; }
        switch (verb)
        {
            // (none of these for something worn, as the official viewer has none for an attachment)
            case "delete" or "take" or "duplicate" or "link" or "unlink" or "move" or "put" or "place" when l.Worn:
                Answer(WornOnly(l, verb is "put" or "place" ? "move" : verb));
                return;
            case "what" or "status" or "summary": await BuildWhereAsync(); Answer(BuildSummary()); return;
            case "where" or "touching" when rest.Length == 0:
                await BuildWhereAsync();
                await ShowBuildRowsAsync();
                Answer($"{Cap(l.Name)}: {_buildWhere ?? "not known"}.");
                return;
            case "face" or "side": PickFace(rest); return;
            case "all" when rest is "sides" or "faces": PickFace("all"); return;
            // (all parts is the word offered: "whole" sounds as "hole", a setting here)
            case "all" when rest.Equals("parts", StringComparison.OrdinalIgnoreCase) || rest.Equals("of it", StringComparison.OrdinalIgnoreCase):
            case "whole" when rest.Length == 0 || rest.Equals("object", StringComparison.OrdinalIgnoreCase):
                await AllPartsAsync(l);
                return;
            case "parts": SayParts(l); return;
            case "lock" when rest.Length == 0: await ApplyBuildAsync("locked", "on"); return;
            case "unlock" when rest.Length == 0: await ApplyBuildAsync("locked", "off"); return;
            case "move" or "put" or "place": await MoveBuildAsync(rest); return;
            case "turn" or "rotate" or "spin": await TurnAsync(rest); return;
            case "scale": await ScaleAsync(rest); return;
            case "size" when rest.Length == 0:
                Answer(BuildRows.Row(l, l.Whole ? "overall" : "size.x", null) is { } oa && l.Whole ? oa.Words + "." : $"{Said(l, "size")}.");
                return;
            case "position" or "pos" when rest.Length == 0: Answer($"{Said(l, "pos")}."); return;
            case "rotation" when rest.Length == 0: Answer($"{Said(l, "rot")}."); return;
            case "size" when l.Whole:
                Answer($"Size is each part's own: scale 2 sizes all of it, or part 2, next or root picks a part. You're editing all {l.Count} parts.");
                return;
            case "size" when BuildRows.Numbers(rest, true) is { Count: 1 or 3 } sz:
                await SetVectorAsync("scale", sz.Count == 1 ? new[] { sz[0], sz[0], sz[0] } : sz.ToArray(), "Size");
                return;
            case "position" or "pos" when BuildRows.Numbers(rest, true) is { Count: 3 } at:
                await SetVectorAsync("pos", at.ToArray(), "Position");
                return;
            case "rotation" when BuildRows.Numbers(rest, false) is { Count: 3 } rot:
                await SetVectorAsync("rot_euler", rot.ToArray(), "Rotation");
                return;
            case "undo" or "redo": await UndoAsync(verb == "redo", rest); return;
            case "delete": await DeleteBuildAsync(l); return;
            case "take": await TakeBuildAsync(l); return;
            case "duplicate": await DuplicateAsync(l, rest); return;
            case "link": await LinkAsync(l, rest); return;
            case "unlink": await UnlinkAsync(l); return;
            // (alone: "next owner copy off" is a setting)
            case "part":
            case "root" or "next" or "previous" or "prev" when rest.Length == 0:
                await PartStepAsync(l, verb, rest);
                return;
            case "add": await AddContentAsync(rest); return;
            case "paste": await PasteIntoContentAsync(); return;
            case "remove" when rest.Length > 0: await RemoveContentNamedAsync(rest); return;
            case "copy" when CopyAllWords.IsMatch(rest): await CopyAllContentAsync(); return;
            case "copy" when rest.Length > 0:
                if (System.Text.RegularExpressions.Regex.Match(rest, @"^(?:(?<what>.*?)\s+)?from\s+(?<source>.+)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase) is { Success: true } cm
                    && CopyWhat(cm.Groups["what"].Value) is { } what)
                    await CopySettingsAsync(l, what, cm.Groups["what"].Length > 0, cm.Groups["source"].Value);
                else await CopyContentAsync(rest);
                return;
            case "look" or "describe": DescribeBuild(l); return;
        }
        if (BuildRows.Match(t) is not { } m)
        {
            // (only a value that setting takes: sphere after colour is still a shape)
            if (_buildAsked is { } asked && Environment.TickCount64 - asked.At < 120_000
                && BuildRows.Match($"{asked.Words} {t}") is { Value.Length: > 0 } forAsked
                && BuildRows.Change(l, forAsked.Key, forAsked.Value, BuildRows.TabOf(forAsked.Key) == "Texture" ? _buildFace : null, TextureFor).Item1 != null)
            {
                await ApplyBuildAsync(forAsked.Key, forAsked.Value);
                return;
            }
            // a shape's name alone is the type of what's edited (she typed sphere three times)
            if (BuildRows.Types.Contains(lower)) { await ApplyBuildAsync("type", lower); return; }
            if (BuildRows.ParseColour(t) is not null)
            {
                Answer($"{t} is a colour: colour {t} colours its faces{(l.LightOn ? $", light colour {t} its light" : "")}.");
                return;
            }
            // what she typed back in the box to fix, rather than typed again
            if (_buildCommand.Text.Length == 0) { _buildCommand.Text = text.Trim(); _buildCommand.SelectionStart = _buildCommand.Text.Length; }
            // a word it knows with what it can't read after it ("rotation 0 0 rotaiton 0 0 145" was told there's no
            // rotation and asked if she meant rotation): what the word takes
            var takes = verb switch
            {
                "rotation" => "Rotation takes three numbers of degrees, X, Y and Z: rotation 0 0 145.",
                "position" or "pos" => "Position takes three numbers of metres, X, Y and Z, in the region: position 128 128 25.",
                "size" => "Size takes one number of metres for all three, or three, X, Y and Z: size 0.5, or size 1 2 0.5.",
                _ => null,
            };
            var guess = Typos.Closest(verb, BuildVerbs.Concat(BuildRows.Words));
            if (takes == null && guess != null && guess.Equals(verb, StringComparison.OrdinalIgnoreCase))
                takes = $"{Cap(verb)} didn't take what came after it: help says what each takes.";
            Answer(takes != null ? $"{takes} It's back in the box to correct."
                : $"No build command or setting {verb}.{(guess != null ? $" Did you mean {guess}?" : " help lists them.")} It's back in the box to correct.");
            return;
        }
        if (m.Value.Length == 0)
        {
            if (BuildRows.NotWorn(l, m.Key) is { } notWorn) { Answer(notWorn); return; }
            if (l.Whole && BuildRows.OnesOwn(m.Key)) { Answer(BuildRows.OwnWords(l, m.Key)); return; }
            var face = BuildRows.TabOf(m.Key) == "Texture" ? _buildFace : null;
            if (m.Key == "where") await BuildWhereAsync();
            _buildAsked = (t, Environment.TickCount64);
            Answer((BuildRows.Row(BuildLook() ?? l, m.Key, face)?.Words ?? m.Key) + ".");
            return;
        }
        await ApplyBuildAsync(m.Key, m.Value);
    }

    /// <summary>A tab's name typed: its settings read out, and the list showing it.</summary>
    async Task SayTabAsync(int tab)
    {
        if (_buildTab.SelectedIndex != tab) _buildTab.SelectedIndex = tab;
        if (BuildLook() is not { } l) { Answer(NothingToEdit); return; }
        if (BuildRows.Tabs[tab] == "Object") await BuildWhereAsync();
        if (BuildRows.Tabs[tab] == "Content")
        {
            var c = await ContentsAsync();
            await ShowBuildRowsAsync();
            // (a linked object's are its root's, as the list's name says)
            var of = l.Whole ? $"the root of {l.RootName}" : l.Name;
            Answer(c == null ? "Its contents couldn't be read." : c.Count == 0 ? $"Content: nothing inside {of}."
                : $"Content of {of}, {(c.Count == 1 ? "1 item" : $"{c.Count} items")}: {string.Join("; ", c.Select(ContentWords))}.");
            return;
        }
        await ShowBuildRowsAsync();
        var face = BuildRows.Tabs[tab] == "Texture" ? _buildFace : null;
        var rows = BuildRows.For(BuildLook() ?? l, BuildRows.Tabs[tab], face);
        Answer($"{BuildRows.Tabs[tab]}: {string.Join("; ", rows.Select(r => r.Words))}.");
    }

    void PickFace(string words)
    {
        if (BuildLook() is not { } l) return;
        var w = words.Trim().ToLowerInvariant();
        if (l.Whole)
        {
            Answer(w is "" or "all" or "all sides" or "all faces" or "every face" or "every side" ? $"All sides of all {l.Count} parts."
                : $"Faces are each part's own: part 2, next or root picks one. You're editing all {l.Count} parts.");
            return;
        }
        if (w is "" ) { Answer($"Face: {(_buildFace is { } f0 ? l.FaceName(f0) : "all sides")}. face top, face 2, or all sides."); return; }
        if (w is "all" or "all sides" or "all faces" or "every face" or "every side")
        {
            _buildFace = null;
            Answer($"All sides ({(l.Faces == 1 ? "1 face" : $"{l.Faces} faces")}).");
        }
        else
        {
            var shapes = _buildShapesOf == l.P.ID ? _buildShapes : null;
            int? hit = null;
            if (int.TryParse(w.Replace("face ", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
                hit = n >= 0 && n < l.Faces ? n : null;
            else if (shapes != null)
                // (something worn: by its own axes, a HUD's as on the screen; the compass and where she stands say nothing there)
                hit = (BuildShapes.ByAxis(shapes, w, new(l.Rot.X, l.Rot.Y, l.Rot.Z, l.Rot.W), compass: !l.Worn)
                       ?? (!l.Worn ? Linkset.FindFace(shapes, w, Eye()) : l.OnHud ? Linkset.FindHudFace(shapes, w) : null))?.Face;
            if (hit is not { } face)
            {
                Answer(shapes == null && !int.TryParse(w, out _) ? $"Its faces' directions aren't known (a mesh, without the 3D view): a number from 0 to {l.Faces - 1}."
                    : l.OnHud ? $"No face {words.Trim()}: front, back, top, bottom, left, right, inside, plusx, or a number from 0 to {l.Faces - 1}."
                    : l.Worn ? $"On something worn on the body, faces go by number, from 0 to {l.Faces - 1}, or by its own axes: plusx, minusz."
                    : $"No face {words.Trim()}: top, bottom, front, far, left, right, inside, north, plusx, or a number from 0 to {l.Faces - 1}.");
                return;
            }
            _buildFace = face;
            Answer($"Face: {l.FaceName(face)}.");
        }
        _ = ShowBuildFacesAsync();
        if (BuildTabName == "Texture") _ = ShowBuildRowsAsync();
    }

    async Task SetVectorAsync(string key, double[] v, string label)
    {
        if (key == "scale" && v.Any(x => x < 0.01 || x > 64)) { Answer("Size: each from 0.01 to 64 metres."); return; }
        if (key == "pos" && BuildLook() is { Worn: true } worn)
        {
            if (worn.IsRoot && Math.Sqrt(v.Sum(x => x * x)) > BuildRows.MaxWornOffset) { Answer(BuildRows.WornTooFar(worn)); return; }
        }
        else if (key == "pos" && (v[0] is < 0 or > 256 || v[1] is < 0 or > 256 || v[2] is < 0 or > 4096)) { Answer("Position: inside the region, 0 to 256 east and north."); return; }
        var args = new JsonObject { [key] = new JsonArray(v.Select(x => (JsonNode)x).ToArray()) };
        await ChangedAsync(args, label);
    }

    /// <summary>A placement change (move, turn, size by command) sent, then said back with where it ended up.</summary>
    async Task ChangedAsync(JsonObject args, string label)
    {
        if (BuildLook() is not { } before) return;
        var key = args.ContainsKey("scale") ? "size" : args.ContainsKey("pos") ? "pos" : "rot";
        string Words(PrimLook l) => Said(l, key);
        var was = Words(before);
        if (!await ModifyAsync(new List<JsonObject> { args })) return;
        string? now = null;
        for (int i = 0; i < 20 && now == null; i++)
        {
            await Task.Delay(150);
            if (BuildLook() is { } l && Words(l) != was) now = Words(l);
        }
        await BuildWhereAsync();
        await ShowBuildRowsAsync();
        await ShowBuildFacesAsync();
        Answer(now == null ? $"{label} sent; Second Life hasn't shown the change yet."
            : $"{now}.{ScopeWords(before, key == "size" ? "size.x" : key + ".x")}{WhereAfter(BuildLook() ?? before)}");
    }

    /// <summary>Its size, position or rotation, as said back (something worn's from where it's worn, in centimetres' detail).</summary>
    static string Said(PrimLook l, string key)
    {
        var from = l.WornOn is { } on ? $" from {on}" : "";
        int dp = l.Worn ? 3 : 2;
        return key switch
        {
            "size" => $"Size: {BuildRows.N(l.P.Scale.X)} by {BuildRows.N(l.P.Scale.Y)} by {BuildRows.N(l.P.Scale.Z)} metres",
            "pos" => $"Position{from}: {BuildRows.N(l.Pos.X, dp)}, {BuildRows.N(l.Pos.Y, dp)}, {BuildRows.N(l.Pos.Z, dp)}{(l.Worn ? " metres" : "")}",
            _ => $"Rotation{from}: {BuildRows.N(BuildRows.Euler(l.Rot).X, 1)}, {BuildRows.N(BuildRows.Euler(l.Rot).Y, 1)}, {BuildRows.N(BuildRows.Euler(l.Rot).Z, 1)} degrees",
        };
    }

    /// <summary>move WORDS: where from the person ("a metre to my left", "2 metres ahead"), set down on what's under the
    /// spot; "by 20 cm up" from where it is; "to 128 64 25" in the region.</summary>
    async Task MoveBuildAsync(string words)
    {
        if (Host?.Session is not { } s || s.Region is not { } w || BuildPrim() is not { } p || BuildLook() is not { } l) { Answer(NothingToEdit); return; }
        if (words.StartsWith("to ", StringComparison.OrdinalIgnoreCase) && BuildRows.Numbers(words, true) is { Count: 2 or 3 } at)
        {
            await SetVectorAsync("pos", new[] { at[0], at[1], at.Count == 3 ? at[2] : l.Pos.Z }, "Position");
            return;
        }
        var (spot, error) = PlaceWords.Parse(words);
        if (spot == null) { Answer(error!); return; }
        double x, y, z;
        if (spot.Relative || !spot.Horizontal)
        {
            var (dx, dy) = spot.Offset(_ops.Me()?.Heading ?? 0);
            (x, y, z) = (l.Pos.X + dx, l.Pos.Y + dy, l.Pos.Z + spot.Up);
        }
        else
        {
            if (await SpotAsync(spot, p) is not { } a) { Answer("Not in a region yet."); return; }
            // its own underside on the surface: the whole object's for its root, else this part's box
            double below = l.IsRoot ? await BottomAsync(s.Objects.RootOf(w, p).ID)
                : l.Pos.Z - new BuildShapes.Box(default, new(l.Rot.X, l.Rot.Y, l.Rot.Z, l.Rot.W), new(p.Scale.X / 2, p.Scale.Y / 2, p.Scale.Z / 2)).Bottom;
            (x, y, z) = (a.X, a.Y, a.Z + spot.Up + below);
        }
        await SetVectorAsync("pos", new[] { x, y, z }, "Position");
    }

    /// <summary>turn DEGREES [left | right | around x | y | z]: about the region's vertical by default, left being
    /// counter-clockwise seen from above (Second Life's own sense of positive).</summary>
    async Task TurnAsync(string words)
    {
        if (BuildLook() is not { } l) return;
        var w = words.ToLowerInvariant();
        if (BuildRows.Numbers(w, false) is not { Count: 1 } nums) { Answer(l.Worn ? "turn 90 around z (or x, or y)." : "turn 90, turn 45 right, turn 90 around x."); return; }
        // something worn has no left and right from above: it turns round its attachment point's own X, Y or Z
        if (l.Worn && !System.Text.RegularExpressions.Regex.IsMatch(w, @"\b(around|about) [xyz]\b"))
        {
            Answer($"Something worn turns round the X, Y or Z of where it's worn, {l.WornOn}: turn {BuildRows.N(nums[0])} around z, for one.");
            return;
        }
        double deg = nums[0] * (w.Contains("right") || w.Contains("clockwise") && !w.Contains("counter") && !w.Contains("anti") ? -1 : 1);
        var axis = w.Contains("around x") || w.Contains("about x") ? LibreMetaverse.Vector3.UnitX
            : w.Contains("around y") || w.Contains("about y") ? LibreMetaverse.Vector3.UnitY : LibreMetaverse.Vector3.UnitZ;
        var q = l.Rot * LibreMetaverse.Quaternion.CreateFromAxisAngle(axis, (float)(deg * Math.PI / 180));
        q = LibreMetaverse.Quaternion.Normalize(q);
        await ChangedAsync(new JsonObject { ["rot"] = new JsonArray((double)q.X, (double)q.Y, (double)q.Z, (double)q.W) }, "Turn");
    }

    async Task ScaleAsync(string words)
    {
        if (BuildLook() is not { } l) return;
        if (BuildRows.Numbers(words.Replace("%", " percent"), false) is not { Count: 1 } n || n[0] <= 0) { Answer("scale 2 doubles it; scale 0.5 halves it."); return; }
        double f = words.Contains('%') || words.Contains("percent") ? n[0] / 100 : n[0];
        if (l.Parts is { } parts) { await ScaleAllAsync(l, parts, f); return; }
        await SetVectorAsync("scale", new[] { l.P.Scale.X * f, l.P.Scale.Y * f, l.P.Scale.Z * f }, "Size");
    }

    /// <summary>scale on all of a linked object: every part's size and its distance from the root, each sent as a part's
    /// own (the region takes those from any viewer), one undo step. Second Life's link distance is the region's to hold
    /// to, so it's noted and read back rather than refused.</summary>
    async Task ScaleAllAsync(PrimLook l, IReadOnlyList<PrimLook> parts, double f)
    {
        static double Least(LibreMetaverse.Vector3 s) => Math.Min(Math.Min(s.X, s.Y), s.Z);
        static double Most(LibreMetaverse.Vector3 s) => Math.Max(Math.Max(s.X, s.Y), s.Z);
        double low = parts.Max(x => 0.01 / Least(x.P.Scale)), high = parts.Min(x => 64 / Most(x.P.Scale));
        if (f < low || f > high)
        {
            Answer($"Scale {BuildRows.N(f)}: each part has to stay between 1 centimetre and 64 metres, so this one goes from scale {BuildRows.N(low)} to {BuildRows.N(high)}.");
            return;
        }
        var was = l.Overall;
        var sets = parts.Select(x =>
        {
            var set = new JsonObject { ["id"] = x.P.ID.ToString(), ["scale"] = Xyz(x.P.Scale.X * f, x.P.Scale.Y * f, x.P.Scale.Z * f) };
            if (!x.IsRoot) set["local_pos"] = Xyz(x.P.Position.X * f, x.P.Position.Y * f, x.P.Position.Z * f);
            return set;
        }).ToList();
        if (!await ModifyAsync(sets)) return;
        var want = was * (float)f;
        bool Shown() => BuildLook() is { Whole: true } n && System.Numerics.Vector3.Distance(n.Overall, want) < 0.01f + want.Length() * 0.005f;
        for (int i = 0; i < 30 && !Shown(); i++) await Task.Delay(150);
        await BuildWhereAsync();
        await ShowBuildRowsAsync();
        if (BuildLook() is not { Whole: true } now) return;
        var overall = $"{BuildRows.N(now.Overall.X)} by {BuildRows.N(now.Overall.Y)} by {BuildRows.N(now.Overall.Z)} metres overall";
        var far = now.Overall.Length() > 54 ? " Second Life's links reach about 54 metres, so that may not hold there." : "";
        Answer(Shown() ? $"Scaled {l.Name} by {BuildRows.N(f)}: {overall}.{far}{WhereAfter(now)}"
            : $"Scale {BuildRows.N(f)} sent, and Second Life shows {overall} so far: not all of it may have taken. undo goes back.{far}");
    }

    // --- making, copying, linking, deleting -------------------------------------------------------------------------

    static readonly string[] NewShapes = { "box", "cylinder", "prism", "sphere", "torus", "tube", "ring", "cone", "pyramid" };

    /// <summary>new [SHAPE] [WHERE]: a prim half a metre each way, where the words say (2 metres ahead unless said), with
    /// its underside on what's there (a floating rez in Radegast, the smallest first test); then
    /// it's the one being edited.</summary>
    async Task NewPrimAsync(string words)
    {
        var w = words.Trim();
        var shape = "box";
        var first = w.Split(' ', 2)[0].ToLowerInvariant().TrimEnd('s');
        if (first is "a" or "an" && w.Split(' ', 2) is { Length: 2 } wa) { w = wa[1]; first = w.Split(' ', 2)[0].ToLowerInvariant(); }
        if (first == "prim" || NewShapes.Contains(first)) { shape = first == "prim" ? "box" : first; w = w.Split(' ', 2) is { Length: 2 } r ? r[1] : ""; }
        var (spot, error) = PlaceWords.Parse(w.Length == 0 ? "2 metres ahead" : w);
        if (spot == null) { Answer(error!); return; }
        if (spot.Relative) { Answer("Say where from you: new box 2 metres ahead."); return; }
        if (!spot.Horizontal) spot = spot with { Ahead = 2 };
        if (await SpotAsync(spot, null) is not { } at) { Answer("Not in a region yet."); return; }
        var r0 = await _ops.DoAsync("TesselBuild", "create", new JsonObject { ["shape"] = shape, ["pos"] = Xyz(at.X, at.Y, at.Z + spot.Up + 0.5), ["scale"] = Xyz(0.5, 0.5, 0.5) });
        if (PersonOps.Error(r0) is { } e || !UUID.TryParse(r0.Str("id"), out var id)) { Answer($"Couldn't make a {shape}: {Theirs(PersonOps.Error(r0) ?? "no prim came")}"); return; }
        var bottom = await BottomAsync(id);
        await _ops.DoAsync("TesselBuild", "modify", new JsonObject { ["id"] = id.ToString(), ["pos"] = Xyz(at.X, at.Y, at.Z + spot.Up + bottom) });
        await Task.Delay(400);
        SetBuildTarget(id);
        if (_areas.SelectedTab != _buildPage) { _ = BuildSelectAsync(); }
        await BuildWhereAsync();
        await ShowBuildFacesAsync();
        await ShowBuildRowsAsync();
        Answer($"Made a {shape}, half a metre each way, {PlaceWords.Say(spot)}{OnWhat(at)}. Editing it.");
    }

    async Task DuplicateAsync(PrimLook l, string words)
    {
        if (Host?.Session is not { } s || s.Region is not { } w || BuildPrim() is not { } p) return;
        var root = s.Objects.RootOf(w, p);
        double ox, oy, oz = 0;
        if (words.Trim().Length > 0)
        {
            var (spot, error) = PlaceWords.Parse(words.Trim().StartsWith("by ") ? words : "by " + words);
            if (spot == null) { Answer(error!); return; }
            (ox, oy) = spot.Offset(_ops.Me()?.Heading ?? 0);
            oz = spot.Up;
        }
        else
        {
            // beside it to the person's right, a little more than the width of all of it
            var h = (_ops.Me()?.Heading ?? 0) * Math.PI / 180;
            var right = new System.Numerics.Vector3((float)Math.Cos(h), (float)-Math.Sin(h), 0);
            var boxes = BuildLinkset().Select(x => BoxOf(w.RegionPosition(x), w.RegionRotation(x), x.Scale)).ToList();
            double step = boxes.Max(b => System.Numerics.Vector3.Dot(b.Centre, right) + b.Reach(right)) - boxes.Min(b => System.Numerics.Vector3.Dot(b.Centre, right) - b.Reach(right)) + 0.05;
            (ox, oy) = (right.X * step, right.Y * step);
        }
        var r = await _ops.DoAsync("TesselBuild", "duplicate", new JsonObject { ["id"] = root.ID.ToString(), ["offset"] = Xyz(ox, oy, oz) });
        if (PersonOps.Error(r) is { } e || !UUID.TryParse(r.Str("id"), out var id)) { Answer($"Not copied: {Theirs(PersonOps.Error(r) ?? "no copy came")}"); return; }
        SetBuildTarget(id);
        await RefreshBuildAsync(said: false);
        Answer($"Copied {l.RootName}{(l.Count > 1 ? $" (all {l.Count} parts)" : "")}; editing the copy. {Cap(_buildWhere ?? "")}.");
    }

    async Task DeleteBuildAsync(PrimLook l)
    {
        if (!l.IsRoot) { Answer($"That's {l.Name}: deleting takes all of the object. unlink first to delete only this part, or all parts then delete for all of it."); return; }
        if (l.Locked) { Answer($"{Cap(l.RootName)} is locked: locked off first."); return; }
        if (await ConfirmedAsync("TesselBuild", "delete", new JsonObject { ["ids"] = new JsonArray(_buildId.ToString()) }) is not { } r) return;
        if (PersonOps.Error(r) is { } e) { Answer($"Not deleted: {Theirs(e)}"); return; }
        Answer($"Deleted {l.RootName}{(l.Count > 1 ? $", all {l.Count} parts" : "")} (in the Trash). undo brings it back.");
        SetBuildTarget(UUID.Zero);
        await RefreshBuildAsync(said: false);
    }

    async Task TakeBuildAsync(PrimLook l)
    {
        if (Host?.Session is not { } s || s.Region is not { } w || BuildPrim() is not { } p) return;
        if (l.Locked) { Answer($"{Cap(l.RootName)} is locked: locked off first."); return; }
        var root = s.Objects.RootOf(w, p);
        var r = await _ops.DoAsync("TesselBuild", "take", new JsonObject { ["ids"] = new JsonArray(root.ID.ToString()) });
        if (PersonOps.Error(r) is { } e) { Answer($"Not taken: {Theirs(e)}"); return; }
        Answer($"Took {l.RootName}{(l.Count > 1 ? $", all {l.Count} parts," : "")} into your inventory (Objects).");
        SetBuildTarget(UUID.Zero);
        await RefreshBuildAsync(said: false);
    }

    /// <summary>link NAME: another object of the person's joined to this one, this one's root staying the root.</summary>
    async Task LinkAsync(PrimLook l, string name)
    {
        if (Host?.Session is not { } s || s.Region is not { } w || BuildPrim() is not { } p) return;
        var root = s.Objects.RootOf(w, p);
        var near = (await _ops.ObjectsAsync(30, 60)).Where(t => t.Id != root.ID).ToList();
        name = name.Trim();
        string also = "";
        PersonOps.Thing? other;
        if (name.Length == 0)
        {
            var mine = near.Where(t => t.Mine).ToList();
            if (mine.Count == 0) { Answer("None of your objects are within 30 metres to link."); return; }
            var picked = Dialogs.Pick(this, $"Link to {l.RootName}", mine.Select(t => new Dialogs.Someone(t.Id, t.Name, _ops.Where(t.Pos) ?? "")).ToList(),
                _ => Task.FromResult<Dialogs.Someone?>(null), "Your objects within 30 metres");
            if (picked == null) return;
            other = mine.First(t => t.Id == picked.Id);
        }
        else
        {
            var called = near.Where(t => t.Name.Contains(name, StringComparison.OrdinalIgnoreCase)).ToList();
            var exact = called.Where(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (exact.Count > 0) called = exact;
            if (called.Count == 0) { Answer($"Nothing called {name} within 30 metres to link."); return; }
            var mine = called.Where(t => t.Mine).ToList();
            if (mine.Count == 0) { Answer($"{called[0].Name} isn't yours, so it can't be linked."); return; }
            other = mine[0];
            if (mine.Count > 1) also = $" That's the nearest of {mine.Count} called {name}, {_ops.Where(other.Pos)}.";
        }
        await LinkToAsync(l, root, other, also);
    }

    /// <summary>Whether a build is open that this thing could be linked to.</summary>
    bool LinkableNow(PersonOps.Thing t) => BuildPrim() is { } p && Host?.Session is { Region: { } w } s && s.Objects.RootOf(w, p).ID != t.Id;

    /// <summary>Objects' "Link to what I'm editing".</summary>
    async Task LinkThingAsync(PersonOps.Thing t)
    {
        if (Host?.Session is not { } s || s.Region is not { } w || BuildPrim() is not { } p || BuildLook() is not { } l) { Answer("Nothing is being edited: Control+B on something first."); return; }
        if (l.Worn) { Answer(WornOnly(l, "link")); return; }
        await LinkToAsync(l, s.Objects.RootOf(w, p), t, "");
    }

    async Task LinkToAsync(PrimLook l, Primitive root, PersonOps.Thing other, string also)
    {
        if (Host?.Session is not { } s || s.Region is not { } w) return;
        var r = await _ops.DoAsync("TesselBuild", "link", new JsonObject { ["ids"] = new JsonArray(root.ID.ToString(), other.Id.ToString()) });
        if (PersonOps.Error(r) is { } e) { Answer($"Not linked: {Theirs(e)}"); return; }
        var newRoot = UUID.TryParse(r.Str("root_id"), out var nr) ? nr : root.ID;
        // all of it from here, as the official editor leaves a linked object chosen; what's joined it wants selecting too
        _buildSelected = UUID.Zero;
        SetBuildTarget(newRoot);
        await RefreshBuildAsync(said: false);
        var count = s.Objects.Linkset(w, w.PrimById(newRoot) ?? root).Count;
        Answer($"Linked {other.Name} to {l.RootName}: {count} parts, {(newRoot == root.ID ? $"{l.RootName}'s root still the root" : $"{other.Name}'s root the root now")}. "
               + $"You're editing all of it.{AllExplained()} unlink takes a part out again; undo too.{also}");
    }

    async Task UnlinkAsync(PrimLook l)
    {
        if (l.Count == 1) { Answer($"{Cap(l.Name)} is one prim; nothing to unlink."); return; }
        var r = await _ops.DoAsync("TesselBuild", "unlink", new JsonObject { ["id"] = _buildId.ToString() });
        if (PersonOps.Error(r) is { } e) { Answer($"Not unlinked: {Theirs(e)}"); return; }
        SetBuildTarget(_buildId);
        await RefreshBuildAsync(said: false);
        Answer(l.IsRoot ? $"Unlinked all {l.Count} parts of {l.RootName}: each is an object of its own now; still editing the one that was the root."
            : $"Unlinked {l.Name}: it's an object of its own now, still the one being edited.");
    }

    async Task UndoAsync(bool redo, string words)
    {
        int steps = int.TryParse(words.Trim(), out var n) && n > 0 ? Math.Min(n, 20) : 1;
        if (await ConfirmedAsync("SojournBuild", redo ? "redo" : "undo", new JsonObject { ["steps"] = steps }) is not { } r) return;
        if (PersonOps.Error(r) is { } e) { Answer($"{(redo ? "Nothing redone" : "Nothing undone")}: {Theirs(e)}."); return; }
        var done = (r[redo ? "redone" : "undone"] as JsonArray)?.Select(x => x?.ToString()).OfType<string>().Select(UndoWords).ToList() ?? new();
        var failed = (r["failed"] as JsonArray)?.OfType<JsonObject>().Select(f => $"{f.Str("what")}: {PersonOps.Words(f.Str("error") ?? "")}").ToList() ?? new();
        await Task.Delay(500);
        await RefreshBuildAsync(said: false);
        Answer($"{(redo ? "Redone" : "Undone")}: {(done.Count == 0 ? "nothing" : string.Join("; ", done))}.{(failed.Count > 0 ? " Couldn't: " + string.Join("; ", failed) + "." : "")}"
               + (BuildPrim() == null && _buildId != UUID.Zero ? " What was being edited is gone." : ""));
    }

    /// <summary>An undo step's words with modify's keys as the editor's names ("changed rot_euler on Table": "changed
    /// rotation on Table").</summary>
    static string UndoWords(string what) => System.Text.RegularExpressions.Regex.Replace(what, @"\b(rot_euler|local_rot_euler|local_rot|rot|local_pos|pos|scale|desc|tex_offset|tex_rotation|texgen|color|shiny|bump|phantom|physics|temp|flexi|click_action|next_perms|everyone_perms|group_perms|radius_offset|profile_cut|path_cut|top_shear|hole_size)\b",
        m => m.Value switch
        {
            "rot_euler" or "rot" or "local_rot" or "local_rot_euler" => "rotation", "pos" or "local_pos" => "position", "scale" => "size",
            "desc" => "description", "tex_offset" => "texture offset", "tex_rotation" => "texture rotation", "texgen" => "mapping",
            "color" => "colour", "shiny" => "shininess", "bump" => "bumpiness", "physics" => "physical", "temp" => "temporary",
            "flexi" => "flexible path", "click_action" => "when left-clicked", "next_perms" => "next owner's permissions",
            "everyone_perms" => "anyone's permissions", "group_perms" => "sharing with the group", "radius_offset" => "radius",
            var k => k.Replace('_', ' '),
        }).Replace(" prims", " parts");

    /// <summary>edit NAME: a part of this object by that very name first (once linked in, it's no object of its own any
    /// more), then an object nearby or something she wears (by that very name before one with it in its name), then a
    /// part with the name in it.</summary>
    async Task EditNamedAsync(string name)
    {
        await ReadPartsAsync();
        void EditPart(Primitive part) => EditThing(part.ID, null,
            Host?.Session is { Region: { } w } s && s.Objects.RootOf(w, part).LocalID != part.LocalID);
        if (PartNamed(name, exact: true) is { } exact) { EditPart(exact); return; }
        var near = (await _ops.ObjectsAsync(30, 60, name)).Where(t => t.Name.Contains(name, StringComparison.OrdinalIgnoreCase)).ToList();
        var worn = (await WornAsync()).Where(t => t.Name.Contains(name, StringComparison.OrdinalIgnoreCase)).ToList();
        bool Exact(PersonOps.Thing t) => t.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase);
        var hit = near.FirstOrDefault(Exact) ?? worn.FirstOrDefault(Exact) ?? near.FirstOrDefault() ?? worn.FirstOrDefault();
        if (hit != null) { EditThing(hit.Id); return; }
        if (PartNamed(name, exact: false) is { } part) { EditPart(part); return; }
        Answer($"Nothing called {name} within 30 metres, or among what you wear.");
    }

    Primitive? PartNamed(string name, bool exact)
    {
        var w = name.Trim();
        return BuildLinkset().FirstOrDefault(x => x.Properties?.Name is { } n && (exact ? n.Equals(w, StringComparison.OrdinalIgnoreCase) : n.Contains(w, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>all parts, or edit linked off: all of the linked object from here.</summary>
    async Task AllPartsAsync(PrimLook l)
    {
        if (l.Count == 1) { Answer($"{Cap(l.Name)} is one prim: nothing's linked to it."); return; }
        SetBuildTarget(BuildLinkset()[0].ID);
        await RefreshBuildAsync(said: false);
        Answer(BuildSummary());
    }

    /// <summary>edit linked: the official editor's checkbox, as words and as a row. On is one part, off all of them.</summary>
    async Task EditLinkedAsync(string words)
    {
        if (BuildLook() is not { } l) { Answer(NothingToEdit); return; }
        if (l.Count == 1) { Answer($"Edit linked: {l.Name} is one prim, so there's nothing linked to choose between."); return; }
        var w = words.Trim().ToLowerInvariant();
        if (w == "on" && l.Whole) { await PartStepAsync(l, "root", ""); return; }
        if (w == "off" && !l.Whole) { await AllPartsAsync(l); return; }
        Answer(l.Whole ? $"Edit linked is off: you're editing all {l.Count} parts. edit linked on, or part 2, picks one."
            : $"Edit linked is on: you're editing {l.Name}. edit linked off, or all parts, edits all of it.");
    }

    /// <summary>parts: the object's parts by number and name (in a window to arrow through when there are many).</summary>
    void SayParts(PrimLook l)
    {
        if (l.Count == 1) { Answer($"{Cap(l.Name)} is one prim."); return; }
        var lines = BuildLinkset().Select((x, i) => $"{i + 1} {(i == 0 ? $"{l.RootName}, the root" : Linkset.Unnamed(x.Properties?.Name ?? "", l.RootName) ? "not named" : x.Properties!.Name)}").ToList();
        if (lines.Count <= 8) { Answer($"{Cap(l.RootName)} has {lines.Count} parts: {string.Join("; ", lines)}."); return; }
        Answer($"{Cap(l.RootName)}'s {lines.Count} parts, in a window to arrow through. Escape closes it.");
        BeginInvoke(() => ShowText($"Parts of {l.RootName}", string.Join("\n", lines)));
    }

    /// <summary>part N, root, next, previous: another prim of the same object.</summary>
    async Task PartStepAsync(PrimLook l, string verb, string rest)
    {
        if (Host?.Session is not { } s || s.Region is not { } w || BuildPrim() is not { } p) return;
        var ordered = BuildLinkset();
        await ReadPartsAsync();
        int at = verb switch
        {
            "root" => 1,
            "next" => l.Number % ordered.Count + 1,
            "previous" or "prev" => (l.Number + ordered.Count - 2) % ordered.Count + 1,
            _ => int.TryParse(rest, out var n) ? n : (PartNamed(rest, exact: true) ?? PartNamed(rest, exact: false)) is { } named ? ordered.FindIndex(x => x.LocalID == named.LocalID) + 1 : -1,
        };
        if (at < 1 || at > ordered.Count) { Answer($"part 1 to {ordered.Count}, or a part's name ({l.RootName} has {ordered.Count} part{(ordered.Count == 1 ? "" : "s")})."); return; }
        SetBuildTarget(ordered[at - 1].ID, null, onePart: true);
        if (ordered[at - 1].Properties == null)
            try { await s.Objects.FetchAsync(w, new[] { ordered[at - 1] }, TimeSpan.FromSeconds(2), CancellationToken.None); } catch (Exception) { }
        await RefreshBuildAsync(said: false);
        Answer(BuildSummary());
    }

    void DescribeBuild(PrimLook l) => _ = DescribeAsync(BuildSubject(l));

    Subject BuildSubject(PrimLook l) =>
        // a HUD as it shows on her screen, as Control+D on it in Objects; something on her body as it is on her
        l.OnHud ? HudSubject(BuildLinkset().FirstOrDefault()?.ID ?? _buildId, l.RootName)
        : l.Worn ? new(_buildId.ToString(), "view", l.Whole ? l.RootName : l.Name,
            $"Describe {(l.Whole ? l.RootName : l.Name)}, which I'm wearing on my {l.WornOn}, as it is now: its shape, size and colours")
        : new(_buildId.ToString(), "view", l.Whole ? l.RootName : l.Name, l.Whole
        ? $"Describe {l.RootName}, the linked object I'm building, all of it as it is now: its parts, their shapes, sizes and colours, how they join, and how it sits with what's around it"
        : $"Describe {l.Name}, the prim I'm building, as it is now: its shape, size and colours, and how it sits with what's around it");

    /// <summary>Control+D in the editor: the prim being edited.</summary>
    Subject? BuildDescribeSubject() => _buildPage.ContainsFocus && BuildLook() is { } l ? BuildSubject(l) : null;

    // --- copying settings from another prim ---------------------------------------------------------------------------

    static readonly string[] EveryCopy = { "shape", "size", "rotation", "material", "colour", "texture", "features" };
    /// <summary>What goes to every part of a linked object; the rest are each part's own.</summary>
    static readonly string[] CopyToAll = { "material", "colour", "texture" };

    /// <summary>"shape and colour": what's to be copied; everything when nothing's named; null when it isn't such words.</summary>
    static List<string>? CopyWhat(string words)
    {
        var picked = new List<string>();
        foreach (var w in words.ToLowerInvariant().Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (w is "and" or "its" or "the") continue;
            if (w is "everything" or "all" or "settings") return EveryCopy.ToList();
            var one = w switch
            {
                "shape" or "size" or "rotation" or "material" or "colour" or "features" or "texture" => w,
                "color" => "colour", "textures" => "texture", "feature" => "features",
                _ => null,
            };
            if (one == null) return null;
            if (!picked.Contains(one)) picked.Add(one);
        }
        return picked.Count == 0 ? EveryCopy.ToList() : picked;
    }

    static string AndList(List<string> words) => words.Count < 2 ? string.Concat(words) : $"{string.Join(", ", words.Take(words.Count - 1))} and {words[^1]}";

    /// <summary>copy [WHAT] from SOURCE: a part of this object (part 2, root, its name), an object nearby by name, or part
    /// 2 of an object nearby.</summary>
    async Task CopySettingsAsync(PrimLook l, List<string> what, bool named, string source)
    {
        var (from, also, error) = await CopySourceAsync(source.Trim());
        if (from == null) { Answer(error!); return; }
        await CopyToBuildAsync(l, from, what, named, also);
    }

    async Task<(Primitive? Prim, string Also, string? Error)> CopySourceAsync(string words)
    {
        if (Host?.Session is not { } s || s.Region is not { } w) return (null, "", "Not in a region yet.");
        await ReadPartsAsync();
        async Task<(PersonOps.Thing? Thing, string Also)> ObjectCalled(string name)
        {
            var called = (await _ops.ObjectsAsync(30, 60, name)).Where(t => t.Name.Contains(name, StringComparison.OrdinalIgnoreCase)).ToList();
            var exact = called.Where(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (exact.Count > 0) called = exact;
            var mine = called.Where(t => t.Mine).ToList();
            if (mine.Count > 0) called = mine;
            return (called.FirstOrDefault(), called.Count > 1 ? $" That's the nearest of {called.Count} called {name}." : "");
        }
        if (words.Equals("root", StringComparison.OrdinalIgnoreCase)) return (BuildLinkset().FirstOrDefault(), "", null);
        var m = System.Text.RegularExpressions.Regex.Match(words, @"^part\s+(\d+)(?:\s+of\s+(.+))?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (m.Success)
        {
            int n = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            var set = BuildLinkset();
            var of = "this object";
            var said = "";
            if (m.Groups[2].Success)
            {
                var (thing, also) = await ObjectCalled(m.Groups[2].Value.Trim());
                if (thing == null || w.PrimById(thing.Id) is not { } obj) return (null, "", $"Nothing called {m.Groups[2].Value.Trim()} within 30 metres to copy from.");
                set = new List<Primitive> { obj };
                set.AddRange(s.Objects.Linkset(w, obj).Where(x => x.LocalID != obj.LocalID).OrderBy(x => x.LocalID));
                of = thing.Name;
                said = also;
            }
            return n >= 1 && n <= set.Count ? (set[n - 1], said, null) : (null, "", $"{Cap(of)} has parts 1 to {set.Count}.");
        }
        if (PartNamed(words, exact: true) is { } part) return (part, "", null);
        var (near, note) = await ObjectCalled(words);
        if (near != null && w.PrimById(near.Id) is { } prim) return (prim, note, null);
        if (PartNamed(words, exact: false) is { } some) return (some, "", null);
        return (null, "", $"Nothing called {words} within 30 metres to copy from.");
    }

    /// <summary>Objects' and Parts' menus: everything from that one to what's being edited.</summary>
    async Task CopyToEditingAsync(UUID from)
    {
        if (Host?.Session is not { } s || s.Region is not { } w || w.PrimById(from) is not { } prim || BuildLook() is not { } l) { Answer("Nothing is being edited: Control+B on something first."); return; }
        await CopyToBuildAsync(l, prim, EveryCopy.ToList(), named: false, "");
    }

    async Task CopyToBuildAsync(PrimLook l, Primitive from, List<string> what, bool named, string also)
    {
        if (l.Whole)
        {
            var own = what.Where(x => !CopyToAll.Contains(x)).ToList();
            if (named && own.Count > 0) { Answer($"{Cap(AndList(own))}: each part's own. part 2, next or root picks one; you're editing all {l.Count} parts."); return; }
            what = what.Where(CopyToAll.Contains).ToList();
        }
        if (from.ID == _buildId && !l.Whole) { Answer($"That's the one you're editing, {l.Name}."); return; }
        // a rotation from where something's worn and one in the region aren't from the same place: held back, and said
        var heldBack = "";
        if (what.Contains("rotation") && Host?.Session is { Region: { } rw } rs && (WornPoint(rs.Objects.RootOf(rw, from)) != null) != l.Worn)
        {
            const string why = "one is worn and the other isn't, so their rotations aren't from the same place";
            if (named && what.Count == 1) { Answer($"Not copied: {why}."); return; }
            what = what.Where(x => x != "rotation").ToList();
            heldBack = $" Not its rotation: {why}.";
        }
        var targets = l.Whole ? BuildLinkset() : new List<Primitive> { l.P };
        string Reading() => string.Join("|", targets.Select(x => $"{ShapeKey(x)}{x.Rotation}{x.PrimData.Material}{Convert.ToBase64String(x.Textures?.GetBytes() ?? Array.Empty<byte>())}{x.Light?.Intensity}{x.Flexible?.Softness}"));
        var was = Reading();
        var args = new JsonObject
        {
            ["from"] = from.ID.ToString(),
            ["ids"] = new JsonArray(targets.Select(x => (JsonNode)x.ID.ToString()).ToArray()),
            ["what"] = new JsonArray(what.Select(x => (JsonNode)x).ToArray()),
        };
        if (_buildFace is { } face) args["face"] = face;
        var r = await _ops.DoAsync("TesselBuild", "copyFrom", args);
        if (PersonOps.Error(r) is { } e) { Answer($"Not copied: {Theirs(e)}"); return; }
        // said once the region shows it, and its updates have settled
        string seen = was;
        int same = 0;
        for (int i = 0; i < 25 && same < 3; i++)
        {
            await Task.Delay(150);
            var now = Reading();
            if (now != seen) { seen = now; same = 0; }
            else if (now != was) same++;
        }
        await RefreshBuildAsync(said: false);
        var fromName = from.Properties?.Name is { Length: > 0 } fn ? fn : "that prim";
        var copied = (r["copied"] as JsonArray)?.Select(x => x?.ToString() ?? "").ToList() ?? what;
        var look = BuildLook() ?? l;
        var said = new List<string>();
        if (!look.Whole && (copied.Contains("shape") || copied.Contains("size")))
            said.Add($"Now {ShapeWords(look)} {BuildRows.N(look.P.Scale.X)} by {BuildRows.N(look.P.Scale.Y)} by {BuildRows.N(look.P.Scale.Z)} metres");
        if (copied.Contains("rotation") && !look.Whole) said.Add(Said(look, "rot"));
        if (copied.Contains("material")) said.Add(BuildRows.Row(look, "material", null)!.Words);
        if (copied.Contains("colour")) said.Add(BuildRows.Row(look, "colour", _buildFace)!.Words);
        if (copied.Contains("texture")) said.Add(BuildRows.Row(look, "texture", _buildFace)!.Words);
        var left = (r["left"] as JsonArray)?.OfType<JsonObject>().Select(x => $" Not its {x.Str("what")}: {x.Str("why")}.").ToList() ?? new();
        var where = !look.Whole && (copied.Contains("shape") || copied.Contains("size") || copied.Contains("rotation")) ? WhereAfter(look) : "";
        var unseen = seen == was ? " Second Life hasn't shown a change: it may have been so already." : "";
        Answer($"Copied {AndList(copied)} from {fromName} to {look.Name}.{unseen}{(said.Count > 0 ? $" {string.Join("; ", said)}." : "")}{where}{string.Concat(left)}{heldBack}{also}");
    }

    // --- content: what's inside the prim ------------------------------------------------------------------------------

    async Task<List<ContentItem>?> ContentsAsync()
    {
        if (_buildId == UUID.Zero) return null;
        var r = await _ops.ReadAsync("TesselBuild", "contents", new JsonObject { ["id"] = _buildId.ToString(), ["running"] = true });
        if (PersonOps.Error(r) != null) return null;
        return (r["items"] as JsonArray ?? new()).OfType<JsonObject>()
            .Select(o => new ContentItem(UUID.TryParse(o.Str("item_id"), out var id) ? id : UUID.Zero, o.Str("name") ?? "item", o.Str("type") ?? "item",
                o["running"] is JsonValue rv && rv.TryGetValue<bool>(out var run) ? run : null, o.Str("out") ?? "copy"))
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    static string ContentWords(ContentItem c) => $"{c.Name}, {c.Type}{(c.Running is { } r ? r ? ", running" : ", not running" : "")}"
        + c.Out switch { "move" => ", no-copy", "no" => ", not yours to copy", _ => "" };

    /// <summary>A row's words: "Bell, sound, marked".</summary>
    string ContentRowWords(ContentItem c) => ContentWords(c) + (_contentMarked.Contains(c.Id) ? ", marked" : "");

    /// <summary>The marked items the list shows, in its order.</summary>
    List<ContentItem> ContentMarked() => _buildRows.Items.Cast<ListViewItem>().Select(i => i.Tag).OfType<ContentItem>()
        .Where(c => _contentMarked.Contains(c.Id)).ToList();

    /// <summary>Space: the item marked, or unmarked; how many are marked said, as in the inventory.</summary>
    void ToggleContentMark(ListViewItem row, ContentItem c)
    {
        if (!_contentMarked.Remove(c.Id)) _contentMarked.Add(c.Id);
        row.Text = ContentRowWords(c);
        int n = ContentMarked().Count;
        Reader?.Answer(n == 0 ? "Nothing marked." : $"{n} marked.", keep: false);
    }

    void UnmarkContents()
    {
        if (_contentMarked.Count == 0) return;
        _contentMarked.Clear();
        foreach (ListViewItem row in _buildRows.Items)
            if (row.Tag is ContentItem c && row.Text != ContentWords(c)) row.Text = ContentWords(c);
    }

    /// <summary>Enter on what's inside: a script or notecard opened to read and change, anything else said.</summary>
    async Task ContentEnterAsync(ContentItem c)
    {
        if (c.Running != null || c.Type == "notecard") { await OpenContentAsync(c); return; }
        var take = c.Out == "move" ? "Move into your inventory takes it out of the object, as it's no-copy"
            : c.Out == "no" ? "Copy into your inventory says why it can't come" : "Copy into your inventory puts a copy there";
        Answer($"{ContentRowWords(c)}. The Applications key has what you can do with it: {take}, Copy all copies everything inside, Delete removes it. "
            + "Space marks it, to copy or remove several at once.");
    }

    /// <summary>A script's running switch (the menu's Start or Stop running). Its row changes before it's said, so the menu
    /// opened on hearing it offers the other way: read again only after, it had offered the same switch again (the scripts
    /// test step's second press, in full runs, 2026-12-07 and 12-09).</summary>
    async Task ContentRunAsync(ContentItem c)
    {
        if (c.Running is not { } running) return;
        var r = await _ops.DoAsync("TesselBuild", "script", new JsonObject { ["id"] = _buildId.ToString(), ["item_id"] = c.Id.ToString(), ["running"] = !running });
        if (PersonOps.Error(r) is { } e) Answer($"Not changed: {Theirs(e)}");
        else
        {
            if (_buildRows.Items.Cast<ListViewItem>().FirstOrDefault(i => i.Tag is ContentItem x && x.Id == c.Id) is { } row)
            {
                var now = c with { Running = !running };
                row.Tag = now;
                row.Text = ContentRowWords(now);
            }
            Answer($"{c.Name}: {(!running ? "running" : "not running")}.");
        }
        await ShowBuildRowsAsync();
    }

    /// <summary>Delete (and the menu's): what's marked, else the item she's on.</summary>
    async Task RemoveChosenContentAsync(ContentItem focused)
    {
        var marked = ContentMarked();
        if (marked.Count > 1) await RemoveContentsAsync(marked);
        else if (await RemoveContentAsync(marked.Count == 1 ? marked[0] : focused) && marked.Count == 1) UnmarkContents();
    }

    /// <summary>One thing removed from inside, through her confirmation; whether it went.</summary>
    async Task<bool> RemoveContentAsync(ContentItem c)
    {
        if (await ConfirmedAsync("TesselBuild", "removeFromContents", new JsonObject { ["id"] = _buildId.ToString(), ["item_id"] = c.Id.ToString() }) is not { } r) return false;
        var error = PersonOps.Error(r);
        Answer(error is { } e ? $"Not removed: {Theirs(e)}" : $"Removed {c.Name} from it.");
        await ShowBuildRowsAsync();
        return error == null;
    }

    /// <summary>The marked things removed together (the blind tester put eleven sounds in twice, and each Delete was its own
    /// confirmation and wait): one confirmation naming how many and which, the op's one wait for the listing,
    /// one answer saying how many went and any that didn't.</summary>
    async Task RemoveContentsAsync(List<ContentItem> items)
    {
        var holder = ContentHolder();
        var args = new JsonObject
        {
            ["id"] = _buildId.ToString(), ["item_ids"] = new JsonArray(items.Select(c => (JsonNode)c.Id.ToString()).ToArray()),
        };
        if (await ConfirmedAsync("TesselBuild", "removeFromContents", args) is not { } r) return;
        if (PersonOps.Error(r) is { } e) { Answer($"Not removed: {Theirs(e)}"); return; }
        int removed = ContentNames(r["removed"]).Count;
        var still = ContentNames(r["still_there"]);
        int notInside = (r["not_inside"] as JsonArray)?.Count ?? 0;
        var said = new List<string>
        {
            removed == items.Count ? $"Removed {removed} items from inside {holder}." : $"Removed {removed} of the {items.Count} items from inside {holder}.",
        };
        if (still.Count > 0) said.Add($"Still inside after 10 seconds: {FewNames(still)}. F5 reads what's inside again.");
        if (notInside > 0) said.Add(notInside == 1 ? "One wasn't inside any more." : $"{notInside} weren't inside any more.");
        Answer(string.Join(" ", said));
        UnmarkContents();
        await ShowBuildRowsAsync();
    }

    static string FewNames(List<string> n) => n.Count <= 6 ? AndList(n) : $"{string.Join(", ", n.Take(5))} and {n.Count - 5} more";

    async Task RemoveContentNamedAsync(string name)
    {
        var c = (await ContentsAsync())?.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                ?? (await ContentsAsync())?.FirstOrDefault(x => x.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
        if (c == null) { Answer($"Nothing called {name} inside it."); return; }
        await RemoveContentAsync(c);
    }

    async Task CopyContentAsync(string name)
    {
        var c = (await ContentsAsync())?.FirstOrDefault(x => x.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
        if (c == null) { Answer($"Nothing called {name} inside it. copy all copies everything inside; to copy a prim's settings: copy from NAME, or copy colour from NAME."); return; }
        await CopyContentAsync(c);
    }

    /// <summary>One thing inside copied into her inventory, saying which folder it's in (the blind tester's thirteen sounds
    /// went into her Sounds folder, each said only as "into your inventory", and she wasn't sure they'd come);
    /// a no-copy one is said as moved out.</summary>
    async Task CopyContentAsync(ContentItem c)
    {
        var r = await _ops.DoAsync("TesselBuild", "copyFromContents", new JsonObject { ["id"] = _buildId.ToString(), ["item_id"] = c.Id.ToString() });
        if (PersonOps.Error(r) is { } e) { Answer($"Not copied: {Theirs(e)}"); return; }
        var into = r.Str("folder") is { Length: > 0 } f ? $"into your {f} folder" : "into your inventory";
        bool moved = r["moved"] is JsonValue mv && mv.TryGetValue<bool>(out var m) && m;
        Answer(moved ? $"Moved {c.Name} {into}: it's no-copy, so it's no longer inside {ContentHolder()}." : $"Copied {c.Name} {into}.");
        if (UUID.TryParse(r.Str("folder_id"), out var fid)) RefreshInventory(fid);
        if (moved && BuildTabName == "Content") await ShowBuildRowsAsync();
    }

    /// <summary>Copy into your inventory (the menu's): what's marked, else the item she's on.</summary>
    async Task CopyChosenContentAsync(ContentItem focused)
    {
        var marked = ContentMarked();
        if (marked.Count > 1) { await CopyContentsAsync(marked); return; }
        await CopyContentAsync(marked.Count == 1 ? marked[0] : focused);
        if (marked.Count == 1) UnmarkContents();
    }

    /// <summary>The marked things copied into her inventory together, each into the folder for its type as one is: sent
    /// at once and said once, with how many came and where, then as Copy all says them: what stayed inside as no-copy,
    /// what she may not take, what hadn't come.</summary>
    async Task CopyContentsAsync(List<ContentItem> items)
    {
        var holder = ContentHolder();
        Answer($"Copying {items.Count} items from inside {holder} into your inventory.");
        var r = await _ops.DoAsync("TesselBuild", "copyFromContents", new JsonObject
        {
            ["id"] = _buildId.ToString(), ["item_ids"] = new JsonArray(items.Select(c => (JsonNode)c.Id.ToString()).ToArray()),
        });
        if (PersonOps.Error(r) is { } e) { Answer($"Not copied: {Theirs(e)}"); return; }
        var copied = (r["copied"] as JsonArray ?? new()).OfType<JsonObject>().ToList();
        var words = new List<string>();
        if (copied.Count > 0)
        {
            var many = copied.Count == items.Count ? $"the {items.Count} items" : $"{copied.Count} of the {items.Count} items";
            var into = copied.GroupBy(o => o.Str("folder") ?? "").Select(g => (Folder: g.Key, Count: g.Count())).ToList();
            static string Where(string folder) => folder.Length > 0 ? $"your {folder} folder" : "your inventory";
            words.Add(into.Count == 1 ? $"Copied {many} into {Where(into[0].Folder)}."
                : $"Copied {many}: {AndList(into.Select(g => $"{g.Count} into {Where(g.Folder)}").ToList())}.");
        }
        else words.Add("Nothing copied.");
        words.AddRange(ContentLeftWords(r, holder, copied.Count > 0));
        int notInside = (r["not_inside"] as JsonArray)?.Count ?? 0;
        if (notInside > 0) words.Add(notInside == 1 ? "One wasn't inside any more." : $"{notInside} weren't inside any more.");
        Answer(string.Join(" ", words));
        UnmarkContents();
        RefreshInventory(copied.Select(o => UUID.TryParse(o.Str("folder_id"), out var f) ? f : UUID.Zero).Where(f => f != UUID.Zero).Distinct().ToArray());
    }

    /// <summary>The prim whose contents the list shows, by name.</summary>
    string ContentHolder() => Host?.Session.Region?.PrimById(_buildId)?.Properties?.Name is { Length: > 0 } n ? n : "the object";

    static readonly System.Text.RegularExpressions.Regex CopyAllWords = new(
        @"^(all|everything|it all|all of it|all contents|(the )?contents|everything inside)( (in)?to (my |your |the )?inventory)?$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>
    /// Everything inside copied into her inventory at once (the Content list's Copy all, `copy all` in the build box), as
    /// the viewer's Copy to Inventory in its Open window: a new folder named for the thing at the top of her inventory,
    /// said with how many came, its name and where, and what stayed inside and why (the blind tester copied thirteen
    /// sounds out of a box one by one and asked for this). A no-copy item stays inside, where the viewer moves
    /// it out after a warning: its own Move into your inventory does that.
    /// </summary>
    async Task CopyAllContentAsync()
    {
        if (_buildId == UUID.Zero) { Answer("Nothing is being edited: Contents on a thing in Objects, or Control+B, first."); return; }
        var holder = ContentHolder();
        Answer($"Copying what's inside {holder} into your inventory.");
        var r = await _ops.DoAsync("TesselBuild", "copyAllFromContents", new JsonObject { ["id"] = _buildId.ToString() });
        if (PersonOps.Error(r) is { } e) { Answer($"Not copied: {Theirs(e)}"); return; }
        Answer(CopiedAllWords(r, holder));
        if (Store?.RootFolder is { } root) RefreshInventory(root.UUID);
    }

    static List<string> ContentNames(JsonNode? n) => (n as JsonArray)?.OfType<JsonObject>().Select(o => o.Str("name") ?? "item").ToList() ?? new();

    static string CopiedAllWords(JsonObject r, string holder)
    {
        int count = r["count"] is JsonValue cv && cv.TryGetValue<int>(out var cn) ? cn : 0;
        var came = ContentNames(r["copied"]).Count + ContentNames(r["moved"]).Count;
        var missing = ContentNames(r["missing"]);
        var words = new List<string>();
        if (count == 0) return $"Nothing inside {holder} to copy.";
        if (came > 0 || missing.Count > 0)
        {
            var folder = r.Str("folder") ?? holder;
            var where = r["made"] is JsonValue mv && mv.TryGetValue<bool>(out var made) && !made ? $"the folder {folder}" : $"a new folder, {folder}, at the top of your inventory";
            words.Add(came == count ? (count == 1 ? $"Copied the one item inside into {where}." : $"Copied all {count} items into {where}.")
                : came == 0 ? $"Nothing came into {where} yet."
                : $"Copied {came} of the {count} items into {where}.");
            if (r["others_called_that"] is JsonValue ov && ov.TryGetValue<int>(out var others) && others > 0)
                words.Add(others == 1 ? "Another folder there has that name too; this one is the newest." : $"{others} other folders there have that name too; this one is the newest.");
        }
        else words.Add("Nothing copied.");
        words.AddRange(ContentLeftWords(r, holder, came > 0));
        return string.Join(" ", words);
    }

    /// <summary>What a copy out of an object left behind, said after what came: no-copy things left inside (and what takes
    /// one out), what she may not take and why, what hadn't come yet.</summary>
    static List<string> ContentLeftWords(JsonObject r, string holder, bool cameAny)
    {
        var words = new List<string>();
        var left = ContentNames(r["left"]);
        var missing = ContentNames(r["missing"]);
        if (left.Count > 0)
            words.Add($"Left inside, as {(left.Count == 1 ? "it's" : "they're")} no-copy and would move out of {holder}: {FewNames(left)}. "
                + "Move into your inventory, on one in this list, takes it out.");
        foreach (var g in (r["refused"] as JsonArray ?? new()).OfType<JsonObject>().GroupBy(o => o.Str("why") ?? "you may not"))
        {
            var n = g.Select(o => o.Str("name") ?? "item").ToList();
            words.Add($"Not copied, {FewNames(n)}: {g.Key}.");
        }
        if (missing.Count > 0)
            words.Add($"{FewNames(missing)} hadn't come {(cameAny ? "10 seconds after the rest" : "after 10 seconds")}; {(missing.Count == 1 ? "it" : "they")} may still, "
                + "so look in the folder before copying again.");
        return words;
    }

    /// <summary>What she copied or cut in the inventory (Control+C or Control+X there) put inside what she's editing:
    /// Control+V in its Content list, the list's Paste, or `paste` in the build box, as dragging it onto the viewer's Content
    /// tab does (an item she can copy is copied in, one she can't moves in). Each through the op's gate, so a script waits
    /// for her confirmation as a new script does everywhere; a link puts in what it links to; folders aren't put in (the
    /// blind tester's ask: objects, sounds and scripts, by copying and pasting). How each went: <see cref="PutInsideAsync"/>.</summary>
    async Task PasteIntoContentAsync()
    {
        if (_buildId == UUID.Zero) { Answer("Nothing is being edited: Contents on a thing in Objects, or Control+B, first."); return; }
        var copied = _invClip.Select(id => Store is { } s && s.Contains(id) ? s[id] : null).OfType<InventoryBase>().ToList();
        var items = copied.OfType<InventoryItem>().Select(Target).ToList();
        if (items.Count == 0)
        {
            Answer(copied.Count > 0 ? "Folders can't go inside an object: copy the things in one instead."
                : "Nothing copied: in your inventory, Control+C on what to put inside, then Control+V here.");
            return;
        }
        var put = new List<string>();
        var not = new List<string>();
        var other = new List<string>();
        var into = _buildId;   // (she may go on to edit something else while they go in, one after another)
        foreach (var it in items)
        {
            var (went, words) = await PutInsideAsync(into, it);
            if (went == Put.In) put.Add(it.Name);
            else if (went is Put.Not or Put.Unconfirmed) not.Add(words);
            else other.Add(words);
        }
        var folders = copied.Count - copied.OfType<InventoryItem>().Count();
        var said = new List<string>();
        if (put.Count > 0) said.Add($"Put {Listed(put)} inside.");
        if (not.Count > 0) said.Add($"Not put in: {string.Join("; ", not)}.");
        said.AddRange(other);
        if (folders > 0) said.Add(folders == 1 ? "The folder stays out: folders can't go inside." : $"The {folders} folders stay out: folders can't go inside.");
        Answer(string.Join(" ", said));
        if (BuildTabName == "Content") await ShowBuildRowsAsync();

        static string Listed(List<string> n) => n.Count <= 1 ? string.Join("", n) : string.Join(", ", n.Take(n.Count - 1)) + " and " + n[^1];
    }

    enum Put { In, Not, Unconfirmed, Unsure, MaybeIn, Going }

    /// <summary>When she was told a drop may already be inside (what she's editing, the item): a paste of it again within
    /// two minutes of that puts in another copy.</summary>
    readonly Dictionary<(UUID, UUID), DateTime> _toldMaybeInside = new();

    /// <summary>One item put inside a thing (what she was editing when she asked), and what to say of it: put in; not, with why ("NAME: why"); or a
    /// whole sentence for the rest. A drop whose outcome Second Life didn't show (the op's unsure) is said as not known,
    /// with F5 to look; the next paste of the same in the five minutes after says it may already be inside, and only a
    /// paste after that puts in another copy, so a second press never adds one unheard. Another while one is still going
    /// in is said so, not sent (the blind tester pasted her sound three times into her worn HUD, and heard
    /// "not put in", "not put in", then "something went wrong").</summary>
    async Task<(Put, string)> PutInsideAsync(UUID into, InventoryItem it)
    {
        var contents = _ops.Session.Contents;
        var key = (into, it.UUID);
        if (contents.Going(into, it.UUID)) return (Put.Going, $"{it.Name} is still going in from the last paste.");
        bool again = false;
        if (contents.UnsureSince(into, it.UUID) is { } at)
        {
            if (_toldMaybeInside.TryGetValue(key, out var told) && told > at && DateTime.UtcNow - told < TimeSpan.FromMinutes(2)) again = true;
            else
            {
                _toldMaybeInside[key] = DateTime.UtcNow;
                var secs = (DateTime.UtcNow - at).TotalSeconds;
                var ago = secs < 90 ? $"{secs:0} seconds ago" : $"{secs / 60:0} minutes ago";
                return (Put.MaybeIn, $"{it.Name} may already be inside: it went in {ago}, and Second Life didn't show whether it landed. "
                    + "F5 here reads what's inside again; Control+V again puts in another copy anyway.");
            }
        }
        var args = new JsonObject { ["id"] = into.ToString(), ["item_id"] = it.UUID.ToString() };
        if (again) args["again"] = true;
        var asked = DateTime.UtcNow;
        var r = await ConfirmedAsync("TesselBuild", "addToContents", args);
        if (r == null) return (Put.Unconfirmed, $"{it.Name}, not confirmed");
        _toldMaybeInside.Remove(key);
        if (PersonOps.Error(r) is not { } e) return (Put.In, "");
        if (contents.UnsureSince(into, it.UUID) is { } u && u >= asked)
            return (Put.Unsure, $"Not sure {it.Name} went in: Second Life hadn't shown it inside after 15 seconds, and it may still land. "
                + "F5 here reads what's inside again; look before pasting it again.");
        const string Nothing = "nothing was added: ";
        var why = Theirs(e);
        return (Put.Not, $"{it.Name}: {(why.StartsWith(Nothing) ? why[Nothing.Length..] : why)}");
    }

    /// <summary>add NAME: an item from the inventory put inside (a script starts running; a new script waits for the
    /// person's confirmation, as everywhere).</summary>
    async Task AddContentAsync(string name)
    {
        name = name.Trim();
        if (name.Length == 0) { Answer("add NAME: an item from your inventory, by its name."); return; }
        if (Store is not { RootFolder: { } root } store) { Answer("The inventory isn't loaded yet."); return; }
        var found = new List<InventoryItem>();
        var into = _buildId;
        var trash = Host?.Session.Inventory.FolderFor(FolderType.Trash) ?? UUID.Zero;
        await Task.Run(() => Walk(store, root.UUID, "", trash, CancellationToken.None, (n, _) =>
        {
            if (n is InventoryItem it && it.AssetType is not (AssetType.Link or AssetType.LinkFolder) && it.Name.Contains(name, StringComparison.OrdinalIgnoreCase)) found.Add(it);
            return found.Count < 50;
        }));
        var item = found.FirstOrDefault(i => i.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? found.FirstOrDefault();
        if (item == null) { Answer($"No item called {name} in your inventory."); return; }
        var (went, words) = await PutInsideAsync(into, item);
        if (went == Put.Unconfirmed) return;
        Answer(went switch { Put.In => $"Put {item.Name} inside.", Put.Not => $"Not added: {words}.", _ => words });
        if (BuildTabName == "Content") await ShowBuildRowsAsync();
    }
}
