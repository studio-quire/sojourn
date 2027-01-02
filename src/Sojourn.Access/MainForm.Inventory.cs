using System.Text.RegularExpressions;
using System.Globalization;
using System.Text.Json.Nodes;
using LibreMetaverse;
using Sojourn.Core;
using Sojourn.Core.Access;
using Sojourn.Core.Agents;
using Microsoft.Extensions.Logging;

namespace Sojourn.Access;

/// <summary>
/// Inventory (Alt+4): a tree of folders and items, each item's name with its type and whether it's worn ("Red Dress,
/// skirt, worn"; "Hair, object, worn on Skull"), a search box and a Show choice (everything, worn, recent) that list
/// what matches flat, with where each lives. Space marks items (in the item's own words: "..., marked"), and what's
/// marked is what the actions take, on one of them; on anything else, that one alone. Enter does the obvious thing (wears, opens a
/// notecard or script in an edit control, teleports by a landmark); the Applications key lists every action: wear, add,
/// take off, replace or add to the outfit, rez on the ground or where the person says, unbox, give (confirmed), cut,
/// copy, paste, rename, new folder or notecard, details, delete (confirmed). Control+X, C, V, Delete and F2 work on the
/// tree too.
///
/// A second pane (a blind tester's second inventory window: for moving many items between folders, her fishing catch):
/// Alt+Shift+4 opens it beside the first (Alt+4 goes back to the first, the Applications key and the menu bar's View
/// too); each has its own tree, search, Show
/// and marks; Control+M moves what's marked (or selected) into the folder selected in the other pane, the Applications
/// key's "Copy to the other pane" copies, and cut and paste work across them; Control+W in the second pane closes it.
/// The trees don't change under the person: their actions refresh the folders they touched (in both panes), coming to the
/// inventory from elsewhere brings what's open up to date first, and F5 asks the grid for everything.
///
/// A search or Show's list walks the whole inventory, thousands of items in a real one (a fishing game's catch): the
/// walk runs off the window's thread, the newest asked cancelling the one before, so the window and the screen reader
/// never wait on it (docs/access-app.md > How it fits > Big inventories). Searches leave the Trash out; Show: Trash lists
/// what's in it.
/// </summary>
public sealed partial class MainForm
{
    TabPage _inventoryPage = null!;
    InvPane _pane1 = null!, _pane2 = null!;
    /// <summary>The pane the person is in, or was in last.</summary>
    InvPane _pane = null!;
    TableLayoutPanel _invLayout = null!;
    ContextMenuStrip _invMenu = null!;
    readonly List<UUID> _invClip = new();
    bool _invClipCut;

    /// <summary>One pane of the inventory: its tree, search and Show, and what's marked, open and shown there.</summary>
    sealed class InvPane
    {
        public required string Title;   // "" for the first, "second pane" for the second
        public required TreeView Tree;
        public required TextBox Search;
        public required ComboBox Show;
        /// <summary>What Search's words are looked for in (the official viewer's Search by): the name, the creator, the description.</summary>
        public required ComboBox By;
        public required TableLayoutPanel Panel;
        public readonly System.Windows.Forms.Timer SearchTimer = new() { Interval = 450 };
        // what Space marked (by id): said in the item's own words ("..., marked"), not as a check box, which a screen
        // reader reads on every item ("check box, not checked") and the guided test took for worn or not
        public readonly HashSet<string> Marked = new();
        public readonly HashSet<string> Open = new();   // the folders the person has open, kept open when the tree is filled again
        public string Mode = "";   // "" the tree; else what the flat list shows: "search", "worn", "recent", "trash", "favorites"
        public CancellationTokenSource? Finding;   // the flat list being found off the window's thread, if one is
        public readonly Dictionary<UUID, object> Fills = new();   // big folders still going in, by folder (FillRest)
        public string? Keep;   // during a fill: the node that stays selected
        public (HashSet<UUID> Ids, Dictionary<UUID, string> Points)? WornShown;
        public bool ShownOnce;
        public bool Contains(Control? c) => c != null && (c == Tree || c == Search || c == Show || c == By);
    }

    IEnumerable<InvPane> Panes => _secondOpen ? new[] { _pane1, _pane2 } : new[] { _pane1 };
    InvPane Other(InvPane p) => p == _pane1 ? _pane2 : _pane1;
    // (not the panel's Visible: that's false whenever the inventory's page isn't the one showing)
    bool _secondOpen;
    bool SecondOpen => _secondOpen;

    long _wornAt;

    LibreMetaverse.Inventory? Store => _ops?.Client?.Inventory.Store;

