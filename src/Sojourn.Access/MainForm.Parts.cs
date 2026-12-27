using System.Text.Json.Nodes;
using LibreMetaverse;
using Sojourn.Core;
using Sojourn.Render.World;

namespace Sojourn.Access;

/// <summary>
/// Every part reachable (docs/access.md > M2): in Objects (Alt+7), the object selected above has its parts listed below
/// it ("Parts of Treasure Chest"), each by name and number or, unnamed, by what and where it is (Linkset.cs), and the part
/// selected there has its faces listed below that ("Faces of part 2"), by direction from where the person is. Enter on a
/// part touches that part (not the root), Enter on a face touches that face; the Applications key has the rest. Show
/// switches the objects list between what's nearby and what the person wears (HUDs first, then attachments such as a pet
/// with a menu; Alt+Shift+7), whose buttons are parts like any other.
/// The lists follow the selection above them only when it moves: Tab passing through a list never changes what the next
/// one is about (Radegast's lesson: tabbing past its object list made the root the target again, the guided test of
/// 2026-10-29), and none changes while the person is in it.
/// </summary>
public sealed partial class MainForm
{
    ListView _parts = null!, _faces = null!;
    ComboBox _objectsShow = null!;
    ContextMenuStrip _partMenu = null!, _faceMenu = null!;
    UUID _partsOf, _facesOf;
    int _partsVersion, _facesVersion;
    Sojourn.Session.Offscreen.OffscreenRenderer? _view;
    Sojourn.Session.Collision.LocalCollision? _rays;

    bool ShowingWorn => _objectsShow.SelectedIndex == 1;
    bool ShowingOthers => _objectsShow.SelectedIndex == 2;

