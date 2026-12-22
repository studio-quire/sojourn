using LibreMetaverse;
using Microsoft.Extensions.Logging;
using Sojourn.Access.Sound;
using Sojourn.Access.Walk;
using Sojourn.Session;
using Sojourn.Session.Social;

namespace Sojourn.Access;

/// <summary>
/// A sound of its own for someone's IMs, or a group's chat (Sound/ImSounds.cs): "IM sound for NAME..." on the
/// Applications key of a person nearby, a friend and an IM's tab, "Group sound for NAME..." on a group and a group
/// chat's tab, each opening the list of sounds, played as she moves through it; //imsound NAME SOUND too. The list has
/// the made sounds, then the sounds in her inventory, the newest first, with Find to narrow them
/// (Sound/InventorySounds.cs shapes and keeps those).
/// </summary>
public sealed partial class MainForm
{
    InventorySounds? _invSounds;

    /// <summary>With the session's audio: the inventory sounds someone has made ready (from their copies kept on disk,
    /// fetched where a copy is gone), and the settings' hooks for the agent API's access_im_sounds.</summary>
    void StartImSounds(SessionHost host)
    {
        _invSounds = new InventorySounds(_opt.BaseDir, host.Audio, () => Host?.Session, line => host.Log.LogInformation("{Line}", line));
        if (_earcons != null)
        {
            _earcons.Inventory = _invSounds;
            _earcons.Missing = (asset, e) => BeginInvoke(() => MissingImSound(asset, e));
        }
        _set.FindInventorySound = FindInventorySound;
        _set.ImSoundsChanged = () => BeginInvoke(KeptImSounds);
        KeptImSounds();
    }

    /// <summary>The inventory sounds someone has ready and kept on disk; those nobody has let go.</summary>
    void KeptImSounds()
    {
        if (_invSounds is not { } sounds) return;
        var inUse = _set.ImSoundAssets();
        sounds.Tidy(inUse);
        foreach (var asset in inUse)
            _ = sounds.PrepareAsync(asset).ContinueWith(t => { if (t.Result != null) sounds.Keep(asset); }, TaskContinuationOptions.OnlyOnRanToCompletion);
    }

    /// <summary>Someone's sound from her inventory couldn't be had for their IM (its kept copy gone, the grid not giving
    /// it), so the usual one played: said once, until it plays again.</summary>
    void MissingImSound(UUID asset, FeedEntry e)
    {
        var sound = _set.ImSoundWords(asset.ToString());
        Announce(e.Kind == FeedKind.Group
            ? $"The {e.SessionName ?? "group"} group chat's sound, {sound}, couldn't be fetched from Second Life, so the usual one played. It's tried again at its next line."
            : $"{e.Name}'s IM sound, {sound}, couldn't be fetched from Second Life, so the usual one played. It's tried again at their next IM.");
    }

    /// <summary>A sound item in her inventory: its name, the folder it's in (null: kept, but not found in her inventory,
    /// which is only said as gone when it had all loaded), its asset and when it came.</summary>
    sealed record InvSound(string Name, string? Folder, UUID Asset, DateTime Made, bool Loading = false)
    {
        public string Words => Folder != null ? $"{Name}, in {Folder}" : Loading ? $"{Name}, from your inventory" : $"{Name}, no longer in your inventory";
    }

    List<InvSound> InventorySoundItems() => InventorySoundItems(out _);

    /// <summary>The sound items in her inventory as far as it's loaded (Trash left out, links followed), one per sound and
    /// name, the newest first: what was just unboxed is at the top. One whose asset key the grid didn't give can't be
    /// fetched, so it's left out and counted (keyless).</summary>
    List<InvSound> InventorySoundItems(out int keyless)
    {
        keyless = 0;
        if (Store?.RootFolder is not { } root || _ops.Session.Inventory is not { } inv) return new();
        var seen = new HashSet<(UUID, string)>();
        var all = new List<InvSound>();
        foreach (var item in inv.ItemsInStore(root.UUID))
        {
            var it = item.AssetType == AssetType.Link && inv.Node(item.AssetUUID) is InventoryItem target ? target : item;
            if (it.AssetType != AssetType.Sound) continue;
            if (it.AssetUUID == UUID.Zero) { keyless++; continue; }
            if (!seen.Add((it.AssetUUID, it.Name))) continue;
            all.Add(new(it.Name, inv.Node(item.ParentUUID)?.Name ?? "your inventory", it.AssetUUID, it.CreationDate));
        }
        return all.OrderByDescending(s => s.Made).ToList();
    }

