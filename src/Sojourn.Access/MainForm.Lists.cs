using System.Text.Json.Nodes;
using LibreMetaverse;
using Microsoft.Extensions.Logging;
using Sojourn.Core.Access;

namespace Sojourn.Access;

/// <summary>People and objects nearby: lists, nearest first, each item one sentence ("Kestrel, 4 m, two o'clock"),
/// with every action on the Applications key (or Shift+F10, or Enter). A list the person is in doesn't change under
/// them: it refreshes on F5, and by itself only while they're elsewhere.</summary>
public sealed partial class MainForm
{
    TabPage _peoplePage = null!, _objectsPage = null!;
    ListView _people = null!, _objects = null!;
    ContextMenuStrip _personMenu = null!, _objectMenu = null!;
    /// <summary>People nearby again in the chat area, a Tab from Say (Radegast keeps its nearby list beside chat, and a
    /// blind tester's habit reaches for it there): the same items, actions and refreshing as Alt+3's.</summary>
    ListView _chatPeople = null!;
    ContextMenuStrip _chatPersonMenu = null!;
    long _listsAt;

    bool _objectsAToZ;

    /// <summary>Whether she's sitting on this object or one of its parts.</summary>
    bool SeatedOn(UUID thing)
    {
        if (_ops.Client is not { } c || c.Self.SittingOn == 0 || Host?.Session.Region is not { } w) return false;
        if (!w.Prims.TryGetValue(c.Self.SittingOn, out var seat)) return false;
        return seat.ID == thing || (seat.ParentID != 0 && w.Prims.TryGetValue(seat.ParentID, out var root) && root.ID == thing);
    }

    static ListView List(string name, string accessibleName)
    {
        var l = new ReaderList
        {
            Name = name, AccessibleName = accessibleName, View = View.Details, HeaderStyle = ColumnHeaderStyle.None, FullRowSelect = true,
            MultiSelect = false, HideSelection = false, Dock = DockStyle.Fill,
        };
        l.Columns.Add(accessibleName, 800);
        return l;
    }

    void BuildPeople()
    {
        _peoplePage = new TabPage("People nearby") { Name = "peoplePage", AccessibleName = "People nearby" };
        (_people, _personMenu) = PeopleList("people", "personMenu");
        BuildPeoplePage();
    }

    /// <summary>A People nearby list with its actions on the Applications key (or Shift+F10, or Enter), F5 refreshing it.</summary>
    (ListView, ContextMenuStrip) PeopleList(string name, string menuName)
    {
        var list = List(name, "People nearby");
        var menu = PersonMenu(menuName, () => list.FocusedItem?.Tag is PersonOps.Person p ? (p.Id, p.Name) : null);
        MenuOn(list, menu);
        list.KeyDown += (_, e) => ListKey(list, menu, e, asked => RefreshPeople(asked, list));
        // people come in under her on "Nobody nearby." with no item focused (RefreshPeople): Down or Up reaches the first
        list.KeyDown += (_, e) =>
        {
            if (e.KeyData is not (Keys.Down or Keys.Up) || list.FocusedItem != null || list.Items.Count == 0) return;
            e.Handled = e.SuppressKeyPress = true;
            list.Items[0].Selected = true;
            list.Items[0].Focused = true;
        };
        return (list, menu);
    }

    /// <summary>The People nearby list the focus is in, if it's in one.</summary>
    ListView? PeopleFocused => _people.Focused ? _people : _chatPeople.Focused ? _chatPeople : null;

