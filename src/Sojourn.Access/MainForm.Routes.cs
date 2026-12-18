using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using LibreMetaverse;
using Sojourn.Core;
using Sojourn.Access.Walk;

namespace Sojourn.Access;

/// <summary>
/// Recording a route by walking it (M3; docs/access-app.md > Walk mode > Recording a route): R in walk mode or
/// `//record` starts it, and the same words run it from walk mode's keys, the command and World's menu alike (a note, a
/// wait, take back the last, pause, save, discard). Pausing the recording and a wait in the route are told apart in
/// what's said: a pause gone on from where it began becomes a wait as long, said so with how to take it back (the blind
/// tester paused to listen and expected the route to wait, 2026-11-22). The route itself is Walk/RouteRecorder's; here it's asked a name for, saved as a
/// notecard in the inventory's Routes folder (made at the top when there's none) and said, so `//route NAME` plays it at
/// once.
/// </summary>
public sealed partial class MainForm
{
    RouteRecorder? _route;

    void StartRouteRecording(Sojourn.Session.Collision.LocalCollision rays)
    {
        var rec = _route = new RouteRecorder(_walk!, rays);
        _walk!.Recorder = rec;
        _walk.RecordKey = words => _ = RecordWordsAsync(words, key: true);
        _walk.Touched += name => rec.Touched(name);
        _cmd.Record = words => (Task)Invoke(() => RecordWordsAsync(words, key: false));
        LoadRouteFromBefore();
    }

    // --- kept on disk while it records ------------------------------------------------------------------------------
    // The route as a save would write it, in the account's state dir, written about each minute and whenever a step is
    // kept or taken back (Slow), atomically, off the window's thread; gone once saved or thrown away. One found there at
    // login is a route recorded when the app closed (a crash, or quitting while recording), kept as the route from
    // before: said once, saved by //record save NAME, dropped by //record discard, and in the way of starting another
    // until then. An hour's drive on the blind tester's PC lived only in memory until it was saved (2026-12-05).

    const string RouteFileName = "route-recording.txt";
    string _routeFile = "";
    string? _routeBefore;   // the route from before (its text), not saved yet
    readonly object _routeFileLock = new();
    int _routeFileGen;      // bumped by a delete: a write asked for before it doesn't bring the file back
    long _routeFileAsked, _routeFileWritten;
    long _routeKeptAt;
    int _routeKeptSteps = -1;
    string? _routeKeptText;

    void LoadRouteFromBefore()
    {
        _routeFile = Path.Combine(Host!.Session.StateDir, RouteFileName);
        try
        {
            if (!File.Exists(_routeFile)) return;
            var text = File.ReadAllText(_routeFile);
            if (text.Split('\n').Any(l => Commands.IsCommand(l.Trim()))) _routeBefore = text;
            else File.Delete(_routeFile);
        }
        catch (Exception e) { Host.Log.LogWarning("record: the route kept from before couldn't be read: {Error}", e.Message); }
    }

    /// <summary>Said once, a little after arriving: a route from before that wasn't saved, and how to save or drop it.</summary>
    async Task SayRouteFromBeforeAsync()
    {
        if (_routeBefore is not { } text) return;
        await Task.Delay(TimeSpan.FromSeconds(6));   // (after what comes with arriving)
        if (IsDisposed || _routeBefore == null) return;
        var (steps, region) = RouteWords(text);
        Announce($"A route you were recording wasn't saved when Sojourn Access closed ({Steps(steps)}{(region != null ? $", from {region}" : "")}). "
            + "//record save NAME saves it; //record discard throws it away.");
    }

    /// <summary>A route's text: how many steps, and the region it starts in (from its first line, as Lines writes it).</summary>
    static (int Steps, string? Region) RouteWords(string text)
    {
        var lines = text.Split('\n').Select(l => l.Trim()).ToList();
        var start = System.Text.RegularExpressions.Regex.Match(lines.FirstOrDefault() ?? "", @"^Starts in (.+), at -?\d");
        return (lines.Count(Commands.IsCommand), start.Success ? start.Groups[1].Value : null);
    }