    /// <summary>A kept inventory sound whose item was renamed is said by its new name: the first item with that sound,
    /// where none still has the name kept.</summary>
    void RenamedImSounds(List<InvSound> inv)
    {
        foreach (var asset in _set.ImSoundAssets())
        {
            var key = asset.ToString();
            var items = inv.Where(s => s.Asset == asset).ToList();
            if (items.Count > 0 && !items.Any(s => s.Name == _set.ImSoundWords(key))) _set.RenameImSound(key, items[0].Name);
        }
    }

    /// <summary>An inventory sound in words: the key of its item or its asset, its whole name, or one whose name has all
    /// the words (the newest first). For the agent API's setting (any thread) and //imsound.</summary>
    (UUID Asset, string Name)? FindInventorySound(string words) => FindInventorySound(words, InventorySoundItems(), loose: true);

    static (UUID Asset, string Name)? FindInventorySound(string words, List<InvSound> items, bool loose)
    {
        if (UUID.TryParse(words.Trim(), out var key) && key != UUID.Zero)
            return items.FirstOrDefault(s => s.Asset == key) is { } byAsset ? (byAsset.Asset, byAsset.Name) : null;
        var w = ImSounds.Plain(words);
        if (w.Length == 0) return null;
        var hit = items.FirstOrDefault(s => ImSounds.Plain(s.Name) == w);
        if (hit == null && loose)
        {
            var parts = w.Split(' ');
            hit = items.FirstOrDefault(s => s.Name.StartsWith(w, StringComparison.OrdinalIgnoreCase))
                ?? items.FirstOrDefault(s => parts.All(p => s.Name.Contains(p, StringComparison.OrdinalIgnoreCase)));
        }
        return hit != null ? (hit.Asset, hit.Name) : null;
    }

    /// <summary>The list of sounds for someone (or a group), each heard as she reaches it; the one chosen is kept. The made
    /// sounds, then hers from her inventory, each shaped as it would play and fetched where she stops (not each one held
    /// arrows pass), the one sounding stopped as she moves on.</summary>
    async void ChooseImSound(UUID id, string name, bool group)
    {
        if (_earcons is not { } earcons) return;
        var made = ImSounds.All;
        var inv = InventorySoundItems(out int keyless);
        // (whether Second Life gives every sound item's asset key, seen in the log if she misses one in the list)
        Host?.Log.LogInformation("im sounds: the list opened with {Count} from the inventory{Keyless}", inv.Count,
            keyless > 0 ? $"; {keyless} sound items without an asset key left out" : "");
        RenamedImSounds(inv);
        // (her inventory takes 40 s or so to load after a login: until then, what isn't found may only not have come yet)
        bool loading = _ops.Session.Inventory.Loading is { IsCompleted: false };
        int listed = inv.Count;
        var now = _set.ImSoundOf(id);
        // a kept sound whose item is gone is still hers to keep
        if (ImSounds.IsAsset(now, out var nowAsset) && !inv.Any(s => s.Asset == nowAsset))
            inv.Insert(0, new(_set.ImSoundWords(now!), null, nowAsset, DateTime.MaxValue, loading));
        var names = new List<string> { group ? "the usual group chat sound" : "the usual IM sound" };
        names.AddRange(made.Select(s => s.Name));
        names.AddRange(inv.Select(s => s.Words));
        int current = ImSounds.IsAsset(now, out _) ? 1 + made.Length + inv.FindIndex(s => s.Asset == nowAsset)
            : Array.FindIndex(made, s => s.Name == now) + 1;   // (none: 0, the usual one)
        var usual = group ? CueSounds.Cue.EarGroup : CueSounds.Cue.EarIm;
        if (loading)
            Reader?.Answer(listed == 0 ? $"{made.Length} sounds. Your inventory is still loading, so its sounds aren't listed yet."
                : $"{made.Length} sounds, then {listed} from your inventory, which is still loading, so more may come. Find, Alt+F, narrows the list.", keep: false);
        else if (inv.Count > 0)
            Reader?.Answer($"{made.Length} sounds, then {inv.Count} from your inventory, the newest first. Find, Alt+F, narrows the list.", keep: false);

        int wanted = -1;
        bool open = true;
        UUID sounding = UUID.Zero;
        async void Play(int i)
        {
            wanted = i;
            if (sounding != UUID.Zero) { _walk?.Sounds.StopOwn(InventorySounds.BankId(sounding)); sounding = UUID.Zero; }
            if (i <= made.Length) { earcons.Try(i == 0 ? usual : made[i - 1].Cue, group); return; }
            if (_invSounds is not { } sounds) return;
            var asset = inv[i - 1 - made.Length].Asset;
            if (sounds.Ready(asset) == null)
            {
                await Task.Delay(200);
                if (wanted != i || !open) return;
            }
            var shaped = await sounds.PrepareAsync(asset);
            if (wanted != i || !open) return;
            if (shaped == null) { Reader?.Answer("That sound couldn't be fetched from Second Life.", keep: false); return; }
            sounding = asset;
            earcons.TryOwn(asset, group);
        }
        var pick = Dialogs.ChooseSound(this, $"{(group ? "Group" : "IM")} sound for {name}", names, current, Play, t => Reader?.Answer(t, keep: false));
        open = false;
        if (pick is not { } p)
        {
            Reader?.Answer("Not changed.", keep: false);
            _invSounds?.Tidy(_set.ImSoundAssets());
            return;
        }
        if (p <= made.Length) { SetImSound(id, name, group, p == 0 ? null : made[p - 1].Name); return; }
        await GiveInventorySoundAsync(id, name, group, inv[p - 1 - made.Length].Asset, inv[p - 1 - made.Length].Name, play: false);
    }