    void BuildObjects()
    {
        _objectsPage = new TabPage("Objects nearby") { Name = "objectsPage", AccessibleName = "Objects nearby" };
        _objects = List("objects", "Objects nearby");
        _objectMenu = new ContextMenuStrip { Name = "objectMenu", AccessibleName = "Actions" };
        // on the thing the menu was opened on, whatever the list holds by the time she picks: a refresh under the open
        // menu (Show changing, F5's answer coming late) had Take off act on the row in its place, a pose ball she'd sat
        // on rather than the bag she wore (the blind tester)
        // (and where it is now, StillBeside: the row may be from before she moved)
        void Item(string text, Action<PersonOps.Thing> act) =>
            _objectMenu.Items.Add(new ToolStripMenuItem(text, null, (_, _) => { if (_objectMenuThing is { } t && StillBeside(t) is { } now) act(now); }));
        Item("&Touch", t => _ = TouchThingAsync(t));
        Item("&Sit", t => _ = ThingOpAsync("requestSit", t, $"Sitting on {t.Name}."));
        var sitItem = _objectMenu.Items[^1];
        Item("&Stand up", t => _ = _cmd.RunAsync("//stand"));
        var standItem = _objectMenu.Items[^1];
        // what it shows (a cinema's screen, a club's): played here, its sound from the screen (MainForm.Screen.cs), or in
        // her browser (MainForm.Media.cs); the one playing here, its page gone into or stopped
        Item("Pla&y it here", PlayThingPage);
        var playItem = _objectMenu.Items[^1];
        Item("Go into its page", _ => ScreenKey());
        var intoItem = _objectMenu.Items[^1];
        Item("Stop playing it here", _ => StopScreen("yours"));
        var stopItem = _objectMenu.Items[^1];
        Item("&Open its web page in your browser", OpenThingPage);
        var pageItem = _objectMenu.Items[^1];
        // her seat for this region, sat on again when she logs in or teleports here (MainForm.AutoSit.cs)
        Item("Auto-sit on it", t => { if (SeatFor(t.Id) is { } seat) ForgetSeat(seat); else SetSeat(t.Id, t.Name); });
        var autoSitItem = _objectMenu.Items[^1];
        // as the viewer's pie menu offers them (ThingActions.For; the blind tester's tip jars)
        Item("P&ay...", t => _ = PayThingAsync(t.PayTo, t.Name));
        var payItem = _objectMenu.Items[^1];
        Item("B&uy", t => _ = BuyThingAsync(t.Id, t.Name));
        var buyItem = _objectMenu.Items[^1];
        Item("Take a &copy", t => _ = TakeCopyAsync(t.Id, t.Name));
        var copyItem = _objectMenu.Items[^1];
        Item("&Walk to", t => _ = _cmd.WalkAsync(t.Pos, t.Name, 1.5, $"//go tp object {t.Name}", thing: t.Id));
        // (no letter: every letter of its words is taken here)
        Item("Walk into", t => _ = _cmd.WalkAsync(t.Pos, t.Name, 1.5, $"//go tp object {t.Name}", thing: t.Id, into: true));
        Item("&Beacon", t => _walk?.BeaconOn(t.Name, t.Id));
        Item("&Face", t => _ = _cmd.FacePointAsync(t.Pos, t.Name));
        // her arm on it for a friend to see (MainForm.PointAt.cs; no letter: every letter of its words is taken here)
        Item("Point at", PointThing);
        var pointItem = _objectMenu.Items[^1];
        Item("&Describe", t => _ = DescribeAsync(Of(t)));
        Item("Deta&ils", t => _ = ThingDetailsAsync(t.Id, t.Name));
        Item("W&here", t => Answer(t.Hud ? $"{t.Name} is worn {t.Text}."
            : t.WornBy != UUID.Zero ? $"{t.Name} is worn by {t.WornByName} on {t.Point}, {_ops.Where(t.Pos, full: true)}."
            : $"{t.Name} is {_ops.Where(t.Pos, full: true)}.{(string.IsNullOrWhiteSpace(t.Text) ? "" : $" Its sign says: {t.Text}")}"));
        Item("Co&ntents", t => _ = ContentsOfAsync(t.Id, onePart: false));
        var contentsItem = _objectMenu.Items[^1];
        Item("&Parts", _ => _parts.Focus());
        Item("&Move...", t => _ = MoveByWordsAsync(t));
        var moveItem = _objectMenu.Items[^1];
        Item("&Edit (build)", t => EditThing(t.Id));
        var editItem = _objectMenu.Items[^1];
        Item("Link to what I'm editin&g", t => _ = LinkThingAsync(t));
        var linkItem = _objectMenu.Items[^1];
        Item("Cop&y its settings to what I'm editing", t => _ = GuardedAsync(() => CopyToEditingAsync(t.Id), t.Name));
        var copySettings = _objectMenu.Items[^1];
        Item("E&xport to a file...", t => BeginInvoke(() => RealInput.Ours(() => _ = GuardedAsync(() => ExportThingAsync(t.Id, t.Name), "export"))));
        var exportItem = _objectMenu.Items[^1];
        Item("Bl&ock", t => _ = BlockAsync(t.Id, t.Name, "object"));
        var blockItem = _objectMenu.Items[^1];
        Item("Report abuse...", t => _ = ReportAsync(null, t.Id, t.Name));
        var reportItem = _objectMenu.Items[^1];
        var sortItem = new ToolStripMenuItem("Sort A to &Z", null, (_, _) =>
        {
            _objectsAToZ = !_objectsAToZ;
            Reader?.Answer(_objectsAToZ ? "A to Z." : "Nearest first.", keep: false);
            _ = RefreshObjects(true);
        });
        _objectMenu.Items.Add(sortItem);
        // what may leave the world together, each through her confirmation where it isn't hers, and well away from what's
        // pressed every day: Return has no letter of its own, so only the arrows reach it (the blind tester found no way to
        // delete what she'd rezzed)
        Item("Ta&ke into your inventory", t => _ = TakeThingAsync(t));
        var takeItem = _objectMenu.Items[^1];
        Item("De&lete", t => _ = DeleteThingAsync(t));
        var deleteItem = _objectMenu.Items[^1];
        Item("Return to its owner...", t => _ = ReturnThingAsync(t));
        var returnItem = _objectMenu.Items[^1];
        // what she wears, off again from where she found it (the blind tester couldn't take a HUD off here)
        Item("Take &off", t => _ = TakeOffWornAsync(t));
        var offItem = _objectMenu.Items[^1];
        // F5's refresh, here too so it can be found (the blind tester found no way to refresh)
        _objectMenu.Items.Add(new ToolStripMenuItem("&Refresh", null, (_, _) => _ = RefreshObjects(true)));
        // something worn is touched, described, its parts listed; what's in the world has the rest
        _objectMenu.Opening += (_, _) =>
        {
            var sel = _objectMenuThing = _objects.FocusedItem?.Tag as PersonOps.Thing;
            bool mine = sel is { Hud: true }, others = sel != null && sel.WornBy != UUID.Zero, world = sel != null && !mine && !others;
            foreach (ToolStripItem i in _objectMenu.Items)
                i.Visible = world || i.Text is "&Touch" or "&Describe" or "Deta&ils" or "W&here" or "&Parts" or "&Refresh";
            offItem.Visible = mine;
            // on what she's sitting on, Stand up in its place
            bool seated = world && sel != null && SeatedOn(sel.Id);
            sitItem.Visible = world && !seated;
            standItem.Visible = seated;
            sortItem.Text = _objectsAToZ ? "Sort nearest first, &Z" : "Sort A to &Z";
            sortItem.Visible = true;
            moveItem.Visible = world;
            // what she wears is edited where it's worn, as the official viewer edits an attachment or a HUD
            contentsItem.Visible = editItem.Visible = world || mine;
            blockItem.Visible = reportItem.Visible = world && sel is { Mine: false };
            takeItem.Visible = world && MayTake(sel!);
            deleteItem.Visible = world && MayDelete(sel!);
            returnItem.Visible = world && MayReturn(sel!);
            payItem.Visible = (world || others) && sel is { Money: true };
            buyItem.Visible = world && sel is { Mine: false, Sale: not null };
            var shows = sel == null || others ? null : sel.Page ?? ScreensOn(sel.Id).FirstOrDefault()?.Url;
            pageItem.Visible = shows != null;
            pageItem.Text = OpenWords(shows);
            bool playingIt = shows != null && PlayingOn(sel!);
            playItem.Visible = shows != null && !playingIt;
            intoItem.Visible = stopItem.Visible = playingIt;
            copyItem.Visible = world && sel is { MayCopy: true };
            linkItem.Visible = copySettings.Visible = world && sel is { Mine: true } && LinkableNow(sel);
            if (EditingWorn) linkItem.Visible = false;   // (something worn isn't linked)
            exportItem.Visible = world && sel is { Mine: true };
            autoSitItem.Visible = world;
            pointItem.Visible = world;
            pointItem.Text = sel != null && PointingAt(sel.Id) ? "Stop pointing" : "Point at";
            autoSitItem.Text = sel != null && SeatFor(sel.Id) != null ? "Stop auto-sitting on it" : "Auto-sit on it";
            // its own click action leads, as the viewer's left click does it
            _objectMenu.Items.Remove(payItem);
            _objectMenu.Items.Remove(buyItem);
            foreach (var i in new[] { playItem, intoItem, stopItem, pageItem }) _objectMenu.Items.Remove(i);
            int after = _objectMenu.Items.IndexOf(_objectMenu.Items.OfType<ToolStripItem>().First(i => i.Text == "&Sit")) + 1;
            _objectMenu.Items.Insert(after, buyItem);
            _objectMenu.Items.Insert(after, payItem);
            // (first among Media nearby's, where it's what the line is for)
            int at = sel?.Page != null ? 0 : after;
            foreach (var i in new[] { pageItem, stopItem, intoItem, playItem }) _objectMenu.Items.Insert(at, i);
            if ((sel?.Click == "pay" ? payItem : sel?.Click == "buy" ? buyItem : null) is { Available: true } lead)   // (Visible reads false until the menu shows)
            {
                _objectMenu.Items.Remove(lead);
                _objectMenu.Items.Insert(0, lead);
            }
            if (sel != null)
                Host?.Log.LogInformation("objects: actions on {Name} ({Where}, left click {Click}): {Items}", sel.Name, mine ? "worn" : others ? "worn by someone" : sel.Mine ? "yours, nearby" : "nearby", sel.Click ?? "touch",
                    string.Join(", ", _objectMenu.Items.OfType<ToolStripItem>().Where(i => i.Available).Select(i => i.Text.Replace("&", ""))));
        };
        KeysOn(_objectMenu, ("Go into its page", "F8"), ("Stop playing it here", "Shift+F8"), ("&Describe", "Control+D"), ("Deta&ils", "Alt+Enter"), ("&Parts", "Tab"), ("Point at", "Control+P"), ("&Edit (build)", "Control+B"), ("De&lete", "Delete"), ("Take &off", "Delete"), ("&Refresh", "F5"));
        MenuOn(_objects, _objectMenu);
        _objects.KeyDown += (_, e) => ListKey(_objects, _objectMenu, e, RefreshObjects);
        _objects.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && _objects.FocusedItem?.Name == MoreRow) { e.Handled = e.SuppressKeyPress = true; MoreObjects(); return; }
            if ((e.KeyCode is Keys.Enter or Keys.Apps || e.KeyData == (Keys.Shift | Keys.F10)) && _objects.FocusedItem?.Name == ParcelMediaRow)
            {
                e.Handled = e.SuppressKeyPress = true;
                ShowParcelMediaMenu();
                return;
            }
            if (e.KeyData == (Keys.Alt | Keys.Enter) && _objects.FocusedItem?.Tag is PersonOps.Thing d) { e.Handled = e.SuppressKeyPress = true; _ = ThingDetailsAsync(d.Id, d.Name); return; }
            if (e.KeyData == (Keys.Control | Keys.P) && _objects.FocusedItem?.Tag is PersonOps.Thing pt)
            {
                e.Handled = e.SuppressKeyPress = true;
                if (StillBeside(pt) is { } ptNow) PointThing(ptNow);
                return;
            }
            if (e.KeyData != Keys.Delete || _objects.FocusedItem?.Tag is not PersonOps.Thing row) return;
            e.Handled = e.SuppressKeyPress = true;
            if (StillBeside(row) is not { } t) return;
            if (t.Hud) _ = TakeOffWornAsync(t);
            else _ = DeleteThingAsync(t);
        };
        BuildParts();
    }

    ContextMenuStrip? _parcelMediaMenu;

    /// <summary>The parcel's media line (no thing behind it): its own few actions, as a screen's lead its menu.</summary>
    void ShowParcelMediaMenu()
    {
        if (_parcelMediaMenu == null)
        {
            var m = _parcelMediaMenu = new ContextMenuStrip { Name = "parcelMediaMenu", AccessibleName = "Actions" };
            m.Items.Add(new ToolStripMenuItem("Pla&y it here", null, (_, _) => PlayParcelMedia()));
            m.Items.Add(new ToolStripMenuItem("Go into its page", null, (_, _) => ScreenKey()));
            m.Items.Add(new ToolStripMenuItem("Stop playing it here", null, (_, _) => StopScreen("yours")));
            m.Items.Add(new ToolStripMenuItem("&Open its web page in your browser", null, (_, _) => OpenParcelMedia()));
            KeysOn(m, ("Go into its page", "F8"), ("Stop playing it here", "Shift+F8"));
            m.Opening += (_, _) =>
            {
                var s = _screens.FirstOrDefault(x => x.OfParcel);
                bool playing = s != null && PlayingThis(s);
                m.Items[0].Visible = !playing;
                m.Items[1].Visible = m.Items[2].Visible = playing;
                ((ToolStripMenuItem)m.Items[3]).Text = OpenWords(s?.Url);
            };
        }
        if (_objects.FocusedItem is not { } row) return;
        _parcelMediaMenu.Show(_objects, new Point(row.Bounds.Left + 10, row.Bounds.Bottom));
        Mnemonics.Fix(_parcelMediaMenu);
    }

    /// <summary>A thing in the world into the person's inventory's Objects folder, as the viewer's Take: theirs at once,
    /// someone else's (the viewer offers it where they may change it and pass it on) after their confirmation.</summary>
    async Task TakeThingAsync(PersonOps.Thing t)
    {
        if (!MayTake(t)) { Answer($"{t.Name} isn't yours to take."); return; }
        var args = new JsonObject { ["ids"] = new JsonArray(t.Id.ToString()) };
        if ((t.Mine ? await _ops.DoAsync("TesselBuild", "take", args) : await ConfirmedAsync("TesselBuild", "take", args)) is not { } r) return;
        if (PersonOps.Error(r) is { } e && Slow(e)) { Answer($"Not taken yet: Second Life hasn't taken {t.Name} after 15 seconds; you'll hear if it goes."); WatchGoing(t, "it's in your inventory, in Objects"); }
        else Answer(PersonOps.Error(r) is { } e2 ? $"Not taken: {e2}" : $"Took {t.Name} into your inventory.");
        await Task.Delay(500);
        _ = RefreshObjects(false);
    }

    /// <summary>A take or delete the region was only slow to do (BuildOps.GoneTries), not one it refused.</summary>
    static bool Slow(string error) => error.Contains("hasn't taken them yet", StringComparison.Ordinal);

    /// <summary>A thing a take or delete hadn't moved yet, watched for two minutes more: when it leaves the region, said, with
    /// where it went, so she isn't left thinking it's still there (the blind tester's edited HUD).</summary>
    void WatchGoing(PersonOps.Thing t, string where)
    {
        var region = Host?.Session.Region;
        _ = Task.Run(async () =>
        {
            for (int i = 0; i < 120; i++)
            {
                await Task.Delay(1000);
                // (she left its region, or was logged out: whether it went can't be seen from here)
                if (region == null || !ReferenceEquals(Host?.Session.Region, region)) return;
                if (region.PrimById(t.Id) != null) continue;
                BeginInvoke(() =>
                {
                    Answer($"{t.Name} went after all: {where}.");
                    _ = RefreshObjects(false);
                });
                return;
            }
            BeginInvoke(() => Answer($"{t.Name} is still there, two minutes on: Second Life didn't take it. Take into your inventory again, or ask the land's owner."));
        });
    }

    /// <summary>The thing the objects list's menu was last opened on (its items act on it).</summary>
    PersonOps.Thing? _objectMenuThing;

    /// <summary>A row's thing as an action on it is to act on it: where it is now, in her region's metres (the row's
    /// place is where it was as the list was filled, from wherever she was then), if it's in her region or one beside
    /// it. Else null, said, and the list read again: back in a region she's teleported away from, whose connection
    /// lingers a while, Touch on a row 18 s after the teleport rezzed her horse there (the blind tester), and
    /// Walk to or Face would have gone by the old region's metres in the new one. What's worn is as it is, where it's worn.</summary>
    PersonOps.Thing? StillBeside(PersonOps.Thing t)
    {
        if (t.Hud || t.WornBy != UUID.Zero || Host?.Session is not { } s) return t;
        foreach (var w in s.VisibleRegions())
        {
            if (w.PrimById(t.Id) is not { } p) continue;
            if (!s.Beside(w)) break;
            var at = w.RegionPosition(p) + s.FrameOffset(w);
            return t with { Pos = at, Dist = _ops.Me() is { } me ? Vector3.Distance(at, me.Pos) : t.Dist };
        }
        var left = s.VisibleRegions().FirstOrDefault(w => w.PrimById(t.Id) != null)?.Name;
        Answer(left is { Length: > 0 } ? $"{t.Name} is in {left}, which isn't beside you now; the list is read again." : $"{t.Name} isn't near you any more; the list is read again.");
        _ = RefreshObjects(false);
        return null;
    }

    /// <summary>Something worn taken off, back into the inventory (Delete on it, or Take off): never deleted. Only what she
    /// wears now, and "Took off" only once the region no longer has it on her (it once said so of a pose ball).</summary>
    async Task TakeOffWornAsync(PersonOps.Thing t)
    {
        if (!WornByMe(t.Id)) { Answer($"{t.Name} isn't something you're wearing now."); _ = RefreshObjects(false); return; }
        var r = await _ops.DoAsync("TesselAgent", "detach", new JsonObject { ["object_id"] = t.Id.ToString() });
        if (PersonOps.Error(r) is { } e) { Answer($"Didn't take off {t.Name}: {e}"); return; }
        long until = Environment.TickCount64 + 8000;
        while (WornByMe(t.Id) && Environment.TickCount64 < until) await Task.Delay(200);
        Answer(WornByMe(t.Id) ? $"{t.Name} is still on you: Second Life hasn't taken it off." : $"Took off {t.Name}.");
        _ = RefreshObjects(false);
    }

    /// <summary>A thing in the world deleted, after the person's confirmation (Notices): theirs goes to their Trash.</summary>
    async Task DeleteThingAsync(PersonOps.Thing t)
    {
        if (!MayDelete(t)) { Answer($"{t.Name} isn't yours to delete."); return; }
        if (await ConfirmedAsync("TesselBuild", "delete", new JsonObject { ["ids"] = new JsonArray(t.Id.ToString()) }) is not { } r) return;
        if (PersonOps.Error(r) is { } e && Slow(e)) { Answer($"Not deleted yet: Second Life hasn't taken {t.Name} after 15 seconds; you'll hear if it goes."); WatchGoing(t, t.Mine ? "it's in your Trash" : "it's deleted"); }
        else Answer(PersonOps.Error(r) is { } e2 ? $"Not deleted: {e2}" : t.Mine ? $"Deleted {t.Name} (in the Trash)." : $"Deleted {t.Name}.");
        await Task.Delay(500);
        _ = RefreshObjects(false);
    }

    async Task ThingOpAsync(string op, PersonOps.Thing t, string done)
    {
        var r = await _ops.DoAsync("LLAgent", op, new JsonObject { ["obj_uuid"] = t.Id.ToString() });
        Answer(PersonOps.Error(r) is { } e ? $"Didn't work: {e}{(op == "requestSit" ? _cmd.SeatLandWords(t.Id) : "")}" : done);
        if (op == "requestTouch" && PersonOps.Error(r) is null && !t.Hud && t.WornBy == UUID.Zero) _route?.Touched(t.Name);   // (a route being recorded keeps it)
    }

    void ListKey(ListView list, ContextMenuStrip menu, KeyEventArgs e, Func<bool, Task> refresh)
    {
        if (e.KeyCode == Keys.F5) { e.Handled = true; _ = refresh(true); }
        else if (e.KeyCode == Keys.Enter && !e.Alt && list.FocusedItem?.Tag != null)
        {
            e.Handled = e.SuppressKeyPress = true;
            ShowListMenu(list, menu);
        }
    }

    /// <summary>A list's actions on the Applications key, Shift+F10 or a right click: shown on its key's press, not by
    /// the control's ContextMenuStrip (which opens on WM_CONTEXTMENU, a key's release, and never for posted keys).</summary>
    static void MenuOn(ListView list, ContextMenuStrip menu)
    {
        list.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Apps && e.KeyData != (Keys.Shift | Keys.F10)) return;
            e.Handled = e.SuppressKeyPress = true;
            ShowListMenu(list, menu);
        };
        list.MouseUp += (_, e) => { if (e.Button == MouseButtons.Right) ShowListMenu(list, menu); };
    }

    static void ShowListMenu(ListView list, ContextMenuStrip menu)
    {
        if (list.FocusedItem?.Tag == null) return;
        var r = list.FocusedItem.Bounds;
        menu.Show(list, new Point(r.Left + 10, r.Bottom));
        Mnemonics.Fix(menu);
    }

    void AreaShown()
    {
        if (_areas.SelectedTab == _peoplePage) { _ = RefreshPeople(false, _people); RefreshFriendsAndGroups(said: false); }
        else if (_areas.SelectedTab == _chatPage) _ = RefreshPeople(false);
        else if (_areas.SelectedTab == _objectsPage) _ = RefreshObjects(false);
        else if (_areas.SelectedTab == _inventoryPage) InventoryShown();
        else if (_areas.SelectedTab == _placesPage) _ = RefreshPlacesAsync(said: false);
        else if (_areas.SelectedTab == _settingsPage && Host?.Session.Online == true) _ = RefreshSettings();
    }

    void AutoRefreshLists()
    {
        if (Environment.TickCount64 - _listsAt < 3000) return;
        _listsAt = Environment.TickCount64;
        if (_areas.SelectedTab == _peoplePage && Renewable(_people) || _areas.SelectedTab == _chatPage && Renewable(_chatPeople)) _ = RefreshPeople(false);
        if (_areas.SelectedTab == _peoplePage) RefreshFriendsAndGroups(said: false);
        if (_areas.SelectedTab == _objectsPage && !_objects.Focused && !_objectsBusy) _ = RefreshObjectsAsync(false, behind: true);
    }

    bool _peopleBusy, _objectsBusy;
    bool? _objectsAgain;   // asked for while a refresh was under way (Show changed, F5): once it ends, again (said if any asked)

    /// <summary>Tests: the first fill of People nearby and Objects nearby held back this long (SOJOURN_TEST_LIST_DELAY_MS),
    /// as on a busy Second Life region, where the objects list waits up to 3 s for names: arriving before it fills.</summary>
    static readonly int ListDelayMs = int.TryParse(Environment.GetEnvironmentVariable("SOJOURN_TEST_LIST_DELAY_MS"), out var ms) ? ms : 0;
    readonly HashSet<ListView> _delayed = new();
    Task ListDelay(ListView list) => ListDelayMs > 0 && _delayed.Add(list) ? Task.Delay(ListDelayMs) : Task.CompletedTask;

    /// <summary>A list not filled yet says so in its name, so arriving in it before it fills isn't silence ("Objects
    /// nearby, looking"); its first item is then read as the focus moves to it.</summary>
    static void Looking(ListView list, string name, bool looking) => list.AccessibleName = looking ? $"{name}, looking" : name;

    (bool Asked, ListView? Into)? _peopleAgain;   // asked for while a refresh was under way: once it ends, again

    /// <summary>Only the line saying a list is empty ("Nobody nearby."): nothing in it to keep still under her.</summary>
    static bool OnlyEmptyLine(ListView list) => list.Items.Count == 1 && list.Items[0].Tag == null && list.Items[0].Name.Length == 0;

    /// <summary>A People nearby list kept current by itself: while she's elsewhere, or while it says nobody's there or
    /// holds nothing yet, her focus in it or not (tabbing in a moment after a teleport found "Nobody nearby." and it stayed
    /// so; tabbing in a second after logging in, before its first fill, left it empty and silent).</summary>
    static bool Renewable(ListView list) => !list.Focused || list.Items.Count == 0 || OnlyEmptyLine(list);

    /// <summary>People nearby into the lists showing that the person isn't in (Alt+3's, the chat area's) or that say
    /// nobody's there, and into `into` even if they are (F5 there, or the area's key pressed again: read again). People
    /// arriving in a list she's on "Nobody nearby." in come in under her without an item taking the focus (Down reaches
    /// the first), said once as an arrival ("2 people nearby now.").</summary>
    async Task RefreshPeople(bool asked, ListView? into = null)
    {
        if (Host?.Session.Online != true) return;
        if (_peopleBusy)
        {
            // (arriving in it empty while another list's refresh runs: still not silence)
            if (into is { Items.Count: 0 }) Looking(into, "People nearby", true);
            if (into != null || asked || _peopleAgain == null) _peopleAgain = (asked || _peopleAgain?.Asked == true, into ?? _peopleAgain?.Into);
            return;
        }
        var lists = new[] { (_people, _peoplePage), (_chatPeople, _chatPage) }
            .Where(l => l.Item1 == into || _areas.SelectedTab == l.Item2 && Renewable(l.Item1)).Select(l => l.Item1).ToList();
        if (lists.Count == 0) return;
        _peopleBusy = true;
        var first = lists.Where(l => l.Items.Count == 0).ToList();
        foreach (var l in first) Looking(l, "People nearby", true);
        try
        {
            var people = await _ops.PeopleAsync(_set.PeopleRange);
            // someone she has blocked is still there, so still listed (walking into them otherwise), said as blocked: the
            // blind tester blocked five and still found them looking round, not knowing whether that was right
            var mutes = Host?.Session.Mutes;
            var items = people.Select(p => (Text: $"{p.Name}, {_ops.Where(p.Pos)}{(mutes?.IsMuted(p.Id) == true ? ", blocked" : "")}", Key: p.Id.ToString(), Tag: (object)p)).ToList();
            foreach (var l in lists)
            {
                await ListDelay(l);
                // (it may have taken the focus meanwhile: then it stays as it is, unless asked for, still empty, or
                // saying nobody's there)
                if (l != into && l.Focused && OnlyEmptyLine(l))
                {
                    if (items.Count == 0) continue;
                    Fill(l, items, "Nobody nearby.", under: true);
                    if (!asked) Reader?.Say(AnnounceKind.Notices, $"{items.Count} {(items.Count == 1 ? "person" : "people")} nearby now.", keep: false, from: LineFrom.App);
                }
                else if (l == into || !l.Focused || l.Items.Count == 0) Fill(l, items, "Nobody nearby.");
            }
            if (asked) Reader?.Answer(people.Count == 0 ? "Nobody nearby." : $"{people.Count} {(people.Count == 1 ? "person" : "people")}.", keep: false);
        }
        finally
        {
            _peopleBusy = false;
            foreach (var l in first) Looking(l, "People nearby", false);
        }
        if (_peopleAgain is { } again) { _peopleAgain = null; await RefreshPeople(again.Asked, again.Into); }
    }

    Task RefreshObjects(bool asked) => RefreshObjectsAsync(asked, behind: false);

    /// <summary>behind: the list kept current while she's elsewhere (every 3 s, a friend's pointing), so it isn't filled
    /// if she's gone into it meanwhile: the rows moving and her item read again under her.</summary>
    async Task RefreshObjectsAsync(bool asked, bool behind)
    {
        if (Host?.Session.Online != true) return;
        // (Show changed while a refresh waits up to 3 s for names: a list the person is in never refreshes by itself)
        if (_objectsBusy) { ObjectsAgain(asked, behind); return; }
        _objectsBusy = true;
        bool first = _objects.Items.Count == 0;
        if (first) Looking(_objects, ObjectsName, true);
        try
        {
            bool worn = ShowingWorn, others = ShowingOthers, screens = ShowingMedia;
            var one = ShowingOne ? _wornBy : null;
            var filter = ObjectsFilter;
            int limit = ObjectsLimit, pages = _objectsPages;   // (the limit first: another region starts the pages again)
            // scripted things' names asked again (F5 all of them, else those over 5 s old): a script renaming its
            // object reaches only those who have it selected, so a list holding names for minutes missed renames
            var page = worn ? WornPage(await WornAsync(), filter)
                : screens ? await MediaPageAsync(filter, asked || first)
                : one is { } by ? await _ops.NearbyAsync(512, limit, filter, scan: filter != null, wornBy: by.Id)   // (one person's: wherever they are)
                : await _ops.NearbyAsync(_set.ObjectsRange, limit, filter, renew: filter != null ? null : asked ? 0 : 5, scan: filter != null, others: others);
            // one person's things by name (all at their distance); what a friend pointed at among things nearby
            var things = one != null ? page.Things.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList() : await WithPointedAsync(page.Things);
            if (_objectsAToZ && !worn) things = things.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            // nothing nearby by those words, but something she wears has them: the list shows nearby things only, and a
            // HUD looked for there was missing until she found Show (the blind tester)
            var wornHint = "";
            if (filter != null && !worn && !screens && one == null && things.Count == 0 && WornPage(await WornAsync(), filter).Things.Count is var n and > 0)
                wornHint = (n == 1 ? " One thing you wear has it" : $" {n} things you wear have it") + ": Alt+Shift+7 shows what you wear.";
            await ListDelay(_objects);
            // what it was asked for changed while it looked (Show, whose things, the filter, More's pages): it's left to
            // the refresh that change brings (a filter still being typed, to its timer's). Filled anyway, the blind
            // tester's list held her worn things under Show's things nearby, her own ten counted as "10 objects."
            // (19:49:18); she went into it and opened her bag's actions, and the refresh for nearby then put
            // the 200 nearest in their place, the focus on the first, a pose ball, which Take off then acted on
            bool shown = worn == ShowingWorn && others == ShowingOthers && screens == ShowingMedia && one?.Id == (ShowingOne ? _wornBy?.Id : null) && pages == _objectsPages;
            if (!shown || filter != ObjectsFilter)
            {
                if (!shown || !_objectsFilterTimer.Enabled) ObjectsAgain(asked, behind);
            }
            else if (!(behind && _objects.Focused && _objects.Items.Count > 0 && !OnlyEmptyLine(_objects)))
            {
                var items = things.Select(t => (Text: ObjectLine(t), t.Key, Tag: (object)t)).ToList();
                if (screens && filter == null && ParcelMediaLine is { } parcelMedia) items.Insert(0, (parcelMedia, ParcelMediaRow, null!));
                if (page.More > 0) items.Add(($"More: {page.More} further on. Enter lists the next {Math.Min(page.More, ObjectsPage)}.", MoreRow, null!));
                Fill(_objects, items, ObjectsEmpty(filter) + wornHint);
                LandAfterMore();
                if (_objectsAgain == null) _ = LandOnPointedAsync();   // (Control+Shift+P; a refresh still to come has the list as asked)
                _objects.AccessibleName = ObjectsName;
                if (asked && !(screens && things.Count == 0 && items.Count > 0)) Reader?.Answer(ObjectsCount(things, page, filter) + wornHint, keep: false);
                // the parts below follow the object selected, unless the person is in them
                // (or the same one renamed: "Parts of" its new name)
                if (_objects.FocusedItem?.Tag is PersonOps.Thing sel && (sel.Id != _partsOf || _parts.AccessibleName != $"Parts of {sel.Name}")
                    && !_parts.Focused && !_faces.Focused) _ = RefreshPartsAsync(sel);
                else if ((things.Count == 0 || _objects.FocusedItem?.Name == ParcelMediaRow) && !_parts.Focused && !_faces.Focused) { _partsOf = UUID.Zero; Fill(_parts, new(), "No object selected."); Fill(_faces, new(), "No part selected."); }
            }
        }
        finally
        {
            _objectsBusy = false;
            if (first) Looking(_objects, ObjectsName, false);
        }
        if (_objectsAgain is { } again)
        {
            _objectsAgain = null;
            await RefreshObjectsAsync(again, _objectsAgainBehind);
        }
    }

    /// <summary>A refresh again once the one under way ends: said if any of those asking asked, kept behind her (not
    /// filled in the list she's in) only if all of them were.</summary>
    void ObjectsAgain(bool asked, bool behind)
    {
        _objectsAgainBehind = _objectsAgain == null ? behind : _objectsAgainBehind && behind;
        _objectsAgain = asked || _objectsAgain == true;
    }

    bool _objectsAgainBehind;

    /// <summary>The list's items replaced, the one the person was on still focused (by key), or a line saying it's empty.
    /// <paramref name="under"/>: in under her, on the empty line in the list she's in, with no item made the focused one,
    /// so nothing's read until she moves (Down reaches the first): focusing one in the list she's in would read it.</summary>
    static void Fill(ListView list, List<(string Text, string Key, object Tag)> items, string empty, bool under = false)
    {
        // the same words as shown: only what the actions use is renewed (where people are), so a list beside the one
        // the person is in (the chat area's, while they type) isn't emptied and refilled every few seconds for nothing
        if (!list.Focused && items.Count > 0 && list.Items.Count == items.Count
            && items.Select((it, i) => list.Items[i].Name == it.Key && list.Items[i].Text == it.Text).All(x => x))
        {
            for (int i = 0; i < items.Count; i++) list.Items[i].Tag = items[i].Tag;
            // (left with none focused by people coming in under her, and she left without moving: the nearest, for her return)
            if (list.FocusedItem == null) { list.Items[0].Selected = true; ReaderList.MakeCurrent(list.Items[0]); }
            return;
        }
        // still empty: the line saying so left as it is (made again in the list she's in, it would be read again)
        if (items.Count == 0 && OnlyEmptyLine(list) && list.Items[0].Text == empty) return;
        var focusedKey = list.FocusedItem?.Name;
        list.BeginUpdate();
        try
        {
            UiaRelease.Clear(list);
            if (items.Count == 0) list.Items.Add(new ListViewItem(empty) { Name = "" });
            foreach (var (text, key, tag) in items) list.Items.Add(new ListViewItem(text) { Name = key, Tag = tag });
            if (under && items.Count > 0) return;
            var keep = (focusedKey != null ? list.Items[focusedKey] : null) ?? list.Items[0];
            keep.Selected = true;
            ReaderList.MakeCurrent(keep);   // announced only in the list the person is in
        }
        finally { list.EndUpdate(); }
    }
}