    /// <summary>Slow's: the route being recorded written to its file, when a step was kept or taken back or a minute on
    /// (the drive so far with it), worked out and written off the window's thread, and only when its text changed.</summary>
    void KeepRouteRecording()
    {
        if (_route is not { On: true } rec || _routeFile.Length == 0) return;
        long now = Environment.TickCount64;
        int steps = rec.Steps.Count;
        if (steps == _routeKeptSteps && now - _routeKeptAt < 60_000) return;
        (_routeKeptSteps, _routeKeptAt) = (steps, now);
        var lines = rec.LinesLater();
        var (path, gen, asked) = (_routeFile, _routeFileGen, ++_routeFileAsked);
        _ = Task.Run(() =>
        {
            try
            {
                var text = string.Join("\n", lines());
                lock (_routeFileLock)
                {
                    if (gen != _routeFileGen || asked < _routeFileWritten || text == _routeKeptText) return;
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllText(path + ".tmp", text);
                    File.Move(path + ".tmp", path, overwrite: true);
                    (_routeFileWritten, _routeKeptText) = (asked, text);
                }
            }
            catch (Exception e) { Host?.Log.LogWarning("record: the route couldn't be kept on disk: {Error}", e.Message); }
        });
    }

    /// <summary>The file gone: the route saved or thrown away.</summary>
    void DeleteRouteFile()
    {
        lock (_routeFileLock)
        {
            _routeFileGen++;
            _routeKeptText = null;
            try { File.Delete(_routeFile); } catch (Exception) { }
        }
        _routeKeptSteps = -1;
    }

    ToolStripMenuItem RouteMenu()
    {
        var m = new ToolStripMenuItem("Recordi&ng a route") { Name = "menuRoute" };
        m.DropDownItems.AddRange(new ToolStripItem[]
        {
            Item("&Start, or how it's going", "R in walk mode", () => _ = RecordWordsAsync("", key: true)),
            Item("A &note here", "N in walk mode", () => _ = RecordWordsAsync("note", key: true)),
            Item("A &wait here", "Shift+P in walk mode", () => _ = RecordWordsAsync("wait", key: true)),
            Item("Take &back the last point, note or wait", "Backspace in walk mode", () => _ = RecordWordsAsync("undo", key: true)),
            Item("&Pause recording, or go on", "P in walk mode", () => _ = RecordWordsAsync("pause", key: true)),
            // (a ride someone else drives is a drive by default, anything else not hers to drive a ride: this turns it over)
            Item("Record the ride as a &drive, or as a ride", "//record drive, //record ride",
                () => _ = RecordWordsAsync(_route?.RecordedAsDrive == true ? "ride" : "drive", key: false)),
            Item("Sa&ve it", "Shift+R in walk mode", () => _ = RecordWordsAsync("save", key: true)),
            Item("&Throw it away", "//record discard", () => _ = RecordWordsAsync("discard", key: false)),
        });
        return m;
    }