    void BuildParts()
    {
        _parts = List("parts", "Parts");
        _faces = List("faces", "Faces");
        _objectsShow = new ComboBox { Name = "objectsShow", AccessibleName = "Show", DropDownStyle = ComboBoxStyle.DropDownList, Width = 160 };
        _objectsShow.Items.AddRange(new object[] { "Things nearby", "What you wear, HUDs first", "What people nearby wear", "Media: screens and web pages" });
        _objectsShow.SelectedIndex = 0;
        _objectsShow.SelectedIndexChanged += (_, _) =>
        {
            ObjectsShowChanged();
            _ = RefreshObjects(_objectsShow.Focused);
        };
        BuildObjectsFilter();

        _partMenu = new ContextMenuStrip { Name = "partMenu", AccessibleName = "Actions" };
        void PartItem(string text, Action<Linkset.Part> act) =>
            _partMenu.Items.Add(new ToolStripMenuItem(text, null, (_, _) => { if (_parts.FocusedItem?.Tag is Linkset.Part p) act(p); }));
        // (on a read button or the reading line, Touch is Enter's: press it, read them)
        _partMenu.Items.Add(new ToolStripMenuItem("&Touch", null, (_, _) => PartEnter()));
        // for a press that can't be held (a braille display's Enter, dictation): two seconds
        _partMenu.Items.Add(new ToolStripMenuItem("Touch and h&old", null, (_, _) => PartEnter(holdFor: 2)));
        PartItem("&Sit", p => _ = SitPartAsync(p));
        // the object's, from any of its parts; a pay goes to this part if it has the money event
        PartItem("P&ay...", p => _ = PayThingAsync(p.Money ? p.Id : p.Root, p.Money ? PartName(p) : p.RootName));
        var payPart = _partMenu.Items[^1];
        PartItem("B&uy", p => _ = BuyThingAsync(p.Root, p.RootName));
        var buyPart = _partMenu.Items[^1];
        PartItem("Take a &copy", p => _ = TakeCopyAsync(p.Root, p.RootName));
        var copyPart = _partMenu.Items[^1];
        _partMenu.Opening += (_, _) =>
        {
            var p = _parts.FocusedItem?.Tag as Linkset.Part;
            var thing = p != null && _objects.FocusedItem?.Tag is PersonOps.Thing t && t.Id == p.Root ? t : null;
            var of = p is { Hud: false } ? thing : null;
            // (something someone else wears: a tip jar pays as one in the world does)
            payPart.Visible = p is { Hud: false, Money: true } || of is { Money: true } || thing != null && thing.WornBy != UUID.Zero && (thing.Money || p!.Money);
            buyPart.Visible = of is { Mine: false, Sale: not null };
            copyPart.Visible = of is { MayCopy: true };
        };
        PartItem("&Point at", PointPart);
        var pointPart = _partMenu.Items[^1];
        _partMenu.Opening += (_, _) =>
        {
            var p = _parts.FocusedItem?.Tag as Linkset.Part;
            pointPart.Visible = p is { Hud: false };
            pointPart.Text = p != null && PointingAt(p.Id) ? "Stop &pointing" : "&Point at";
        };
        PartItem("W&here", p => Answer(p.Hud ? $"{PartName(p)} is {(OnHud(p.Root) ? "on your HUD" : WornByMe(p.Root) ? "part of something you're wearing" : "part of something someone's wearing")}." : $"{PartName(p)} is {_ops.Where(L(p.Pos), full: true)}."));
        PartItem("&Describe", p => _ = DescribeAsync(Of(p)));
        PartItem("Deta&ils", p => _ = ThingDetailsAsync(p.Id, PartName(p)));
        // (hers, worn or not, as the official viewer edits an attachment; someone else's worn things only they can open)
        PartItem("Co&ntents", p => { if (!p.Hud || WornByMe(p.Root)) _ = ContentsOfAsync(p.Id, onePart: true); else Answer("What's inside something worn shows only to whoever wears it."); });
        PartItem("&Faces", p => { _faces.Focus(); });
        PartItem("&Edit this part (build)", p => { if (!p.Hud || WornByMe(p.Root)) EditThing(p.Id, null, onePart: true); else Answer("Only whoever wears it can edit it."); });
        PartItem("Cop&y its settings to what I'm editing", p => _ = GuardedAsync(() => CopyToEditingAsync(p.Id), PartName(p)));
        var copySettingsPart = _partMenu.Items[^1];
        _partMenu.Opening += (_, _) => copySettingsPart.Visible = _parts.FocusedItem?.Tag is Linkset.Part { Hud: false } q && q.Id != _buildId && BuildPrim() != null;
        KeysOn(_partMenu, ("&Touch", "Enter"), ("Touch and h&old", "Enter held"), ("&Point at", "Control+P"), ("&Describe", "Control+D"), ("Deta&ils", "Alt+Enter"), ("&Faces", "Tab"), ("&Edit this part (build)", "Control+B"));
        MenuOn(_parts, _partMenu);
        _parts.KeyDown += (_, e) => PartKey(e);
        _parts.SelectedIndexChanged += (_, _) => { if (_parts.FocusedItem?.Tag is Linkset.Part p && p.Id != _facesOf) _ = RefreshFacesAsync(p); };

        _faceMenu = new ContextMenuStrip { Name = "faceMenu", AccessibleName = "Actions" };
        _faceMenu.Items.Add(new ToolStripMenuItem("&Touch", null, (_, _) => FaceEnter()));
        _faceMenu.Items.Add(new ToolStripMenuItem("Touch and h&old", null, (_, _) => FaceEnter(holdFor: 2)));
        _faceMenu.Items.Add(new ToolStripMenuItem("W&here", null, (_, _) =>
        {
            if (_faces.FocusedItem?.Tag is FaceItem f) Answer($"{_faces.FocusedItem.Text}: {_ops.Where(L(f.Face.Point), full: true)}.");
            else if (_faces.FocusedItem?.Tag is HudFaceItem hf) Answer($"{hf.Words}, on your HUD.");
        }));
        KeysOn(_faceMenu, ("&Touch", "Enter"), ("Touch and h&old", "Enter held"));
        MenuOn(_faces, _faceMenu);
        _faces.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && !e.Alt && _faces.FocusedItem?.Tag is FaceItem or HudFaceItem) { e.Handled = e.SuppressKeyPress = true; if (TouchKeyDown()) FaceEnter(keyHeld: true); }
            else if (e.KeyCode == Keys.F5 && _parts.FocusedItem?.Tag is Linkset.Part p) { e.Handled = true; _ = RefreshFacesAsync(p, said: true); }
        };

        _objects.SelectedIndexChanged += (_, _) =>
        {
            if (_objects.FocusedItem?.Tag is PersonOps.Thing t && t.Id != _partsOf && !_parts.Focused && !_faces.Focused) _ = RefreshPartsAsync(t);
        };

        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 4 };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 30));
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 25));
        // (a label's letter goes to the next control after it in Tab order: each label takes its control's place)
        t.Controls.Add(new Label { Text = "Fi&lter", AutoSize = true, Anchor = AnchorStyles.Left, TabIndex = 3 }, 0, 0);
        t.Controls.Add(_objectsFilterBox, 1, 0);
        t.Controls.Add(new Label { Text = "Sh&ow", AutoSize = true, Anchor = AnchorStyles.Left, TabIndex = 4 }, 2, 0);
        t.Controls.Add(_objectsShow, 3, 0);
        t.Controls.Add(_objects, 0, 1);
        t.SetColumnSpan(_objects, 4);
        t.Controls.Add(_parts, 0, 2);
        t.SetColumnSpan(_parts, 4);
        t.Controls.Add(_faces, 0, 3);
        t.SetColumnSpan(_faces, 4);
        _objects.TabIndex = 0; _parts.TabIndex = 1; _faces.TabIndex = 2; _objectsFilterBox.TabIndex = 3; _objectsShow.TabIndex = 4;
        _objectsPage.Controls.Add(t);
        Fill(_parts, new(), "No object selected.");
        Fill(_faces, new(), "No part selected.");
    }

    sealed record FaceItem(Linkset.Part Part, FaceShape Face);

    static LibreMetaverse.Vector3 L(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);

    /// <summary>"Latch", "Treasure Chest" (the root or a lone prim), "part 2 of Treasure Chest".</summary>
    static string PartName(Linkset.Part p) => p.Named ? p.Name : p.Number == 1 ? p.RootName : $"part {p.Number} of {p.RootName}";

    void PartKey(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter && !e.Alt && _parts.FocusedItem?.Tag is Linkset.Part or ReadButton or ReadButtonsItem) { e.Handled = e.SuppressKeyPress = true; if (TouchKeyDown()) PartEnter(keyHeld: true); }
        else if (e.KeyCode == Keys.F5 && _objects.FocusedItem?.Tag is PersonOps.Thing t) { e.Handled = true; _ = RefreshPartsAsync(t, said: true); }
        else if (e.KeyData == (Keys.Alt | Keys.Enter) && _parts.FocusedItem?.Tag is Linkset.Part d) { e.Handled = e.SuppressKeyPress = true; _ = ThingDetailsAsync(d.Id, PartName(d)); }
        else if (e.KeyData == (Keys.Control | Keys.P) && _parts.FocusedItem?.Tag is Linkset.Part pt) { e.Handled = e.SuppressKeyPress = true; PointPart(pt); }
    }

    /// <summary>Enter (or Touch) on the parts list: a part touched, a HUD's read button pressed, or its buttons read. By
    /// Enter, the touch is held while the key is, as a mouse button held on it (a group drive's HUD wanted its Next Leg
    /// "continuously pressed for at least one second", the blind tester's drive of one day).</summary>
    void PartEnter(bool keyHeld = false, double holdFor = 0)
    {
        switch (_parts.FocusedItem?.Tag)
        {
            case Linkset.Part p: _ = TouchFromListAsync(p, null, keyHeld, holdFor); break;
            case ReadButton b: _ = PressButtonAsync(b, keyHeld, holdFor); break;
            case ReadButtonsItem r: ReadButtons(r); break;
        }
    }

    void FaceEnter(bool keyHeld = false, double holdFor = 0)
    {
        switch (_faces.FocusedItem?.Tag)
        {
            case FaceItem f: _ = TouchFromListAsync(f.Part, f.Face, keyHeld, holdFor); break;
            case HudFaceItem hf: _ = TouchHudFaceAsync(hf, keyHeld, holdFor); break;
        }
    }

    /// <summary>A part touched from the parts or faces list, kept by a route being recorded in the words //touch finds it
    /// by again: the object's name, then a named part's, and a face by its number. A part with no name of its own can't
    /// be found so: the touch's answer says the route leaves it out.</summary>
    async Task TouchFromListAsync(Linkset.Part p, FaceShape? face, bool keyHeld, double holdFor)
    {
        var rec = !p.Hud && _route is { On: true, Paused: false } r ? r : null;
        bool rootNamed = !Linkset.Unnamed(p.RootName, "") && p.RootName != "the object";
        bool findable = p.Number == 1 ? rootNamed : p.Named;
        string? after = rec != null && !findable ? " It has no name of its own, so the route you're recording can't touch it again." : null;
        if (!await TouchPartAsync(p, face, keyHeld, holdFor, after) || rec == null || !findable) return;
        var words = p.Number == 1 ? p.RootName : rootNamed ? $"{p.RootName} {p.Name}" : p.Name;
        rec.Touched(face is { } f ? $"{words} face {f.Face}" : words);
    }

    /// <summary>Enter went down on something to touch: false for its repeats while it's held. The touch started now is held
    /// as long as Enter is, counted from when it reaches the region (AgentSession.TouchPress), until Enter comes up
    /// anywhere, or the window loses the keyboard.</summary>
    bool TouchKeyDown()
    {
        if (RealInput.KeyRepeat) return false;
        if (Host?.Session is { } s) s.TouchKeyDown(RealInput.KeyAt);
        return true;
    }

    /// <summary>Enter came up at that time (on any thread: the keyboard hook's too), or the window lost the keyboard.</summary>
    void TouchKeyUp(long at)
    {
        if (Host?.Session is { } s) s.TouchKeyUp(at);   // (none before login: Enter on the login form)
    }

    /// <summary>"Touched X." or, held half a second or more, "Touched X, held 1.4 seconds."</summary>
    static string Touched(string what, JsonObject r) =>
        r.Num("held", 0) is >= 0.5 and var held ? $"Touched {what}, held {held:0.0} seconds." : $"Touched {what}.";

    /// <summary>The selected object's parts (their names asked of the region first, a HUD's by selecting it as the edit
    /// tool does); the part the person was on kept when it's the same object.</summary>
    async Task RefreshPartsAsync(PersonOps.Thing t, bool said = false)
    {
        int version = ++_partsVersion;
        bool same = t.Id == _partsOf;
        _partsOf = t.Id;
        _parts.AccessibleName = $"Parts of {t.Name}";
        if (!same) Fill(_parts, new(), "Finding its parts.");
        bool worn = t.Hud || t.WornBy != UUID.Zero;
        var parts = await PartsOfAsync(t.Id, worn, placed: !worn || OnHud(t.Id));
        if (version != _partsVersion || IsDisposed) return;
        if (parts == null) { Fill(_parts, new(), $"{t.Name} isn't here any more."); return; }
        var items = parts.Select(p => (p.Words + PointedPartMark(p.Id), p.Id.ToString(), (object)p)).ToList();
        // the buttons read off the picture of a HUD, or of a thing here that takes touches, and the line that reads them
        if (t.Hud && OnHud(t.Id)) items.AddRange(await ReadButtonItemsAsync(t.Id, t.Name, hud: true));
        else if (!worn && parts.Any(p => p.Touch)) items.AddRange(await ReadButtonItemsAsync(t.Id, t.Name, hud: false));
        if (version != _partsVersion || IsDisposed) return;
        Fill(_parts, items, "No parts.");
        if (said) Reader?.Answer(parts.Count == 1 ? "1 part." : $"{parts.Count} parts.", keep: false);
        if (_parts.FocusedItem?.Tag is Linkset.Part first && (first.Id != _facesOf || said)) _ = RefreshFacesAsync(first);
    }

    async Task<List<Linkset.Part>?> PartsOfAsync(UUID root, bool hud, bool placed = true)
    {
        if (Host?.Session.Region is not { } w || w.PrimById(root) is not { } prim) return null;
        // every part selected briefly, as the edit tool's linked parts are (Radegast's parts list does the same): the
        // region sends each its own properties then. On the local grid neither selecting the root nor asking a child's
        // family properties brought a child's name.
        var views = Host.Session.Objects;
        try { await views.FetchFullAsync(w, views.Linkset(w, prim), TimeSpan.FromSeconds(3), CancellationToken.None); }
        catch (Exception) { /* names are a nicety: the parts are listed either way */ }
        for (int i = 0; i < 15 && views.Linkset(w, prim).Any(p => p.Properties == null); i++) await Task.Delay(100);
        var missing = views.Linkset(w, prim).Where(p => p.Properties == null).ToList();
        if (missing.Count > 0 && !hud)
            try { await views.FetchAsync(w, missing, TimeSpan.FromSeconds(2), CancellationToken.None); } catch (Exception) { }
        if (Host.Session.Region is not { } w2 || w2.PrimById(root) is not { } p2) return null;
        var me = _ops.Me() is { } m ? new System.Numerics.Vector3(m.Pos.X, m.Pos.Y, m.Pos.Z) : (System.Numerics.Vector3?)null;
        return Linkset.Parts(w2, Host.Session.Objects, p2, Host.Session, me, hud, placed);
    }

    /// <summary>The selected part's faces by direction from the person (the renderer out of sight knows them once it has
    /// drawn the part; it glances at it first if not).</summary>
    async Task RefreshFacesAsync(Linkset.Part p, bool said = false)
    {
        int version = ++_facesVersion;
        _facesOf = p.Id;
        _faces.AccessibleName = $"Faces of {PartName(p)}";
        if (p.Hud && OnHud(p.Root) && _view != null)
        {
            // a HUD part's faces as they show on its screen (OffscreenRenderer.Hud.cs: placed and picked, nothing drawn)
            Fill(_faces, new(), "Finding its faces.");
            var shown = await HudFacesAsync(p);
            if (version != _facesVersion || IsDisposed) return;
            if (shown == null) { Fill(_faces, new(), "Its faces aren't known yet (not drawn): F5 here looks again."); return; }
            Fill(_faces, shown, "None of it shows on the screen (covered, or off the edge).");
            if (said) Reader?.Answer(shown.Count == 1 ? "1 face." : $"{shown.Count} faces.", keep: false);
            return;
        }
        if (p.Hud) { Fill(_faces, new(), OnHud(p.Root) ? $"Faces need the 3D view. {ViewWords.Down(_view)} Enter on the part touches it."
            : "Faces of what's worn on a body aren't drawn here: Enter on the part touches it."); return; }
        if (ViewWords.Gone(_view)) { Fill(_faces, new(), $"Faces need the 3D view. {ViewWords.Down(_view)} Enter on the part touches it."); return; }
        Fill(_faces, new(), "Finding its faces.");
        var set = await _view!.FacesAsync(p.Id);
        if (version != _facesVersion || IsDisposed) return;
        if (set is not { } faces) { Fill(_faces, new(), "Its faces aren't known yet (not drawn): F5 here looks again."); return; }
        var eye = Eye();
        var items = faces.Faces.Select(f => (Text: Linkset.FaceWords(f, eye), Key: f.Face.ToString(), Tag: (object)new FaceItem(p, f)))
            .OrderBy(x => Order(x.Text)).ThenBy(x => ((FaceItem)x.Tag).Face.Face).ToList();
        Fill(_faces, items, "No faces.");
        if (said) Reader?.Answer(items.Count == 1 ? "1 face." : $"{items.Count} faces.", keep: false);
    }

    /// <summary>The faces in the order a person would look: the side facing you first, then top, sides, far, bottom.</summary>
    static int Order(string words) => words.StartsWith("The side facing") ? 0 : words.StartsWith("The top") ? 1
        : words.StartsWith("The left") || words.StartsWith("The right") ? 2 : words.StartsWith("The far") ? 3
        : words.StartsWith("The bottom") ? 4 : 5;

    System.Numerics.Vector3 Eye() => _ops.Me() is { } m ? new(m.Pos.X, m.Pos.Y, m.Pos.Z + 0.7f) : default;

    /// <summary>A part touched as the person's own click on it (the part itself, never its root), on a face when one is
    /// given (where on it the face's middle is, as a script's llDetectedTouchFace and ST read it).</summary>
    /// <summary>Touches a part (on a face), saying so (with <paramref name="after"/> once touched); true when it was.</summary>
    async Task<bool> TouchPartAsync(Linkset.Part p, FaceShape? face, bool keyHeld = false, double holdFor = 0, string? after = null, string? where = null)
    {
        var args = new JsonObject { ["obj_uuid"] = p.Id.ToString() };
        if (face is { } f) args["face"] = f.Face;
        if (keyHeld) args["until_key_up"] = true;
        else if (holdFor > 0) args["hold"] = holdFor;
        var screen = TouchedScreen(p.Id, p.Root);
        var answer = AnswerListener(p);
        var r = await _ops.DoAsync("LLAgent", "requestTouch", args);
        var what = face is { } ff ? $"{PartName(p)}, {Linkset.FaceWords(ff, Eye()).Split(", face")[0].ToLowerInvariant()}" : PartName(p);
        if (where != null) what += $", {where}";
        var error = PersonOps.Error(r);
        Answer(error is { } e ? $"Didn't touch {what}: {e}" : Touched(what, r) + after + screen);
        _ = answer(error is null);
        return error is null;
    }

    async Task SitPartAsync(Linkset.Part p)
    {
        var r = await _ops.DoAsync("LLAgent", "requestSit", new JsonObject { ["obj_uuid"] = p.Id.ToString() });
        Answer(PersonOps.Error(r) is { } e ? $"Didn't sit: {e}" : $"Sitting on {PartName(p)}.");
    }

    /// <summary>"2 HUDs and 14 other things worn."</summary>
    string WornCount(List<PersonOps.Thing> things)
    {
        int huds = things.Count(t => OnHud(t.Id)), rest = things.Count - huds;
        string h = huds == 1 ? "1 HUD" : $"{huds} HUDs", r = rest == 1 ? "1 other thing worn" : $"{rest} other things worn";
        return huds == 0 ? $"No HUDs, {(rest == 1 ? "1 thing" : $"{rest} things")} worn." : rest == 0 ? $"{h}." : $"{h} and {r}.";
    }

    /// <summary>Alt+Shift+7: the objects list showing what you wear (HUDs first), the focus in it.</summary>
    void GoWorn()
    {
        if (_objectsShow.SelectedIndex != 1) _objectsShow.SelectedIndex = 1;
        GoArea(_objectsPage);
    }

    /// <summary>Alt+7: objects nearby, whatever Show was left on (Alt+Shift+7 had switched it to what you wear).</summary>
    void GoNearby()
    {
        if (_objectsShow.SelectedIndex != 0) _objectsShow.SelectedIndex = 0;
        GoArea(_objectsPage);
    }

    /// <summary>Whether a worn object (by its root) is on a HUD point rather than the body.</summary>
    bool OnHud(UUID root) => Host?.Session.Region?.PrimById(root) is { } p && (int)p.PrimData.AttachmentPoint is >= 31 and <= 38;

    bool WornByMe(UUID root) => Host?.Session.Region?.PrimById(root) is { } p && _ops.Client is { } c && p.ParentID == c.Self.LocalID;

    /// <summary>What the person wears, for the objects list's Show: HUDs first, then what's attached to the body (a pet or
    /// a skirt with a menu is touched as a HUD is; the blind tester couldn't reach her worn things). Thing.Hud
    /// marks them all as worn.</summary>
    async Task<List<PersonOps.Thing>> WornAsync()
    {
        if (Host?.Session.Region is not { } w || _ops.Client is not { } c) return new();
        var roots = w.Prims.Values.Where(p => p.ParentID == c.Self.LocalID && c.Self.LocalID != 0).ToList();
        // a worn object's own name comes only once it's been selected (the edit tool's)
        if (roots.Any(p => p.Properties == null))
            try { await Host.Session.Objects.FetchFullAsync(w, roots, TimeSpan.FromSeconds(3), CancellationToken.None); } catch (Exception) { }
        return roots.Select(p =>
        {
            bool hud = (int)p.PrimData.AttachmentPoint is >= 31 and <= 38;
            var name = p.Properties?.Name is { Length: > 0 } n ? n : hud ? "a HUD" : "something worn";
            var point = Sojourn.Core.Agents.ObjectViews.AttachPointName((int)p.PrimData.AttachmentPoint);
            int count = Host.Session.Objects.Linkset(w, p).Count;
            bool touch = Host.Session.Objects.Linkset(w, p).Any(x => (Host.Session.State.PrimFlagsOf(x) & PrimFlags.Touch) != 0);
            bool rootTouch = (Host.Session.State.PrimFlagsOf(p) & PrimFlags.Touch) != 0;
            return (Hud: hud, Thing: new PersonOps.Thing(p.ID, name, default, 0, false, rootTouch,
                $"on {point}, {(count == 1 ? "1 part" : $"{count} parts")}{(touch ? ", touchable" : "")}") { Hud = true, PartTouch = touch && !rootTouch });
        }).OrderBy(x => x.Hud ? 0 : 1).ThenBy(x => x.Thing.Name, StringComparer.OrdinalIgnoreCase).Select(x => x.Thing).ToList();
    }

    /// <summary>`//touch NAME [face WORDS]`: the nearest part (or object) within 10 m whose name has the words, or the
    /// part named so of the object named first ("//touch chest lid"); on a face by direction or number.</summary>
    async Task TouchWordsAsync(string words)
    {
        var w = Typed.Name(words);
        string? faceWords = null;
        int at = w.LastIndexOf(" face ", StringComparison.OrdinalIgnoreCase);
        if (at >= 0) { faceWords = w[(at + 6)..].Trim(); w = w[..at].Trim(); }
        else if (w.StartsWith("face ", StringComparison.OrdinalIgnoreCase)) { Answer("//touch NAME face top: the name first."); return; }
        if (w.Length == 0) { Answer("//touch NAME, or //touch NAME face top (or front, left, a number)."); return; }
        var found = await FindPartAsync(w);
        string? where = null;
        if (found is null && faceWords == null)
        {
            if (await TouchReadWordsAsync(w)) return;
            var (pressed, idle) = await TouchHudWordsAsync(w);
            if (pressed) return;
            // further off, as a click reaches whatever's in view: a hunt's snowflakes were gone before the blind tester could
            // be within 10 m of them, and what she was told of was the HUD she wore with the word in its name
            var (far, within, unnamed) = await _cmd.NamedThingsAsync(w, 40, touch: true);
            var called = far.Where(t => Sojourn.Core.NameWords.Fit(t.Name, w) != null).ToList();
            if (called.FirstOrDefault(t => t.Touch || t.PartTouch) is { } t)
            {
                found = PartCalled([t], w);
                where = _ops.Where(t.Pos);
            }
            if (found is null)
            {
                Answer((called.Count > 0 ? $"{called[0].Name}, {_ops.Where(called[0].Pos)}, takes no touches." : Commands.NoneCalled("object", w, within, unnamed))
                    + (idle != null ? $" {idle}, which you wear, takes none{(called.Count > 0 ? " either" : "")}." : ""));
                return;
            }
        }
        if (found is not { } p) { Answer($"Nothing called {w} within 10 metres."); return; }
        FaceShape? face = null;
        if (faceWords != null && p.Hud && OnHud(p.Root) && int.TryParse(faceWords, out int hudFace))
        {
            await TouchHudFaceAsync(new HudFaceItem(p, hudFace, $"face {hudFace}"));
            return;
        }
        if (faceWords != null)
        {
            if (p.Hud || _view == null || await _view.FacesAsync(p.Id) is not { } set) { Answer($"{PartName(p)}'s faces aren't known: touching it without a face."); }
            else if (Linkset.FindFace(set.Faces, faceWords, Eye()) is { } f) face = f;
            else { Answer($"{PartName(p)} has no face {faceWords}: top, bottom, front, far, left, right, inside, or a number."); return; }
        }
        await TouchPartAsync(p, face, where: where);
        if (!p.Hud) _route?.Touched(words.Trim());   // a route being recorded keeps the words, as //touch finds it again
    }

    /// <summary>A part by words: an object's name then a part's ("chest lid"), else any part or object within 10 m whose
    /// name has them, nearest first; a part with its own script before the object itself.</summary>
    async Task<Linkset.Part?> FindPartAsync(string words)
    {
        var things = await _ops.ObjectsAsync(10, 30);
        // by the names known already, at once: every part of each nearer thing asked of the region first, a thing at a time,
        // took seconds in a crowd, and what she wanted was gone (the blind tester's snowflake hunt)
        if (PartCalled(things, words) is { } known) return known;
        if (Host?.Session is not { } s || s.Region is not { } w) return null;
        var prims = things.Select(t => w.PrimById(t.Id)).OfType<Primitive>().SelectMany(p => s.Objects.Linkset(w, p)).Take(400).ToList();
        try { await s.Objects.FetchFullAsync(w, prims, TimeSpan.FromSeconds(3), CancellationToken.None); } catch (Exception) { }
        return PartCalled(things, words);
    }

    Linkset.Part? PartCalled(IEnumerable<PersonOps.Thing> things, string words)
    {
        if (Host?.Session is not { } s || s.Region is not { } w) return null;
        var me = _ops.Me() is { } m ? new System.Numerics.Vector3(m.Pos.X, m.Pos.Y, m.Pos.Z) : (System.Numerics.Vector3?)null;
        var lw = words.ToLowerInvariant();
        foreach (var t in things)
        {
            if (w.PrimById(t.Id) is not { } prim) continue;
            var parts = Linkset.Parts(w, s.Objects, prim, s, me, false);
            var tn = t.Name.ToLowerInvariant();
            // "chest lid": the object's name, then a part's
            if (lw.StartsWith(tn + " ") && parts.FirstOrDefault(p => p.Named && p.Name.Contains(words[(tn.Length + 1)..], StringComparison.OrdinalIgnoreCase)) is { } named)
                return named;
            if (parts.Skip(1).FirstOrDefault(p => p.Named && p.Name.Contains(words, StringComparison.OrdinalIgnoreCase)) is { } child) return child;
            if (Sojourn.Core.NameWords.Fit(t.Name, words) is 0 or 1)
                // the object by name: the one part that takes touches when only a child does (the sunken city's chests)
                return parts[0].Touch || parts.Count(p => p.Touch) != 1 ? parts[0] : parts.First(p => p.Touch);
        }
        return null;
    }
}
