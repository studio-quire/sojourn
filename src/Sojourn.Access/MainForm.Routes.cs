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
/// tester paused to listen and expected the route to wait). The route itself is Walk/RouteRecorder's; here it's asked a name for, saved as a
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
        _cmd.SaveBeside = (card, text, name) => (Task<(string, string?)>)Invoke(() => SaveBesideAsync(card, text, name));
        _cmd.Record = words => (Task)Invoke(() => RecordWordsAsync(words, key: false));
        LoadRouteFromBefore();
        _cmd.KeepRoutesIn(Host!.Session.StateDir);
        // (a spell begun while recording: the file is left as it was before it, KeepRouteRecording)
        Host.Session.Private.Changed += (on, _, _) => { if (on) BeginInvoke(() => { if (rec.On) _routeInSpell = true; }); };
    }

    // --- kept on disk while it records ------------------------------------------------------------------------------
    // The route as a save would write it, in the account's state dir, written about each minute and whenever a step is
    // kept or taken back (Slow), atomically, off the window's thread; gone once saved or thrown away. One found there at
    // login is a route recorded when the app closed (a crash, or quitting while recording), kept as the route from
    // before: said once, saved by //record save NAME, dropped by //record discard, and in the way of starting another
    // until then. An hour's drive on the blind tester's PC lived only in memory until it was saved.
    // Nothing from an incognito spell is kept (docs/decisions.md > Incognito): once one has been on while it records, the
    // file isn't written again for that recording, so after a crash only what came before the spell is offered. Saving it
    // herself (Shift+R, //record save) is her own act, and saves it whole. Until Neon's audit of one day the spell's
    // steps were written each minute like any others.

    const string RouteFileName = "route-recording.txt";
    string _routeFile = "";
    string? _routeBefore;   // the route from before (its text), not saved yet
    long _routeSavingSince; // a save on its way to the inventory, since when (0: none)
    readonly object _routeFileLock = new();
    int _routeFileGen;      // bumped by a delete: a write asked for before it doesn't bring the file back
    long _routeFileAsked, _routeFileWritten;
    long _routeKeptAt;
    int _routeKeptSteps = -1;
    string? _routeKeptText;
    bool _routeInSpell;     // an incognito spell has been on while this recording went on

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
        await Task.Delay(TimeSpan.FromSeconds(6));   // (after what comes with arriving)
        if (!IsDisposed && _cmd.KeptRouteWords() is { } kept) Announce(kept);   // (a route played: Commands.RouteKept.cs)
        if (_routeBefore is not { } text) return;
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
        if (Host?.Session.Private.On == true) _routeInSpell = true;
        if (_routeInSpell) return;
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
            Item("The assistant's last &answer as a note here", "Shift+N in walk mode", () => _ = RecordWordsAsync("answer", key: true)),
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

        // (a save takes seconds, more in parts, with nothing said till it's done: Shift+R pressed again saved the route a
        // second time, and what was recorded meanwhile after P went as the save ended)
        if (_routeSavingSince != 0 && Environment.TickCount64 - _routeSavingSince < 180_000 && verb != "help") { Answer("Still saving the route: a moment."); return; }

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
            _routeInSpell = Host?.Session.Private.On == true;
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
            // the assistant's last answer as a note, hers to trim first: a tour's descriptions, which took describing, copying the
            // answer, N and pasting it (the blind tester's tour)
            case "answer":
            {
                if (Host == null || LastAssistantAnswer() is not { } said) { Answer($"The assistant hasn't answered anything yet. Describe a place first, then {K("Shift+N", "//record answer")} puts what it said in the route."); return; }
                // (still answering, the last answer is as far as it's got, or the one before: a note is heard each time the route is played)
                if (Host.Assistant.Panel.Read(p => p.Working)) { Answer($"The assistant's still answering. Once it's done, {K("Shift+N", "//record answer")} puts what it said in the route."); return; }
                var one = string.Join(" ", said.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));   // (a note is one line)
                var text = key ? Dialogs.Ask(this, "The assistant's last answer, as a note in the route", "Note, read out where the route is played. Change what you like; Enter keeps it", one) : one;
                if (string.IsNullOrWhiteSpace(text)) { Answer("No note."); return; }
                text = text.Trim();
                rec.Note(text);
                int count = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
                Answer($"The assistant's words kept as a note, after step {rec.CountSteps()}: {count} {(count == 1 ? "word" : "words")}.");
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
                // (her own word, for a log: twice one day she typed one it didn't take, and the log couldn't say which)
                Host?.Log.LogInformation("record: no verb {Verb}", verb);
                // ("delete" is taken for neither: once she then typed undo, once discard)
                if (verb is "delete" or "remove") { Answer($"{undo} takes back the last thing kept; //record discard throws the whole route away."); return; }
                if (Typos.Closest(verb, RecordVerbs) is { } meant) { Answer($"//record doesn't take {verb}. Did you mean //record {meant}?"); return; }
                Answer($"//record doesn't take {verb}. It takes: note WORDS, wait SECONDS, undo, pause, resume, drive, ride, save NAME, discard; alone, how it's going.");
                return;
        }
    }

    static readonly string[] RecordVerbs = { "note", "wait", "undo", "pause", "resume", "drive", "ride", "save", "discard" };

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
        _routeSavingSince = Environment.TickCount64;
        try
        {
            var said = await SaveRouteCardAsync(string.Join("\n", lines), lines.Count(Commands.IsCommand), rec.StartRegion, name);
            rec.Discard();
            DeleteRouteFile();
            said += TeleportsIn(lines);
            Answer(left == 0 ? said
                : $"{said} Its drive leaves out the {(left == 1 ? "stop" : $"{left} stops")} where you waited behind {behind ?? "the one you drove after"}.");
        }
        catch (Exception ex)
        {
            if (!wasPaused) rec.Resume();
            Answer($"Couldn't save the route: {ex.Message}. Still recording; Shift+R tries again.");
        }
        finally { _routeSavingSince = 0; }
    }

    /// <summary>The steps that teleport her within a region, said as it's saved: played, they do it out of nowhere, where she may only
    /// have been catching up with whoever she followed (the blind tester's trail: she wondered who had moved her).</summary>
    static string TeleportsIn(IReadOnlyList<string> lines)
    {
        var at = lines.Where(Commands.IsCommand).Select((l, i) => (Line: l, Step: i + 1))
            .Where(x => x.Line.TrimStart().StartsWith("//go tp ", StringComparison.OrdinalIgnoreCase)).Select(x => x.Step).ToList();
        if (at.Count == 0) return "";
        const int named = 5;
        var steps = at.Count == 1 ? $"Step {at[0]} is a teleport" : at.Count <= named ? $"Steps {string.Join(", ", at.SkipLast(1))} and {at[^1]} are teleports" : $"{at.Count} of its steps are teleports, the first step {at[0]}";
        return $" {steps}, as you teleported there: to be walked there instead, take the tp out of {(at.Count == 1 ? "that line" : "those lines")} in the notecard, so //go tp xyz is //go xyz.";
    }

    /// <summary>The route from before saved, said; failing, said, and it's still kept.</summary>
    async Task SaveRouteFromBeforeAsync(string text, string name)
    {
        var (steps, region) = RouteWords(text);
        _routeSavingSince = Environment.TickCount64;
        try
        {
            var said = await SaveRouteCardAsync(text, steps, region, name);
            _routeBefore = null;
            DeleteRouteFile();
            Answer(said);
        }
        catch (Exception ex) { Answer($"Couldn't save the route from before: {ex.Message}. It's still kept; //record save NAME tries again."); }
        finally { _routeSavingSince = 0; }
    }

    /// <summary>A route as a notecard in Routes (a name taken there already gets a number): the words saying it's saved, with
    /// how to play it. One too long for a notecard is saved in parts that play on into each other (Walk/RouteParts.cs):
    /// "NAME part 1", "NAME part 2" and so on, all or none (a part that fails takes back the ones saved before it), said
    /// as saved in parts with why.</summary>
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
        var where = made ? "a new folder, Routes, at the top of your inventory" : "Routes";
        var given = name;
        if (System.Text.Encoding.UTF8.GetByteCount(text) > PartBytes && await SaveRoutePartsAsync(folder.Value, text, steps, startRegion, name, where, root) is { } inParts)
            return inParts;
        name = await SaveCardInAsync(folder.Value, text, name, n => $"A route recorded in Sojourn Access, from {startRegion}: //route {n} plays it", root);
        var renamed = name != given ? $" (there's a {given} already)" : "";
        return $"Saved {name}{renamed} in {where}: {Steps(steps)}. //route {name} plays it.";
    }

    /// <summary>The most a route's notecard is given (RouteParts.MostBytes; SOJOURN_ROUTE_PART_BYTES sets it for the
    /// scripted test, so a short route comes out in parts).</summary>
    static int PartBytes => int.TryParse(Environment.GetEnvironmentVariable("SOJOURN_ROUTE_PART_BYTES"), out var b) && b >= 200
        ? Math.Min(b, RouteParts.MostBytes) : RouteParts.MostBytes;

    /// <summary>A route too long for one notecard saved as parts (Walk/RouteParts.cs) under a name nothing in the folder
    /// has, nor any of its parts (else "NAME 2" on), so `//route NAME` finds its first part. All or none: a part that
    /// fails takes back those saved before it (made moments ago by this save), and the error says which. Null when it
    /// fits one after all (its blank lines and spaces left out).</summary>
    async Task<string?> SaveRoutePartsAsync(UUID folder, string text, int steps, string? startRegion, string name, string where, UUID root)
    {
        var inv = Host!.Session.Inventory;
        var store = _ops.Client!.Inventory.Store;
        await inv.EnsureLoadedAsync(folder, CancellationToken.None);
        var taken = store.GetContents(folder).Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var lines = text.Replace("\r\n", "\n").Split('\n');
        // (an inventory name holds 63 characters: room for " part 12")
        var given = name = name.Length > 54 ? name[..54].TrimEnd() : name;
        RouteParts.Split split;
        for (int i = 2; ; i++)
        {
            // (off the window's thread: an evening's route, its drives read at each cut, took 0.2 s on the main PC)
            split = await Task.Run(() => RouteParts.SplitAsync(lines, name, _cmd.RegionNameAsync, PartBytes));
            int n = split.Parts.Count;
            if (n == 1) return null;
            if (!taken.Contains(name) && !Enumerable.Range(1, n).Any(k => taken.Contains(RouteParts.PartName(name, k)))) break;
            name = $"{given} {i}";
        }
        int count = split.Parts.Count;
        Host.Log.LogInformation("record: {Bytes} bytes, cut into {Parts} parts of {Sizes} bytes{Cut}", System.Text.Encoding.UTF8.GetByteCount(text), count,
            string.Join(", ", split.Parts.Select(RouteParts.Bytes)), split.DrivesCut > 0 ? $", {split.DrivesCut} drives cut into pieces" : "");
        var saved = new List<UUID>();
        for (int k = 1; k <= count; k++)
        {
            var part = RouteParts.PartName(name, k);
            var desc = $"Part {k} of {count} of a route recorded in Sojourn Access, from {startRegion}: //route {name} plays it";
            var r = await _ops.DoAsync("TesselInventory", "createNotecard", new JsonObject
            {
                ["name"] = part, ["folder_id"] = folder.ToString(), ["text"] = string.Join("\n", split.Parts[k - 1]),
                ["desc"] = desc.Length <= 127 ? desc : desc[..127],   // (what an inventory description holds)
            });
            if (PersonOps.Error(r) is { } e)
            {
                // (the parts saved already are this save's own, seconds old: taken back, so trying again starts clean
                // rather than leaving parts that go on into one that isn't there)
                foreach (var id in saved)
                {
                    try { await _ops.Client!.Inventory.RemoveItemAsync(id, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)); }
                    catch (Exception x) { Host.Log.LogWarning("record: part of a failed save not taken back: {Error}", x.Message); }
                }
                RefreshAfterSave(folder, root);
                throw new InvalidOperationException($"saving part {k} of {count} failed: {e.Replace("saving the notecard failed: ", "")}");
            }
            if (UUID.TryParse(r.Str("item_id"), out var made)) saved.Add(made);
        }
        RefreshAfterSave(folder, root);
        var renamed = name != given ? $" (there's a {given} already)" : "";
        var cut = split.DrivesCut switch
        {
            0 => "",
            1 => " A drive too long for one notecard is cut where one part goes on into the next, so the vehicle stops there a moment.",
            var d => $" {d} drives too long for one notecard are cut where one part goes on into the next, so the vehicle stops there a moment.",
        };
        return $"Saved {name}{renamed} in {where} in {count} parts, as it's too long for one notecard: {name} part 1 to part {count}, "
               + $"{Steps(steps)} in all, each part going on into the next.{cut} //route {name} plays it.";
    }

    void RefreshAfterSave(UUID folder, UUID root)
    {
        try { RefreshInventory([root, folder]); }
        catch (Exception x) { Host?.Log.LogWarning("record: saved, the inventory's view not refreshed: {Error}", x.Message); }   // (saved all the same)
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

    async Task<(string Name, string? Folder)> SaveBesideAsync(UUID card, string text, string name)
    {
        var store = _ops.Client!.Inventory.Store;
        var folder = store.Contains(card) ? store[card].ParentUUID : throw new InvalidOperationException("the old route isn't in the inventory any more");
        // (an inventory name holds 63 characters: room for a number after it)
        var saved = await SaveCardInAsync(folder, text, name.Length > 58 ? name[..58].TrimEnd() : name, n => $"Two routes joined: //route {n} plays them");
        return (saved, store.Contains(folder) ? store[folder].Name : null);
    }

    /// <summary>The inventory's "Join another piece onto the route..." on a notecard: which of the other route cards beside it, newest first,
    /// goes on from it (Commands.JoinRoutesAsync).</summary>
    async Task JoinOntoAsync(InventoryItem card)
    {
        var store = _ops.Client!.Inventory.Store;
        await Host!.Session.Inventory.EnsureLoadedAsync(card.ParentUUID, CancellationToken.None);
        var others = store.GetContents(card.ParentUUID).OfType<InventoryItem>().Where(i => i.AssetType == AssetType.Notecard && i.UUID != card.UUID)
            .OrderByDescending(i => i.CreationDate).ToList();
        if (others.Count == 0) { Answer($"There's no other notecard beside {card.Name}. Record the new piece first, starting somewhere along {card.Name}, and keep both in one folder."); return; }
        if (Dialogs.Choose(this, $"Which one goes on from {card.Name}?", "Notecards, the newest first", others.Select(i => i.Name).ToList(), 0) is int k)
            await _cmd.JoinRoutesAsync((card.UUID, card.Name), (others[k].UUID, others[k].Name));
    }

    // --- a route's copy without its stops ----------------------------------------------------------------------------

    /// <summary>The inventory's "Copy the route without its stops" on a notecard: its route saved beside it as "NAME without
    /// stops", each drive's stops on the way taken out (DriveTrack.WithoutStops: no wait, and no slowing to a crawl where
    /// they were, but for a bend), every other line as it was, `//pause` lines too (a ride's, or a wait she put in). Said
    /// with how many went and the drive's time now. For the blind tester: another person stopped often while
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

    /// <summary>The inventory's "Copy the route to walk it on foot" on a notecard: its route saved beside it as "NAME on foot",
    /// each drive written as walks along its way (Walk/RouteOtherWay.cs), to edit, keep or give to someone without the horse. For the
    /// blind tester, who asked for a route "converted into one of each kind" and had tried by hand. The other way
    /// needs no copy: a walked route is ridden by playing it while riding.</summary>
    async Task CopyRouteOnFootAsync(InventoryItem chosen, InventoryItem card)
    {
        var r = await _ops.ReadAsync("TesselInventory", "readNotecard", new JsonObject { ["item_id"] = card.UUID.ToString() });
        if (PersonOps.Error(r) is { } e) { Answer($"Couldn't read {card.Name}: {e}"); return; }
        var lines = (r.Str("text") ?? "").Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).ToList();
        var on = await Task.Run(() => RouteOtherWay.Walked(lines));
        if (on.Lines is not { } walks) { Answer(RouteOtherWay.Drives(lines) ? $"{card.Name} can't be walked. {on.Why}" : $"{card.Name} has no drive in it, so it's a route on foot already."); return; }
        int steps = walks.Count(Commands.IsCommand);
        Host?.Log.LogInformation("route: a copy on foot: {Steps} steps, {Metres:0} m of drives, {Jumps} jumps", steps, on.Metres, on.Jumps);
        try
        {
            var name = await SaveCardInAsync(chosen.ParentUUID, string.Join("\n", walks), $"{card.Name} on foot", n => $"{card.Name}, on foot: //route {n} plays it");
            var folder = _ops.Client?.Inventory.Store is { } store && store.Contains(chosen.ParentUUID) ? store[chosen.ParentUUID].Name : null;
            Answer($"Saved {name}{(folder != null ? $" in {folder}" : "")}, beside {card.Name}: {steps} steps, all on foot, along the way it was driven.{(on.Jumps > 0 ? " It has a jump in it, which a walk may not get over." : "")} //route {name} plays it.");
        }
        catch (Exception ex) { Answer($"Couldn't save a copy of {card.Name} on foot: {ex.Message}"); }
    }
}