    /// <summary>`//record`'s words (and the keys', as words): start, or how it's going; note [WORDS]; wait [SECONDS];
    /// undo; pause (or resume); save [NAME]; discard. <paramref name="key"/>: said with walk mode's keys rather than the
    /// commands.</summary>
    async Task RecordWordsAsync(string words, bool key)
    {
        if (_route is not { } rec) { Answer("Not in a region yet."); return; }
        var w = words.Trim();
        int sp = w.IndexOf(' ');
        var verb = (sp < 0 ? w : w[..sp]).ToLowerInvariant();
        var rest = sp < 0 ? "" : w[(sp + 1)..].Trim();
        string K(string keyWords, string command) => key ? keyWords : command;
        var undo = K("Backspace", "//record undo");

        // the route from before, not saved yet: saved or dropped before another starts (the two then never mix)
        if (!rec.On && _routeBefore is { } before)
        {
            switch (verb)
            {
                case "save" or "stop" or "end" or "finish" or "done":
                {
                    var name = rest.Length > 0 ? rest : Dialogs.Ask(this, "Save the route from before", "Route name", $"{RouteWords(before).Region ?? "Recorded"} route");
                    if (name == null) { Answer("Not saved; the route from before is still kept."); return; }
                    await SaveRouteFromBeforeAsync(before, name);
                    return;
                }
                case "discard" or "cancel":
                    _routeBefore = null;
                    DeleteRouteFile();
                    Answer($"The route from before thrown away ({Steps(RouteWords(before).Steps)}).");
                    return;
                case "help":
                    break;
                default:
                    Answer($"First the route you were recording when Sojourn Access closed, which wasn't saved ({Steps(RouteWords(before).Steps)}): "
                        + $"{K("Shift+R", "//record save NAME")} saves it; //record discard throws it away.");
                    return;
            }
        }
        if (verb is "" or "start" or "status")
        {
            if (rec.On) { Answer(RouteState(rec, key)); return; }
            if (!rec.Start()) { Answer("Not in a region yet."); return; }
            Answer("Recording a route from here. Walk it however you go: " + K(
                "R says how it's going, N adds a note, Shift+P a wait, Backspace takes back the last thing kept, P pauses recording, Shift+R saves.",
                "//record says how it's going, //record note WORDS adds a note, //record wait SECONDS a wait, //record undo takes back the last thing kept, //record pause pauses recording, //record save NAME saves."));
            return;
        }
        if (verb is "help") { await _cmd.RunAsync("//help record"); return; }
        if (!rec.On) { Answer($"Not recording a route. {K("R in walk mode", "//record")} starts one."); return; }
        switch (verb)
        {
            case "note":
            {
                var text = key && rest.Length == 0
                    ? Dialogs.Ask(this, "A note in the route", "Note, read out where the route is played (left empty: just a point here)", allowEmpty: true)
                    : rest;
                if (text == null) { Answer("No note."); return; }
                if (text.Length == 0)
                {
                    Answer(rec.PointHere() ? $"A point here: step {rec.CountSteps()}." : "There's a point here already.");
                    return;
                }
                rec.Note(text);
                Answer($"Note kept, after step {rec.CountSteps()}: {text}");
                return;
            }
            case "undo" or "back":
            {
                if (rec.Undo() is not { } gone) { Answer("Nothing to take back: the route is only where it starts."); return; }
                Answer($"Took back {gone}. {Steps(rec.CountSteps())}{LastPointWords(rec)}.");
                return;
            }
            case "wait":
            {
                var given = key && rest.Length == 0
                    ? Dialogs.Ask(this, "A wait in the route", "Seconds the route waits here when it's played", "10")
                    : rest;
                if (given == null) { Answer("No wait."); return; }
                if (WaitSeconds(given) is not { } secs)
                {
                    Answer(given.Length == 0
                        ? "//record wait SECONDS puts a wait in the route here: //record wait 20 waits 20 seconds."
                        : $"How long to wait wasn't clear: {given}. A number of seconds, as 20, or of minutes, as 2 minutes.");
                    return;
                }
                bool paused = rec.Paused;
                int s = rec.Wait(secs);
                if (s == 0) { Answer("Not in a region yet."); return; }
                Answer($"The route waits {RouteRecorder.WaitWords(s)} here{(secs > RouteRecorder.MaxWait ? " (an hour at most)" : "")}"
                    + (paused ? ", and going on from the pause adds no other wait" : "") + $"; {undo} takes it back.");
                return;
            }
            case "pause" or "resume" or "continue":
            {
                if (rec.Paused)
                {
                    var (wait, more) = rec.Resume();
                    Answer(wait > 0 ? $"Recording again. The route waits {RouteRecorder.WaitWords(wait)} here, as long as you paused; {undo} takes it back." : $"Recording again.{more}");
                }
                else if (verb == "pause")
                {
                    var (drive, moving) = rec.Pause();
                    var on = K("P", "//record resume");
                    Answer(moving ? $"Recording paused, {Steps(rec.CountSteps())}; what you ride while paused won't be in the route. {on} goes on."
                        : drive ? $"Recording paused, {Steps(rec.CountSteps())}. {on} goes on; going on from here, the drive carries on."
                        : $"Recording paused, {Steps(rec.CountSteps())}. {on} goes on; going on from here, the route waits here as long as you were paused.");
                }
                else Answer("Recording already.");
                return;
            }
            case "drive" or "ride":
                Answer(rec.KeepAs(drive: verb == "drive"));
                return;
            case "discard" or "cancel":
            {
                int n = rec.CountSteps();
                rec.Discard();
                DeleteRouteFile();
                Answer($"Route thrown away ({Steps(n)}); not recording.");
                return;
            }
            case "save" or "stop" or "end" or "finish" or "done":
            {
                bool wasPaused = rec.Paused;
                rec.Finish();
                if (rec.Steps.Count <= 1 && rec.DriveSoFar == null)
                {
                    if (!wasPaused) rec.Resume();
                    Answer("Nothing to save yet: the route is only where it starts. Still recording.");
                    return;
                }
                var name = rest.Length > 0 ? rest : Dialogs.Ask(this, "Save the route", "Route name", $"{rec.StartRegion} route");
                if (name == null)
                {
                    if (!wasPaused) rec.Resume();
                    Answer($"Not saved; still recording{(wasPaused ? ", paused" : "")}.");
                    return;
                }
                await SaveRouteAsync(rec, name, wasPaused);
                return;
            }
            default:
                // (her own word, for a log: twice on 2026-11-22 she typed one it didn't take, and the log couldn't say which)
                Host?.Log.LogInformation("record: no verb {Verb}", verb);
                Answer($"//record doesn't take {verb}. It takes: note WORDS, wait SECONDS, undo, pause, resume, drive, ride, save NAME, discard; alone, how it's going.");
                return;
        }
    }

    static string Steps(int n) => n == 1 ? "1 step" : $"{n} steps";

    /// <summary>A wait's length as typed: seconds ("20", "20 seconds", "1.5 minutes", "2 min", "1:30"), or null.</summary>
    static double? WaitSeconds(string text)
    {
        var t = text.Trim().ToLowerInvariant().Replace(',', '.');
        var mmss = System.Text.RegularExpressions.Regex.Match(t, @"^(\d+):([0-5]?\d)$");
        if (mmss.Success) return int.Parse(mmss.Groups[1].Value) * 60 + int.Parse(mmss.Groups[2].Value);
        var m = System.Text.RegularExpressions.Regex.Match(t, @"^(\d+(?:\.\d+)?)\s*(s|secs?|seconds?|m|mins?|minutes?)?$");
        if (!m.Success || !double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n) || n <= 0) return null;
        return m.Groups[2].Value.StartsWith('m') ? n * 60 : n;
    }

    string RouteState(RouteRecorder rec, bool key)
    {
        var (waits, secs) = rec.Waits();
        var waited = waits == 0 ? "" : waits == 1 ? $" (one a wait of {RouteRecorder.WaitWords(secs)})" : $" ({waits} of them waits, {RouteRecorder.WaitWords(secs)} in all)";
        var paused = !rec.Paused ? "" : rec.PausedSecs > 0 ? $", paused for {RouteRecorder.WaitWords(rec.PausedSecs)}" : ", paused";
        // (a drive being recorded: the last step, as far as it's gone)
        var driving = rec.DriveSoFar is not { } d ? ""
            : d.Driver == null ? $", the last the drive you're on, {DriveTrack.LengthWords(d.Metres)} so far"
            : $", the last the ride you're on, recorded as a drive, {DriveTrack.LengthWords(d.Metres)} so far";
        return $"Recording{paused}: {Steps(rec.CountSteps())}{waited}{driving}, {Bearings.Metres(rec.Walked)} walked{(driving.Length > 0 ? "" : LastPointWords(rec))}. "
            + (key ? "Shift+R saves." : "//record save NAME saves.");
    }

    /// <summary>"; the last point is 3 metres, seven o'clock" (or in which region).</summary>
    string LastPointWords(RouteRecorder rec)
    {
        if (rec.LastPlace() is not { } l || _ops.Client?.Network.CurrentSim is not { } sim) return "";
        if (l.Region != sim.Handle) return $"; the last point is in {l.RegionName}";
        var where = _ops.Where(new Vector3(l.Pos.X, l.Pos.Y, l.Pos.Z));
        return where == null ? "" : $"; the last point is {where}";
    }

    /// <summary>The route being recorded saved (SaveRouteCardAsync), said, with any stops left out of its drive as she
    /// waited behind the one she drove after; failing, said, and it goes on recording.</summary>
    async Task SaveRouteAsync(RouteRecorder rec, string name, bool wasPaused)
    {
        var steps = rec.StepsToSave();
        var lines = RouteRecorder.LinesOf(steps);
        var (left, behind) = rec.StopsLeftOut(steps);
        try
        {
            var said = await SaveRouteCardAsync(string.Join("\n", lines), lines.Count(Commands.IsCommand), rec.StartRegion, name);
            rec.Discard();
            DeleteRouteFile();
            Answer(left == 0 ? said
                : $"{said} Its drive leaves out the {(left == 1 ? "stop" : $"{left} stops")} where you waited behind {behind ?? "the one you drove after"}.");
        }
        catch (Exception ex)
        {
            if (!wasPaused) rec.Resume();
            Answer($"Couldn't save the route: {ex.Message}. Still recording; Shift+R tries again.");
        }
    }

    /// <summary>The route from before saved, said; failing, said, and it's still kept.</summary>
    async Task SaveRouteFromBeforeAsync(string text, string name)
    {
        var (steps, region) = RouteWords(text);
        try
        {
            var said = await SaveRouteCardAsync(text, steps, region, name);
            _routeBefore = null;
            DeleteRouteFile();
            Answer(said);
        }
        catch (Exception ex) { Answer($"Couldn't save the route from before: {ex.Message}. It's still kept; //record save NAME tries again."); }
    }

    /// <summary>A route as a notecard in Routes (a name taken there already gets a number): the words saying it's saved, with
    /// how to play it.</summary>
    async Task<string> SaveRouteCardAsync(string text, int steps, string? startRegion, string name)
    {
        var inv = Host!.Session.Inventory;
        var root = inv.FolderFor(FolderType.Root);
        await inv.EnsureLoadedAsync(root, CancellationToken.None);
        var store = _ops.Client!.Inventory.Store;
        var folder = store.GetContents(root).OfType<InventoryFolder>().FirstOrDefault(f => f.Name.Equals("Routes", StringComparison.OrdinalIgnoreCase))?.UUID;
        bool made = false;
        if (folder == null)
        {
            var f = await _ops.DoAsync("TesselInventory", "createFolder", new JsonObject { ["name"] = "Routes", ["parent_id"] = root.ToString() });
            if (PersonOps.Error(f) != null || !UUID.TryParse(f.Str("folder_id"), out var fid)) throw new InvalidOperationException(PersonOps.Error(f) ?? "no folder came back");
            folder = fid;
            made = true;
        }
        var given = name;
        name = await SaveCardInAsync(folder.Value, text, name, n => $"A route recorded in Sojourn Access, from {startRegion}: //route {n} plays it", root);
        var renamed = name != given ? $" (there's a {given} already)" : "";
        return $"Saved {name}{renamed} in {(made ? "a new folder, Routes, at the top of your inventory" : "Routes")}: {Steps(steps)}. //route {name} plays it.";
    }

    /// <summary>A notecard saved in <paramref name="folder"/> (a name taken there already gets a number, " 2" on): the name
    /// it got. Throws with the words of what went wrong.</summary>
    async Task<string> SaveCardInAsync(UUID folder, string text, string name, Func<string, string> desc, UUID? alsoRefresh = null)
    {
        var inv = Host!.Session.Inventory;
        var store = _ops.Client!.Inventory.Store;
        await inv.EnsureLoadedAsync(folder, CancellationToken.None);
        var taken = store.GetContents(folder).Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var given = name;
        for (int i = 2; taken.Contains(name); i++) name = $"{given} {i}";
        var r = await _ops.DoAsync("TesselInventory", "createNotecard", new JsonObject
        {
            ["name"] = name, ["folder_id"] = folder.ToString(), ["text"] = text, ["desc"] = desc(name),
        });
        if (PersonOps.Error(r) is { } e) throw new InvalidOperationException(e);
        try { RefreshInventory(alsoRefresh is { } other ? [other, folder] : [folder]); }
        catch (Exception x) { Host.Log.LogWarning("record: saved, the inventory's view not refreshed: {Error}", x.Message); }   // (saved all the same)
        return name;
    }

    // --- a route's copy without its stops ----------------------------------------------------------------------------

    /// <summary>The inventory's "Copy the route without its stops" on a notecard: its route saved beside it as "NAME without
    /// stops", each drive's stops on the way taken out (DriveTrack.WithoutStops: no wait, and no slowing to a crawl where
    /// they were, but for a bend), every other line as it was, `//pause` lines too (a ride's, or a wait she put in). Said
    /// with how many went and the drive's time now. For the blind tester (2026-12-17): her partner stopped often while
    /// leading her, so she could catch up, and each stop was in the drive she recorded behind him, 2747 points on one line
    /// of a notecard, too long to edit by hand with a screen reader. <paramref name="chosen"/>: what she chose (a link,
    /// maybe), whose folder it's saved in; <paramref name="card"/>, the notecard read.</summary>
    async Task CopyRouteWithoutStopsAsync(InventoryItem chosen, InventoryItem card)
    {
        var r = await _ops.ReadAsync("TesselInventory", "readNotecard", new JsonObject { ["item_id"] = card.UUID.ToString() });
        if (PersonOps.Error(r) is { } e) { Answer($"Couldn't read {card.Name}: {e}"); return; }
        var lines = (r.Str("text") ?? "").Replace("\r\n", "\n").Split('\n');
        var (without, drives, stops, secs, driveSecs) = await Task.Run(() => DriveTrack.WithoutStops(lines));
        if (stops == 0)
        {
            Answer(drives == 0 ? $"{card.Name} has no drive in it, so there are no stops to take out."
                : $"{card.Name}'s {(drives == 1 ? "drive has" : "drives have")} no stops on the way to take out.");
            return;
        }
        Host?.Log.LogInformation("route: a copy without stops: {Drives} drives, {Stops} stops, {Secs} s of waiting taken out, {DriveSecs:0} s of driving now",
            drives, stops, secs, driveSecs);
        try
        {
            var name = await SaveCardInAsync(chosen.ParentUUID, string.Join("\n", without), $"{card.Name} without stops",
                n => $"{card.Name}, its drives without their stops: //route {n} plays it");
            var folder = _ops.Client?.Inventory.Store is { } store && store.Contains(chosen.ParentUUID) ? store[chosen.ParentUUID].Name : null;
            Answer($"Saved {name}{(folder != null ? $" in {folder}" : "")}, beside {card.Name}: {(stops == 1 ? "1 stop" : $"{stops} stops")} taken out of its "
                + $"{(drives == 1 ? "drive" : "drives")} ({RouteRecorder.WaitWords(secs)} of waiting), so it drives on through where they were, slowing only for a bend; "
                + $"about {RouteRecorder.WaitWords(Math.Max(1, (int)Math.Round(driveSecs)))} of driving now. //route {name} plays it.");
        }
        catch (Exception ex) { Answer($"Couldn't save a copy of {card.Name} without its stops: {ex.Message}"); }
    }
}