    /// <summary>A sound from her inventory given to someone: shaped (fetched if it wasn't heard in the list), kept on disk,
    /// set; said with how much of it plays where it's long.</summary>
    async Task GiveInventorySoundAsync(UUID id, string name, bool group, UUID asset, string soundName, bool play)
    {
        if (_invSounds is not { } sounds) return;
        var shaped = sounds.Ready(asset);
        if (shaped == null)
        {
            Reader?.Answer($"Getting {soundName} from Second Life.", keep: false);
            shaped = await sounds.PrepareAsync(asset);
        }
        if (shaped == null)
        {
            Answer($"{soundName} couldn't be fetched from Second Life, so {(group ? $"{name} group chat's" : $"{name}'s")} sound hasn't changed.");
            sounds.Tidy(_set.ImSoundAssets());
            return;
        }
        sounds.Keep(asset);
        SetImSound(id, name, group, asset.ToString(), soundName, shaped);
        if (play) _earcons?.TryOwn(asset, group);
    }

    void SetImSound(UUID id, string name, bool group, string? sound, string? soundName = null, InventorySounds.Shaped? shaped = null)
    {
        _set.SetImSound(id, sound, soundName);
        _invSounds?.Tidy(_set.ImSoundAssets());
        var line = $"{(group ? $"{name} group chat" : $"IMs from {name}")}: {ImSoundSaid(sound)}.";
        if (shaped is { Cut: true })
            line += $" It's {Seconds(shaped.Seconds)} long, so its first {InventorySounds.MaxSeconds:0.#} seconds play.";
        if (sound != null && _set.EarconLevel(group ? "group" : "im") <= 0)
            line += group ? " Group chat sounds are off: Alt+0, Sounds, Group chat sound, turns them on." : " IM sounds are off: Alt+0, Sounds, IM sound, turns them on.";
        // chosen from their conversation, where it's most likely tried next and stays quiet
        else if (sound != null && !group && !_set.ImSoundHere && _areas.SelectedTab == _conversationsPage && _conversations.SelectedTab?.Tag is Conversation { Group: false } cv && cv.Other == id)
            line += " It plays while you're anywhere but in this conversation; Alt+0, Sounds, IM sound in the conversation you're in too, has it play here as well.";
        Answer(line);
    }

    string ImSoundSaid(string? sound) => sound == null ? "the usual sound"
        : ImSounds.IsAsset(sound, out _) ? $"{_set.ImSoundWords(sound)}, from your inventory" : sound;

    static string Seconds(double s) => s >= 2.95 ? $"{Math.Round(s)} seconds" : $"{s:0.#} seconds";

    static string SoundItemText(string? name, bool group) =>
        $"{(group ? "Group" : "IM")} &sound{(name != null ? $" for {name.Replace("&", "&&")}" : "")}...";

    /// <summary>"IM sound for NAME..." (a group's "Group sound for NAME...") added to a list's menu, named for whoever
    /// is selected as it opens.</summary>
    void SoundItem(ContextMenuStrip menu, Func<(UUID Id, string Name)?> who, bool group)
    {
        var item = new ToolStripMenuItem(SoundItemText(null, group)) { Name = "imSoundItem" };
        item.Click += (_, _) => { if (who() is { } w) ChooseImSound(w.Id, w.Name, group); };
        menu.Opening += (_, _) => item.Text = SoundItemText(who()?.Name, group);
        menu.Items.Add(item);
    }