    void BuildInventory()
    {
        _inventoryPage = new TabPage("Inventory") { Name = "inventoryPage", AccessibleName = "Inventory" };
        _invMenu = new ContextMenuStrip { Name = "inventoryMenu", AccessibleName = "Actions" };
        _pane1 = MakePane("", "inventory", "Inventory");
        _pane2 = MakePane("second pane", "inventory2", "Inventory, second pane");
        _pane2.Panel.Visible = false;
        _pane = _pane1;
        // (the assistant can change the order too, from another thread)
        _set.InventorySortChanged += () => { if (IsHandleCreated) BeginInvoke(() => Resort(said: false)); };

        _invLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        _invLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _invLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 0));
        _invLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _invLayout.Controls.Add(_pane1.Panel, 0, 0);
        _invLayout.Controls.Add(_pane2.Panel, 1, 0);
        _pane1.Panel.TabIndex = 0; _pane2.Panel.TabIndex = 1;
        _inventoryPage.Controls.Add(_invLayout);
    }

    InvPane MakePane(string title, string name, string accessibleName)
    {
        var tree = new ReaderTree
        {
            Name = name, AccessibleName = accessibleName, Dock = DockStyle.Fill, HideSelection = false,
            ShowRootLines = true, PathSeparator = "/",
        };
        var search = new LineBox { Name = name == "inventory" ? "inventorySearch" : name + "Search", AccessibleName = title == "" ? "Search inventory" : "Search the second pane", Dock = DockStyle.Fill };
        var show = new ComboBox { Name = name == "inventory" ? "inventoryShow" : name + "Show", AccessibleName = title == "" ? "Show" : "Show, second pane", DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
        show.Items.AddRange(new object[] { "Everything", "Worn", "Recent", "Trash", "Favorites", "Gestures" });
        show.SelectedIndex = 0;
        // (after Show in the Tab order, so Tab from Search still reaches Show as it always has)
        var by = new ComboBox { Name = name == "inventory" ? "inventoryBy" : name + "By", AccessibleName = title == "" ? "Search by" : "Search by, second pane", DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
        by.Items.AddRange(SearchBy);
        by.SelectedIndex = 0;
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 6, RowCount = 2, Margin = Padding.Empty };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        // the mnemonics only on the first pane's labels (Alt+S and Alt+O there, Alt+H being Help's; the second's are reached by Tab)
        t.Controls.Add(new Label { Text = title == "" ? "&Search" : "Search", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        t.Controls.Add(search, 1, 0);
        t.Controls.Add(new Label { Text = title == "" ? "Sh&ow" : "Show", AutoSize = true, Anchor = AnchorStyles.Left }, 2, 0);
        t.Controls.Add(show, 3, 0);
        // (no mnemonic: Alt+B is the Build menu's, Alt+Y nobody's but too far from its words to find)
        t.Controls.Add(new Label { Text = "Search by", AutoSize = true, Anchor = AnchorStyles.Left }, 4, 0);
        t.Controls.Add(by, 5, 0);
        t.Controls.Add(tree, 0, 1);
        t.SetColumnSpan(tree, 6);
        tree.TabIndex = 0; search.TabIndex = 1; show.TabIndex = 2; by.TabIndex = 3;
        var p = new InvPane { Title = title, Tree = tree, Search = search, Show = show, By = by, Panel = t };

        // the menu by the Applications key, Shift+F10 or a right click, built for what's chosen then (not the control's
        // ContextMenuStrip: a menu shown for its own key would open again on the key's release)
        tree.MouseUp += (_, e) =>
        {
            if (e.Button != MouseButtons.Right) return;
            if (tree.GetNodeAt(e.Location) is { } at) tree.SelectedNode = at;
            ShowInventoryMenu(p);
        };
        tree.BeforeExpand += (_, e) => { if (e.Node != null && e.Node.Tag is InventoryFolder f && !Filled(e.Node)) FillFolder(p, e.Node, f.UUID, null, opening: true); };
        tree.AfterExpand += (_, e) => { if (p.Mode == "" && e.Node?.Tag is InventoryFolder) p.Open.Add(e.Node.Name); };
        tree.AfterCollapse += (_, e) => { if (p.Mode == "" && e.Node?.Tag is InventoryFolder) p.Open.Remove(e.Node.Name); };
        tree.KeyDown += (_, e) => InventoryKey(p, e);
        foreach (Control c in new Control[] { tree, search, show, by }) c.Enter += (_, _) => _pane = p;
        search.TextChanged += (_, _) => { p.SearchTimer.Stop(); p.SearchTimer.Start(); };
        p.SearchTimer.Tick += (_, _) => { p.SearchTimer.Stop(); ShowInventory(p, said: true); };
        search.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.Handled = e.SuppressKeyPress = true; p.SearchTimer.Stop(); ShowInventory(p, said: true, focus: true); }
            else if (e.KeyCode == Keys.Escape) { e.Handled = e.SuppressKeyPress = true; search.Clear(); p.SearchTimer.Stop(); ShowInventory(p, said: false, focus: true); }
        };
        show.SelectedIndexChanged += (_, _) => ShowInventory(p, said: show.Focused);
        // a search shown again by what it's looked for in; with no words, nothing to do
        by.SelectedIndexChanged += (_, _) => { if (search.Text.Trim().Length > 0) ShowInventory(p, said: by.Focused); };
        // Control+F from Show goes to Search, as from the tree; and its character never reaches the list, whose
        // first-letter search took it as F and picked Favorites (the inventory test's search after Show: Worn)
        foreach (var box in new[] { show, by })
            box.KeyDown += (_, e) =>
            {
                if (e.KeyData != (Keys.Control | Keys.F)) return;
                e.Handled = e.SuppressKeyPress = true;
                search.Focus();
                search.SelectAll();
            };
        return p;
    }

    void InventoryShown()
    {
        if (_pane1.ShownOnce)
        {
            // what came while she was elsewhere (something taken, bought, given to her), put in before she's in the tree
            if (Store?.RootFolder is { } top)
                foreach (var p in Panes)
                    if (p.ShownOnce && p.Mode == "" && p.Finding == null) FillFolder(p, null, top.UUID);
            return;
        }
        // not loaded yet (just arrived on a busy grid): a line saying so is there to land on, never an empty tree
        if (Store?.RootFolder == null) { if (_pane1.Tree.Nodes.Count == 0) ShowInventory(_pane1, said: false); return; }
        _pane1.ShownOnce = true;
        ShowInventory(_pane1, said: false);
    }

    /// <summary>Alt+Shift+4 (the inventory's page showing): to the second pane, opening it the first time (at the top,
    /// or where it was left).</summary>
    void OpenSecondPane()
    {
        _pane = _pane2;
        if (SecondOpen) { _pane2.Tree.Focus(); return; }
        _secondOpen = true;
        _pane2.Panel.Visible = true;
        _invLayout.ColumnStyles[0].Width = 50;
        _invLayout.ColumnStyles[1].Width = 50;
        if (!_pane2.ShownOnce) { _pane2.ShownOnce = true; ShowInventory(_pane2, said: false); }
        _pane2.Tree.Focus();
        Reader?.Answer("Second pane. Alt+4 goes to the first, Alt+Shift+4 back here, Control+M moves what's marked into the folder selected in the other, Control+W closes this one.", keep: false);
    }

    void CloseSecondPane()
    {
        _secondOpen = false;
        _pane2.Panel.Visible = false;
        _invLayout.ColumnStyles[0].Width = 100;
        _invLayout.ColumnStyles[1].Width = 0;
        _pane = _pane1;
        _pane1.Tree.Focus();
        Reader?.Answer("Second pane closed.", keep: false);
    }

    bool InInventory => _areas.SelectedTab == _inventoryPage && (_pane1.Contains(ActiveControl) || _pane2.Contains(ActiveControl));

    // --- what's shown ---------------------------------------------------------------------------------------------------

    static bool Filled(TreeNode n) => !(n.Nodes.Count == 1 && n.Nodes[0].Tag == null);

    static TreeNode Placeholder() => new("Loading") { Name = "" };

    /// <summary>The tree, or the flat list for a search or the Show choice; said: how many, when the person asked;
    /// focus: the tree takes the focus once it shows them (Enter and Escape in Search). A flat list is found off the
    /// window's thread (FindFlat), cancelling the one asked before; one found within a tenth of a second shows at once,
    /// as it always did, and a slower one says "Searching." at half a second (when the person asked) and shows when
    /// it's found, the focus going to the tree then if it's still in Search.</summary>
    void ShowInventory(InvPane p, bool said, bool focus = false)
    {
        p.Finding?.Cancel();
        p.Finding = null;
        var tree = p.Tree;
        if (Store is not { RootFolder: { } root } store || _ops.Client is not { } client)
        {
            p.Fills.Clear();
            UiaRelease.Clear(tree.Nodes);
            tree.SelectedNode = tree.Nodes.Add("Inventory not loaded yet. F5 to look again.");
            if (focus) tree.Focus();
            return;
        }
        var words = Typed.Name(p.Search.Text);
        var show = p.Show.SelectedIndex;
        var mode = words.Length > 0 ? "search" : show == 1 ? "worn" : show == 2 ? "recent" : show == 3 ? "trash" : show == ShowFavorites ? "favorites" : show == ShowOnlyGestures ? "gestures" : "";
        if (show == ShowFavorites && FavoritesNotReady(p, said, focus)) return;
        if (mode == "")
        {
            p.Mode = "";
            FillFolder(p, null, root.UUID);
            if (focus) tree.Focus();
            return;
        }
        var names = Host!.Session.Names;
        var ask = new FlatAsk(store, root.UUID, client.Inventory.FindFolderForType(FolderType.Trash), mode, words, show, Worn(), Meta.IsFavorite,
            p.By.SelectedIndex, _set.InventoryByDate, names, (ids, ct) => ResolveCreatorsAsync(client, names, ids, ct));
        var cts = p.Finding = new CancellationTokenSource();
        var find = Task.Run(() => FindFlatAsync(ask, cts.Token), cts.Token);
        try { find.Wait(100); }
        catch (AggregateException) { }   // (cancelled or failed: ShowFlat and ShowFlatLater see which)
        if (find.IsCompleted) ShowFlat(p, cts, find, said, focus);
        else ShowFlatLater(p, cts, find, said, focus);
    }

    /// <summary>A flat list still being found: "Searching." at half a second if the person asked, then the list.
    /// (async void: a failure reaches the window's handler, logged and said, as one on the window's thread does.)</summary>
    async void ShowFlatLater(InvPane p, CancellationTokenSource cts, Task<Flat> find, bool said, bool focus)
    {
        if (said && await Task.WhenAny(find, Task.Delay(400)) != find && p.Finding == cts) Reader?.Answer("Searching.", keep: false);
        try { await find; }
        catch (OperationCanceledException) { return; }
        // the focus follows only if it's still where Enter was pressed (the person may have gone on elsewhere)
        ShowFlat(p, cts, find, said, focus && ActiveControl == p.Search);
    }

    /// <summary>A flat list found, shown, unless a newer one was asked for meanwhile or it's another login's.</summary>
    void ShowFlat(InvPane p, CancellationTokenSource cts, Task<Flat> find, bool said, bool focus)
    {
        if (p.Finding != cts || find.IsCanceled) return;
        p.Finding = null;
        var (ask, ordered, inTrash, seen, walkMs) = find.Result;   // (a failure throws here, on the window's thread)
        if (Store != ask.Store) return;
        var tree = p.Tree;
        var worn = ask.Worn;
        var words = ask.Words;
        bool trashOnly = ask.Show == 3;
        p.Mode = ask.Mode;
        var keep = tree.SelectedNode?.Name;
        p.WornShown = worn;
        // what a search left out in the Trash is counted, and Show: Trash lists it
        var trashed = inTrash > 0 ? $"{inTrash} in the Trash (Show: Trash lists {(inTrash == 1 ? "it" : "them")})" : "";
        var shown = System.Diagnostics.Stopwatch.StartNew();
        long clearMs = 0, addMs = 0;
        int had = 0;
        p.Fills.Clear();   // (a big folder still going in has left the tree)
        tree.BeginUpdate();
        try
        {
            had = tree.GetNodeCount(true);
            UiaRelease.Clear(tree.Nodes);
            clearMs = shown.ElapsedMilliseconds;
            foreach (var (n, path) in ordered)
                tree.Nodes.Add(MakeNode(p, n, worn, path.Length > 0 ? path : "My Inventory"));
            addMs = shown.ElapsedMilliseconds - clearMs;
            var nothing = "Nothing " + ask.By switch { ByCreator => $"made by {words}", ByDescription => $"with {words} in its description", _ => $"called {words}" };
            if (ordered.Count == 0)
                tree.Nodes.Add(new TreeNode(p.Mode switch
                {
                    "search" when trashOnly => $"{nothing} in the Trash.",
                    "search" => trashed.Length > 0 ? $"{nothing}, but {trashed}." : $"{nothing}.",
                    "worn" => "Nothing worn.",
                    "trash" => "The Trash is empty.",
                    "favorites" => "No favorites yet. Control+Shift+F on an item or folder adds it.",
                    "gestures" => "No gestures in your inventory.",
                    _ => "No items in your inventory yet.",
                }));
            tree.SelectedNode = (keep != null ? tree.Nodes[keep] : null) ?? tree.Nodes[0];
        }
        finally { tree.EndUpdate(); }
        if (said)
        {
            var many = $"{ordered.Count}{(ordered.Count >= FlatLimit ? " or more" : "")}";
            Reader?.Answer(ordered.Count == 0 ? tree.Nodes[0].Text
                : p.Mode == "worn" ? $"{many} worn."
                : p.Mode == "favorites" ? $"{many} {(ordered.Count == 1 ? "favorite" : "favorites")}."
                : p.Mode == "gestures" ? $"{many} {(ordered.Count == 1 ? "gesture" : "gestures")}."
                : trashOnly ? $"{many} in the Trash."
                : p.Mode == "recent" ? (ordered.Count >= FlatLimit ? $"The newest {FlatLimit}, the newest first." : $"{ordered.Count} items, the newest first.")
                : trashed.Length > 0 ? $"{many} found, and {trashed}." : $"{many} found.", keep: false);
        }
        if (focus) tree.Focus();
        // (how long each part took, for a tester's log: the walk off the window's thread, the list on it; on the blind tester's
        // PC a list of 3 to 20 took 0.3-1.3 s to show where ours take 20-50 ms, so how long the old nodes took to
        // go, the new ones to go in, and the rest, selecting and the focus among it)
        _ops.Session.Log.LogInformation("inventory {Mode}: {Seen} looked at, {Found} listed, {InTrash} in the Trash; walked in {Walk} ms, shown in {Shown} ms ({Had} nodes cleared in {Clear} ms, added in {Add} ms, the rest {Rest} ms)",
            p.Mode, seen, ordered.Count, inTrash, walkMs, shown.ElapsedMilliseconds, had, clearMs, addMs, shown.ElapsedMilliseconds - clearMs - addMs);
    }

    const int FlatLimit = 500;

    /// <summary>What a flat list asks for, with what's read on the window's thread for it (the Trash's id, what's worn,
    /// what the words are looked for in, the order), and how creators' names are known and asked for.</summary>
    sealed record FlatAsk(LibreMetaverse.Inventory Store, UUID Root, UUID Trash, string Mode, string Words, int Show,
        (HashSet<UUID> Ids, Dictionary<UUID, string> Points) Worn, Func<UUID, bool> Favorite, int By, bool ByDate,
        Sojourn.Core.World.NameCache Names, Func<List<UUID>, CancellationToken, Task> Resolve);

    /// <summary>Search by's choices, the official viewer's words.</summary>
    static readonly object[] SearchBy = { "Name", "Creator", "Description" };
    const int ByCreator = 1, ByDescription = 2;

    /// <summary>A search by creator: the names of the creators not known yet asked for first (a full inventory has
    /// hundreds of makers), then the list found. Any thread.</summary>
    static async Task<Flat> FindFlatAsync(FlatAsk a, CancellationToken ct)
    {
        if (a.Mode != "search" || a.By != ByCreator) return FindFlat(a, ct);
        var took = System.Diagnostics.Stopwatch.StartNew();
        var unknown = new HashSet<UUID>();
        Walk(a.Store, a.Root, "", UUID.Zero, ct, (n, _) =>
        {
            if (n is InventoryItem it && CreatorOf(Target(a.Store, it)) is var cr && cr != UUID.Zero && !a.Names.Has(cr)) unknown.Add(cr);
            return true;
        });
        if (unknown.Count > 0) await a.Resolve(unknown.ToList(), ct);
        return FindFlat(a, ct) with { Ms = took.ElapsedMilliseconds };
    }

    /// <summary>Creators' names asked of the grid, 80 at a time, four requests at once, each waiting at most 5 s: a name
    /// that doesn't come in that time just doesn't match.</summary>
    static async Task ResolveCreatorsAsync(GridClient c, Sojourn.Core.World.NameCache names, List<UUID> ids, CancellationToken ct)
    {
        var parts = ids.Chunk(80).ToList();
        for (int i = 0; i < parts.Count; i += 4)
        {
            ct.ThrowIfCancellationRequested();
            await Task.WhenAll(parts.Skip(i).Take(4).Select(part => names.ResolveAsync(c, part, TimeSpan.FromSeconds(5), ct)));
        }
    }

    /// <summary>A flat list found: its nodes in order, with the folder each is in, how many matches the Trash has, how
    /// many nodes were looked at and how long it took.</summary>
    sealed record Flat(FlatAsk Ask, List<(InventoryBase Node, string Path)> Found, int InTrash, int Seen, long Ms);

    /// <summary>A flat list's walk, off the window's thread. It reads the store as Sojourn.Core's own walks do: GetContents
    /// hands out a copy of a folder's contents taken under that folder's lock, and lookups are LibreMetaverse's concurrent
    /// dictionary; nothing of the window's is touched. A search leaves the Trash out, counting its matches; Show: Trash
    /// walks only the Trash. At most 500, as before.</summary>
    static Flat FindFlat(FlatAsk a, CancellationToken ct)
    {
        var took = System.Diagnostics.Stopwatch.StartNew();
        var store = a.Store;
        int seen = 0;
        // (any form of their name: as written, in plain letters, the username)
        bool MadeBy(UUID id) => id != UUID.Zero && a.Names.Forms(id).Any(f => f.Contains(a.Words, StringComparison.OrdinalIgnoreCase));
        bool Words(InventoryBase n) => a.By switch
        {
            ByCreator => n is InventoryItem ci && MadeBy(CreatorOf(Target(store, ci))),
            ByDescription => n is InventoryItem di && (Target(store, di).Description ?? "").Contains(a.Words, StringComparison.OrdinalIgnoreCase),
            // (a calling card by its person's name too: a viewer's own card is often still called "(Loading...)")
            _ => n.Name.Contains(a.Words, StringComparison.OrdinalIgnoreCase)
                 || n is InventoryItem { AssetType: AssetType.CallingCard } card && CardKey(card) is var k && k != UUID.Zero && MadeBy(k),
        };
        bool Hit(InventoryBase n) => a.Mode switch
        {
            "search" => Words(n)
                        && (a.Show != 1 || n is InventoryItem wi && a.Worn.Ids.Contains(Target(store, wi).UUID))
                        && (a.Show != 2 || n is InventoryItem)
                        && (a.Show != ShowFavorites || n is not InventoryItem { AssetType: AssetType.Link or AssetType.LinkFolder } && a.Favorite(n.UUID))
                        && (a.Show != ShowOnlyGestures || n is InventoryItem { AssetType: AssetType.Gesture }),
            "gestures" => n is InventoryItem { AssetType: AssetType.Gesture },
            "worn" => n is InventoryItem it && it.AssetType is not (AssetType.Link or AssetType.LinkFolder) && a.Worn.Ids.Contains(it.UUID),
            "trash" => true,
            // Show: Recent, everything newest first (it was only the last day's: too short to find last week's purchase)
            _ => n is InventoryItem,
        };
        bool trashOnly = a.Show == 3;
        var found = new List<(InventoryBase Node, string Path)>();
        if (trashOnly && a.Trash == UUID.Zero) return new(a, found, 0, 0, 0);
        if (a.Mode == "favorites")
        {
            WalkFavorites(store, a.Root, "", a.Trash, a.Favorite, found, ref seen, ct);
            return new(a, found.OrderBy(f => f.Node is InventoryFolder ? 0 : 1).ThenBy(f => f.Node.Name, StringComparer.OrdinalIgnoreCase).ToList(), 0, seen, took.ElapsedMilliseconds);
        }
        var trashName = store.TryGetValue<InventoryFolder>(a.Trash, out var tf) ? tf.Name : "Trash";
        // Recent, or a search in it: the newest can be anywhere, so all of them, then the newest kept
        bool all = a.Mode == "recent" || a.Mode == "search" && a.Show == 2;
        Walk(store, trashOnly ? a.Trash : a.Root, trashOnly ? trashName : "", trashOnly ? UUID.Zero : a.Trash, ct, (n, path) =>
        {
            seen++;
            if (Hit(n)) found.Add((n, path));
            return all || found.Count < FlatLimit;
        });
        int inTrash = 0;
        if (a.Mode == "search" && !trashOnly && a.Trash != UUID.Zero)
            Walk(store, a.Trash, trashName, UUID.Zero, ct, (n, _) => { seen++; if (Hit(n)) inTrash++; return true; });
        var ordered = all
            ? found.OrderByDescending(f => ((InventoryItem)f.Node).CreationDate).Take(FlatLimit).ToList()
            : found.OrderBy(f => f.Node is InventoryFolder ? 0 : 1)
                .ThenByDescending(f => a.ByDate && f.Node is InventoryItem di ? di.CreationDate : DateTime.MinValue)
                .ThenBy(f => f.Node.Name, StringComparer.OrdinalIgnoreCase).ToList();
        return new(a, ordered, inTrash, seen, took.ElapsedMilliseconds);
    }

    static DateTime Utc(DateTime d) => d.Kind == DateTimeKind.Local ? d.ToUniversalTime() : DateTime.SpecifyKind(d, DateTimeKind.Utc);

    /// <summary>Every node under a folder, depth first, with the path of the folder it's in (the outfit's links and
    /// <paramref name="skip"/> not entered); false once told to stop. Any thread; throws when cancelled.</summary>
    static bool Walk(LibreMetaverse.Inventory store, UUID folder, string path, UUID skip, CancellationToken ct, Func<InventoryBase, string, bool> each)
    {
        ct.ThrowIfCancellationRequested();
        List<InventoryBase> contents;
        try { contents = store.GetContents(folder); }
        catch (InventoryException) { return true; }   // (gone meanwhile)
        foreach (var n in contents)
        {
            if (!each(n, path)) return false;
            if (n is InventoryFolder f && f.PreferredType != FolderType.CurrentOutfit && f.UUID != skip
                && !Walk(store, f.UUID, path.Length > 0 ? $"{path}/{f.Name}" : f.Name, skip, ct, each))
                return false;
        }
        return true;
    }

    /// <summary>A folder's contents as nodes (folder null: the top of the tree), folders first then items, by name; the
    /// nodes that were open, marked and selected stay so. Shown already (a refresh after an action, F5), they're brought
    /// up to date in place (Reconcile): emptying a tree view costs as much as filling it, 200 ms for a folder of 4,500
    /// (a fishing game's catch), so only what changed goes or comes. Shown the first time, a folder of thousands goes in
    /// a part at a time: the first 500 (and as far as the one that stays selected) at once, the rest in parts of 500
    /// between the person's keys (FillRest); the whole folder at once held the window's thread 200 ms, nearly all of it
    /// the tree view's own inserting.</summary>
    void FillFolder(InvPane p, TreeNode? node, UUID folder) => FillFolder(p, node, folder, null);

    /// <param name="opening">She's opening it now: a folder whose contents hadn't come from the grid yet opens once they
    /// do, if she's still on it (Windows doesn't open a node with nothing under it).</param>
    void FillFolder(InvPane p, TreeNode? node, UUID folder, (HashSet<UUID> Ids, Dictionary<UUID, string> Points)? wornNow, bool opening = false)
    {
        if (Store is not { } store) return;
        var tree = p.Tree;
        var nodes = node?.Nodes ?? tree.Nodes;
        List<InventoryBase> kids;
        try { kids = InTreeOrder(store.GetContents(folder)); }
        catch (InventoryException) { kids = new(); }   // (gone meanwhile)
        if (kids.Count == 0 && node != null)
            _ = _ops.Session.Inventory.EnsureLoadedAsync(folder, CancellationToken.None).ContinueWith(_ =>
            {
                if (IsDisposed) return;
                BeginInvoke(() =>
                {
                    if (node.TreeView == null || Store != store || !store.Contains(folder)) return;
                    if (store.GetContents(folder).Count == 0) { if (!Filled(node)) UiaRelease.Clear(node.Nodes); return; }
                    FillFolder(p, node, folder);
                    if (opening && !node.IsExpanded && tree.SelectedNode == node) node.Expand();
                });
            });
        var worn = wornNow ?? Worn();
        p.WornShown = worn;
        if (ShowsTree(nodes))
        {
            Reconcile(p, node, folder, nodes, kids, worn);
            return;
        }
        var selected = tree.SelectedNode?.Name;
        // (the outermost fill's selection: a folder opened inside it, as open folders are, keeps that one among its first part)
        bool outer = p.Keep == null;
        if (outer) p.Keep = selected ?? "";
        try
        {
            var made = kids.Select(k => MakeNode(p, k, worn, null)).ToArray();
            var keep = p.Keep;
            int now = made.Length <= FillPart ? made.Length : Math.Max(FillPart, Array.FindIndex(made, n => n.Name == keep) + 1);
            var fill = p.Fills[folder] = new object();
            tree.BeginUpdate();
            try
            {
                UiaRelease.Clear(nodes);
                nodes.AddRange(made[..now]);
                // (opening one fills it, and it opens its own open folders in turn)
                OpenAgain(p, made[..now]);
                if (node == null && nodes.Count == 0) nodes.Add(new TreeNode("Inventory is empty, or not loaded yet. F5 to look again."));
                // (a line with no item, as a search's count, has no name, and Find refuses an empty one)
                var again = !string.IsNullOrEmpty(selected) ? tree.Nodes.Find(selected, true).FirstOrDefault() : null;
                if (again != null) tree.SelectedNode = again;
                else if (tree.SelectedNode == null && tree.Nodes.Count > 0) tree.SelectedNode = tree.Nodes[0];
            }
            finally { tree.EndUpdate(); }
            if (now < made.Length) AfterInput(() => FillRest(p, node, folder, made, now, fill));
            else p.Fills.Remove(folder);
        }
        finally { if (outer) p.Keep = null; }
    }

    /// <summary>Whether these nodes are a folder's contents as the tree shows them (not a flat list's, a line saying
    /// there's nothing, or a folder's placeholder).</summary>
    static bool ShowsTree(TreeNodeCollection nodes)
    {
        if (nodes.Count == 0) return false;
        foreach (TreeNode n in nodes)
            if (n is not InvNode { Path: null }) return false;
        return true;
    }

    /// <summary>A folder shown already, brought up to date: nodes no longer in it removed, new ones put in their place,
    /// moved ones (renamed) moved, every node's words and item renewed, and its folders that were filled brought up to
    /// date the same way. What's open stays open; what's selected stays selected, or if it went, the folder itself
    /// (the top of the tree, for the top) takes the selection.</summary>
    void Reconcile(InvPane p, TreeNode? node, UUID folder, TreeNodeCollection nodes, List<InventoryBase> kids,
        (HashSet<UUID> Ids, Dictionary<UUID, string> Points) worn)
    {
        var tree = p.Tree;
        p.Fills.Remove(folder);   // (a big folder still going in: the rest goes in now, below)
        var want = kids.Select(k => k.UUID.ToString()).ToHashSet();
        var selected = tree.SelectedNode;
        bool lost = false;
        tree.BeginUpdate();
        try
        {
            for (int i = nodes.Count - 1; i >= 0; i--)
            {
                if (want.Contains(nodes[i].Name)) continue;
                for (var up = selected; up != null && !lost; up = up.Parent) lost = up == nodes[i];
                nodes.RemoveAt(i);
            }
            var have = new Dictionary<string, InvNode>();
            foreach (InvNode n in nodes) have[n.Name] = n;
            for (int i = 0; i < kids.Count; i++)
            {
                var k = kids[i];
                if (have.TryGetValue(k.UUID.ToString(), out var tn))
                {
                    if (!ReferenceEquals(nodes[i], tn))
                    {
                        bool wasSelected = selected == tn;
                        nodes.Remove(tn);
                        nodes.Insert(i, tn);
                        if (wasSelected) tree.SelectedNode = tn;
                    }
                    tn.Item = k;
                    tn.Tag = k;
                    if (Label(p, tn, worn) is var text && tn.Text != text) tn.Text = text;
                    if (k is InventoryFolder && Filled(tn)) FillFolder(p, tn, k.UUID, worn);
                }
                else
                {
                    var made = MakeNode(p, k, worn, null);
                    nodes.Insert(i, made);
                    if (p.Open.Contains(made.Name)) made.Expand();
                }
            }
            if (node == null && nodes.Count == 0) nodes.Add(new TreeNode("Inventory is empty, or not loaded yet. F5 to look again."));
            if (lost || tree.SelectedNode == null) tree.SelectedNode = node ?? (tree.Nodes.Count > 0 ? tree.Nodes[0] : null);
        }
        finally { tree.EndUpdate(); }
    }

    const int FillPart = 500;

    /// <summary>The rest of a big folder's nodes, a part at a time, each after whatever input came meanwhile; stops when
    /// the folder was filled or brought up to date again since, or its node left the tree.</summary>
    void FillRest(InvPane p, TreeNode? node, UUID folder, TreeNode[] made, int from, object fill)
    {
        if (IsDisposed || !p.Fills.TryGetValue(folder, out var f) || f != fill || node is { TreeView: null }) return;
        var nodes = node?.Nodes ?? p.Tree.Nodes;
        int to = Math.Min(made.Length, from + FillPart);
        p.Tree.BeginUpdate();
        try
        {
            nodes.AddRange(made[from..to]);
            OpenAgain(p, made[from..to]);
        }
        finally { p.Tree.EndUpdate(); }
        if (to < made.Length) AfterInput(() => FillRest(p, node, folder, made, to, fill));
        else p.Fills.Remove(folder);
    }

    static void OpenAgain(InvPane p, TreeNode[] added)
    {
        foreach (var tn in added)
            if (p.Open.Contains(tn.Name)) tn.Expand();
    }

    /// <summary>Runs on the window's thread once the input waiting has been handled: a WinForms timer's tick comes after
    /// keys in Windows' order, where BeginInvoke's message would come before them.</summary>
    static void AfterInput(Action a)
    {
        var t = new System.Windows.Forms.Timer { Interval = 1 };
        t.Tick += (_, _) =>
        {
            t.Stop();
            t.Dispose();
            a();
        };
        t.Start();
    }

    static List<InventoryBase> Sorted(IEnumerable<InventoryBase> nodes) => nodes
        .OrderBy(n => n is InventoryFolder ? 0 : 1).ThenBy(n => n.Name, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>A folder's contents in the tree's order: folders first by name, then items by name, or newest first
    /// (access_inventory_sort; Radegast's Sort by date, which keeps folders by name).</summary>
    List<InventoryBase> InTreeOrder(IEnumerable<InventoryBase> nodes) => nodes
        .OrderBy(n => n is InventoryFolder ? 0 : 1)
        .ThenByDescending(n => _set.InventoryByDate && n is InventoryItem it ? it.CreationDate : DateTime.MinValue)
        .ThenBy(ShownName, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>An item's name as the lists show it: a calling card's person's where its description holds their key and
    /// their name is known (CardName), else its own.</summary>
    string ShownName(InventoryBase n) =>
        n is InventoryItem { AssetType: AssetType.CallingCard } card && CardKey(card) is var k && k != UUID.Zero
        && Host?.Session.Names is { } names && names.Has(k) ? names.Complete(k, card.Name) : n.Name;

    static IEnumerable<TreeNode> Descendants(TreeNodeCollection nodes)
    {
        foreach (TreeNode n in nodes)
        {
            yield return n;
            foreach (var d in Descendants(n.Nodes)) yield return d;
        }
    }

    /// <summary>An inventory node, with the folder it's in when it's in a flat list (for its words again later).</summary>
    sealed class InvNode(InventoryBase item, string? path) : TreeNode
    {
        public InventoryBase Item = item;   // (renewed when a refresh finds it again: LibreMetaverse may have replaced it)
        public readonly string? Path = path;
    }

    TreeNode MakeNode(InvPane p, InventoryBase n, (HashSet<UUID> Ids, Dictionary<UUID, string> Points) worn, string? path)
    {
        var tn = new InvNode(n, path) { Name = n.UUID.ToString(), Tag = n };
        tn.Text = Label(p, tn, worn);
        // (a folder opens onto its contents in a flat list too, as in the tree: only the favourites' did until 2026-12-26)
        if (n is InventoryFolder) tn.Nodes.Add(Placeholder());
        return tn;
    }

    /// <summary>"Red Dress, skirt, worn, favorite, in Clothing, marked".</summary>
    string Label(InvPane p, InvNode tn, (HashSet<UUID> Ids, Dictionary<UUID, string> Points) worn) =>
        Words(p, tn.Item, worn) + (SaysFavorite(p, tn) ? ", favorite" : "")
        + ((p.Mode == "recent" || p.Mode == "search" && p.Show.SelectedIndex == 2) && tn.Path != null && tn.Item is InventoryItem ri ? $", {Came(ri.CreationDate)}" : "")
        + (tn.Path != null ? $", in {tn.Path}" : "") + (p.Marked.Contains(tn.Name) ? ", marked" : "");

    /// <summary>When something came into the inventory, for Show: Recent: "today 14:05", "yesterday 09:12", "3 November",
    /// "3 November 2024".</summary>
    static string Came(DateTime when)
    {
        var d = Utc(when).ToLocalTime();
        var days = (DateTime.Today - d.Date).Days;
        return days == 0 ? $"today {d:HH:mm}" : days == 1 ? $"yesterday {d:HH:mm}"
            : d.ToString(d.Year == DateTime.Today.Year ? "d MMMM" : "d MMMM yyyy", CultureInfo.InvariantCulture);
    }

    /// <summary>Every node's words again where they changed (worn, marked), without rebuilding the tree: the place
    /// and what's open stay, and the screen reader hears the item it's on change.</summary>
    void Relabel(InvPane p, (HashSet<UUID> Ids, Dictionary<UUID, string> Points)? worn = null)
    {
        var w = worn ?? Worn();
        p.WornShown = w;
        foreach (var tn in Descendants(p.Tree.Nodes).OfType<InvNode>())
            if (Label(p, tn, w) is var text && tn.Text != text) tn.Text = text;
    }

    /// <summary>The slow tick, while the inventory shows: when what's worn changes (a wear or take-off landing, or the
    /// outfit changed some other way), the items' words follow.</summary>
    void WatchWorn()
    {
        if (_areas.SelectedTab != _inventoryPage || Environment.TickCount64 - _wornAt < 1000) return;
        _wornAt = Environment.TickCount64;
        var now = Worn();
        // the outfit's things not attached stop being "still arriving" once its first minute or two is over
        bool arrivingFlipped = _arrivingShown != OutfitArriving;
        _arrivingShown = OutfitArriving;
        foreach (var p in Panes)
        {
            if (p.WornShown is not { } shown) continue;
            if (!arrivingFlipped && now.Ids.SetEquals(shown.Ids) && now.Points.Count == shown.Points.Count && now.Points.All(x => shown.Points.TryGetValue(x.Key, out var v) && v == x.Value))
                continue;
            Relabel(p, now);
        }
    }

    /// <summary>"Red Dress, skirt, worn", "Hair, object, worn on Skull", "Dresses" (a folder), "Home, landmark, link".</summary>
    string Words(InvPane p, InventoryBase n, (HashSet<UUID> Ids, Dictionary<UUID, string> Points) worn)
    {
        if (n is InventoryFolder f) return p.Mode == "" ? FolderWords(f) : $"{FolderWords(f)}, folder";
        var it = (InventoryItem)n;
        var target = Target(it);
        var words = $"{(target.AssetType == AssetType.CallingCard ? CardName(target) : it.Name)}, {TypeWord(target)}";
        if (worn.Ids.Contains(target.UUID))
            words += worn.Points.TryGetValue(target.UUID, out var at) ? $", worn on {at}"
                // in the outfit (its link in Current Outfit) and not on the avatar yet: arriving, or not attached
                : target.AssetType == AssetType.Object ? $", {NotAttachedWords}" : ", worn";
        else if (target.AssetType == AssetType.Gesture && GestureActive(target))
            words += Sojourn.Core.Agents.GestureOps.KnownTrigger(target.AssetUUID) is { Length: > 0 } t ? $", active, {t}" : ", active";
        if (it.AssetType == AssetType.Link) words += ", link";
        else if (it.AssetType == AssetType.LinkFolder) words += ", folder link";
        return words;
    }

    /// <summary>What a link points to (else the item itself).</summary>
    InventoryItem Target(InventoryItem it) => Store is { } store ? Target(store, it) : it;

    static InventoryItem Target(LibreMetaverse.Inventory store, InventoryItem it) =>
        it.AssetType == AssetType.Link && store.TryGetValue<InventoryItem>(it.AssetUUID, out var t) ? t : it;

    static string TypeWord(InventoryItem it) => it.AssetType switch
    {
        AssetType.Clothing or AssetType.Bodypart => ((WearableType)(it.Flags & 0xFF)).ToString().ToLowerInvariant(),
        AssetType.Object => "object",
        AssetType.Notecard => "notecard",
        AssetType.LSLText => "script",
        AssetType.Landmark => "landmark",
        AssetType.Texture => it.InventoryType == InventoryType.Snapshot ? "snapshot" : "texture",
        AssetType.Sound => "sound",
        AssetType.Animation => "animation",
        AssetType.Gesture => "gesture",
        AssetType.CallingCard => "calling card",
        AssetType.Settings => "environment settings",
        AssetType.Material => "material",
        AssetType.Link => "link",
        AssetType.LinkFolder => "folder link",
        _ => "item",
    };

    /// <summary>The key a calling card's description holds, else zero. A card a viewer makes itself (one for each friend
    /// in Calling Cards' Friends folder, or Add to contacts) is made by her, with the person's key as its description and
    /// their name as the viewer knew it then, "(Loading...)" when it didn't yet (llviewerinventory.cpp's
    /// create_inventory_callingcard); the viewer takes that key as the card's creator and names the card by them
    /// (LLInventoryModel::updateItem).</summary>
    static UUID CardKey(InventoryItem card) => UUID.TryParse(card.Description?.Trim() ?? "", out var id) ? id : UUID.Zero;

    /// <summary>An item's creator as the viewer reads it: a calling card's person (CardKey) where its description holds
    /// them, else the creator. The person a card is for is its creator, either way.</summary>
    static UUID CreatorOf(InventoryItem it) =>
        it.AssetType == AssetType.CallingCard && CardKey(it) is var k && k != UUID.Zero ? k : it.CreatorID;

    /// <summary>A calling card's name in the lists: its person's, as the app names people, where its description holds
    /// their key (the viewer shows their username); its own until that name comes, asked for then.</summary>
    string CardName(InventoryItem card)
    {
        var key = CardKey(card);
        if (key == UUID.Zero || Host?.Session.Names is not { } names) return card.Name;
        if (names.Has(key)) return names.Complete(key, card.Name);
        AskCardName(key);
        return card.Name;
    }

    readonly HashSet<UUID> _cardNamesAsked = new();
    List<UUID>? _cardNamesWaiting;

    /// <summary>Cards' people not known by name yet, asked once each, those met while a list is drawn together; every
    /// list's words follow once they're in. Window's thread.</summary>
    void AskCardName(UUID id)
    {
        if (!_cardNamesAsked.Add(id) || _ops.Client is not { } c || Host is not { } h) return;
        if (_cardNamesWaiting != null) { _cardNamesWaiting.Add(id); return; }
        _cardNamesWaiting = new() { id };
        BeginInvoke(async () =>
        {
            var ids = _cardNamesWaiting!;
            _cardNamesWaiting = null;
            try { await ResolveCreatorsAsync(c, h.Session.Names, ids, CancellationToken.None); }
            catch (Exception) { /* a name that doesn't come keeps the card's own */ }
            if (IsDisposed) return;
            foreach (var p in Panes) Relabel(p);
        });
    }

    /// <summary>What's worn: items attached now (by the region's word, with their points) and the outfit's links.</summary>
    (HashSet<UUID> Ids, Dictionary<UUID, string> Points) Worn()
    {
        var ids = new HashSet<UUID>();
        var points = new Dictionary<UUID, string>();
        if (_ops?.Client is not { } c) return (ids, points);
        // (the region's prims walked in place, once a second on this page: Values would copy them all first)
        if (Host!.Session.Region is { } w && w.AvatarById(c.Self.AgentID) is { } me)
            foreach (var (_, p) in w.Prims)
                if (p.ParentID == me.LocalID && AgentInventory.AttachItemId(p) is var id && id != UUID.Zero)
                {
                    ids.Add(id);
                    points[id] = ObjectViews.AttachPointName((int)p.PrimData.AttachmentPoint);
                }
        var cof = c.Inventory.FindFolderForType(FolderType.CurrentOutfit);
        if (Store is { } store && cof != UUID.Zero)
            foreach (var l in store.GetContents(cof).OfType<InventoryItem>()) ids.Add(l.AssetUUID);
        return (ids, points);
    }

    /// <summary>The folders whose contents changed: shown again in each pane (the person's place kept), or a flat list
    /// redone.</summary>
    void RefreshInventory(params UUID[] folders)
    {
        var root = Store?.RootFolder?.UUID ?? UUID.Zero;
        foreach (var p in Panes)
        {
            if (!p.ShownOnce) continue;
            if (p.Mode != "") { ShowInventory(p, said: false); continue; }
            foreach (var f in folders.Distinct())
            {
                if (f == root || f == UUID.Zero) { FillFolder(p, null, root); continue; }
                foreach (var tn in p.Tree.Nodes.Find(f.ToString(), true))
                    if (Filled(tn) && tn.Tag is InventoryFolder) FillFolder(p, tn, f);
            }
        }
    }

    // --- what the person picked -------------------------------------------------------------------------------------

    List<TreeNode> Marked(InvPane p) => Descendants(p.Tree.Nodes).Where(n => n.Tag is InventoryBase && p.Marked.Contains(n.Name)).ToList();

    /// <summary>What an action takes: the marked nodes when the selected one is among them (or nothing is selected), else
    /// the selected one alone. A mark left elsewhere doesn't take over the item she's on: the blind tester's Space on a
    /// landmark after teleporting by it ("1 marked.") gave the route she'd just saved, three minutes later and in
    /// another folder, the landmark's menu (Teleport there, no Open or Play as a route) through an F5, until she logged in
    /// again; nothing on the route's row or in its menu said anything was marked.</summary>
    List<InventoryBase> Chosen(InvPane p)
    {
        var at = p.Tree.SelectedNode;
        if (TakesMarks(p) && Marked(p) is { Count: > 0 } marked) return marked.Select(n => (InventoryBase)n.Tag).ToList();
        return at?.Tag is InventoryBase b ? new() { b } : new();
    }

    /// <summary>Whether an action now takes the marked ones (Chosen): then it unmarks them once done, and one on the row
    /// she's on alone (or Enter's, always the row's) leaves the marks elsewhere as they are. Until Neon's audit,
    /// every action unmarked all, so a Wear or Delete on one thing wiped, unsaid, what she'd marked in another folder.
    /// Read as Chosen is: as the action starts, or for the menu's, as it's filled.</summary>
    bool TakesMarks(InvPane p) => p.Marked.Count > 0 && (p.Tree.SelectedNode is not { Tag: InventoryBase } at || p.Marked.Contains(at.Name));

    void Unmark(InvPane p)
    {
        if (p.Marked.Count == 0) return;
        p.Marked.Clear();
        Relabel(p, p.WornShown);
    }

    /// <summary>Space: the selected item marked, or unmarked; how many are marked said.</summary>
    void ToggleMark(InvPane p)
    {
        if (p.Tree.SelectedNode is not InvNode tn) return;
        if (!p.Marked.Remove(tn.Name)) p.Marked.Add(tn.Name);
        tn.Text = Label(p, tn, p.WornShown ?? Worn());
        int n = Marked(p).Count;
        Reader?.Answer(n == 0 ? "Nothing marked." : $"{n} marked.", keep: false);
    }

    string Named(List<InventoryBase> nodes) => nodes.Count == 1 ? ShownName(nodes[0]) : $"{nodes.Count} items";

    /// <summary>The folder a pane points at: the folder selected, or the one the selected item is in (else the top).</summary>
    InventoryFolder? FolderAt(InvPane p)
    {
        var at = p.Tree.SelectedNode?.Tag as InventoryBase;
        return at is InventoryFolder f ? f : at != null && Store?.TryGetValue<InventoryFolder>(at.ParentUUID, out var pf) == true ? pf : Store?.RootFolder;
    }

    // --- keys and the menu ------------------------------------------------------------------------------------------

    void InventoryKey(InvPane p, KeyEventArgs e)
    {
        bool handled = true;
        var tree = p.Tree;
        switch (e.KeyData)
        {
            case Keys.Enter:
                if (tree.SelectedNode is { Tag: InventoryFolder } fn) { if (fn.IsExpanded) fn.Collapse(); else fn.Expand(); }
                else if (tree.SelectedNode?.Tag is InventoryItem it)
                {
                    if (DefaultAction(p, it) is { } act) act.Do();
                    else Reader?.Answer("Nothing to open; the Applications key has its actions.", keep: false);
                }
                break;
            case Keys.Space: ToggleMark(p); break;
            case Keys.Delete: _ = DeleteAsync(p); break;
            case Keys.F2: Rename(p); break;
            case Keys.Control | Keys.X: Clip(p, cut: true); break;
            case Keys.Control | Keys.C: Clip(p, cut: false); break;
            case Keys.Control | Keys.V: _ = PasteAsync(p); break;
            case Keys.Control | Keys.M: _ = ToOtherPaneAsync(p, copy: false); break;
            case Keys.Control | Keys.F: p.Search.Focus(); p.Search.SelectAll(); break;
            case Keys.Control | Keys.Shift | Keys.F: _ = FavoriteAsync(p); break;
            // (in the favourites list, read from the service again: marks made in another viewer meanwhile)
            case Keys.F5 when p.Show.SelectedIndex == ShowFavorites && Meta.Available:
                Reader?.Answer("Reading your favorites again.", keep: false);
                ReadFavorites(refresh: true).ContinueWith(_ => BeginInvoke(() => ShowInventory(p, said: true)), TaskScheduler.Default);
                break;
            case Keys.F5: _ = ReloadInventoryAsync(p); break;
            // (Windows' tree views open everything under a folder on the number pad's star)
            case Keys.Multiply: if (tree.SelectedNode is { Tag: InventoryFolder } open) ExpandAll(p, open); break;
            case Keys.Apps or (Keys.Shift | Keys.F10): ShowInventoryMenu(p); break;
            default: handled = false; break;
        }
        if (handled) e.Handled = e.SuppressKeyPress = true;
    }

    /// <param name="Key">the key that does it too, shown on the menu</param>
    sealed record InvAction(string Text, Action Do, string? Key = null);

    /// <summary>Enter on an item: wear it, open it, or teleport by it.</summary>
    InvAction? DefaultAction(InvPane p, InventoryItem item) => ItemActions(p, new() { item }).TakeWhile(a => a.Text != "-").FirstOrDefault();

    ContextMenuStrip? _cardMenu;
    (UUID Id, string Name)? _cardPerson;

    /// <summary>A calling card's person's actions, the same list as anywhere their name is, at the card in the tree.</summary>
    void ShowCardPersonMenu(InvPane p, UUID id, string name)
    {
        _cardPerson = (id, name);
        _cardMenu ??= PersonMenu("cardPersonMenu", () => _cardPerson);
        var r = p.Tree.SelectedNode?.Bounds ?? Rectangle.Empty;
        _cardMenu.Show(p.Tree, new Point(r.Left + 10, r.Bottom));
        Mnemonics.Fix(_cardMenu);
    }

    void ShowInventoryMenu(InvPane p)
    {
        if (!FillInventoryMenu(p)) return;
        var r = p.Tree.SelectedNode?.Bounds ?? Rectangle.Empty;
        _invMenu.Show(p.Tree, new Point(r.Left + 10, r.Bottom));
        Mnemonics.Fix(_invMenu);
    }

    bool FillInventoryMenu(InvPane p)
    {
        _invMenu.Items.Clear();
        var chosen = Chosen(p);
        if (chosen.Count == 0) return false;
        bool marks = TakesMarks(p);
        var actions = chosen.Count == 1 && chosen[0] is InventoryFolder f ? FolderActions(p, f, marks) : ItemActions(p, chosen, marks);
        foreach (var a in actions)
        {
            if (a.Text == "-") { _invMenu.Items.Add(new ToolStripSeparator()); continue; }
            var act = a;
            _invMenu.Items.Add(new ToolStripMenuItem(a.Text, null, (_, _) => act.Do()) { ShortcutKeyDisplayString = a.Key });
        }
        // what the person was offered, and on what as the tree said it (a worn HUD she couldn't take off)
        _ops.Session.Log.LogInformation("inventory: actions on {What}: {Items}",
            chosen.Count == 1 ? p.Tree.SelectedNode?.Text ?? chosen[0].Name : $"{chosen.Count} marked",
            string.Join(", ", actions.Where(a => a.Text != "-").Select(a => a.Text.Replace("&", ""))));
        // the other pane, as Alt+4 and Alt+Shift+4 go there (after the menu has closed and given the focus back)
        _invMenu.Items.Add(new ToolStripSeparator());
        bool inSecond = p == _pane2;
        _invMenu.Items.Add(new ToolStripMenuItem(inSecond ? "To the first pane" : SecondOpen ? "To the second pane" : "Open a second pane", null,
            (_, _) => BeginInvoke(() => RealInput.Ours(() => GoInventory(second: !inSecond)))) { ShortcutKeyDisplayString = inSecond ? "Alt+4" : "Alt+Shift+4" });
        return _invMenu.Items.Count > 0;
    }

    /// <param name="marks">what's chosen is what's marked (TakesMarks): an action on it unmarks them once done</param>
    List<InvAction> ItemActions(InvPane p, List<InventoryBase> chosen, bool marks = false)
    {
        var list = new List<InvAction>();
        var items = chosen.OfType<InventoryItem>().ToList();
        var worn = Worn();
        var wearable = items.Select(Target).Where(i => i.AssetType is AssetType.Object or AssetType.Clothing or AssetType.Bodypart).ToList();
        bool one = chosen.Count == 1 && items.Count == 1;
        var target = one ? Target(items[0]) : null;
        if (one && target!.AssetType is AssetType.Notecard or AssetType.LSLText) list.Add(new("&Open", () => _ = OpenAsync(p, target)));
        if (one && target!.AssetType == AssetType.Notecard) list.Add(new("Play as a ro&ute", () => _ = PlayRouteAsync(target)));
        if (one && target!.AssetType == AssetType.Notecard) list.Add(new("Play as a route back&wards", () => _ = PlayRouteAsync(target, backwards: true)));
        if (one && target!.AssetType == AssetType.Notecard) list.Add(new("Play &just one loop or part...", () => _ = PlayLoopAsync(target)));
        if (one && target!.AssetType == AssetType.Notecard) list.Add(new("Copy the route without its &stops", () => _ = CopyRouteWithoutStopsAsync(items[0], target)));
        if (one && target!.AssetType == AssetType.Notecard) list.Add(new("Copy the route to walk it on &foot", () => _ = CopyRouteOnFootAsync(items[0], target)));
        if (one && target!.AssetType == AssetType.Notecard) list.Add(new("Join anot&her piece onto the route...", () => _ = JoinOntoAsync(target)));
        // (each menu's letters its own: Cu&t below has T)
        if (one && target!.AssetType == AssetType.Landmark) list.Add(new("Teleport the&re", () => _ = _cmd.TeleportLandmarkAsync(target.UUID, target.Name)));
        if (one && target!.AssetType == AssetType.Landmark) list.Add(new("&About the place", () => _ = LandmarkAboutAsync(target)));
        // a calling card is for a person, its creator as the viewer reads it (CreatorOf: the key in a viewer's own card's
        // description, which another tester's Friends folder is full of, else the creator): Enter opens their
        // profile, as the viewer's open does, and their actions are a person's anywhere (another tester's ask:
        // nothing on one did more than any item's)
        if (one && target!.AssetType == AssetType.CallingCard && CreatorOf(target) is var who && who != UUID.Zero)
        {
            // (named as the app names them where it knows them: a card can be renamed, or still be "(Loading...)")
            var name = Host?.Session.Names.Complete(who, target.Name).Split(" (")[0] ?? target.Name;
            list.Add(new("Their &profile", () => _ = ProfileAsync(who, name)));
            // (her own card is her: her profile, and no actions on herself)
            if (who != _ops.Client?.Self.AgentID)
                list.Add(new("Their actio&ns...", () => BeginInvoke(() => ShowCardPersonMenu(p, who, name))));
        }
        if (one && target!.AssetType == AssetType.Sound) list.Add(new("Pla&y", () => _ = PlaySoundAsync(target)));
        if (one && target!.AssetType == AssetType.Animation)
        {
            list.Add(new("Pla&y", () => _ = PlayAnimationAsync(target, play: true)));
            list.Add(new("St&op it", () => _ = PlayAnimationAsync(target, play: false)));
        }
        // gestures: Enter plays one; the chosen ones activated or deactivated together
        var gestures = items.Select(Target).Where(i => i.AssetType == AssetType.Gesture).ToList();
        if (one && gestures.Count == 1) list.Add(new("Pla&y", () => _ = PlayGestureAsync(gestures[0].UUID)));
        if (gestures.Any(g => !GestureActive(g))) list.Add(new("&Activate", () => _ = ActivateGesturesAsync(gestures.Where(g => !GestureActive(g)).ToList(), on: true)));
        if (gestures.Any(GestureActive)) list.Add(new("Deacti&vate", () => _ = ActivateGesturesAsync(gestures.Where(GestureActive).ToList(), on: false)));
        // (an object in the outfit but not on the avatar can be worn again: Wear attaches it)
        var notWorn = wearable.Where(i => !worn.Ids.Contains(i.UUID) || i.AssetType == AssetType.Object && !worn.Points.ContainsKey(i.UUID)).ToList();
        var isWorn = wearable.Where(i => worn.Ids.Contains(i.UUID)).ToList();
        if (notWorn.Count > 0) list.Add(new("&Wear", () => _ = WearAsync(p, notWorn, replace: true, marks)));
        if (notWorn.Any(i => i.AssetType is AssetType.Object or AssetType.Clothing)) list.Add(new("&Add to outfit", () => _ = WearAsync(p, notWorn, replace: false, marks)));
        if (isWorn.Count > 0) list.Add(new("Ta&ke off", () => _ = TakeOffAsync(p, isWorn, marks)));
        if (one && target!.AssetType == AssetType.Object && !worn.Ids.Contains(target.UUID))
        {
            list.Add(new("&Rez on the ground", () => _ = RezAsync(target)));
            // (no letter: every letter of its words is taken here)
            list.Add(new("Rez facing the way you face", () => _ = RezAsync(target, _ops.Me()?.Heading)));
            list.Add(new("Rez where you &say...", () => _ = RezAtAsync(target)));
            list.Add(new("Attach t&o...", () => _ = AttachToAsync(p, target, marks)));   // (H is Copy to's, with the second pane open)
            list.Add(new("&Unbox", () => _ = UnboxAsync(target)));
            // (the new folder straight into the other pane's, where the blind tester moved each one by hand after unboxing
            // a dozen boxes of sounds)
            if (SecondOpen && FolderAt(Other(p)) is { } into)
                list.Add(new($"Unbo&x into {into.Name.Replace("&", "&&")}, in the other pane", () => _ = UnboxAsync(target, into)));
        }
        list.Add(new("-", () => { }));
        // (not Enter's, which takes what's above the line)
        if (one && target!.AssetType == AssetType.Texture) list.Add(new("&Use as your profile picture", () => _ = SetPictureAsync(target.UUID, target.Name)));
        list.Add(new("&Give to...", () => _ = GiveAsync(p, chosen, marks)));
        list.Add(new("Cu&t", () => Clip(p, cut: true), "Control+X"));
        list.Add(new("&Copy", () => Clip(p, cut: false), "Control+C"));
        if (_invClip.Count > 0) list.Add(new("&Paste", () => _ = PasteAsync(p), "Control+V"));
        if (_invClip.Count > 0) list.Add(new("Paste as &link", () => _ = PasteLinksAsync(p)));
        if (SecondOpen && FolderAt(Other(p)) is { } there)
        {
            list.Add(new($"&Move to {there.Name.Replace("&", "&&")}, in the other pane", () => _ = ToOtherPaneAsync(p, copy: false), "Control+M"));
            list.Add(new($"Copy to {there.Name.Replace("&", "&&")}, in t&he other pane", () => _ = ToOtherPaneAsync(p, copy: true)));
        }
        list.AddRange(FavoriteActions(p, chosen, folder: false));
        if (one) list.Add(new("Re&name", () => Rename(p), "F2"));
        if (one) list.Add(new("Propert&ies...", () => _ = PropertiesAsync(items[0])));
        if (p.Mode == "") list.Add(SortAction());
        else if (one) list.Add(new("Show it in its folder", () => ShowInTree(p, items[0])));
        if (one) list.Add(new("D&etails", () => _ = DetailsAsync(items[0])));
        if (one) list.Add(new("Descri&be", () => DescribeKey(me: false), "Control+D"));
        list.Add(new("&Delete", () => _ = DeleteAsync(p), "Delete"));
        if (chosen.All(InTrash)) list.Add(new("E&mpty the Trash", () => _ = EmptyTrashAsync(), "//emptytrash"));
        if (chosen.All(InLostAndFound)) list.Add(new("E&mpty Lost and Found", () => _ = EmptyLostAndFoundAsync(), "//emptylostandfound"));
        if (UnmarkAll(p) is { } unmark) list.Add(unmark);
        // what Enter does, the first action, says so (one item chosen: Enter acts on the selected one)
        if (one && list.Count > 0 && list[0].Text != "-") list[0] = list[0] with { Key = "Enter" };
        return list;
    }

    /// <summary>Unmark all, where anything's marked. On something not marked the menu is its own, so the marks elsewhere
    /// are said here, and aren't forgotten: an item's menu, and a folder's too since Neon's audit, 2027-01-01.</summary>
    InvAction? UnmarkAll(InvPane p) => Marked(p) is { Count: > 0 } marks
        ? new(marks.Contains(p.Tree.SelectedNode!) ? "Unmark a&ll" : $"Unmark a&ll ({marks.Count} marked elsewhere)",
            () => { Unmark(p); Reader?.Answer("Nothing marked.", keep: false); })
        : null;

    List<InvAction> FolderActions(InvPane p, InventoryFolder f, bool marks)
    {
        var list = new List<InvAction>
        {
            new("&Replace outfit", () => _ = OutfitAsync(f, append: false)),
            new("&Add to outfit", () => _ = OutfitAsync(f, append: true)),
            new("Ta&ke off the folder's items", () => _ = TakeOffFolderAsync(f)),
            new("-", () => { }),
            new("New &folder", () => _ = NewFolderAsync(f)),
            new("New n&otecard", () => _ = NewNotecardAsync(p, f)),   // (Re&name has N)
            new("New scr&ipt", () => _ = NewScriptAsync(p, f)),
            new("&Upload a file here...", () => _ = UploadAsync(f, null), "Control+U"),
            new("&Give to...", () => _ = GiveAsync(p, new() { f }, marks)),
            new("Cu&t", () => Clip(p, cut: true), "Control+X"),
            new("&Copy", () => Clip(p, cut: false), "Control+C"),
        };
        if (_invClip.Count > 0) list.Add(new("&Paste", () => _ = PasteAsync(p), "Control+V"));
        if (_invClip.Count > 0) list.Add(new("Paste as &link", () => _ = PasteLinksAsync(p)));
        if (SecondOpen && FolderAt(Other(p)) is { } there && there.UUID != f.UUID)
        {
            list.Add(new($"&Move to {there.Name.Replace("&", "&&")}, in the other pane", () => _ = ToOtherPaneAsync(p, copy: false), "Control+M"));
            list.Add(new($"Copy to {there.Name.Replace("&", "&&")}, in t&he other pane", () => _ = ToOtherPaneAsync(p, copy: true)));
        }
        list.AddRange(FavoriteActions(p, new() { f }, folder: true));
        list.Add(new("Re&name", () => Rename(p), "F2"));
        // Radegast's Expand All and Collapse; in a flat list a folder has no tree under it to open
        if (p.Mode == "" && p.Tree.SelectedNode is { Tag: InventoryFolder } node)
        {
            list.Add(new("E&xpand all in it", () => ExpandAll(p, node), "Number pad *"));
            if (node.IsExpanded) list.Add(new("C&ollapse all in it", () => CollapseAll(p, node)));
        }
        if (p.Mode == "") list.Add(SortAction());
        else list.Add(new("Show it in its folder", () => ShowInTree(p, f)));
        list.Add(new("&Back up to disk...", () => _ = BackupAsync(f)));
        // the whole inventory, from any folder at its top (the tree has no node for My Inventory itself)
        if (f.ParentUUID == Store?.RootFolder?.UUID) list.Add(new("Back up all your inventory to disk...", () => _ = BackupAsync(null)));
        list.Add(new("&Delete", () => _ = DeleteAsync(p), "Delete"));
        // the Trash's own: first, as what it's opened for; and anything in it has it too
        if (f.PreferredType == FolderType.Trash) list.Insert(0, new("E&mpty the Trash", () => _ = EmptyTrashAsync(), "//emptytrash"));
        else if (InTrash(f)) list.Add(new("E&mpty the Trash", () => _ = EmptyTrashAsync(), "//emptytrash"));
        // Lost and Found's the same (what's returned from the world lands there, and fills up)
        if (f.PreferredType == FolderType.LostAndFound) list.Insert(0, new("E&mpty Lost and Found", () => _ = EmptyLostAndFoundAsync(), "//emptylostandfound"));
        else if (InLostAndFound(f)) list.Add(new("E&mpty Lost and Found", () => _ = EmptyLostAndFoundAsync(), "//emptylostandfound"));
        if (UnmarkAll(p) is { } unmark) list.Add(unmark);
        return list;
    }

    /// <summary>The menu's item turning the order the other way (access_inventory_sort).</summary>
    InvAction SortAction() => _set.InventoryByDate ? new("Sort by na&me", () => SetSort(byDate: false)) : new("Sort by da&te, newest first", () => SetSort(byDate: true));

    void SetSort(bool byDate)
    {
        _set.SetInventorySort(byDate);
        Resort(said: true);
    }

    /// <summary>Every pane shown again in the order chosen, the person's place kept.</summary>
    void Resort(bool said)
    {
        foreach (var pane in Panes)
            if (pane.ShownOnce) ShowInventory(pane, said: false);
        if (said)
            Reader?.Answer(_set.InventoryByDate ? "Sorted newest first: in each folder the newest things come first, folders still first, by name."
                : "Sorted by name.", keep: false);
    }

    /// <summary>Radegast's Expand All: a folder and every folder under it opened, as opening each by hand does (each filled
    /// from the store, a big one's rest going in between keys as usual), the focus staying on it; how many said.</summary>
    void ExpandAll(InvPane p, TreeNode node)
    {
        int folders = 0, items = 0;
        var tree = p.Tree;
        tree.BeginUpdate();
        try
        {
            var open = new Stack<TreeNode>();
            open.Push(node);
            while (open.Count > 0)
            {
                var n = open.Pop();
                if (n.Tag is not InventoryFolder f) continue;
                if (!n.IsExpanded) n.Expand();   // (BeforeExpand fills it)
                folders++;
                try { items += Store?.GetContents(f.UUID).Count(k => k is InventoryItem) ?? 0; }
                catch (InventoryException) { }
                foreach (TreeNode k in n.Nodes)
                    if (k.Tag is InventoryFolder) open.Push(k);
            }
        }
        finally { tree.EndUpdate(); }
        tree.SelectedNode = node;
        Reader?.Answer(folders == 1 ? $"Opened {node.Text}: {Count(items, "item")} in it." : $"Opened {node.Text} and the {Count(folders - 1, "folder")} in it: {Count(items, "item")} in all.", keep: false);
    }

    /// <summary>Something in a flat list (a search's, Recent) shown where it is in the tree, the folders down to it opened.</summary>
    void ShowInTree(InvPane p, InventoryBase n)
    {
        if (Store is not { RootFolder: { } root } store) return;
        for (var id = n.ParentUUID; id != UUID.Zero && id != root.UUID && store.TryGetValue<InventoryFolder>(id, out var up); id = up.ParentUUID)
            if (!p.Open.Add(id.ToString()) && p.Open.Count > 5000) break;
        p.Search.Clear();
        if (p.Show.SelectedIndex != 0) p.Show.SelectedIndex = 0;
        p.SearchTimer.Stop();
        ShowInventory(p, said: false, focus: true);
        if (p.Tree.Nodes.Find(n.UUID.ToString(), true).FirstOrDefault() is not { } node) { Reader?.Answer($"{n.Name} isn't in the tree.", keep: false); return; }
        p.Tree.SelectedNode = node;
        node.EnsureVisible();
    }

    /// <summary>Radegast's Collapse: a folder and every folder under it closed, so they don't open again by themselves.</summary>
    void CollapseAll(InvPane p, TreeNode node)
    {
        foreach (var n in Descendants(node.Nodes).Prepend(node))
            if (n.Tag is InventoryFolder) p.Open.Remove(n.Name);
        node.Collapse(ignoreChildren: false);
        p.Tree.SelectedNode = node;
        Reader?.Answer($"Closed {node.Text} and everything in it.", keep: false);
    }

    // --- actions --------------------------------------------------------------------------------------------------------

    async Task WearAsync(InvPane p, List<InventoryItem> items, bool replace, bool marks)
    {
        var shown = OutfitFolders(p, items);
        var done = new List<string>();
        // several of a kind worn at once (two shirts, two HUDs for one corner): the first takes the place of what's worn, the
        // rest go on beside it; each replacing, only the last stayed on, all said as worn. An object never worn yet (as
        // things just unboxed) doesn't say its point: each of those replaces, or a new pair's right shoe would go on over
        // the old one
        var kinds = new HashSet<(AssetType, uint)>();
        foreach (var it in items)
        {
            bool first = kinds.Add((it.AssetType, it.Flags & 0xFF)) || it.AssetType == AssetType.Object && (it.Flags & 0xFF) == 0;
            var r = await _ops.DoAsync("TesselAgent", "attach", new JsonObject { ["item_id"] = it.UUID.ToString(), ["replace"] = replace && first });
            if (PersonOps.Error(r) is { } e) Answer($"Didn't wear {it.Name}: {e}");
            else done.Add(it.Name);
        }
        if (done.Count > 0) Answer($"{(replace ? "Wearing" : "Added")} {Join(done)}.");
        if (done.Count > 0) LogOutfitLater(20_000);
        if (marks) Unmark(p);
        await Task.Delay(1500);
        RefreshInventory(shown);
    }

    async Task TakeOffAsync(InvPane p, List<InventoryItem> items, bool marks)
    {
        var shown = OutfitFolders(p, items);
        var done = new List<string>();
        foreach (var it in items)
        {
            var r = await _ops.DoAsync("TesselAgent", "detach", new JsonObject { ["item_id"] = it.UUID.ToString() });
            if (PersonOps.Error(r) is { } e) Answer($"Didn't take off {it.Name}: {e}");
            else done.Add(it.Name);
        }
        if (done.Count > 0) Answer($"Took off {Join(done)}.");
        if (done.Count > 0) LogOutfitLater(20_000);
        if (marks) Unmark(p);
        await Task.Delay(1500);
        RefreshInventory(shown);
    }

    /// <summary>The folders a wear or take off changes in the tree: the things' own, Current Outfit (a link there comes
    /// and goes with what's worn) and where the chosen rows are, a link's folder rather than its target's. A link taken off
    /// from Current Outfit stayed in the tree, gone from the inventory, and Delete on it then found no such item (the
    /// blind tester's Watch).</summary>
    UUID[] OutfitFolders(InvPane p, List<InventoryItem> items) => items.Select(i => i.ParentUUID)
        .Concat(Chosen(p).Select(c => c.ParentUUID))
        .Append(_ops.Session.Inventory.FolderFor(FolderType.CurrentOutfit)).Distinct().ToArray();

    async Task OutfitAsync(InventoryFolder f, bool append)
    {
        Answer(append ? $"Adding {f.Name} to the outfit." : $"Changing into {f.Name}.");
        var r = await _ops.DoAsync("LLAppearance", "wearOutfit", new JsonObject { ["folder_id"] = f.UUID.ToString(), ["append"] = append });
        Answer(PersonOps.Error(r) is { } e ? $"Didn't change: {e}" : append ? $"Added {f.Name}." : $"Wearing {f.Name}.");
        LogOutfitLater(20_000);
        await Task.Delay(1500);
        RefreshInventory(f.ParentUUID, f.UUID, _ops.Session.Inventory.FolderFor(FolderType.CurrentOutfit));
    }

    async Task TakeOffFolderAsync(InventoryFolder f)
    {
        var worn = Worn();
        var items = Store?.GetContents(f.UUID).OfType<InventoryItem>().Select(Target).Where(i => worn.Ids.Contains(i.UUID) && i.AssetType != AssetType.Bodypart).ToList() ?? new();
        if (items.Count == 0) { Answer($"Nothing in {f.Name} is worn (body parts stay on)."); return; }
        var r = await _ops.DoAsync("LLAppearance", "detachItems", new JsonObject { ["items_id"] = new JsonArray(items.Select(i => (JsonNode)i.UUID.ToString()).ToArray()) });
        Answer(PersonOps.Error(r) is { } e ? $"Didn't take them off: {e}" : $"Took off {Join(items.Select(i => i.Name).ToList())}.");
        LogOutfitLater(20_000);
        await Task.Delay(1500);
        RefreshInventory(f.UUID, _ops.Session.Inventory.FolderFor(FolderType.CurrentOutfit));
    }

    static string Join(List<string> names) => names.Count switch
    {
        0 => "nothing", 1 => names[0], 2 => $"{names[0]} and {names[1]}",
        <= 5 => string.Join(", ", names.Take(names.Count - 1)) + $" and {names[^1]}",
        _ => $"{names.Count} items",
    };

    /// <summary>Rezzes an object 2 m ahead and sets it down with its bottom on what's under it there; its id and what it's on,
    /// or null (said). Its bottom is its lowest part's: by its root's own height alone, until lately, a thing whose other
    /// parts hang below its root went into the ground (the blind tester's flying carpet, 2.1 m into the road: it turned under
    /// her keys and couldn't move off).</summary>
    async Task<(UUID Id, string On)?> RezOnGroundAsync(InventoryItem item, bool unboxing = false, double? facing = null)
    {
        if (await SpotAsync(PlaceWords.TwoAhead, null) is not { } at) { Answer("Not in a region yet."); return null; }
        var r = await _ops.DoAsync("TesselBuild", "rez", new JsonObject { ["item_id"] = item.UUID.ToString(), ["pos"] = Xyz(at.X, at.Y, at.Z + 0.5) });
        if (PersonOps.Error(r) is { } e || !UUID.TryParse(r.Str("id"), out var id)) { Answer(RezRefused(item, PersonOps.Error(r), unboxing)); return null; }
        await SetDownAsync(id, at, 0, facing);
        return (id, OnWhat(at));
    }

    /// <summary>A rez that didn't come, said. Unboxing where the parcel shuts her out or is full says why plainly and where it
    /// can be done (docs/access-gaps.md: the failure didn't suggest a sandbox): the op's hint names a closed parcel, and
    /// the region's alert says "does not allow it" or "too full".</summary>
    static string RezRefused(InventoryItem item, string? why, bool unboxing)
    {
        bool closed = why is not null && (why.Contains("no building on this parcel", StringComparison.Ordinal) || why.Contains("does not allow", StringComparison.OrdinalIgnoreCase));
        bool full = why is not null && Regex.IsMatch(why, @"too full|parcel is full|object limit|prim limit", RegexOptions.IgnoreCase);
        if (unboxing && (closed || full))
            return $"Couldn't unbox {item.Name} here: unboxing puts the box out first, and this parcel "
                + (full ? "has no room for more objects." : "doesn't let you put things out.")
                + " A sandbox lets anyone; Alt+5 searches places for one.";
        return $"Couldn't rez {item.Name}: {why ?? "no object came"}";
    }

    /// <summary>A position for an op (as doubles: the ops read a float JsonValue as nothing, which put a rez at 0, 0, 0).</summary>
    static JsonArray Xyz(double x, double y, double z) => new(x, y, z);

    async Task RezAsync(InventoryItem item, double? facing = null)
    {
        if (await RezOnGroundAsync(item, facing: facing) is not { } rezzed) return;
        Answer($"Rezzed {item.Name}, 2 metres ahead{(rezzed.On.Length > 0 ? rezzed.On : ", on the ground")}{FacingWords(facing)}.");
        RefreshInventory(item.ParentUUID);
    }

    /// <summary>Unboxing: the box rezzed in front, its contents copied into a new folder named after it at the top of the
    /// inventory (or in <paramref name="into"/>, the other pane's folder), then the box put away (deleted when the inventory still has it, taken back when it was no-copy). The
    /// copy is copyAllFromContents: the folder waited for until the inventory service lists it (what's moved into a folder
    /// it doesn't have yet is lost), then everything sent at once, a no-copy item moved out as one at a time did.</summary>
    async Task UnboxAsync(InventoryItem box, InventoryFolder? into = null)
    {
        Answer($"Unboxing {box.Name}.");
        if (await RezOnGroundAsync(box, unboxing: true) is not { Id: var id }) return;
        JsonArray items = new();
        string? unread = null;
        for (int i = 0; i < 6 && items.Count == 0; i++)
        {
            await Task.Delay(i == 0 ? 500 : 1000);
            var r = await _ops.DoAsync("TesselBuild", "contents", new JsonObject { ["id"] = id.ToString(), ["running"] = false });
            unread = PersonOps.Error(r);
            items = r["items"] as JsonArray ?? new();
        }
        int copied = 0, count = items.Count;
        string? folderName = null, failed = null;
        if (items.Count > 0)
        {
            var ask = new JsonObject { ["id"] = id.ToString(), ["name"] = box.Name, ["move"] = true };
            if (into != null) ask["parent_id"] = into.UUID.ToString();
            var r = await _ops.DoAsync("TesselBuild", "copyAllFromContents", ask);
            if (PersonOps.Error(r) is { } e) failed = e;
            else
            {
                folderName = r.Str("folder") ?? box.Name;
                if (r["count"] is JsonValue cv && cv.TryGetValue<int>(out var n)) count = n;
                copied = ((r["copied"] as JsonArray)?.Count ?? 0) + ((r["moved"] as JsonArray)?.Count ?? 0);
                foreach (var it in (r["refused"] as JsonArray ?? new()).OfType<JsonObject>())
                    Answer($"Didn't copy {it.Str("name")}: {it.Str("why")}.");
                foreach (var it in (r["missing"] as JsonArray ?? new()).OfType<JsonObject>())
                    Answer($"Didn't copy {it.Str("name")}: it hadn't come into the folder after 10 seconds.");
            }
        }
        // the box away again: the rezzed copy deleted (the inventory keeps the box), or a no-copy box taken back
        bool copyable = (box.Permissions.OwnerMask & PermissionMask.Copy) != 0;
        var away = copyable
            ? await _ops.DoAsync("TesselBuild", "delete", new JsonObject { ["ids"] = new JsonArray(id.ToString()) })
            : await _ops.DoAsync("TesselBuild", "take", new JsonObject { ["ids"] = new JsonArray(id.ToString()), ["folder_id"] = box.ParentUUID.ToString() });
        var left = PersonOps.Error(away) is { } ae ? $" The box is still out, 2 metres ahead ({ae})." : "";
        Answer(items.Count == 0 ? unread != null ? $"Couldn't unbox {box.Name}: what's inside it didn't come ({unread}). Try again in a moment.{left}" : $"Nothing inside {box.Name}.{left}"
            : failed != null ? $"Couldn't unbox {box.Name}: {failed}.{left}"
            : $"Unboxed {box.Name}: {copied} of {count} {(count == 1 ? "item" : "items")} into the folder {folderName}, {(into != null ? $"in {into.Name}" : "at the top of your inventory")}.{left}");
        await Task.Delay(1000);
        RefreshInventory(into?.UUID ?? Store?.RootFolder?.UUID ?? UUID.Zero, box.ParentUUID);
    }

    /// <param name="from">The window to go back to on closing it (a card opened from another's list), else the tree.</param>
    async Task OpenAsync(InvPane p, InventoryItem item, Form? from = null)
    {
        bool script = item.AssetType == AssetType.LSLText;
        var r = await _ops.ReadAsync("TesselInventory", script ? "readScript" : "readNotecard", new JsonObject { ["item_id"] = item.UUID.ToString() });
        if (PersonOps.Error(r) is { } e) { Answer($"Couldn't open {item.Name}: {e}"); return; }
        // (a blank window says nothing to a screen reader: the blind tester's scripts opened so)
        bool empty = string.IsNullOrWhiteSpace(r.Str("text")) && r["embedded"] is not JsonArray { Count: > 0 };
        var card = script ? null : new CardHeld(this, p, item.Name, item.UUID, UUID.Zero, r);
        // read only without modify on it, as the viewer's preview opens it (LLPreview::canModify)
        bool canModify = (item.Permissions.OwnerMask & PermissionMask.Modify) != 0;
        var editor = new EditorForm(script ? "Script" : "Notecard", item.Name, r.Str("text") ?? "", async text =>
        {
            if (card != null) return await card.SaveAsync(text);
            var w = await _ops.DoAsync("TesselInventory", "writeScript", new JsonObject { ["item_id"] = item.UUID.ToString(), ["text"] = text });
            if (PersonOps.Error(w) is { } we) return ($"Not saved: {we}", null, null);
            var errors = ScriptErrorLines((w["errors"] as JsonArray)?.Select(x => x?.ToString() ?? "").Where(x => x.Length > 0));
            return w["compiled"]?.GetValue<bool>() == false && errors.Count == 0
                ? ("Saved. This grid compiles a script only once it's inside an object.", null, null)
                : ScriptSaved(errors);
        }, text => Reader?.Answer(text, keep: false), readOnly: !canModify, caretAtEnd: false);
        card?.Opened(editor);
        var heldSaid = Joined(canModify ? null : NoModifyWords(item.Name, card), card?.Said);
        editor.OpenFirstLink = OpenFirstLink;
        editor.FormClosed += (_, _) =>
        {
            if (IsDisposed) return;
            if (from is { IsDisposed: false }) { from.Activate(); return; }
            Activate();
            p.Tree.Focus();
        };
        if (heldSaid != null) editor.Shown += (_, _) => Reader?.Answer(heldSaid, keep: false);
        else if (empty) editor.Shown += (_, _) => Reader?.Answer($"{item.Name} came with no text: it's empty here, or Second Life sent none.", keep: false);
        editor.Show(this);
    }

    /// <summary>A notecard of `//go` lines (a blind tester's routes) played step by step (Commands.PlayRouteAsync), or backwards
    /// (Commands.PlayRouteBackAsync).</summary>
    async Task PlayRouteAsync(InventoryItem card, bool backwards = false)
    {
        var r = await _ops.ReadAsync("TesselInventory", "readNotecard", new JsonObject { ["item_id"] = card.UUID.ToString() });
        if (PersonOps.Error(r) is { } e) { Answer($"Couldn't read {card.Name}: {e}"); return; }
        if (backwards) await _cmd.PlayRouteBackAsync(card.Name, r.Str("text") ?? "");
        else await _cmd.PlayRouteAsync(card.Name, r.Str("text") ?? "", card: card.UUID);
    }

    /// <summary>One loop of a card with several (Walk/RouteLoops.cs), picked from a list.</summary>
    async Task PlayLoopAsync(InventoryItem card)
    {
        var r = await _ops.ReadAsync("TesselInventory", "readNotecard", new JsonObject { ["item_id"] = card.UUID.ToString() });
        if (PersonOps.Error(r) is { } e) { Answer($"Couldn't read {card.Name}: {e}"); return; }
        var text = r.Str("text") ?? "";
        var loops = Sojourn.Access.Walk.RouteLoops.Of(text.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList());
        if (loops.Count == 0) { Answer($"{card.Name} has no loops or parts to choose from."); return; }
        if (Dialogs.Choose(this, $"Play part of {card.Name}", "Parts", loops.Select(l => l.Title).ToList(), 0) is int k)
            await _cmd.PlayLoopAsync(card.Name, text, loops[k].Title);
    }

    async Task GiveAsync(InvPane p, List<InventoryBase> chosen, bool marks)
    {
        var people = new List<Dialogs.Someone>();
        foreach (var x in await _ops.PeopleAsync(96)) people.Add(new(x.Id, x.Name, _ops.Where(x.Pos) ?? "nearby"));
        var friends = await _ops.ReadAsync("TesselAgent", "friends");
        foreach (var f in (friends["friends"] as JsonArray ?? new()).OfType<JsonObject>()
                     .OrderByDescending(f => f["online"]?.GetValue<bool>() == true))
            if (UUID.TryParse(f.Str("id"), out var fid) && people.All(x => x.Id != fid))
                people.Add(new(fid, PersonOps.SaidName(f, "a friend"),
                    f["online"]?.GetValue<bool>() == true ? "friend, online" : "friend"));
        var who = Dialogs.Pick(this, $"Give {Named(chosen)} to", people, FindSomeoneAsync);
        if (who == null) { Reader?.Answer("Not given.", keep: false); return; }
        foreach (var n in chosen) await GiveOneAsync(n, who.Id, who.Name);
        if (marks) Unmark(p);
        RefreshInventory(chosen.Select(c => c.ParentUUID).ToArray());
    }

    /// <summary>What's cut or copied in the inventory, given to someone from their side (the profile's Give, the people
    /// and friends menus): the blind tester's Radegast habit, copying an item and giving it from the person. Each give waits for her confirmation, as from the inventory.</summary>
    async Task GiveCopiedAsync(UUID to, string name)
    {
        var chosen = _invClip.Select(id => Store is { } s && s.Contains(id) ? s[id] : null).OfType<InventoryBase>().ToList();
        if (chosen.Count == 0)
        {
            Answer($"Nothing copied to give. In your inventory, Alt+4, Control+C on what you'd give {name}, then Give here.");
            return;
        }
        foreach (var n in chosen) await GiveOneAsync(n, to, name);
        RefreshInventory(chosen.Select(c => c.ParentUUID).ToArray());
    }

    /// <summary>One thing given, behind her confirmation, and said as it went: a folder with what went in it (everything
    /// under it counted, as the confirmation counts it), or why it didn't (more than Second Life carries in one offer,
    /// nothing in it that can be given), refused before she's asked (InventoryOps.Gives.cs).</summary>
    async Task GiveOneAsync(InventoryBase n, UUID to, string name)
    {
        var args = new JsonObject { ["to"] = to.ToString() };
        args[n is InventoryFolder ? "folder_id" : "item_id"] = n.UUID.ToString();
        if (await ConfirmedAsync("TesselAgent", "give", args) is not { } r) return;
        if (PersonOps.Error(r) is { } e) { Answer($"{n.Name} not given: {e}"); return; }
        if (n is not InventoryFolder) { Answer($"Gave {n.Name} to {name}."); return; }
        int items = r.Int("items", 0), folders = r.Int("folders", 0), kept = r.Int("kept", 0);
        var what = folders > 0 ? $"{Count(items, "item")} in it and its {Count(folders, "folder")}" : $"{Count(items, "item")} in it";
        Answer($"Gave {n.Name} to {name}, {what}." + (kept > 0 ? $" {Count(kept, "thing")} stayed with you, no-transfer or worn." : ""));
    }

    static string Count(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";

    /// <summary>Anyone on the grid by name (the avatar picker): an exact match, or the only one.</summary>
    async Task<Dialogs.Someone?> FindSomeoneAsync(string name)
    {
        var r = await _ops.ReadAsync("TesselAgent", "findAvatar", new JsonObject { ["name"] = name, ["limit"] = 5 });
        var hits = (r["people"] as JsonArray ?? new()).OfType<JsonObject>().ToList();
        var hit = hits.FirstOrDefault(h => string.Equals(h.Str("username"), name, StringComparison.OrdinalIgnoreCase)
                                           || string.Equals(h.Str("display_name"), name, StringComparison.OrdinalIgnoreCase)
                                           || string.Equals(Sojourn.Core.World.PlainName.Of(h.Str("display_name")), name.Trim(), StringComparison.OrdinalIgnoreCase))
                  ?? (hits.Count == 1 ? hits[0] : null);
        if (hit == null || !UUID.TryParse(hit.Str("id"), out var id))
        {
            Reader?.Answer(hits.Count == 0 ? $"Nobody called {name}." : $"{hits.Count} people match {name}; type more of the name.", keep: false);
            return null;
        }
        return new(id, PersonOps.SaidName(hit, name), "");
    }

    void Clip(InvPane p, bool cut)
    {
        var chosen = Chosen(p);
        if (chosen.Count == 0) return;
        _invClip.Clear();
        _invClip.AddRange(chosen.Select(c => c.UUID));
        _invClipCut = cut;
        if (TakesMarks(p)) Unmark(p);
        Reader?.Answer($"{(cut ? "Cut" : "Copied")} {Named(chosen)}. Control+V on a folder puts {(chosen.Count == 1 ? "it" : "them")} there, or in an object's Contents, inside it.", keep: false);
    }

    async Task PasteAsync(InvPane p)
    {
        if (_invClip.Count == 0) { Reader?.Answer("Nothing cut or copied.", keep: false); return; }
        if (FolderAt(p) is not { } folder) return;
        var ids = _invClip.ToList();
        bool cut = _invClipCut;
        // (what she cut or copied while this was still going stays hers to paste)
        if (await MoveOrCopyAsync(ids, folder, copy: !cut) && cut && _invClipCut && _invClip.SequenceEqual(ids)) _invClip.Clear();
    }

    /// <summary>A landmark's About, as the official viewer's landmark panel: the place it points to (its parcel's name,
    /// rating, owner, size, traffic, a price if it's for sale, its description), where it lands, and the landmark's own
    /// notes and date (InventoryOps.Landmarks.cs).</summary>
    async Task LandmarkAboutAsync(InventoryItem lm)
    {
        Reader?.Answer($"Asking about {lm.Name}.", keep: false);
        var r = await _ops.ReadAsync("TesselInventory", "landmarkAbout", new JsonObject { ["item_id"] = lm.UUID.ToString() });
        if (PersonOps.Error(r) is { } e) { Answer($"Couldn't read {lm.Name}: {e}"); return; }
        var region = r.Str("region") is { Length: > 0 } rg ? rg : "a region the grid didn't name";
        var at = r["pos"] is JsonArray pa && pa.Count >= 3
            ? $"{region}, {Math.Round(Json.AsDouble(pa[0]) ?? 0)}, {Math.Round(Json.AsDouble(pa[1]) ?? 0)}, {Math.Round(Json.AsDouble(pa[2]) ?? 0)}" : region;
        var said = new List<string>();
        bool quotes = false;
        if (r["parcel"] is JsonObject pc)
        {
            var placeName = pc.Str("name") is { Length: > 0 } pn ? pn : "A parcel with no name";
            var place = new List<string> { $"{placeName}, in {region}", $"rated {pc.Str("rating")}" };
            if (UUID.TryParse(pc.Str("owner_id"), out var owner))
                place.Add(pc["group_owned"]?.GetValue<bool>() == true ? $"owned by the group {await GroupNameAsync(owner.ToString())}" : $"owned by {await PersonNameAsync(owner)}");
            place.Add($"{pc.Int("area", 0)} square metres");
            place.Add($"traffic {pc.Int("traffic", 0)}");
            if (pc.Int("for_sale", 0) is var price and > 0) place.Add($"for sale for L${price}");
            said.Add(string.Join("; ", place) + ".");
            if (pc.Str("desc") is { Length: > 0 } pd) { said.Add($"About it: {LineSources.Theirs(Ended(pd.Trim()))}"); quotes = true; }
        }
        else said.Add($"In {region}; {r.Str("parcel_unknown") ?? "the place there couldn't be read"}.");
        said.Add($"{lm.Name} lands at {at}.");
        if (r.Str("notes") is { Length: > 0 } notes) said.Add($"Your notes on it: {Ended(notes.Trim())}");
        if (r.Str("created") is { Length: > 0 } made) said.Add($"Made {made}.");
        Answer(string.Join(" ", said), quotes ? LineFrom.People : LineFrom.App);
    }

    async Task<string> PersonNameAsync(UUID id)
    {
        var names = await _ops.ReadAsync("TesselAgent", "names", new JsonObject { ["ids"] = new JsonArray(id.ToString()), ["timeout"] = 3 });
        if (names["names"] is JsonObject nm && nm[id.ToString()] is { } n)
            return n is JsonObject o ? PersonOps.SaidName(o) : n.ToString();
        return "someone whose name didn't come";
    }

    /// <summary>Paste as link (the official viewer's): a link to each item cut or copied, in the folder the pane points
    /// at, named as the item; the item stays where it is, and what's cut stays on the clipboard (a link moves nothing).
    /// One pet's links in every outfit, rather than a copy in each (the blind tester's ask). Folders aren't
    /// linked, said so.</summary>
    async Task PasteLinksAsync(InvPane p)
    {
        if (_invClip.Count == 0) { Reader?.Answer("Nothing cut or copied.", keep: false); return; }
        if (FolderAt(p) is not { } folder) return;
        var made = new List<string>();
        var folders = new List<string>();
        foreach (var id in _invClip.ToList())
        {
            if (Store?.TryGetValue<InventoryBase>(id, out var n) != true || n is null) continue;
            if (n is InventoryFolder) { folders.Add(n.Name); continue; }
            var r = await _ops.DoAsync("TesselInventory", "link", new JsonObject { ["item_id"] = id.ToString(), ["folder_id"] = folder.UUID.ToString() });
            if (PersonOps.Error(r) is { } e) Answer($"No link to {n.Name}: {e}");
            else made.Add(n.Name);
        }
        var said = new List<string>();
        if (made.Count > 0) said.Add($"Linked {Join(made)} in {folder.Name}.");
        if (folders.Count > 0) said.Add($"{Join(folders)}: {(folders.Count == 1 ? "a folder" : "folders")}, and links are made only for items, so left out.");
        if (said.Count > 0) Answer(string.Join(" ", said));
        await Task.Delay(300);
        RefreshInventory(folder.UUID);
    }

    /// <summary>Control+M (or the menu's Move to and Copy to): what's chosen in this pane (Chosen), into the
    /// folder the other pane points at (the folder selected there, or the one its selected item is in).</summary>
    async Task ToOtherPaneAsync(InvPane p, bool copy)
    {
        if (!SecondOpen) { Reader?.Answer("There's one pane: Alt+4 again opens a second, to move things between folders.", keep: false); return; }
        var chosen = Chosen(p);
        bool marks = TakesMarks(p);
        if (chosen.Count == 0 || FolderAt(Other(p)) is not { } folder) return;
        if (chosen.Any(c => c.UUID == folder.UUID)) { Reader?.Answer($"{folder.Name} can't go into itself: select another folder in the other pane.", keep: false); return; }
        if (await MoveOrCopyAsync(chosen.Select(c => c.UUID).ToList(), folder, copy) && marks) Unmark(p);
    }

    /// <summary>Items and folders moved (or copied) into a folder, said, and every pane showing the folders involved
    /// refreshed; true when it went.</summary>
    async Task<bool> MoveOrCopyAsync(List<UUID> ids, InventoryFolder folder, bool copy)
    {
        var from = ids.Select(i => Store?.TryGetValue<InventoryBase>(i, out var n) == true ? n.ParentUUID : UUID.Zero).ToList();
        bool ok;
        if (!copy)
        {
            if (await ConfirmedAsync("TesselInventory", "move", new JsonObject
                {
                    ["ids"] = new JsonArray(ids.Select(i => (JsonNode)i.ToString()).ToArray()), ["folder_id"] = folder.UUID.ToString(),
                }) is not { } r) return false;
            if (PersonOps.Error(r) is { } e)
            {
                Answer($"Not moved: {e}");
                if (!AllStill(ids, from)) RefreshInventory(from.Append(folder.UUID).ToArray());
                return false;
            }
            Answer($"Moved {(ids.Count == 1 ? Store?.TryGetValue<InventoryBase>(ids[0], out var one) == true ? one.Name : "it" : $"{ids.Count} items")} into {folder.Name}.");
            ok = true;
        }
        else
        {
            int done = 0;
            foreach (var id in ids)
            {
                var r = await _ops.DoAsync("TesselInventory", "copy", new JsonObject { ["id"] = id.ToString(), ["dest_id"] = folder.UUID.ToString() });
                if (PersonOps.Error(r) is { } e) Answer($"Not copied: {e}");
                else done++;
            }
            if (done > 0) Answer($"Copied {(done == 1 ? "it" : $"{done} items")} into {folder.Name}.");
            ok = done > 0;
        }
        await Task.Delay(800);
        RefreshInventory(from.Append(folder.UUID).ToArray());
        return ok;
    }

    /// <summary>Whether they're all where they were: a move or delete of several can fail with some of them gone (its
    /// refusal says how many went), and the lists then show those where they aren't.</summary>
    bool AllStill(List<UUID> ids, List<UUID> from) =>
        ids.Zip(from).All(x => Store?.TryGetValue<InventoryBase>(x.First, out var n) == true && n!.ParentUUID == x.Second);

    void Rename(InvPane p)
    {
        if (p.Tree.SelectedNode?.Tag is not InventoryBase n) return;
        var name = Dialogs.Ask(this, $"Rename {n.Name}", "New name", n.Name);
        if (name == null || name == n.Name) { Reader?.Answer("Not renamed.", keep: false); return; }
        _ = RenameAsync(n, name);
    }

    async Task RenameAsync(InventoryBase n, string name)
    {
        var r = await _ops.DoAsync("TesselInventory", "update", new JsonObject { ["id"] = n.UUID.ToString(), ["name"] = name });
        Answer(PersonOps.Error(r) is { } e ? $"Not renamed: {e}" : $"Renamed to {name}.");
        await Task.Delay(500);
        RefreshInventory(n.ParentUUID);
    }

    async Task NewFolderAsync(InventoryFolder parent)
    {
        var name = Dialogs.Ask(this, $"New folder in {parent.Name}", "Folder name");
        if (name == null) { Reader?.Answer("No folder made.", keep: false); return; }
        var r = await _ops.DoAsync("TesselInventory", "createFolder", new JsonObject { ["name"] = name, ["parent_id"] = parent.UUID.ToString() });
        Answer(PersonOps.Error(r) is { } e ? $"No folder made: {e}" : $"Made the folder {name} in {parent.Name}.");
        await Task.Delay(500);
        RefreshInventory(parent.UUID);
    }

    async Task NewNotecardAsync(InvPane p, InventoryFolder parent)
    {
        var name = Dialogs.Ask(this, $"New notecard in {parent.Name}", "Notecard name");
        if (name == null) { Reader?.Answer("No notecard made.", keep: false); return; }
        var r = await _ops.DoAsync("TesselInventory", "createNotecard", new JsonObject { ["name"] = name, ["folder_id"] = parent.UUID.ToString(), ["text"] = "" });
        if (PersonOps.Error(r) is { } e || !UUID.TryParse(r.Str("item_id"), out var id)) { Answer($"No notecard made: {PersonOps.Error(r)}"); return; }
        RefreshInventory(parent.UUID);
        if (await _ops.Session.Inventory.ItemAsync(id, CancellationToken.None) is { } item) await OpenAsync(p, item);
    }

    async Task NewScriptAsync(InvPane p, InventoryFolder parent)
    {
        var name = Dialogs.Ask(this, $"New script in {parent.Name}", "Script name");
        if (name == null) { Reader?.Answer("No script made.", keep: false); return; }
        var r = await _ops.DoAsync("TesselInventory", "createScript", new JsonObject { ["name"] = name, ["folder_id"] = parent.UUID.ToString(), ["text"] = NewScriptText });
        if (PersonOps.Error(r) is { } e || !UUID.TryParse(r.Str("item_id"), out var id)) { Answer($"No script made: {PersonOps.Error(r)}"); return; }
        RefreshInventory(parent.UUID);
        if (await _ops.Session.Inventory.ItemAsync(id, CancellationToken.None) is { } item) await OpenAsync(p, item);
    }

    async Task DetailsAsync(InventoryItem item)
    {
        var t = Target(item);
        var p = t.Permissions.OwnerMask;
        string Rights(PermissionMask m)
        {
            var r = new List<string>();
            if ((m & PermissionMask.Copy) != 0) r.Add("copy");
            if ((m & PermissionMask.Modify) != 0) r.Add("modify");
            if ((m & PermissionMask.Transfer) != 0) r.Add("transfer");
            return r.Count == 0 ? "none" : string.Join(", ", r);
        }
        string creator = "someone";
        var made = CreatorOf(t);
        var names = await _ops.ReadAsync("TesselAgent", "names", new JsonObject { ["ids"] = new JsonArray(made.ToString()), ["timeout"] = 3 });
        if (names["names"] is JsonObject nm && nm[made.ToString()] is { } cn)
            creator = cn is JsonObject co ? PersonOps.SaidName(co, creator) : cn.ToString();
        // (a card's key in its description is its person, said as Made by, as the viewer reads it)
        var desc = string.IsNullOrWhiteSpace(t.Description) || t.Description == "(No Description)" || made != t.CreatorID ? "" : $" Description: {t.Description}.";
        Answer($"{(t.AssetType == AssetType.CallingCard ? CardName(t) : t.Name)}, {TypeWord(t)}. Yours to {Rights(p)}; the next owner may {Rights(t.Permissions.NextOwnerMask)}. "
               + $"Made by {creator}; in your inventory since {Utc(item.CreationDate).ToLocalTime().ToString("d MMMM yyyy", CultureInfo.InvariantCulture)}.{desc}");
    }

    async Task DeleteAsync(InvPane p)
    {
        var chosen = Chosen(p);
        bool marks = TakesMarks(p);
        if (chosen.Count == 0) return;
        // a row whose thing has left the inventory since it was shown (a link in Current Outfit, gone with what it linked
        // to taken off): said, and its folder read again, rather than "no such item"
        if (Store is { } store && chosen.Where(c => !store.Contains(c.UUID)).ToList() is { Count: > 0 } gone)
        {
            var cof = _ops.Session.Inventory.FolderFor(FolderType.CurrentOutfit);
            Answer(gone.Count > 1 ? $"{gone.Count} of these aren't in your inventory any more; the list is read again."
                : gone[0].ParentUUID == cof ? $"{gone[0].Name}'s link in Current Outfit went when it was taken off; the list is read again."
                : $"{gone[0].Name} isn't in your inventory any more; the list is read again.");
            if (marks) Unmark(p);
            RefreshInventory(gone.Select(c => c.ParentUUID).Distinct().ToArray());
            return;
        }
        // what's in the Trash already goes for good, the confirmation saying so
        bool forGood = chosen.All(InTrash);
        // where they were, read now: a move changes the store's own node (the tree's), so after it ParentUUID is the
        // Trash, and the folder they left kept showing them until she logged in again
        var from = chosen.Select(c => c.ParentUUID).ToList();
        var args = new JsonObject
        {
            ["ids"] = new JsonArray(chosen.Select(c => (JsonNode)c.UUID.ToString()).ToArray()), ["purge"] = forGood,
        };
        // into the Trash at once by her own key, unless she wants asking (access_confirm_trash); for good always asks, and
        // so does a Delete that didn't come from her key (DoAsync goes through the gate then)
        JsonObject? r;
        string? worn = null;
        if (!forGood && !_set.ConfirmTrash && RealInput.Acting)
        {
            worn = _ops.Session.InventoryOps.WornNote(args);
            r = await _ops.DoAsync("TesselInventory", "delete", args);
            if (PersonOps.Error(r) == null) _earcons?.Deleted();
        }
        else if ((r = await ConfirmedAsync("TesselInventory", "delete", args)) == null) return;
        var trash = _ops.Session.Inventory.FolderFor(FolderType.Trash);
        if (PersonOps.Error(r) is { } e)
        {
            Answer($"Not deleted: {e}");
            if (!AllStill(chosen.Select(c => c.UUID).ToList(), from)) RefreshInventory(from.Append(trash).ToArray());
            return;
        }
        var took = worn != null ? " Taken off first." : "";
        Answer(forGood ? $"Deleted {Named(chosen)} for good." : $"Deleted {Named(chosen)} (in the Trash).{took}");
        if (marks) Unmark(p);
        await Task.Delay(500);
        RefreshInventory(from.Append(trash).ToArray());
    }
}