    /// <summary>A conversation's Applications key (in its message box or history): its sound, then what Windows' edit
    /// menu had, which this menu takes the place of.</summary>
    void ConversationMenu(Conversation cv)
    {
        void Show(TextBox box)
        {
            var menu = new ContextMenuStrip { Name = "conversationMenu", AccessibleName = "Actions" };
            void Add(string text, string key, Action act) => menu.Items.Add(new ToolStripMenuItem(text, null, (_, _) => act()) { ShortcutKeyDisplayString = key });
            var name = cv.Group && cv.Title.EndsWith(" (group)") ? cv.Title[..^8] : cv.Title;
            var id = cv.Group ? (UUID.TryParse(cv.SessionId, out var g) ? g : UUID.Zero) : cv.Other;
            // someone's IM: the same as their name has in any list; a group's: its sound. The editing items after them
            // have no letters then, the person's own items having those
            bool person = !cv.Group && id != UUID.Zero;
            if (person) AddPersonItems(menu, id, name);
            else if (id != UUID.Zero) menu.Items.Add(new ToolStripMenuItem(SoundItemText(name, cv.Group), null, (_, _) => ChooseImSound(id, name, cv.Group)) { Name = "imSoundItem" });
            // (Radegast's group chat has its participant list beside it)
            if (cv.Group && id != UUID.Zero) menu.Items.Add(new ToolStripMenuItem("Who's in the c&hat...", null, (_, _) => _ = GroupPeopleAsync(new MyGroup(id, name), chat: true)));
            // a group's or conference's call (a person's is among their actions; MainForm.Calls.cs)
            if (!person && ConversationCallItem(cv) is { } call) menu.Items.Add(call);
            if (!person) menu.Items.Add(new ToolStripMenuItem("Chat lo&g", null, (_, _) => ChatLogOf(cv.SessionId, name)));
            if (id != UUID.Zero || !person) menu.Items.Add(new ToolStripSeparator());
            if (!box.ReadOnly) Add(person ? "Cut" : "Cu&t", "Control+X", box.Cut);
            Add(person ? "Copy" : "&Copy", "Control+C", box.Copy);
            if (!box.ReadOnly) Add(person ? "Paste" : "&Paste", "Control+V", box.Paste);
            Add(person ? "Select all" : "Select &all", "Control+A", box.SelectAll);
            menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
            menu.Show(box, new Point(10, Math.Min(box.Height, 40)));
            Mnemonics.Fix(menu);
        }
        if (cv.Input is LineBox input) input.AppsMenu = () => Show(cv.Input);
        if (cv.History is LineBox history) history.AppsMenu = () => Show(cv.History);
    }

    /// <summary>//imsound: NAME SOUND gives someone (or a group) a sound, a made one or one in her inventory by its name;
    /// NAME alone says theirs; nothing lists the sounds and who has one. The name is looked for among open conversations,
    /// friends, people nearby and groups.</summary>
    async Task ImSoundWordsAsync(string words)
    {
        var w = words.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (w.Length == 0)
        {
            RenamedImSounds(InventorySoundItems());
            var given = _set.ImSoundFor.Select(kv => UUID.TryParse(kv.Key, out var id) ? $"{NameOf(id)}: {ImSoundSaid(kv.Value)}" : null).OfType<string>().ToList();
            Answer($"IM sounds: {ImSounds.Names}, or any sound in your inventory by its name. {(given.Count > 0 ? $"Given: {string.Join("; ", given)}." : "Nobody has one yet.")} "
                + "//imsound NAME SOUND gives one (usual: the usual sound); a person's Applications key has IM sound for them, where each can be heard.");
            return;
        }
        var everyone = await SoundCandidatesAsync();
        var inv = InventorySoundItems();
        RenamedImSounds(inv);
        // the sound is the last words, the name what comes before: the longest that's a sound by its whole name (a made
        // one before one in her inventory), then the longest that's the start of an inventory sound's name or has all its
        // words, each only where what's left names someone
        (UUID Id, string Name, bool Group) who = default;
        string? sound = null, soundName = null;
        for (int pass = 0; pass < 2 && sound == null; pass++)
            for (int k = w.Length - 1; k >= 1 && sound == null; k--)
            {
                var tail = string.Join(' ', w[^k..]);
                (string Sound, string? Name)? found = pass == 0 && ImSounds.Find(tail) is { } made ? (made, null)
                    : FindInventorySound(tail, inv, loose: pass == 1) is { } item ? (item.Asset.ToString(), item.Name) : null;
                if (found is { } f && MatchWho(everyone, string.Join(' ', w[..^k])) is { } m) { who = m; (sound, soundName) = f; }
            }
        if (sound == null)
        {
            if (MatchWho(everyone, words) is { } only)
                Answer($"{(only.Group ? $"{only.Name} group chat" : $"IMs from {only.Name}")}: {ImSoundSaid(_set.ImSoundOf(only.Id))}.");
            else Answer(w.Length > 1
                ? $"No sound or person called that: the sounds are {ImSounds.Names}, usual, or a sound in your inventory by its name."
                : $"No one called {words} in your conversations, friends, groups or nearby.");
            return;
        }
        if (ImSounds.IsAsset(sound, out var asset)) { await GiveInventorySoundAsync(who.Id, who.Name, who.Group, asset, soundName!, play: true); return; }
        SetImSound(who.Id, who.Name, who.Group, sound.Length == 0 ? null : sound);
        if (sound.Length > 0 && ImSounds.CueOf(sound) is { } cue) _earcons?.Try(cue, who.Group);
    }

    /// <summary>Someone (or a group) by name among those a sound can be given to (also how //block, //call and the like
    /// find someone by name).</summary>
    async Task<(UUID Id, string Name, bool Group)?> FindForSoundAsync(string name) => MatchWho(await SoundCandidatesAsync(), name);

    /// <summary>Everyone (and every group) a sound can be given to, by every form of their name: open conversations first,
    /// then friends, people nearby, groups.</summary>
    async Task<List<(UUID Id, string Name, bool Group, string Match)>> SoundCandidatesAsync()
    {
        var all = new List<(UUID Id, string Name, bool Group, string Match)>();
        void Add(UUID id, string said, bool group, IEnumerable<string>? forms = null)
        {
            foreach (var f in (forms ?? Array.Empty<string>()).Prepend(said).Distinct()) all.Add((id, said, group, f));
        }
        var names = Host?.Session.Names;
        foreach (var cv in _convs.Values.Where(c => !c.Builders))
        {
            if (cv.Group && UUID.TryParse(cv.SessionId, out var g)) Add(g, cv.Title.EndsWith(" (group)") ? cv.Title[..^8] : cv.Title, true);
            else if (!cv.Group && cv.Other != UUID.Zero) Add(cv.Other, cv.Title, false, names?.Forms(cv.Other));
        }
        if (_ops.Client is { } c)
            foreach (var f in c.Friends.FriendList.Values) Add(f.UUID, names?.Complete(f.UUID, f.Name ?? "") ?? f.Name ?? "", false, names?.Forms(f.UUID));
        foreach (var p in await _ops.PeopleAsync(512)) Add(p.Id, p.Name, false, p.Names);
        if (Host != null) foreach (var g in Host.Session.State.Groups.Values) Add(g.ID, g.Name, true);
        return all;
    }

    /// <summary>Someone (or a group) by name: a whole name before one starting so, before one containing the words. A
    /// person matches by any form of their name (the one said, the username, the display name as written or in plain
    /// letters) and is named as names are said.</summary>
    static (UUID Id, string Name, bool Group)? MatchWho(List<(UUID Id, string Name, bool Group, string Match)> all, string name)
    {
        var n = name.Trim();
        if (n.Length == 0) return null;
        var plainWords = Sojourn.Core.World.PlainName.Of(n);
        bool Is(string s, string w) => s.Equals(w, StringComparison.OrdinalIgnoreCase);
        bool Starts(string s, string w) => s.StartsWith(w, StringComparison.OrdinalIgnoreCase)
            || s.Split(' ', '.').Any(part => part.StartsWith(w, StringComparison.OrdinalIgnoreCase));
        bool Has(string s, string w) => s.Contains(w, StringComparison.OrdinalIgnoreCase);
        (UUID Id, string Name, bool Group, string Match) hit = default;
        foreach (var test in new Func<string, string, bool>[] { Is, Starts, Has })
            foreach (var w in new[] { n, plainWords }.Where(w => w.Length > 0).Distinct())
                if (hit.Id == UUID.Zero) hit = all.FirstOrDefault(a => a.Match.Length > 0 && test(a.Match, w));
        return hit.Id == UUID.Zero ? null : (hit.Id, hit.Name, hit.Group);
    }

    /// <summary>A person's or group's name for //imsound's list (a group's said so).</summary>
    string NameOf(UUID id) => Host?.Session.State.Groups.TryGetValue(id, out var g) == true ? $"{g.Name} (group)"
        : Host?.Session.Names.Complete(id, "someone not known by name yet") ?? id.ToString();
}
