using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using LibreMetaverse;
using Microsoft.Extensions.Logging;
using Sojourn.Core;
using Sojourn.Core.Agents;

namespace Sojourn.Access;

/// <summary>
/// Radegast's `//` commands, with its syntax, so routes kept in notecards and on blogs run here as they are (Radegast's
/// Core/Commands, from ScriptAble's Guide; docs/radegast.md has them all): go, find, face, sit, stand (unsit),
/// follow, tp, status, help. Not Radegast's bug: `//face object` and `//find object` search for the name alone, not
/// the whole argument. Directions come back relative to the person (a clock face from their facing, metres); degrees
/// are Second Life's (0 east, counter-clockwise), as in Radegast. Each answer goes to the reader and the chat history.
/// </summary>
public sealed partial class Commands
{
    readonly PersonOps _ops;
    readonly Action<string> _say;
    readonly AgentSession _s;

    /// <summary>A teleport this app asked for is under way (the arrival is said by the command, not twice).</summary>
    public volatile bool OwnTeleport;
    long _ownEndedAt;

    /// <summary>This app's teleport is under way or just ended (its arrival event may come after the answer).</summary>
    public bool TeleportingSelf => OwnTeleport || Environment.TickCount64 - Interlocked.Read(ref _ownEndedAt) < 4000;

    void OwnTeleportDone() { OwnTeleport = false; Interlocked.Exchange(ref _ownEndedAt, Environment.TickCount64); }

    /// <param name="say">An answer: read out and put in the nearby chat history.</param>
    public Commands(PersonOps ops, Action<string> say)
    {
        _ops = ops;
        // (a line the flow it's said in holds back is kept from her: a portal's approach's own end, IntoAsync)
        _say = line =>
        {
            _overhear.Value?.Invoke(line);
            if (_hold.Value?.Invoke(line) != true) say(line);
        };
        _s = ops.Session;
    }

    public static bool IsCommand(string text) => text.TrimStart().StartsWith("//", StringComparison.Ordinal);

    /// <summary>A line whose one slash stands before a command's name or another word it's run by ("/follow Kestrel",
    /// "/unsit"), as the `//` line it was meant as; else null.</summary>
    public static string? OneSlash(string text) =>
        text.Length > 1 && text[0] == '/' && text.Split(' ', 2)[0][1..].ToLowerInvariant() is var verb && (All.Any(c => c.Name == verb) || OtherWords.Contains(verb)) ? "/" + text : null;

    /// <summary>The other words RunAsync's cases run a command by, beside the names in All (keep them in step): one slash
    /// before them is rescued too. Her "/unsit" went out into nearby chat, where "/stand" would have stood her
    /// up. Not "send" and "new", commands only with the words after them, nor the scripted test's own.</summary>
    static readonly HashSet<string> OtherWords = new(StringComparer.Ordinal)
        { "unsit", "play", "version", "chatlogs", "deleteim", "rezzone", "sessionlog", "ridestop", "stopride" };

    /// <summary>A `//` line; true when it did what it says (a walk got there, a teleport arrived), which a route waits
    /// for before its next line. <paramref name="frame"/>: a route's line, the region whose coordinates its `//go xyz`
    /// is in, when that isn't the one she's in (a step left out by `//route skip` that would have crossed a border).</summary>
    /// <param name="typed">Typed by her just now, not a route's line: a mistyped one is offered back (RunOffered).</param>
    public async Task<bool> RunAsync(string line, ulong frame = 0, bool typed = false)
    {
        if (typed) _offered = null;
        line = RunTogether(line) ?? line;
        var words = Split(line.TrimStart()[2..].TrimStart('/'));   // ////unsit as //unsit (a typed extra pair, 0.1.0.877)
        if (words.Count == 0) { Help(""); return false; }
        var verb = words[0].ToLowerInvariant().TrimEnd(':');   // "//build:" as the usage line writes it
        var rest = words.Skip(1).ToList();
        try
        {
            switch (verb)
            {
                case "help": Help(string.Join(" ", rest)); return true;
                case "links": Links?.Invoke(); return true;
                case "media": if (Media != null) await Media(string.Join(" ", rest)); return true;
                case "deleteims" or "deleteim": DeleteIms?.Invoke(); return true;
                case "chatlog" or "chatlogs": ChatLog?.Invoke(string.Join(" ", rest)); return true;
                case "join": JoinGroup?.Invoke(); return true;
                case "block": if (Block != null) await Block(string.Join(" ", rest)); return true;
                // (//rez zones is the list of where she may rez: an object of hers called just "zones" can't be put out by words)
                case "rez" when rest.Count > 0 && rest[0].ToLowerInvariant() is "zones" or "zone":
                case "rezzones" or "rezzone":
                    await RezZonesAsync(verb == "rez" ? rest.Skip(1).ToList() : rest);
                    return true;
                case "slurl": Slurl(); return true;
                case "rebake" or "stopanimations" or "animations" or "hover" or "displayname" or "maturity" or "rez" or "take" or "delete" or "emptytrash" or "emptylostandfound" or "saveoutfit" or "run" or "walkround" or "audience" or "music":
                    SelfFailed = false;
                    if (Self != null) await Self(verb, string.Join(" ", rest));
                    return !SelfFailed;
                case "profile": if (Profile != null) await Profile(string.Join(" ", rest)); return true;
                case "notes": if (Notes != null) await Notes(string.Join(" ", rest)); return true;
                case "friend": if (Friend != null) await Friend(string.Join(" ", rest)); return true;
                case "unblock": if (Unblock != null) await Unblock(string.Join(" ", rest)); return true;
                case "report": if (Report != null) await Report(string.Join(" ", rest)); return true;
                case "blocks": if (Unblock != null) await Unblock(""); return true;
                case "holdwindow" when Environment.GetEnvironmentVariable("SOJOURN_TEST_HOLD_WINDOW") == "1":
                    // (the scripted test's: the window's thread held, for WindowWatch; with "turning", once a drive holds a
                    // turn key at 4 m/s or more, for the convoy's guard, WalkMode.Convoy.cs > ConvoyGuard. Its start logged
                    // by the PC's tick count, which the test reads too)
                    if (rest.Count > 1 && rest[1] == "turning")
                    {
                        long until = Environment.TickCount64 + 60_000;
                        while (WalkMode?.DriveTurning(4f) != true)
                        {
                            if (Environment.TickCount64 > until) { _say("No drive turned."); return false; }
                            await Task.Delay(10);
                        }
                        _s.Log.LogInformation("holdwindow: the window's thread held from tick {Tick}", Environment.TickCount64);
                    }
                    Thread.Sleep(TimeSpan.FromSeconds(double.Parse(rest[0], System.Globalization.CultureInfo.InvariantCulture)));
                    return true;
                case "holdapp" when Environment.GetEnvironmentVariable("SOJOURN_TEST_HOLD_WINDOW") == "1":
                    // (the scripted test's: every thread of the app held by the runtime, for AppStops)
                    AppStops.TestHold((int)(1000 * double.Parse(rest[0], System.Globalization.CultureInfo.InvariantCulture)));
                    return true;
                case "blindconvoy" when Environment.GetEnvironmentVariable("SOJOURN_TEST_CONVOY_BLIND") == "1":
                    // (the scripted test's: driving after someone, them unseen for a while, WalkMode.Convoy.cs)
                    WalkMode?.BlindConvoy(double.Parse(rest[0], System.Globalization.CultureInfo.InvariantCulture),
                        double.Parse(rest[1], System.Globalization.CultureInfo.InvariantCulture));
                    return true;
                case "farconvoy" when Environment.GetEnvironmentVariable("SOJOURN_TEST_CONVOY_BLIND") == "1":
                    // (the scripted test's: them seen 150 m off for a while, as a crossing's moment once put another person)
                    WalkMode?.FarConvoy(double.Parse(rest[0], System.Globalization.CultureInfo.InvariantCulture),
                        double.Parse(rest[1], System.Globalization.CultureInfo.InvariantCulture));
                    return true;
                case "glitchconvoy" when Environment.GetEnvironmentVariable("SOJOURN_TEST_CONVOY_BLIND") == "1":
                    // (the scripted test's: the region's word on the seat's velocity read reversed now and then)
                    WalkMode?.GlitchConvoy(double.Parse(rest[0], System.Globalization.CultureInfo.InvariantCulture));
                    return true;
                case "doubtconvoy" when Environment.GetEnvironmentVariable("SOJOURN_TEST_CONVOY_BLIND") == "1":
                    // (the scripted test's: the next crossing's seat counted as not sent for a while)
                    WalkMode?.DoubtConvoy(double.Parse(rest[0], System.Globalization.CultureInfo.InvariantCulture));
                    return true;
                case "frameborder" when Environment.GetEnvironmentVariable("SOJOURN_TEST_CONVOY_BLIND") == "1":
                    // (the scripted test's: her seat's place at a border said in the next region's metres)
                    WalkMode?.FrameBorderFor(double.Parse(rest[0], System.Globalization.CultureInfo.InvariantCulture), rest.Count > 1 && rest[1] == "raw");
                    return true;
                case "slowborder" when Environment.GetEnvironmentVariable("SOJOURN_TEST_CONVOY_BLIND") == "1":
                    // (the scripted test's: the next region slow to take the vehicle, WalkMode.Convoy.cs > HeldAtEdge)
                    WalkMode?.SlowBorderFor(double.Parse(rest[0], System.Globalization.CultureInfo.InvariantCulture));
                    return true;
                case "roadtest" when Environment.GetEnvironmentVariable("SOJOURN_TEST_CONVOY_BLIND") == "1" && rest.Count == 2 && rest[0] == "lane":
                    // (the scripted test's: steering along the road, its lane moved that far right, to run off the road)
                    WalkMode?.RoadTestLane(float.Parse(rest[1], System.Globalization.CultureInfo.InvariantCulture));
                    return true;
                case "shortpilot" when Environment.GetEnvironmentVariable("SOJOURN_TEST_SHORT_PILOT") == "1":
                    // (the scripted test's: the region's autopilot stopping that far short of its points, as Second Life's does)
                    _shortPilot = float.Parse(rest[0], System.Globalization.CultureInfo.InvariantCulture);
                    return true;
                case "rezforget" when Environment.GetEnvironmentVariable("SOJOURN_TEST_REZ") == "1":
                    // (the scripted test's: nothing said of land where she may rez remembered, for its step to start as a session does)
                    WalkMode?.RezForget();
                    return true;
                case "awaybyitself" when Environment.GetEnvironmentVariable("SOJOURN_TEST_AWAY_BY_ITSELF") == "1":
                    // (the scripted test's: away as five minutes without her sets it, which its posted keys can't wait for)
                    _s.Presence.SetAway(true, auto: true);
                    return true;
                case "about" or "version": _say(About?.Invoke() ?? "Sojourn Access."); return true;
                case "describe": if (Describe != null) await Describe(string.Join(" ", rest)); return true;
                case "go": return await GoAsync(rest, frame);
                case "find": await FindAsync(rest); return true;
                case "face": await FaceAsync(rest); return true;
                case "sit": await SitAsync(rest); return true;
                case "stand" or "unsit": await StandAsync(); return true;
                case "follow": await FollowAsync(rest); return true;
                case "road": if (WalkMode is { } roadWalk) roadWalk.RoadCommand(string.Join(" ", rest).ToLowerInvariant()); else _say("Not in a region yet."); return true;
                case "tp": return await TeleportAsync(rest);
                case "status": await StatusAsync(rest); return true;
                // (//play NAME is the blind tester's own word for it, three times in December, offered //pay)
                case "route" or "play": await RouteAsync(rest); return true;
                case "drive": return await DriveAsync(rest, frame);
                case "record": if (Record != null) await Record(AfterVerb(line)); return true;
                case "pause": return await PauseAsync(rest);
                case "thread": return ThreadCommand(AfterVerb(line));
                case "threads": Threads(); return true;
                case "kill": Kill(); return true;
                case "siminfo": await SimInfoAsync(); return true;
                case "parcelinfo": await ParcelInfoAsync(); return true;
                case "scriptinfo": await ScriptInfoAsync(rest); return true;
                case "beacon": await BeaconAsync(rest); return true;
                case "touch": if (Touch != null) await Touch(string.Join(" ", rest)); return true;
                case "details": if (Details != null) await Details(string.Join(" ", rest)); return true;
                case "pay": if (Pay != null) await Pay(string.Join(" ", rest)); return true;
                case "buy": if (Buy != null) await Buy(string.Join(" ", rest)); return true;
                case "switch": if (Switch != null) await Switch(string.Join(" ", rest)); return true;
                // (//stop animations, //stop dancing: what stops those is a word of its own, not to be missed for a walk's "Stopped.")
                case "stop" when Self != null && rest.Any(x => System.Text.RegularExpressions.Regex.IsMatch(x, "^(anim|danc|posing)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)):
                    await Self("stopanimations", "");
                    return true;
                case "stop": if (WalkMode is { } walk) walk.RequestStop(); else _say("Not in a region yet."); return true;
                case "ride": if (Ride != null) await Ride(string.Join(" ", rest)); return true;
                case "ridestop" or "stopride": if (Ride != null) await Ride("stop"); return true;
                case "text": await TextAsync(string.Join(" ", rest)); return true;
                case "outfit": if (Outfit != null) await Outfit(); return true;
                case "upload": if (Upload != null) await Upload(AfterVerb(line)); return true;
                case "export": if (Export != null) await Export(AfterVerb(line)); return true;
                case "import": if (Import != null) await Import(AfterVerb(line)); return true;
                case "autosit": if (AutoSit != null) await AutoSit(string.Join(" ", rest)); return true;
                case "build": if (Build != null) await Build(AfterVerb(line)); return true;
                // (//new sphere: the build box's new, from anywhere; the blind tester's first try)
                case "new" when Build != null && AfterVerb(line).Length > 0: await Build("new " + AfterVerb(line)); return true;
                case "land": if (Land != null) await Land(AfterVerb(line)); return true;
                case "voice": if (Voice != null) await Voice(string.Join(" ", rest)); return true;
                case "imsound": if (ImSound != null) await ImSound(string.Join(" ", rest)); return true;
                case "pointing": if (Pointing != null) await Pointing(string.Join(" ", rest)); return true;
                case "point": if (PointAt != null) await PointAt(string.Join(" ", rest)); return true;
                case "sendlog": SendLog?.Invoke(); return true;
                case "send" when rest.Count == 0 || rest[0].Equals("log", StringComparison.OrdinalIgnoreCase): SendLog?.Invoke(); return true;
                case "log" or "sessionlog": SessionLog?.Invoke(); return true;
                case "clearcache": ClearCache?.Invoke(string.Join(" ", rest)); return true;
                case "newwindow": NewWindow?.Invoke(); return true;
                case "logout": LogOut?.Invoke(); return true;
                case "update": if (Update != null) await Update(string.Join(" ", rest)); return true;
                default:
                {
                    var guess = Typos.Closest(verb, CommandWords);
                    if (typed && guess != null)
                    {
                        _offered = ($"//{guess} {AfterVerb(line)}".TrimEnd(), Environment.TickCount64);
                        _say($"No command {verb}. Did you mean //{guess}? Enter alone runs it so; Control+Up brings your line back.");
                    }
                    else _say($"No command {verb}. {(guess != null ? $"Did you mean //{guess}? " : "")}Control+Up brings your line back; //help lists them.");
                    return false;
                }
            }
        }
        catch (Exception e)
        {
            // (the stack in the log: her //record's "Index was outside the bounds of the array" of one day had none)
            _s.Log.LogWarning("//{Verb} threw {Error}", verb, e.ToString());
            _say($"//{verb} didn't work: {e.Message}");
            return false;
        }
    }

    IEnumerable<string> CommandWords => All.Select(u => u.Name);

    /// <summary>What a mistyped line most likely was, for Enter in the empty box while it's fresh.</summary>
    (string Line, long At)? _offered;

    /// <summary>Enter with nothing typed: the line just offered ("Did you mean //follow?") is run. False when there's none.</summary>
    public bool RunOffered()
    {
        if (_offered is not { } o || Environment.TickCount64 - o.At > 60_000) return false;
        _s.Log.LogInformation("typed: Enter alone, for the //{Verb} offered", o.Line[2..].Split(' ', 2)[0]);
        _ = RunAsync(o.Line, typed: true);
        return true;
    }

    /// <summary>Each command's own words as its usage has them ("//route stop"): what may be run together with it.</summary>
    static readonly Lazy<Dictionary<string, string>> Together = new(MakeTogether);   // (All is made after it)

    static Dictionary<string, string> MakeTogether()
    {
        var made = new Dictionary<string, string>();
        foreach (var (name, usage, _) in All)
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(usage, $@"//{name} ([a-z]+)\b"))
                made.TryAdd(name + m.Groups[1].Value, $"{name} {m.Groups[1].Value}");
        foreach (var word in new[] { "pause", "again", "next" }) made.TryAdd("route" + word, "route " + word);
        foreach (var name in new[] { "route", "follow" }) made.TryAdd("stop" + name, name + " stop");
        foreach (var c in All) made.Remove(c.Name);
        return made;
    }

    /// <summary>A command and its word typed as one, with the space put back: "//routestop" as "//route stop"; null for any
    /// other line. The blind tester's, six times in December, twice to stop a route that was going, each only answered
    /// with what she'd meant.</summary>
    static string? RunTogether(string line)
    {
        var after = AfterVerb(line);
        var verb = line.TrimStart().TrimStart('/').Split((char[]?)null, 2)[0].ToLowerInvariant();
        return Together.Value.TryGetValue(verb, out var apart) ? $"//{apart} {after}".TrimEnd() : null;
    }

    /// <summary>Radegast's parsing: words, "quoted words" as one, backslash escapes.</summary>
    static List<string> Split(string s)
    {
        var list = new List<string>();
        var cur = new StringBuilder();
        bool quoted = false, any = false;
        for (int i = 0; i < s.Length; i++)
        {
            char ch = s[i];
            if (ch == '\\' && i + 1 < s.Length) { cur.Append(s[++i]); any = true; }
            else if (ch == '"') { quoted = !quoted; any = true; }
            else if (char.IsWhiteSpace(ch) && !quoted) { if (any) list.Add(cur.ToString()); cur.Clear(); any = false; }
            else { cur.Append(ch); any = true; }
        }
        if (any) list.Add(cur.ToString());
        return list;
    }

    static readonly (string Name, string Usage, string Desc)[] All =
    {
        ("go", "//go [tp] N [direction] | //go [tp] xyz X,Y[,Z] (or just X,Y[,Z]) | //go [tp] person NAME | //go [tp] object NAME | //go into NAME",
            "walk (or with tp, teleport) N metres ahead or toward a direction (N, NE, ENE... or left, right, back), to region coordinates, or to someone or something; into: walk right into a thing, not stop beside it (something that breaks or does something when you bump it)"),
        ("find", "//find person NAME | //find object NAME | //find NAME", "where everyone and everything with that name is, the nearest first"),
        ("describe", "//describe | //describe me | //describe NAME | //describe person NAME | //describe object NAME | //describe more",
            "the assistant describes where you are, you and what you're wearing, someone or something; more: the last one in detail"),
        ("face", "//face DEGREES | //face DIRECTION | //face person NAME | //face object NAME", "turn: degrees with 0 east, counter-clockwise, as in Second Life; at the wheel of a vehicle of yours that's standing still, it turns the vehicle"),
        ("sit", "//sit NAME | //sit ground", "sit on the nearest thing with that name, or on the ground"),
        ("stand", "//stand (or //unsit)", "stand up"),
        ("follow", "//follow NAME | //follow NAME METRES | //follow stop | //follow", "follow someone (ask first), stop, or say who; at the wheel of something steered by the arrows, drive after them, METRES behind if given (10 if not)"),
        ("tp", "//tp list | //tp N | //tp NAME | //tp Region/X/Y/Z | //tp SLURL", "teleport by landmark (Radegast Landmarks folder, else Landmarks), or to a place"),
        ("status", "//status [doing|region|parcel|location|health|money|time|music]", "what you're doing, where you are, your health where damage is on, your L$, the time in Second Life, the music playing"),
        ("route", "//route NOTECARD | //route NOTECARD, on foot | //route NOTECARD, riding | //route on foot | //route NOTECARD, loop 2 | //route (the lines on the clipboard) | //route back NOTECARD | //route back | //route join OLD, NEW | //route stop | //route resume | //route skip",
            "play a route, or a group drive's card of waypoints (each point said as you get to it, and driven or walked to where the app can: E in walk mode says how it's going): a notecard's (or the clipboard's) // lines one at a time, each walk finished before the next, other lines read as notes; on foot walks a route that was ridden or driven (alone, what's left of the one that's paused); a route that was walked takes you along on what you're riding when you play it there, and riding asks for that by name; where a card has several loops or parts, each under a heading, its name and the loop's plays that one alone; back plays it backwards, from its end to its start, the way back; join keeps OLD up to where NEW starts and goes on in NEW, for a route whose end you've recorded again; where a step doesn't get there the route pauses, resume tries that step again and skip goes on without it (skip while it plays leaves out the step it's on; while a drive waits at one of its stops, only the wait)"),
        ("record", "//record | //record note WORDS | //record answer | //record wait SECONDS | //record undo | //record pause | //record resume | //record drive | //record ride | //record save [NAME] | //record discard",
            "record a route by walking it (R in walk mode): start, or while recording how it's going; a note here; the assistant's last answer as a note here (Shift+N in walk mode, to change it first); a wait here, where the played route stands still that long; take back the last point, note or wait; pause recording, and go on (going on where you paused, the route waits there as long as you were paused); record the ride you're on (or the last) as a drive for you to drive yourself on your own vehicle, or as a ride the route sits on and waits for (a ride someone else drives is a drive unless you say); save it as a notecard in Routes; or throw it away"),
        ("road", "//road | //road off",
            "have the app steer what you drive along the road, while you set the pace and pick the way at junctions (walk mode's Shift+E); while it steers, how it's going; off gives you the wheel"),
        ("drive", "//drive POINTS",
            "drive the vehicle you're on along a recorded drive's track, at the pace it went: a route recorded while you drive writes this line, and //route plays it; an arrow key or Space takes the wheel"),
        ("pause", "//pause [SECONDS]", "wait (in a route: before its next line; 1 second unless said); while recording a route, //record wait SECONDS puts one in it"),
        ("thread", "//thread COMMAND", "run a command without waiting for it: in a route, the next line goes on at once"),
        ("threads", "//threads", "what's running: a route, a walk, following, a pause, commands started by //thread"),
        ("kill", "//kill", "stop everything running: a route, a walk, following, pauses, commands started by //thread"),
        ("siminfo", "//siminfo", "the region: its type, maturity, people, scripts, time dilation and frame rate, and its server where the grid says"),
        ("parcelinfo", "//parcelinfo", "every parcel in the region: its name, area, who may enter and traffic, the one you're on first, and its allowed and banned lists' sizes where you may see them"),
        ("rezzones", "//rezzones (or //rez zones) | //rezzones all | //rezzones N | //rezzones tp N | //rezzones slurl N",
            "the parcels in this region where you can rez, the nearest first: how far, which way, and whether it's for anyone or a group of yours (and its tag); all: every one, not the nearest eight; N, the number in the list or a parcel's name: walk there; tp: teleport there; slurl: copy its SLurl"),
        ("slurl", "//slurl", "copy the SLurl of where you are to the clipboard, as Second Life writes them (maps.secondlife.com/secondlife/Region/X/Y/Z)"),
        ("scriptinfo", "//scriptinfo | //scriptinfo parcel", "the scripts in what you're wearing, per attachment; or the script memory of the objects on the parcel you're on"),
        ("beacon", "//beacon NAME | //beacon off | //beacon",
            "a sound on someone or something to walk to (by hand in walk mode, or by //go), until you reach it; off; or where it is"),
        ("details", "//details NAME", "whose something within 30 metres is, who made it, its description, what you may do with it"),
        ("touch", "//touch NAME | //touch OBJECT PART | //touch NAME face top (or bottom, front, far, left, right, inside, a number)",
            "touch the nearest thing or part within 10 metres with that name (an object whose only touchable part is a child: that part), on a face if given"),
        ("pay", "//pay NAME | //pay NAME 50",
            "pay someone here, or something within 30 metres that takes payment (a tip jar); the amount asked if not given, and your confirmation either way"),
        ("buy", "//buy NAME", "buy the nearest thing with that name within 30 metres that's for sale; your confirmation with its price"),
        ("switch", "//switch | //switch flip | //switch main | //switch branch",
            "the next rail switch and how it's set; throw it, or set it to the main line or the branch (walk mode's W and Shift+W)"),
        ("stop", "//stop", "stop: seated on something moving, it's stopped by its controls, as Space in walk mode; otherwise a walk, a follow or a route"),
        ("ride", "//ride | //ride stop | //ride describe | //ride more",
            "record a ride (C in walk mode): pictures every few seconds and what's around, kept on this PC; stop it (it stops by itself when you stand up after the ride, and goes on through stops while you stay on); have the assistant tell it (Shift+C in walk mode), or tell more"),
        ("text", "//text | //text NAME", "floating text: what you're sitting on shows (Shift+V in walk mode), or the nearest thing with that name within 30 metres"),
        ("outfit", "//outfit", "what you're wearing, by name from the worn list: clothing, attachments and where, HUDs, body parts"),
        ("saveoutfit", "//saveoutfit NAME", "save what you're wearing as an outfit: a folder NAME in My Outfits with a link to each thing, as the official viewer's Save Outfit"),
        ("build", "//build | //build COMMAND (hollow 50, colour red, rotation 0 0 145, new box, undo, help)",
            "the build editor (Control+B), or one of its commands on what you're editing"),
        ("land", "//land | //land COMMAND (options, fly off, ban NAME, for sale 500, buy, help)",
            "About Land (Control+L) on the parcel you're on, or one of its commands"),
        ("upload", "//upload | //upload PATH", "upload a picture, sound, animation or model: with no path, choose the file (Control+U)"),
        ("export", "//export | //export NAME | //export NAME as dae (or xml, oxp)",
            "save something you made to a file: what you're editing, or the nearest of yours with that name; a backup Firestorm and Sojourn rebuild, Radegast's XML, or a Collada model"),
        ("import", "//import | //import PATH", "rebuild an object from a file (a Firestorm or Sojourn backup, or Radegast's XML) 2 metres ahead: with no path, choose the file"),
        ("autosit", "//autosit | //autosit on | //autosit off | //autosit here | //autosit NAME | //autosit now | //autosit forget [NAME | all]",
            "sit back on your seat in a region when you log in or teleport there (Control+Shift+S turns it on and off): how it stands; on or off; what you're sitting on, or the nearest thing with that name, as this region's seat; sit on it now; forget one"),
        ("voice", "//voice | //voice people | //voice mute all | //voice unmute all | //voice reconnect | //voice call NAME | //voice call | //voice hangup | //voice answer | //voice decline | //voice mute NAME | //voice unmute NAME | //voice volume NAME N",
            "who's in voice and speaking, your mic; the people in voice to act on (Control+F4); everyone else muted for you, or everyone heard again; voice started afresh; call someone or a group of yours in voice (alone, in a conversation: call it); leave the call; answer or decline a call ringing; one person muted, or how loud they are from 0 to 2, for you alone"),
        ("imsound", "//imsound NAME SOUND | //imsound NAME usual | //imsound NAME | //imsound",
            "a sound of its own for someone's IMs, or a group's chat, in place of the usual one: a made one, or a sound in your inventory by its name; usual takes it back; with only a name, theirs; with nothing, the sounds and who has one"),
        ("point", "//point NAME | //point off | //point",
            "point at the nearest thing within 30 metres with that name (else a part within 10) for a minute, as Control+P in Objects: people nearby see your arm and a beam on it; off stops; with nothing, what you're pointing at"),
        ("pointing", "//pointing NAME | //pointing off | //pointing",
            "hear what someone nearby points at in their own viewer (a right click on something does), Control+Shift+P going to it; off stops; with nothing, whose you hear and what they last pointed at"),
        ("report", "//report NAME | //report", "report abuse to Linden Lab, as the official viewer does: someone or something by name, or neither; you see the whole report in Notices before anything is sent"),
        ("block", "//block NAME", "block anyone by name, or something nearby: what they say, send or ask stops reaching you"),
        ("rebake", "//rebake", "send your look to the grid again: when you're told you look grey or blurred"),
        ("stopanimations", "//stopanimations", "stop every animation on you, stand up if seated, and take back what scripts were allowed to animate you: when you're told you're stuck in a pose"),
        ("animations", "//animations | //animations NAME | //animations on | //animations off",
            "what's playing on you and what started each, Dancing said first when something says it's a dance (Control+Shift+N); someone nearby's; on or off: being told when a dance machine, someone's dance HUD or a dance ball starts, changes or stops animating you"),
        ("hover", "//hover | //hover N", "your hover height, or change it, from -2 to 2 metres, so your feet meet the floor"),
        ("displayname", "//displayname | //displayname NAME", "your display name and when it can change; or change it, after you confirm"),
        ("maturity", "//maturity | //maturity general, moderate or adult", "the highest rating of region you go into, and how high your account may go; or change it"),
        ("take", "//take NAME", "put away something of yours that's out in the world: the nearest with that name within 30 metres, back into your inventory (into the Trash where you have it in your inventory already and can copy it)"),
        ("delete", "//delete NAME", "delete something of yours that's out in the world, into the Trash, after you confirm: the nearest with that name within 30 metres"),
        ("rez", "//rez NAME | //rez NAME facing west (or left, right, back, any way)", "put out an object from your inventory by its name, 2 metres ahead, facing the way you face, or the way you say"),
        ("emptytrash", "//emptytrash", "delete everything in the Trash for good, after you confirm"),
        ("emptylostandfound", "//emptylostandfound", "delete everything in Lost and Found for good (what's returned from the world lands there), after you confirm"),
        ("run", "//run | //run on | //run off", "always run, or walk again: walking, //go and following all run while it's on"),
        ("walkround", "//walkround | //walkround on | //walkround off", "walks by //go, Walk to and the assistant go round people in the way, or straight again"),
        ("audience", "//audience | //audience on | //audience off", "at a show, a teleport to someone up on a stage, or their teleport offer, sets you down among the audience; or beside them again"),
        ("music", "//music | //music off | //music on | //music down | //music up | //music N",
            "the parcel's music: alone, how loud it is and what's playing; off (F7 too), its volume kept for when it's on again; on; a step quieter or louder (down or up); or a volume from 0 to 3.3, 1 as loud as other viewers start it"),
        ("profile", "//profile | //profile NAME", "your own profile, to read and change; or anyone's, by name"),
        ("notes", "//notes NAME", "your own notes on someone, by name, in their profile: only you see them"),
        ("friend", "//friend NAME", "offer anyone friendship, by name"),
        ("unblock", "//unblock NAME", "take someone or something off your block list"),
        ("blocks", "//blocks", "your block list, as Control+Shift+Y: Enter or Delete unblocks one"),
        ("links", "//links", "the links seen in chat, IMs and notices, as Control+Shift+K: Enter opens one"),
        ("media", "//media | //media play | //media play NAME | //media stop | //media open | //media open NAME | //media list", "what the screens nearby show, web pages and video (a cinema's, a club's); play the nearest, or one by name, here, its sound from the screen, or stop it; open one in your browser; or list them (Alt+Shift+8)"),
        ("deleteims", "//deleteims", "delete every IM and group chat kept on this PC for good, after you confirm; nearby chat and the assistant's answers stay"),
        ("chatlog", "//chatlog | //chatlog NAME", "what's been said, kept on this PC: the logs, or the one with that name"),
        ("join", "//join", "join the group whose link you last opened, as its details said"),
        ("logout", "//logout", "log out and go back to the login window, after you say so"),
        ("about", "//about", "which version of Sojourn Access this is, and where your settings and logs are"),
        ("update", "//update | //update stop | //update back", "a newer build of Sojourn Access, as Control+Shift+U: whether there's one, then get it and start it, or how far it is; stop getting it; or go back to the build before"),
        ("sendlog", "//sendlog", "send a session's log to Studio Quire, with a note on what happened; other people's words are left out"),
        ("log", "//log", "read a session's log, as Send a log would send it: what happened, other people's words left out"),
        ("clearcache", "//clearcache | //clearcache cancel", "clear the cache when Sojourn Access next starts: what Second Life sent, which comes again as it's needed; or take that back"),
        ("newwindow", "//newwindow", "another account in a window of its own, at the login"),
        ("help", "//help [word]", "the commands"),
    };

    void Help(string word)
    {
        var hits = HelpHits(word);
        string taken = "";
        // a slip in a word (her "//help build roation"): each word taken as the nearest the commands use
        if (hits.Count == 0 && word.Length > 0)
        {
            var known = All.SelectMany(c => HelpWords($"{c.Name} {c.Usage} {c.Desc}")).ToHashSet();
            var words = HelpWords(word).ToList();
            var fixedUp = words.Select(w => known.Contains(w) ? w : Typos.Closest(w, known) is { } g && !g.Contains(' ') ? g : w).ToList();
            if (!fixedUp.SequenceEqual(words) && HelpHits(string.Join(" ", fixedUp)) is { Count: > 0 } again)
            {
                hits = again;
                taken = $"Taking {string.Join(" ", words)} as {string.Join(" ", fixedUp)}. ";
            }
        }
        if (hits.Count == 0) { _say($"No command with {word} in it."); return; }
        _say(taken + string.Join(" ", hits.Select(c => word.Length == 0 ? $"//{c.Name}: {c.Desc}." : $"//{c.Name}: {c.Desc}. Usage: {c.Usage}.")));
    }

    /// <summary>`//help WORDS`: the commands whose name has the words in it, as before; or failing that, those with every
    /// word in their name, usage or description ("//help rotation" finds //build).</summary>
    static List<(string Name, string Usage, string Desc)> HelpHits(string word)
    {
        if (word.Length == 0) return All.ToList();
        var byName = All.Where(c => c.Name.Contains(word, StringComparison.OrdinalIgnoreCase)).ToList();
        if (byName.Count > 0) return byName;
        var words = HelpWords(word).ToList();
        if (words.Count == 0) return byName;
        return All.Where(c => HelpWords($"{c.Name} {c.Usage} {c.Desc}").ToHashSet() is var has && words.All(has.Contains)).ToList();
    }

    static IEnumerable<string> HelpWords(string text) =>
        System.Text.RegularExpressions.Regex.Matches(text.ToLowerInvariant(), "[a-z]{3,}").Select(m => m.Value);

    // --- go -------------------------------------------------------------------------------------------------------


    /// <summary>What a walk or follow to someone not within 512 m says: where they are when they're further off (the blind
    /// tester, sent by a landing point to a sky platform 959 m above another person, heard only "Nobody called NAME
    /// nearby." when she asked to walk to him), else that nobody by that name is near.</summary>
    async Task<string> NobodyNearAsync(string name)
    {
        if (await _ops.FindPersonAsync(name, 8192) is not { } far) return $"Nobody called {name} nearby.";
        float up = far.Pos.Z - (_ops.Me()?.Pos.Z ?? far.Pos.Z);
        var height = Math.Abs(up) >= 10 ? $", {Bearings.Metres(Math.Abs(up))} {(up > 0 ? "above you" : "below you")}" : "";
        return $"{far.Name} is {Bearings.Metres(far.Dist)} away{height}, too far to walk to. Request teleport, in their actions, asks them for one.";
    }

    async Task<bool> GoAsync(List<string> a, ulong frame = 0)
    {
        // (a route's height for this line, taken once: a //go she types during the step keeps her own)
        var routeZ = _routeZ;
        bool landed = _routeLanded;
        var walkedFrom = _walkedFrom;
        (_routeZ, _walkedFrom, _routeLanded) = (null, null, false);
        bool tp = a.Count > 0 && a[0].Equals("tp", StringComparison.OrdinalIgnoreCase);
        if (tp) a = a.Skip(1).ToList();
        // //go into NAME: a thing walked into, not stopped beside (Commands.Portals.cs > Walk into)
        bool into = !tp && a.Count > 1 && a[0].Equals("into", StringComparison.OrdinalIgnoreCase);
        if (into) a = a[1].Equals("object", StringComparison.OrdinalIgnoreCase) && a.Count > 2 ? a.Skip(1).ToList() : a.Skip(1).Prepend("object").ToList();
        if (a.Count == 0 || a[0].Equals("help", StringComparison.OrdinalIgnoreCase)) { Help("go"); return false; }
        if (_ops.Me() is not { } me) { _say("Not in a region yet."); return false; }
        Vector3 target;
        string what;
        UUID toPerson = default, thing = default;
        double stop = 0.6;   // the autopilot coasts a little after letting go: routes of waypoints want it close
        bool level = false;   // (a point given with its height)
        var kind = a[0].ToLowerInvariant();
        // coordinates without the word xyz (//go 25,25,56, as she typed it once; //go 25 25 56): two or
        // three numbers and nothing else, which a distance and a direction never are
        var bare = string.Join(",", a).Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        if ((a.Count > 1 || a[0].Contains(',')) && bare.Length is 2 or 3
            && bare.All(n => double.TryParse(n, NumberStyles.Float, CultureInfo.InvariantCulture, out _)))
        {
            kind = "xyz";
            a = a.Prepend(kind).ToList();
        }
        // a name alone: someone nearby, else something (she typed it so at a lift's top, and heard the usage twice)
        if (kind is not ("xyz" or "person" or "object") && !double.TryParse(a[0], NumberStyles.Float, CultureInfo.InvariantCulture, out _))
        {
            kind = await _ops.FindPersonAsync(string.Join(" ", a)) != null ? "person" : "object";
            a = a.Prepend(kind).ToList();
        }
        if (kind == "xyz")
        {
            var nums = string.Join(",", a.Skip(1)).Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(n => double.TryParse(n, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : double.NaN).ToList();
            if (nums.Count < 2 || nums.Any(double.IsNaN)) { _say("//go xyz takes X,Y or X,Y,Z: //go xyz 128,128,22"); return false; }
            target = new Vector3((float)nums[0], (float)nums[1], nums.Count > 2 ? (float)nums[2] : routeZ ?? me.Pos.Z);
            what = string.Create(CultureInfo.InvariantCulture, $"{nums[0]:0.#}, {nums[1]:0.#}");
            level = nums.Count > 2 || routeZ != null && landed;
            // (a route's line in a neighbouring region's frame, said as written)
            if (frame != 0 && _ops.Client?.Network.CurrentSim is { } sim && sim.Handle != frame) target = InFrame(target, frame, sim.Handle);
        }
        else if (kind == "person")
        {
            var name = string.Join(" ", a.Skip(1));
            if (await _ops.FindPersonAsync(name) is not { } p) { _say(await NobodyNearAsync(name)); return false; }
            target = p.Pos;
            what = p.Name;
            toPerson = p.Id;
            stop = 1.5;
        }
        else if (kind == "object")
        {
            var name = string.Join(" ", a.Skip(1));
            var (things, within, unnamed) = await NamedThingsAsync(name, 5);
            if (things.FirstOrDefault() is not { } t) { _say(NoneCalled("object", name, within, unnamed)); return false; }
            target = t.Pos;
            what = t.Name;
            thing = t.Id;
            stop = 1.5;
        }
        else if (double.TryParse(a[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var metres))
        {
            double bearing = me.Heading;
            if (a.Count > 1)
            {
                var dir = string.Join(" ", a.Skip(1)).ToLowerInvariant();
                double? b = dir switch
                {
                    "ahead" or "forward" or "forwards" => me.Heading,
                    "back" or "backward" or "backwards" or "behind" => me.Heading + 180,
                    "left" => me.Heading - 90,
                    "right" => me.Heading + 90,
                    _ => Bearings.ParsePoint(dir),
                };
                if (b is null) { _say($"{dir} isn't a direction: N, NNE, NE ... NNW, or ahead, back, left, right."); return false; }
                bearing = b.Value;
            }
            var rad = (90 - bearing) * Math.PI / 180;
            target = me.Pos + new Vector3((float)(Math.Cos(rad) * metres), (float)(Math.Sin(rad) * metres), 0);
            what = $"{Bearings.MetresTenths(metres)} {(a.Count > 1 ? "to the " + Bearings.Point(bearing) : "ahead")}";
        }
        else { Help("go"); return false; }
        // (land she may not enter there: said why, not walked or teleported toward: Commands.BanLines.cs)
        if (BanRefused(target, what) is { } refused) { _say(refused); return false; }

        // (over the end of a flown drive, on something hung there since: down to where it would have landed, not along the top of it)
        bool down = landed && !tp && kind == "xyz" && me.Pos.Z - target.Z > 2 && TeleportFallback() && !Beyond(target) && TeleportWontLand(target) == null;
        if (down)
        {
            var (got, line) = await TeleportNearAsync(target, what, fallback: true, level: true);
            Heard(got ? $"Teleported down to {what}, under what held you up." : line);
            return got;
        }
        if (tp)
        {
            var (ok, line) = await TeleportNearAsync(target, what, level: level);
            _say(line);
            return ok;
        }
        var hint = kind is "person" or "object" ? $"//go tp {kind} {string.Join(" ", a.Skip(1))}"
            : string.Create(CultureInfo.InvariantCulture, $"//go tp xyz {target.X:0},{target.Y:0}");
        ulong origin = _ops.Client?.Network.CurrentSim?.Handle ?? 0;
        // (a recorded route's point, walked to straight from the one before: past a border it's walked straight anyway)
        var recorded = walkedFrom is { } w && kind == "xyz" && !Beyond(target)
            ? new Recorded(new Vector3(target.X + w.X, target.Y + w.Y, w.Z ?? target.Z), w.Z != null, target, level) : null;
        bool walked = await WalkAsync(target, what, stop, hint, toPerson, thing, into, recorded, level);
        if (kind == "xyz") _pointEnd = (MeIn(origin), target, level);
        return walked;
    }

    /// <summary>The assistant's go (Walk/GoApi.cs, SojournGo go): to a person or a thing in view by its id, or to a point
    /// in her region (<paramref name="point"/>, its height NaN where not given), as `//go person`, `//go object` and
    /// `//go xyz` go, or teleported there as `//go tp` is. A walk answers as it sets out and goes on, said to her as
    /// her own are; a teleport answers once it's landed, with the line said.</summary>
    public async Task<JsonObject> GoForAssistantAsync(UUID id, Vector3? point, bool teleport, bool into = false)
    {
        if (_ops.Me() is not { } me) throw new Sojourn.Core.Leap.LeapError("not in a region yet");
        Vector3 target;
        string what, hint;
        UUID toPerson = default, thing = default;
        double stop = 1.5;
        if (point is { } p)
        {
            target = new Vector3(p.X, p.Y, float.IsNaN(p.Z) ? me.Pos.Z : p.Z);
            what = string.Create(CultureInfo.InvariantCulture, $"{p.X:0.#}, {p.Y:0.#}");
            hint = string.Create(CultureInfo.InvariantCulture, $"//go tp xyz {p.X:0},{p.Y:0}");
            stop = 0.6;
        }
        else if ((await _ops.PeopleAsync(512)).FirstOrDefault(x => x.Id == id) is { } person)
        {
            (target, what, toPerson) = (person.Pos, person.Name, person.Id);
            hint = $"//go tp person {person.Name}";
        }
        else if (await _ops.ThingAsync(id) is { } t)
        {
            (target, what, thing) = (t.Pos, t.Name, t.Id);
            hint = $"//go tp object {t.Name}";
        }
        else throw new Sojourn.Core.Leap.LeapError("to: no one and nothing with that id is in view");
        if (BanRefused(target, what) is { } refused) throw new Sojourn.Core.Leap.LeapError(refused);
        double distance = Math.Round(Flat(me.Pos, target), 1);
        if (teleport)
        {
            var (ok, line) = await TeleportNearAsync(target, what, level: point is { } at && !float.IsNaN(at.Z));
            _say(line);
            return new JsonObject { ["teleported"] = ok, ["said"] = line, ["distance"] = distance };
        }
        if (into && (thing == UUID.Zero || PortalOf(thing, what, asked: true) == null))
            throw new Sojourn.Core.Leap.LeapError(thing == UUID.Zero ? "how into: only a thing, by its id or name" : $"{what} is too big to walk into as one thing (over 12 m across): walk to it, or to a point in it");
        // the walk's first line (it sets out, or there's no way) waited for, up to 6 s, and handed back: answered at once,
        // the assistant twice told another tester it had started a walk to a chair the app had just said it found no way to
        var said = new List<string>();
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var was = _overhear.Value;
        _overhear.Value = line =>
        {
            lock (said) said.Add(line);
            if (!line.StartsWith("Standing up to walk", StringComparison.Ordinal)) first.TrySetResult();
        };
        Task<bool> walking;
        try { walking = WalkAsync(target, what, stop, hint, toPerson, thing, into); }
        finally { _overhear.Value = was; }
        await Task.WhenAny(walking, first.Task, Task.Delay(6000));
        var going = new JsonObject { ["walking"] = what, ["distance"] = distance };
        lock (said) if (said.Count > 0) going["said"] = new JsonArray(said.Select(l => (JsonNode)l).ToArray());
        if (walking.IsCompleted)
        {
            going["ended"] = true;
            going["arrived"] = walking.IsCompletedSuccessfully && walking.Result;
        }
        if (thing != UUID.Zero && PortalOf(thing, what, asked: into) != null) going["into"] = true;   // (a portal: it ends by stepping in)
        return going;
    }

    /// <summary>Lines said within one flow, heard as they're said (the assistant's go: its walk's first line).</summary>
    readonly AsyncLocal<Action<string>?> _overhear = new();

    /// <summary>Where the last walk to a point ended, the point, and whether it was given with its height: for a route,
    /// whose step to a point is done only near it (PointMissedAsync).</summary>
    (Vector3? At, Vector3 Point, bool Level)? _pointEnd;

    /// <summary>A route's height for a point whose line gives none (GoAsync; PlayLinesAsync sets it), else null: her own,
    /// as Radegast's `//go xyz X,Y` takes it.</summary>
    float? _routeZ;
    bool _routeLanded;   // that's where a drive held up over its end would have landed: gone down to, by a teleport too

    /// <summary>Where a recorded route walked from to the point of the line it's playing (RouteWay.From, an offset from that
    /// point), for GoAsync, which takes it once as it does _routeZ.</summary>
    Walk.RouteWay.Before? _walkedFrom;

    /// <summary>How far across from a route's point its step may end and be done: as any walk to a point is (WatchWalkAsync's
    /// 2.5 m), however it ended. A walk's own finish is under a metre, often 1.1 to 1.2 m on Second Life.</summary>
    const float RoutePointOff = 2.5f;

    /// <summary>How far over her a route's point with nothing at its height may be and still count as got to, in the air
    /// (PointMissedAsync): a vehicle's jump, its rider seated a metre or two over a walker's middle.</summary>
    const float InTheAir = 4f;

    /// <summary>The region the route playing (or paused) last got to a point in: one there with nothing at its height isn't
    /// another region's (PointMissedAsync). 0 from a route's top until its first.</summary>
    ulong _reachedIn;
    /// <summary>The route playing is a drive walked: played on foot, or a copy saved so ("NAME on foot", RouteOtherWay).</summary>
    bool _routeOnFoot;

    /// <summary>A route's step to a point that ended off it, though the walk called it done ("as near as the way goes", trusted
    /// to the region, on straight): 2.5 m or more across, or with the point's height given, on another floor (2 m over or
    /// under). Her routes' points are where she walked to recording them, so one ended well off means something went wrong,
    /// and the route going on from there starts its next step from the wrong place (her route up another person's steps on
    /// 1187: the steps' top, out of reach in the model, ended east of it, and the next point, written without a
    /// height, was taken at the deck's, in mid-air). The words, or null.</summary>
    async Task<string?> PointMissedAsync()
    {
        if (_pointEnd is not { At: { } at } e) return null;
        float off = Flat(at, e.Point), up = at.Z - e.Point.Z;
        var missed = off >= RoutePointOff ? $"it ended {Bearings.Metres(off)} short of its point"
            : e.Level && OtherFloor(at, e.Point) ? $"it ended {Bearings.Metres(Math.Abs(up))} {(up < 0 ? "under" : "over")} its point"
            : null;
        bool? floor = off < RoutePointOff && missed != null && Environment.TickCount64 - _s.RegionSince > JustIn && WalkMode is { } walk
            ? await walk.FloorByAsync(new(e.Point.X, e.Point.Y, e.Point.Z)) : null;
        bool reached = _reachedIn != 0 && _reachedIn == Here();
        // (nothing there at its height, just over her, in a region whose points she's been getting to, on a drive walked: where
        // the vehicle was in the air, over a jump, and done. Copies on foot of a drive kept such points until lately, when
        // the blind tester's walk of a motorbike's sky track paused at a dozen of them, 2 or 3 m under. Not in a route walked
        // as recorded, whose point a storey up may be a floor the model lacks)
        if (floor == false && reached && _routeOnFoot && up < 0 && up > -InTheAir)
        {
            WalkNote(string.Create(CultureInfo.InvariantCulture,
                $"route: a step to {e.Point.X:0.00},{e.Point.Y:0.00},{e.Point.Z:0.00} ended {-up:0.0} m under it, with nothing to stand on at its height: a point in the air, done"));
            return null;
        }
        // (nothing there at its height, everything around having come, and no point in this region got to yet: most likely
        // written for another region. The blind tester's loops of one day, whose cards don't say which region they're in,
        // paused so again and again in the one beside it)
        if (floor == false)
            missed += reached ? ", and there's nothing to stand on at that height"
                : $", and there's nothing to stand on at that height here. The route may be written for another region than {_ops.Me()?.Region ?? "this one"}";
        if (missed != null)
            WalkNote(string.Create(CultureInfo.InvariantCulture,
                $"route: a step to {e.Point.X:0.00},{e.Point.Y:0.00}{(e.Level ? $",{e.Point.Z:0.00}" : "")} walked as done, but ended at {at.X:0.00},{at.Y:0.00},{at.Z:0.00}, {off:0.0} m off across and {up:+0.0;-0.0} up: the route paused"));
        return missed;
    }

    CancellationTokenSource? _walk;

    /// <summary>Paths around what's in the way (the renderer out of sight's collision model), when there's one.</summary>
    public Walk.PathPlanner? Planner { get; set; }
    /// <summary>The height of the avatar's feet (walk mode knows its size).</summary>
    public Func<float?>? FeetZ { get; set; }
    /// <summary>A walk with no way around teleports there (the walk_teleport_fallback setting).</summary>
    public Func<bool> TeleportFallback { get; set; } = () => true;
    /// <summary>Always run (the walk_always_run setting): a //go runs.</summary>
    public Func<bool> AlwaysRun { get; set; } = () => false;

    /// <summary>The region's autopilot toward a point, running with Always run on. OpenSim's autopilot turns running off
    /// as it starts (ScenePresence.MoveToTargetHandle), so it's sent again after, and again half a second on, as the
    /// region may start the walk after the first has landed; what Second Life's does isn't known.
    /// Walking off Second Life, a point more than 2 m over the ground under it (upstairs, a balcony) goes at 2 m:
    /// OpenSim's autopilot flies the avatar to any point over one and a half avatar heights above the ground there
    /// (MoveToTarget), and a walk on the ground or a floor steers by X and Y alone, the floor carrying the avatar up the
    /// stairs. On Second Life, walking, it gets her own height (Level), and again as she climbs or comes
    /// down (KeepLevel): given a point above her it settles her east of it by about as far as it's above her. Flying, the
    /// height as given; a flying animation during a walk there is logged (WatchFlying).</summary>
    void AutoPilotTo(GridClient c, double x, double y, double z, CancellationToken ct = default)
    {
        lock (_pilotLock)
        {
            if (ct.IsCancellationRequested) return;
            SendAutoPilot(c, x, y, z);
        }
    }

    /// <summary>Held while a walk's point goes to the region (AutoPilotTo, checking the walk's token; KeepLevel, its
    /// aim) and while the autopilot is cancelled (CancelAutoPilot): a send either goes before the cancel, which ends
    /// it, or sees the walk stopped and doesn't go. A send after the awaits a stretch or a trusted walk starts from,
    /// landing after a stop's own cancel, left the region's autopilot walking her with nothing to end it (the walking
    /// review of one day).</summary>
    readonly object _pilotLock = new();

    /// <summary>A test's (//shortpilot METRES): the autopilot sent that far short of each point.</summary>
    volatile float _shortPilot;

    void SendAutoPilot(GridClient c, double x, double y, double z)
    {
        _aim = new Aim(x, y, z);
        if (!c.Self.Movement.Fly && !OnSecondLife && c.Network.CurrentSim is { } sim && _s.Region is { } w)
        {
            Utils.LongToUInts(sim.Handle, out var rx, out var ry);
            float lx = (float)(x - rx), ly = (float)(y - ry);
            if (lx >= 0 && ly >= 0 && lx < w.SizeX && ly < w.SizeY && w.TerrainHeight(lx, ly) is { } ground) z = Math.Min(z, ground + 2);
        }
        else if (!c.Self.Movement.Fly && OnSecondLife && _ops.Me() is { } me) z = Level(me.Pos.Z, z);
        if (_shortPilot > 0 && c.Network.CurrentSim is { } shortIn && _ops.Me() is { } from)
        {
            Utils.LongToUInts(shortIn.Handle, out var sx, out var sy);
            double dx = x - sx - from.Pos.X, dy = y - sy - from.Pos.Y, by = Math.Min(1, _shortPilot / Math.Max(0.01, Math.Sqrt(dx * dx + dy * dy)));
            (x, y) = (x - dx * by, y - dy * by);
        }
        _sent = (x, y, z);
        _sentAt = Environment.TickCount64;
        FaceWay(c, x, y);
        c.Self.AutoPilot(x, y, z);
        if (!AlwaysRun()) return;
        c.Self.Movement.AlwaysRun = true;
        _ = Task.Delay(500).ContinueWith(_ => { if (ReferenceEquals(_ops.Client, c) && c.Self.Movement.AlwaysRun) c.Self.Movement.AlwaysRun = true; }, TaskScheduler.Default);
    }

    /// <summary>Faces her the way the region's autopilot is about to walk her. It turns her avatar itself, but every agent update
    /// goes on saying which way we have her facing: left as before the walk, she swung back to that at each stop and round
    /// again to go on (seen by the blind tester's partner beside her on her club route: pausing, turning 90 or
    /// 180 degrees, then turning back), and her heading and every clock direction after a walk went by it. Not within a
    /// metre of the point: past it by a step, she'd be turned round.</summary>
    void FaceWay(GridClient c, double x, double y)
    {
        if (c.Self.SittingOn != 0 || c.Network.CurrentSim is not { } sim || _ops.Me() is not { } me) return;
        Utils.LongToUInts(sim.Handle, out var rx, out var ry);
        double dx = x - rx - me.Pos.X, dy = y - ry - me.Pos.Y;
        if (dx * dx + dy * dy < 1) return;
        var mv = c.Self.Movement;
        mv.BodyRotation = mv.HeadRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)Math.Atan2(dy, dx));
        mv.SendUpdate(false);
    }

    /// <summary>The height Second Life's autopilot is sent for a walk: hers (her middle), not the point's. Each of the 13
    /// stretches in the blind tester's logs at another person's place (three sessions) that stuck or ended
    /// short with the point 1 to 5 m over her middle (his height, a point on his floor) left her within 0.07 m of it north
    /// to south and east of it by 0.7 to 1.2 times that height, wherever she'd set out from and whichever way the stretch
    /// went: she walked a metre the wrong way, stuck with nothing ahead, and drifted east off the foot of his steps; the
    /// walks sent a point at her height arrived. The official viewer's Go here steers on its own side by X and Y
    /// (LLAgent::autoPilot), and Radegast's `//go xyz X,Y`, which she and another person write their routes in, sends her
    /// height. Logged once a walk where the point was half a metre or more over or under her.</summary>
    double Level(double mine, double given)
    {
        if (Math.Abs(given - mine) >= 0.5 && Interlocked.Exchange(ref _levelSaid, 1) == 0)
            WalkNote(string.Create(CultureInfo.InvariantCulture, $"go: the region's autopilot sent her own height ({mine:0.00}), not the point's ({given:0.00}), as on Second Life"));
        return mine;
    }

    /// <summary>On Second Life, walking: the region's autopilot sent the point again at her height when she's climbed or
    /// come down 0.4 m or more since it was last sent (at most twice a second), so a point a stretch is walked to never
    /// stands much over or under her (Level). Called from the loops watching a walk.</summary>
    void KeepLevel()
    {
        if (_aim is not { } a || _ops.Me() is not { } me || Math.Abs(me.Pos.Z - _sent.Z) < 0.4 || Environment.TickCount64 - _sentAt < 500) return;
        if (_ops.Client is not { } c || c.Self.Movement.Fly || !OnSecondLife) return;
        lock (_pilotLock)
            if (ReferenceEquals(_aim, a)) SendAutoPilot(c, a.X, a.Y, a.Z);
    }

    /// <summary>Where the region's autopilot is walking her now, as given (global), till it's let go.</summary>
    sealed record Aim(double X, double Y, double Z);
    volatile Aim? _aim;
    long _sentAt;
    int _levelSaid;
    /// <summary>The session is on Second Life's own grid (or its beta grid), not OpenSim's.</summary>
    bool OnSecondLife => Sojourn.Session.Login.Grids.IsSecondLife(Sojourn.Session.Login.Grids.Normalise(_s.Host.LoginUriFor(_s.Config)) ?? "");

    /// <summary>The last point the region's autopilot was sent (global), for the flying line.</summary>
    (double X, double Y, double Z) _sent;

    static readonly Dictionary<UUID, string> Flying = new()
    {
        [Animations.FLY] = "fly", [Animations.FLYSLOW] = "flyslow", [Animations.HOVER] = "hover",
        [Animations.HOVER_UP] = "hover_up", [Animations.HOVER_DOWN] = "hover_down",
    };

    /// <summary>Logs a flying animation on her while a walk of the region's autopilot goes (once a walk, in the session's
    /// log she sends as well as the walk log): on Second Life each stretch is sent at the goal's height, and whether its
    /// autopilot ever flies her to a point upstairs, as OpenSim's did, isn't known. Returns what stops the watch.</summary>
    Action? WatchFlying(string what)
    {
        if (_ops.Client is not { } c || c.Self.Movement.Fly) return null;
        int told = 0;
        void On(object? _, AvatarAnimationEventArgs e)
        {
            if (e.AvatarID != c.Self.AgentID || c.Self.Movement.Fly) return;
            var names = e.Animations.Where(a => Flying.ContainsKey(a.AnimationID)).Select(a => Flying[a.AnimationID]).ToList();
            if (names.Count == 0 || Interlocked.Exchange(ref told, 1) == 1) return;
            var at = c.Self.SimPosition;
            Utils.LongToUInts(c.Network.CurrentSim?.Handle ?? 0, out var rx, out var ry);
            var ground = _s.Region?.TerrainHeight(at.X, at.Y) is { } gh ? gh.ToString("0.0", CultureInfo.InvariantCulture) : "unknown";
            var line = string.Create(CultureInfo.InvariantCulture,
                $"go: a flying animation ({string.Join(", ", names)}) on the walk to {what}{(OnSecondLife ? " on Second Life" : "")}: at {at.X:0.0}, {at.Y:0.0}, {at.Z:0.0}, the ground {ground}; the autopilot was last sent {_sent.X - rx:0.0}, {_sent.Y - ry:0.0}, {_sent.Z:0.0}");
            Walk.WalkMode.Log(line);
            _s.Log.LogInformation("{Line}", line);
        }
        c.Avatars.AvatarAnimation += On;
        return () => c.Avatars.AvatarAnimation -= On;
    }

    /// <summary>Whether a cue's text is wanted (walk mode's settings: "follow").</summary>
    public Func<string, bool> CueText { get; set; } = _ => true;

    /// <summary>Walks to a point in the region by the region's own autopilot (as Radegast's //go: the region knows where
    /// the avatar really is; a host with no renderer hears its own position only now and then), saying how far, then
    /// how close it got once it has stopped. With the collision model, around what's in the way: a path of waypoints
    /// (PathPlanner), each walked by the region's autopilot in turn, each new stretch said; a stretch that sticks is
    /// marked and the rest planned again (twice), unless the region holds her on something the model hasn't got
    /// (TrustRegionAsync); to someone whose floor the plan can't reach, the way they walked there where they did lately
    /// (TrailRouteAsync). A goal out of reach where this floor meets it (on a stage, inside a
    /// bar) is walked as near as the way goes, said, unless that's a storey or more under it with its floor meeting hers
    /// only far off (PathPlanner.Plan.Beneath: no way); a person or a point on another floor, then on straight by the
    /// region (OnFromAsync). Seated, it stands first. With no way at all it says so, and
    /// teleports there once where that can work (walk_teleport_fallback; NoWayAsync), else names the command that
    /// would (<paramref name="tpHint"/>). Completes when the walk ends: true when it got there (or within 2.5 m, or as
    /// near as the way goes). People on their feet are gone round like things, those there as it sets out and those
    /// who step into the way after (Commands.WalkPeople.cs); <paramref name="toPerson"/>, the one it's to, excepted.
    /// Where the only way is through someone it ends short of them, saying who, and never by the teleport.
    /// <paramref name="thing"/>: the object it's to, whose floor is the one at its foot (FootOf). A portal (its name, or
    /// volume detect: PortalOf) is walked into, not stopped beside (IntoAsync). A teleport that isn't the walk's own
    /// (a portal on the way, an offer taken meanwhile) ends any walk there, quietly (WatchAway). <paramref name="into"/>:
    /// she asked to walk into it, whatever it is. <paramref name="recorded"/>: the stretch of a recorded route it's the walk
    /// of, walked straight before anything's planned (Commands.Recorded.cs). <paramref name="level"/>: the point was given
    /// with its height, which a teleport there goes by.</summary>
    public Task<bool> WalkAsync(Vector3 target, string what, double stop = 1, string? tpHint = null, UUID toPerson = default, UUID thing = default, bool into = false,
        Recorded? recorded = null, bool level = false)
    {
        if (_ops.Me() is null || _ops.Client is null) return Task.FromResult(false);
        EndFollowSaid();
        _walk?.Cancel();
        var walk = _walk = new CancellationTokenSource();
        var heading = _heading = new Walk.WalkMode.Target(what, () => new System.Numerics.Vector3(target.X, target.Y, target.Z), false);
        tpHint ??= string.Create(CultureInfo.InvariantCulture, $"//go tp xyz {target.X:0},{target.Y:0}");
        var foot = thing != UUID.Zero ? FootOf(thing, target) : ((float Z, float Reach)?)null;
        var portal = thing != UUID.Zero ? PortalOf(thing, what, note: true, asked: into) : null;
        return Task.Run(async () =>
        {
            var flying = WatchFlying(what);
            Interlocked.Exchange(ref _levelSaid, 0);
            var away = WatchAway(walk, portal);
            try
            {
                return portal != null ? await IntoAsync(portal, target, what, stop, tpHint, walk.Token, foot, away)
                    : await RouteAsync(target, what, stop, tpHint, walk.Token, toPerson, foot, recorded: recorded, level: level);
            }
            finally
            {
                away.Over = true;
                flying?.Invoke();
                if (_walk == walk || _walk == null) _aim = null;   // (nothing for KeepLevel to send again)
                if (_heading == heading) _heading = null;
                // (ended: nothing for walk mode's next key to cancel)
                Interlocked.CompareExchange(ref _walk, null, walk);
            }
        });
    }

    /// <summary>WalkAsync for something that goes on after it (a drive's points on foot): null when it was ended, by her keys or
    /// anything that takes a walk's place, rather than walked to its end.</summary>
    public async Task<bool?> WalkForAsync(Vector3 target, string what, bool level = false)
    {
        _byItself.Value = true;
        async Task<bool?> To(Vector3 to, string to_, bool given)
        {
            var task = WalkAsync(to, to_, level: given);
            var mine = _walk;
            bool got = await task;
            return mine is { IsCancellationRequested: true } ? null : got;
        }
        if (Beyond(target) && _ops.Client?.Network.CurrentSim is { } sim)
        {
            var found = await CrossingAsync(target);
            // (from far off what's past the border may not have come yet: nearer, along the line, and looked for again)
            if (found is not { Is: Walk.WalkMode.Over.Yes } && _ops.Me() is { } far && ToEdge(far.Pos, target) is > 20 and var off)
            {
                var d = target - far.Pos;
                var nearer = far.Pos + d * ((off - 12) / MathF.Max(0.1f, OverEdge(far.Pos, target).X != 0 ? MathF.Abs(d.X) : MathF.Abs(d.Y)));
                if (await To(nearer, "near the border", level) is null) return null;
                found = await CrossingAsync(target);
            }
            for (int i = 0; i < 4 && found is null && _ops.Me() is { } at0 && ToEdge(at0.Pos, target) < 25; i++)
            {
                await Task.Delay(1500);
                found = await CrossingAsync(target);
            }
            if (found is not { } cross) return await To(target, what, level);
            if (_ops.Me() is not { } now0 || Flat(now0.Pos, cross.Spot) >= 1 && await To(cross.Spot, "the border", true) is null) return null;
            if (_ops.Client?.Network.CurrentSim?.Handle == sim.Handle && _ops.Me() is { } at && Flat(at.Pos, cross.Spot) < 3
                && await To(new Vector3(cross.Spot.X + 4 * cross.Over.X, cross.Spot.Y + 4 * cross.Over.Y, cross.Spot.Z), "the next region", true) is null) return null;
            if (_ops.Client?.Network.CurrentSim is { } now && now.Handle != sim.Handle) target = InFrame(target, sim.Handle, now.Handle);
        }
        return await To(target, what, level);
    }

    /// <summary>Where to go over the border to a point past it: beside the straight line to it as near as may be, a spot a metre
    /// inside that there's a way to and nothing in front of for 5 m over it. Null: straight, as before (she's at the border already,
    /// no model, or no such spot). A walk to a point over a border isn't planned, and a trail card's points are a hundred
    /// metres apart: the straight line cut a corner of the road and held the blind tester between a wall and a street
    /// lamp, 3 m short of the next region.</summary>
    async Task<(Vector3 Spot, Vector2 Over, Walk.WalkMode.Over Is)?> CrossingAsync(Vector3 target)
    {
        if (Planner is not { CanAsk: true } planner || WalkMode is not { } walk || _ops.Me() is not { } me || ToEdge(me.Pos, target) is not (< 200f and var toEdge)) return null;
        var over = OverEdge(me.Pos, target);
        if (over.X != 0 && over.Y != 0) return null;
        // where the straight line meets that edge, a metre inside
        const float inside = 1f, step = 2f, widest = 24f, atMost = 40f;
        var d = target - me.Pos;
        float along = MathF.Abs(over.X != 0 ? d.X : d.Y);
        var meets = me.Pos + d * (along > 0.1f ? Math.Clamp((toEdge - inside) / along, 0, 1) : 0);
        var side = new Vector3(-over.Y, over.X, 0);
        float feet = FeetZ?.Invoke() ?? me.Pos.Z - 0.95f;
        var from = new System.Numerics.Vector2(me.Pos.X, me.Pos.Y);
        var spots = new List<(Vector3 At, Walk.WalkMode.Over Is)>();
        for (int k = 0; k <= 2 * (int)(widest / step); k++)
        {
            var spot = meets + side * (step * ((k + 1) / 2) * (k % 2 == 1 ? 1 : -1));
            if (spot.X is < 0.5f or > 255.5f || spot.Y is < 0.5f or > 255.5f) continue;
            spots.Add((spot, await walk.ClearOverAsync(new(spot.X, spot.Y, spot.Z), new(over.X, over.Y, 0))));
        }
        // (nearest the straight line first; one with a floor known past the border before one without)
        foreach (var (spot, sure) in spots.Where(s => s.Is != Walk.WalkMode.Over.No).OrderByDescending(s => s.Is))
        {
            if (Flat(me.Pos, spot) < 1) return (spot, over, sure);
            var to = new System.Numerics.Vector2(spot.X, spot.Y);
            var plan = await planner.PlanAsync(from, feet, to, null, default, spot.Z);
            if (plan is not { GoalMoved: false, Beneath: false, InWay: null }) continue;
            if (Length(me.Pos, plan.Waypoints) > Flat(me.Pos, spot) + atMost) continue;
            WalkNote(string.Create(CultureInfo.InvariantCulture, $"go: over the border at {spot.X:0.0},{spot.Y:0.0}, {Flat(spot, meets):0} m beside the straight line to {target.X:0.0},{target.Y:0.0}"));
            return (spot, over, sure);
        }
        WalkNote(string.Create(CultureInfo.InvariantCulture, $"go: no clear spot at the border by the straight line to {target.X:0.0},{target.Y:0.0}: straight"));
        return null;
    }

    /// <summary>Seated (a chair, a pose ball, a dance): stood up first, as walking needs ("Standing up to walk.").</summary>
    async Task<bool> StandFirstAsync(CancellationToken ct)
    {
        if (_ops.Client is not { } c || c.Self.SittingOn == 0) return true;
        _say("Standing up to walk.");
        WalkMode?.StandAsked();
        await _ops.DoAsync("LLAgent", "requestStand");
        for (int i = 0; i < 30 && c.Self.SittingOn != 0 && !ct.IsCancellationRequested; i++) await Task.Delay(100, CancellationToken.None);
        if (c.Self.SittingOn != 0) { if (!ct.IsCancellationRequested) _say("Couldn't stand up, so not walking."); return false; }
        await Task.Delay(600, CancellationToken.None);   // (the region places the avatar beside the seat)
        return !ct.IsCancellationRequested;
    }

    volatile Walk.WalkMode.Target? _heading;
    /// <summary>Where a walk or a follow of this app's is heading now (walk mode's beacon), or null.</summary>
    public Walk.WalkMode.Target? Heading => _heading;
    /// <summary>Walk mode, for //beacon.</summary>
    public Walk.WalkMode? WalkMode { get; set; }

    /// <param name="into">a portal's approach (IntoAsync): said as a walk into it, the step in to follow, so never "out of
    /// reach" for the stand-in it's walked to.</param>
    async Task<bool> RouteAsync(Vector3 target, string what, double stop, string tpHint, CancellationToken ct, UUID toPerson = default, (float Z, float Reach)? foot = null,
        bool into = false, Recorded? recorded = null, bool level = false)
    {
        if (!await StandFirstAsync(ct)) return false;
        if (_ops.Me() is not { } me || _ops.Client is not { } c || c.Network.CurrentSim is not { } sim) return false;
        ulong origin = sim.Handle;   // the target's frame: a route's point past a border runs beyond 256 or below 0
        double near = Math.Max(stop, 1.2);
        var flat = new Vector2(target.X - me.Pos.X, target.Y - me.Pos.Y).Length();
        // to someone she's beside already: said, no walk (a walk would be a step into them)
        if (toPerson != UUID.Zero && AlreadyBeside(me.Pos, target, stop))
        {
            CancelAutoPilot();   // (a walk this one took over from may still have the region's autopilot going)
            _say($"Already beside {what}: {_ops.Where(Person(toPerson)?.Pos ?? target) ?? Bearings.MetresTenths(flat)}.");
            return true;
        }
        var people = new Bystanders(toPerson) { Through = SeatOf(toPerson) };
        await NameSeatsAsync(me.Pos, target);
        // a recorded route's stretch: straight, as it was walked, unless she isn't on it or something says not to
        bool straight = false;
        if (recorded != null)
        {
            var set = await SetOutAsync(recorded, me.Pos, people, ct, origin);
            if (ct.IsCancellationRequested) return false;
            if (set == Set.Elsewhere) recorded = null;
            if (recorded is { Fell: true }) return await FellAsync(me.Pos.Z, target, what, origin);
            // (up to a floor that hadn't loaded, LoadedAsync: on from there)
            if (recorded is { Waited: true } && c.Network.CurrentSim?.Handle == origin && _ops.Me() is { } on)
            {
                me = on;
                flat = Flat(me.Pos, target);
            }
            straight = set == Set.Straight;
        }
        var route = straight ? null : await PlanAsync(me.Pos, target, ct, people, foot);
        if (ct.IsCancellationRequested) return false;
        // no step to take for the people she's standing among: planned again without those against her (Bystanders.Beside)
        if (route is { Legs.Count: 0, InWay: not null } && SetsOutAmong(people, me.Pos))
        {
            route = await PlanAsync(me.Pos, target, ct, people, foot);
            if (ct.IsCancellationRequested) return false;
        }
        // no way with the stuck spots of her walks in the last two minutes counted as walls: taken back and planned again,
        // as a walk does with its own spot mid-walk. Kept, they made her next walk, route step or //route resume after a
        // stick "no way" (a teleport, a paused route) for two minutes where the model had a way through them, as on another
        // person's steps on 1206 (the walking review of one day)
        if (route is { Legs.Count: 0, InWay: null } && Planner is { } spotted && spotted.UnblockAll() is > 0 and var spots)
        {
            WalkNote($"go: no way with {spots} stuck {(spots == 1 ? "spot" : "spots")} of ours counted as walls: taken back, planned again");
            route = await PlanAsync(me.Pos, target, ct, people, foot);
            if (ct.IsCancellationRequested) return false;
        }
        // the goal out of reach with those spots counted, its stand-in as far off as a route's step ending there would
        // pause (RoutePointOff), and in reach without them: taken back too. Kept, a spot one route step marked stood
        // across the way to the next steps' points there, and every //route resume walked the same way round to the same
        // stand-in 3 m short of the point and paused again (her club's entrance: steps 162 and 165, four
        // resumes each, the spots 0.7 m from the points). Nearer than that, the stand-in does, as before
        if (route is { Moved: true, InWay: null, Legs.Count: > 0, Of.Spots.Count: > 0 } outOfReach
            && Flat(new Vector3(outOfReach.Legs[^1].X, outOfReach.Legs[^1].Y, 0), target) >= RoutePointOff && Planner is { } spotsIn)
        {
            var kept = spotsIn.TakeAll();
            bool taken = false;
            try
            {
                var without = await PlanAsync(me.Pos, target, ct, people, foot);
                if (ct.IsCancellationRequested) return false;
                if (without is null or { Moved: false, InWay: null, Legs.Count: > 0 })
                {
                    int counted = outOfReach.Of!.Spots.Count;
                    WalkNote($"go: out of reach with {counted} stuck {(counted == 1 ? "spot" : "spots")} of ours counted as walls, in reach without: taken back, planned again");
                    (route, taken) = (without, true);
                }
            }
            finally { if (!taken) spotsIn.Restore(kept); }
        }
        // to someone whose floor the plan can't reach, or with no way at all: the way they walked there, where they did
        // lately (Trails: another person up steps the model lacked); before a way planned for a narrower body
        // than the planner's, which the region may not walk
        if (toPerson != UUID.Zero && route is { InWay: null } planned && (planned.Legs.Count == 0 || planned.Beyond || planned.Narrow)
            && await TrailRouteAsync(toPerson, me.Pos, planned) is { } byTrail)
            route = byTrail;
        // no way just after coming into the region: what the way goes over may not have come yet (a bridge, 3 s over a
        // border: LoadedAsync), so looked for again a while before it's said, or teleported past
        if (route is { Legs.Count: 0, InWay: null } && recorded is not { Waited: true } && Environment.TickCount64 - _s.RegionSince < JustIn && c.Network.CurrentSim?.Handle == origin)
        {
            WalkNote(string.Create(CultureInfo.InvariantCulture, $"go: no way {(Environment.TickCount64 - _s.RegionSince) / 1000.0:0} s into the region: maybe not loaded, so looked for again"));
            CancelAutoPilot();
            _say("No way there yet, and this region may still be loading: waiting a moment.");
            long asked = Environment.TickCount64;
            while (route is { Legs.Count: 0, InWay: null } && Environment.TickCount64 - asked < LoadWait)
            {
                try { await Task.Delay(2000, ct); } catch (OperationCanceledException) { return false; }
                if (_ops.Me() is not { } still || c.Network.CurrentSim?.Handle != origin) break;
                me = still;
                flat = Flat(me.Pos, target);
                route = await PlanAsync(me.Pos, target, ct, people, foot);
                if (ct.IsCancellationRequested) return false;
            }
        }
        // no way: past a border since it set out, the target put in this region's frame, and no teleport while it's
        // still over the border (the teleport is within the region she's in) nor a hint by coordinates of the other's
        bool triedOn = false;
        async Task<bool> NoWay(float? round = null)
        {
            // (a point given with its height, a card's or a route's: straight at it first, the once)
            if (level && !triedOn && round == null)
            {
                triedOn = true;
                if (await StraightAtAsync(target, what, near, ct, origin, people) is { } ended) return ended;
            }
            return await NoWayThere(round);
        }
        Task<bool> NoWayThere(float? round)
        {
            if (_ops.Client?.Network.CurrentSim is not { } now || now.Handle == origin) return NoWayAsync(target, what, tpHint, round: round, level: level);
            var here = InFrame(target, origin, now.Handle);
            return NoWayAsync(here, what, tpHint.StartsWith("//go tp xyz", StringComparison.Ordinal) ? null : tpHint, teleport: !Beyond(here), level: level);
        }
        // (planned after all, for someone standing on the recorded line or a drop under it: a way that gets there, and no
        // long way round. Else, for someone, straight on, to end at them if they're still there)
        if (recorded != null && !straight && route is { InWay: null } way && (way.Legs.Count == 0 || way.Moved || recorded.TooFar(way.Legs, me.Pos)))
        {
            if (recorded.Someone) (route, straight) = (null, true);
            else if (way.Legs.Count > 0 && recorded.TooFar(way.Legs, me.Pos)) return await NoWay(Length(me.Pos, way.Legs));
        }
        if (route is { Legs.Count: 0, InWay: null }) return await NoWay();
        if (route is { Legs.Count: 0, InWay: { } hemmed })
        {
            CancelAutoPilot();   // (a walk this one took over from may still have the region's autopilot going)
            _say(await NotWalkingAsync(hemmed, target, what));
            return flat < 2.5;
        }
        // (no way planned: one straight line by the region's autopilot, watched to its end)
        var r = route ?? new Route(new List<System.Numerics.Vector2> { new(target.X, target.Y) }, false) { Straight = true };
        // to a person: ending short of them, on the way's own line (BesideThem)
        if (toPerson != UUID.Zero) r = BesideThem(r, me.Pos, target, stop);
        var legs = r.Legs;
        // a goal out of reach (up on a stage, inside a bar): its stand-in, the nearest spot the way goes to; a way cut
        // short of someone standing in it: where it was cut; a walk to someone: the spot beside them
        Vector3 End() => r.Moved || r.InWay != null || r.Beside ? new Vector3(legs[^1].X, legs[^1].Y, target.Z) : target;
        string Short() => r.Moved && !into ? $"; {what} is out of reach, so as near as the way goes, {Bearings.Metres(Flat(End(), target))} short" : "";
        // "Walking 12 metres to X." or, into a portal, "Walking 12 metres into X." ("Walking into X." from under 2 m)
        string Walking(float m, string to = "to") => into ? (m < 2 ? $"Walking into {what}" : $"Walking {Bearings.Metres(m)} into {what}") : $"Walking {Bearings.Metres(m)} {to} {what}";
        // a step aside for someone (Aside): the same walk to her, so the plain line, and its stretches walked unsaid
        // (their trail: its points unsaid, as a person following them says none)
        bool quiet = r.Trail || SameWalk(r, Length(me.Pos, legs) - flat);
        if (r.Straight) Going($"{Walking(r.Beside ? Length(me.Pos, legs) : flat)}{recorded?.RiseSaid(me.Pos)}.");
        else if (r.Trail) Going($"Walking {Bearings.Metres(Length(me.Pos, legs))} to {what} the way they went{(Math.Abs(r.Rise) >= 1 ? $", {(r.Rise > 0 ? "up" : "down")} {Bearings.Metres(Math.Abs(r.Rise))}" : "")}.");
        else if (quiet) Going($"{Walking(Length(me.Pos, legs))}.");
        else
        {
            var line = legs.Count == 1 ? $"{Walking(Length(me.Pos, legs), "toward")}{Short()}."
                : r.Around is { Count: > 0 } round ? $"{Walking(Length(me.Pos, legs))}, around {await NamesAsync(round)}: {legs.Count} stretches{Short()}."
                : Math.Abs(r.Rise) >= 1.5f ? $"{Walking(Length(me.Pos, legs))}, {(r.Rise > 0 ? "up" : "down")} {Bearings.Metres(Math.Abs(r.Rise))}: {legs.Count} stretches{Short()}."
                : $"{Walking(Length(me.Pos, legs))}, around something in the way: {legs.Count} stretches{Short()}.";
            if (r.InWay is { } cutAt) _say($"{line} {await OnlyAsFarAsync(cutAt, target)}");
            else if (r.Moved) _say(line);
            else Going(line);
        }
        int replans = 0, dodges = 0, lifts = 0;
        bool trustedGoal = false;   // (the region trusted with the goal itself: once a walk, and again after a lift, Lifts)
        bool shutIn = false;   // (a stuck spot that left no way taken back and the region trusted: once a walk)
        int sentOn = -1;   // (the stretch she was sent on along after stopping just short of its corner: once each)
        for (int i = 0; i < legs.Count; i++)
        {
            System.Numerics.Vector2? marked = null;   // (the stuck spot marked at this stretch, if one was)
            if (ct.IsCancellationRequested || _ops.Me() is not { } here) return false;
            bool last = i == legs.Count - 1;
            var leg = last ? End() : new Vector3(legs[i].X, legs[i].Y, target.Z);
            if (i > 0 && !quiet && sentOn != i)
            {
                var d = new Vector2(leg.X - here.Pos.X, leg.Y - here.Pos.Y);
                Going($"{i + 1} of {legs.Count}: {Bearings.Metres(d.Length())} to the {Bearings.Point(Bearings.Compass(0, 0, d.X, d.Y))}.");
            }
            // (within this of the stretch's end it counts as there: 0.5 m at a corner, the walk's own reach at its end;
            // a stand-in short of a goal on another floor that starts under AimShort from her counts as reached, and
            // the walk goes on from there as from the stand-in: a stretch that near from a standstill held her 2 s on
            // Second Life, her route's step 3 on 1212, before straight on worked)
            double reach = r.Straight ? near : !last ? 0.5 : r.InWay != null ? 1.3 : r.Beside ? 0.6 : !r.Moved ? near
                : r.Beyond && MeIn(origin) is { } fromHere && Flat(fromHere, leg) < AimShort ? AimShort : 0.6;
            var sentTo = last ? leg : AimFor(leg, origin, reach);
            var g = GlobalIn(sentTo, origin);
            AutoPilotTo(c, g.X, g.Y, g.Z, ct);
            // someone stepping into the way has it planned afresh round them, a few times a walk, where there's a model to plan by
            // (not on someone's trail: planned afresh round people, it would leave it)
            bool dodging = HeedPeople && dodges < Dodges && Planner is { CanAsk: true } && !Beyond(target) && !r.Trail;
            Leg got;
            if (r.Straight)
            {
                recorded?.SetsOut(here.Pos);
                bool there = r.Beside ? await WatchWalkAsync(End(), BesideReach, ct, origin, null, people, dodging, (toPerson, what))
                    : await WatchWalkAsync(target, near, ct, origin, null, people, dodging, recorded: recorded);
                if (recorded is { Fell: true }) return await FellAsync(here.Pos.Z, target, what, origin);
                if (people.Met == null && recorded is not { Stuck: true }) return there;
                got = people.Met != null ? Leg.Met : Leg.Stalled;
            }
            else got = await LegAsync(leg, reach, ct, origin, dodging ? people : null,
                last && r.InWay != null ? 1.2 : 0, r.Narrow && r.Of is { } of && i < of.Lows.Count ? of.Lows[i] - FellBy : null,
                stopsShort: !last && sentOn != i);
            if (got == Leg.Cancelled)
            {
                if (!ct.IsCancellationRequested) CancelAutoPilot();   // (her place gone 5 s, not a stop: nothing else ends it)
                return false;
            }
            // off a narrow way (the side of steps, beside a squeeze): ended and said, as a straight on off an edge is
            // (where it went on, the walk went on under the way, round by its corners across, and ended there)
            if (got == Leg.Fell)
            {
                CancelAutoPilot();
                WalkNote(string.Create(CultureInfo.InvariantCulture, $"go: off the way on stretch {i + 1} of {legs.Count}, planned for a narrower body: her feet more than {FellBy:0.0} m under its lowest floor there ({r.Of!.Lows[i]:0.00})"));
                return await FellAsync(_legTop, target, what, origin);
            }
            UUID? who = null;   // whoever the way is planned again for
            bool cutEnd = false, onItsFloor = false;
            if (got == Leg.Reached)
            {
                if (!last) continue;
                if (r.InWay is { } cut)
                {
                    // as far as the way went, short of someone standing in it: let go at once, 1.3 m before its end (she
                    // goes on 1 to 1.5 m at a walk: let go a metre before it she ended 1.1 to 1.6 m from the visitor, for
                    // the 1.5 meant) and sooner at a run (LegAsync's lead: a metre before it at 5 m/s she ran on into the
                    // visitor), and planned once more from here, as they may have moved on while she walked up
                    CancelAutoPilot();
                    (who, cutEnd) = (cut, true);
                }
                else if (r.Moved && r.Beyond && foot == null && !trustedGoal)
                {
                    // as near as the way goes to a person or a point on a floor the model can't reach from hers: on to it
                    // straight by the region, trusted, where that can't be a fall of more than a few metres (OnFromAsync)
                    trustedGoal = true;
                    if (await OnFromAsync(leg, target, what, near, ct, origin, people, r.Of?.Under) is { } ended) return ended;
                    onItsFloor = true;
                }
                else return r.Beside ? await WatchWalkAsync(leg, BesideReach, ct, origin, null, people, beside: (toPerson, what))
                    : r.Moved ? await WatchWalkAsync(leg, 0.8, ct, origin, (target, what), people) : await WatchWalkAsync(target, near, ct, origin, null, people);
            }
            else if (got == Leg.Met)
            {
                who = people.Met;
                people.Met = null;
                dodges++;
            }
            else
            {
                CancelAutoPilot();
                if (_ops.Me() is not { } stuck) return false;
                // up against someone: it ends here and says who. No spot marked (they'll move), no pushing on at them
                // again, and never the teleport a way that keeps sticking ends in
                if (Against(people, stuck.Pos, leg) is { } person) return await EndInWayAsync(person, target, letGo: false);
                // stood just short of a corner: most likely the region's autopilot counting her there. Second Life's ends a
                // walk anywhere up to a metre or so from its point (nearest over 0.5 m in 131 of 711 of her walks through
                // one day), so of her stuck spots with nothing of the model's ahead most were 0.5 to 1 m short of a
                // corner, each marked as a wall there and the way planned round it. Sent on along the stretch (AimFor's
                // 1.4 m, which walked her on in 105 of 111) before anything is marked, once a stretch
                if (!last && !r.Straight && sentOn != i && MeIn(origin) is { } at && Flat(at, leg) is var shortBy && shortBy < AimShort)
                {
                    WalkNote(string.Create(CultureInfo.InvariantCulture, $"go: stopped {shortBy:0.00} m short of stretch {i + 1} of {legs.Count}'s corner: sent on"));
                    sentOn = i--;
                    continue;
                }
                // stuck on a recorded stretch off its line (a corner cut, a rail's end): back onto it and on from there, once
                if (r.Straight && recorded != null)
                {
                    NoteStuck("go: stuck on the way as recorded", stuck.Pos, target, target, origin);
                    if (await BackOnLineAsync(recorded, ct, origin) is { } backOn)
                    {
                        if (ct.IsCancellationRequested) return false;
                        if (backOn == Leg.Cancelled) { CancelAutoPilot(); return false; }   // (her place gone 5 s)
                        if (backOn == Leg.Fell) return await FellAsync(_legTop, target, what, origin);
                        i = sentOn = -1;
                        continue;
                    }
                    if (ct.IsCancellationRequested) return false;
                    if (_ops.Me() is { } moved) stuck = moved;
                }
                if (Planner == null)
                {
                    if (recorded == null) return false;
                    return await NoWay();
                }
                var head = $"go: stuck on stretch {i + 1} of {legs.Count}{(r.Trail ? " of their trail" : "")}, time {replans + 1} of 3 (the third ends the walk)";
                // the region holding her on something the model hasn't got, with nothing of the model's ahead and no drop
                // it has on the way: its word wins, so no stuck spot, on by its autopilot (her walks of one day, carried
                // up steps the model lacked while each stretch stuck, was marked and gone round, and the third ended in "no
                // way"): to the goal itself, once a walk, where the model has its floor out of reach (her walks were planned
                // to a spot 7 m short of another person); else to this stretch's end, then on with the rest
                bool toGoal = r.Beyond && !trustedGoal;
                var aim = toGoal ? new Vector3(target.X, target.Y, foot?.Z ?? target.Z) : leg;
                // (straight on by the region is what just stuck on a recorded stretch)
                var (lifted, untrusted) = r.Straight && recorded != null ? (null, null) : await LiftedAsync(stuck.Pos, aim, origin);
                if (lifted != null)
                {
                    NoteStuck($"{head}; lifted, so trusting the region", stuck.Pos, aim, target, origin);
                    trustedGoal |= toGoal;
                    // (the walk's own end, where she has to be on its floor; a corner or a stand-in, there across)
                    bool end = toGoal || last, itsFloor = toGoal || last && !r.Moved;
                    var trust = await TrustRegionAsync(aim, $"{lifted} and nothing of the model's ahead: no stuck spot", toGoal ? near : last ? (r.Moved ? 0.6 : near) : 0.5, itsFloor, end,
                        toGoal ? "so on as near as the way goes, planned again from here" : "no way, so it ends as one", ct, origin, ontoItsFloor: toGoal);
                    switch (trust.Got)
                    {
                        case Trust.Cancelled: return false;
                        case Trust.There when toGoal: return await WatchWalkAsync(aim, near, ct, origin, null, people);
                        case Trust.There when !last: continue;
                        case Trust.There:
                            return r.Beside ? await WatchWalkAsync(leg, BesideReach, ct, origin, null, people, beside: (toPerson, what))
                                : r.Moved ? await WatchWalkAsync(leg, 0.8, ct, origin, (target, what), people) : await WatchWalkAsync(target, near, ct, origin, null, people);
                        case Trust.Close:
                            if (!toGoal && r.Moved) _say($"Finished walking, as near to {what} as the way goes: {what} is {_ops.Where(target) ?? Bearings.Metres(Flat(trust.At, target))}.");
                            else _say($"Finished walking, {OffWords(Flat(trust.At, aim))} from the destination.");
                            return true;
                        case Trust.OnItsFloor:
                            onItsFloor = true;
                            break;
                        case Trust.Fell:
                            return await FellAsync(stuck.Pos.Z, target, what, origin);
                    }
                    // no nearer: making for the goal itself, the walk goes on as near as the way goes, as it did before
                    // the region was trusted (a stage with no steps); else it ends as one with no way does (the
                    // teleport where one can land, which the third stick had)
                    if (!onItsFloor && (!toGoal || ++replans > 2)) return await NoWay();
                }
                else
                {
                    // stuck on the way: something the model hadn't (a thin post, a doorway the region won't fit): marked,
                    // planned again; the session log says what the model has there, so her log can tell
                    if (!r.Straight || recorded == null) NoteStuck(untrusted != null ? $"{head}; {untrusted}" : head, stuck.Pos, leg, target, origin);
                    var dir = Vector2.Normalize(new Vector2(leg.X - stuck.Pos.X, leg.Y - stuck.Pos.Y));
                    marked = new System.Numerics.Vector2(stuck.Pos.X + dir.X * 0.7f, stuck.Pos.Y + dir.Y * 0.7f);
                    Planner.Block(marked.Value, 0.6f, TimeSpan.FromMinutes(2), stuck.Pos.Z);
                    if (++replans > 2) return await NoWay();
                }
            }
            if (_ops.Me() is not { } from) return false;
            Vector3? cutStood = cutEnd && who is { } blocker && people.Stood.TryGetValue(blocker, out var stoodAt) ? stoodAt : null;
            var again = await PlanAsync(from.Pos, target, ct, people, foot);
            if (ct.IsCancellationRequested) return false;
            // on its floor by the trust's measure (level with the goal), and the model, planning from there, still has
            // the goal's floor out of reach: a step short of it, a step the planner can't take. Her club's curved stairs
            // on Second Life: steps of 0.53 m in the model, the region lifted her onto the landing one step
            // under the club's floor, her middle 0.54 m under the point's height, and the walk went to the stand-in beside
            // her and ended there "as near as the way goes", 9 m short, the route paused. On by the region again from
            // where she is, unsaid, while each go lifts her (OnItsFloor is a climb of half a metre or more), Lifts at most
            while (onItsFloor && foot == null && lifts < Lifts && again is { Moved: true, Beyond: true, InWay: null, Legs.Count: > 0 } stillOut)
            {
                lifts++;
                WalkNote("go: the model still has the goal's floor out of reach from here: on by the region again");
                if (await OnFromAsync(from.Pos, target, what, near, ct, origin, people, stillOut.Of?.Under, again: true) is { } onEnded) return onEnded;
                if (_ops.Me() is not { } upNow) return false;
                from = upNow;
                again = await PlanAsync(from.Pos, target, ct, people, foot);
                if (ct.IsCancellationRequested) return false;
            }
            // on a recorded stretch, a way many times its length is a wrong turn of the model's (58 m down off the stairs and
            // round the building for a point 3.2 m off), and is never walked: no way, unless it's only for someone who
            // stepped in, whom she then goes on toward, to end at them if they stay
            if (recorded != null && again is { InWay: null } back)
            {
                bool tooFar = recorded.TooFar(back.Legs, from.Pos);
                if (got == Leg.Met && (tooFar || back.Moved || back.Legs.Count == 0))
                {
                    WalkNote("go: no short way round them on a recorded stretch: straight on");
                    r = new Route(new List<System.Numerics.Vector2> { new(target.X, target.Y) }, false) { Straight = true };
                    legs = r.Legs;
                    i = sentOn = -1;
                    continue;
                }
                if (tooFar) return await NoWay(Length(from.Pos, back.Legs));
            }
            if (again is { Legs.Count: 0, InWay: null })
            {
                // the spot just marked left her no way, where the model had one through it: the only way it has, which
                // the region held her on for a moment (the blind tester on another person's steps: stuck
                // mid-steps on the way the model had up them, the spot shut her in, 12 floor nodes she could get to,
                // and "no way" for two minutes, every walk from there; minutes later the same route went up from half
                // a metre on). The spot taken back, on by the region to the walk's end, once a walk
                if (marked is { } spot && !shutIn && Planner is { } planner)
                {
                    shutIn = true;
                    planner.Unblock(spot);
                    var without = await PlanAsync(from.Pos, target, ct, people, foot);
                    if (ct.IsCancellationRequested) return false;
                    if (without is not { Legs.Count: 0 } && await OnThroughAsync(r, End(), target, what, near, ct, origin, people) is { } through)
                        return through;
                }
                return await NoWay();
            }
            // to a person: beside them now, or as near them as there's room with someone else beside them
            if (toPerson != UUID.Zero && !r.Moved && !r.Trail
                && (AlreadyBeside(from.Pos, target, stop) || again is { InWay: not null } && Flat(from.Pos, target) < BesideWithin && !OtherFloor(from.Pos, target)))
            {
                if (got == Leg.Met) CancelAutoPilot();   // (let go already otherwise: a second let-go is a step more)
                await Task.Delay(700, CancellationToken.None);   // (coming to a stop: where they are is said from where she stands)
                _say(FinishedBeside(toPerson, what));
                return true;
            }
            // still there, or no step further to take toward them
            // (let go already unless it was walking on when someone stepped in: letting go is a press of forward, a step more each time)
            bool walkingOn = got == Leg.Met;
            if (again is { InWay: { } still } && (again.Value.Legs.Count == 0 || cutEnd && still == who)) return await EndInWayAsync(still, target, walkingOn);
            // within 2 m of the point no way is planned (PlanAsync), and the straight line left is through them: it ends
            // here, unless the one the way was cut at has moved on
            if (again == null && who is { } close && Flat(from.Pos, target) < 2
                && (!cutEnd || cutStood is { } was && Others(people.To).Any(p => p.Id == close && Flat(p.Pos, was) < 0.4f)))
                return await EndInWayAsync(close, target, walkingOn);
            // stuck within 2 m of the walk's end on its floor, where no way is planned (PlanAsync): it ends here, as a walk
            // ending that near does, rather than going straight on into what held her, twice, to the third stick's "no
            // way" and a teleport or a paused route, after "going round: 1 stretch" said each time (the walking review
            // of one day)
            if (again == null && got == Leg.Stalled && who == null && !onItsFloor && Planner != null && !Beyond(target)
                && Flat(from.Pos, target) is var short2 && short2 < 2 && !OtherFloor(from.Pos, new Vector3(target.X, target.Y, foot?.Z ?? target.Z)))
            {
                WalkNote(string.Create(CultureInfo.InvariantCulture, $"go: stuck {short2:0.0} m from the walk's end, on its floor: ended there"));
                _say(r.Moved ? $"Finished walking, as near to {what} as the way goes: {what} is {_ops.Where(target) ?? Bearings.Metres(short2)}."
                    : $"Finished walking, {OffWords(short2)} from the destination (something was in the way).");
                return true;
            }
            // how much further the new way is than what was left of the old: said from Further up, and under Aside,
            // round people alone, it's the same walk still (who stepped in is said, the stretches aren't)
            float left = Length(from.Pos, legs.GetRange(i, legs.Count - i));
            r = again ?? new Route(new List<System.Numerics.Vector2> { new(target.X, target.Y) }, false);
            if (toPerson != UUID.Zero) r = BesideThem(r, from.Pos, target, stop);
            legs = r.Legs;
            float now = Length(from.Pos, legs), more = now - left;
            // (up or down on its floor by the region's way: the rest walked unsaid, its end said as any walk's)
            quiet = onItsFloor || again != null && !cutEnd && who != null && SameWalk(r, more);
            var stretches = $"{legs.Count} {(legs.Count == 1 ? "stretch" : "stretches")}";
            var far = more >= Further ? $", {Bearings.Metres(now)} from here" : "";
            if (r.InWay is { } only) _say(await OnlyAsFarAsync(only, target));
            else if (onItsFloor) { }
            else if (cutEnd) _say($"The way is clear now; going on{far}: {stretches}.");
            else if (who is not { } stepped) _say($"Something's in the way; going round{far}: {stretches}.");
            else if (quiet) _say($"{Cap(await NameOfAsync(stepped))} is in the way; going round.");
            else if (again != null) _say($"{Cap(await NameOfAsync(stepped))} is in the way; going round{far}: {stretches}.");
            i = sentOn = -1;
        }
        return false;
    }

    static float Flat(Vector3 a, Vector3 b) => new Vector2(a.X - b.X, a.Y - b.Y).Length();

    /// <summary>A walk that stuck, in the session log: <paramref name="what"/>, where she is (her feet), where she was
    /// heading and the walk's end, then what the collision model has there (walk mode's StuckAsync: rays ahead, what it
    /// hasn't got, the parcels, the region's word). <paramref name="at"/> in the frame of the region she's in, the
    /// other two in <paramref name="origin"/>'s (where the walk began), put in hers when she's crossed since, since the
    /// model's rays and the parcels are hers.</summary>
    void NoteStuck(string what, Vector3 at, Vector3 toward, Vector3 end, ulong origin)
    {
        if (WalkMode is not { } walk) return;
        if (_ops.Client?.Network.CurrentSim is { } sim && sim.Handle != origin)
        {
            (toward, end) = (InFrame(toward, origin, sim.Handle), InFrame(end, origin, sim.Handle));
            what += $", in {sim.Name} past the border (its frame)";
        }
        float feet = FeetZ?.Invoke() ?? at.Z - 0.95f;
        walk.NoteStuck(string.Create(CultureInfo.InvariantCulture,
                $"{what}: at {at.X:0.00},{at.Y:0.00},{at.Z:0.00} (feet {feet:0.00}), heading for {toward.X:0.00},{toward.Y:0.00} ({Flat(at, toward):0.0} m on), the walk's end {end.X:0.00},{end.Y:0.00},{end.Z:0.00}"),
            new(at.X, at.Y, at.Z), feet, new(toward.X, toward.Y, toward.Z));
    }

    /// <summary>Stuck where the region holds her on something the model hasn't got, with nothing of the model's ahead and
    /// no drop it has on the way to <paramref name="toward"/> (WalkMode.LiftedAsync), standing (not flying, not falling
    /// or jumping): the words for the log, or null; and, lifted but not trusted, why not. <paramref name="toward"/> in
    /// <paramref name="origin"/>'s frame, <paramref name="at"/> in hers.</summary>
    async Task<(string? Lifted, string? Not)> LiftedAsync(Vector3 at, Vector3 toward, ulong origin)
    {
        if (WalkMode is not { } walk || _ops.Client is not { Network.CurrentSim: { } sim } c || c.Self.Movement.Fly || Math.Abs(c.Self.Velocity.Z) > 1) return (null, null);
        var ahead = InFrame(toward, origin, sim.Handle);
        float feet = FeetZ?.Invoke() ?? at.Z - 0.95f;
        return await walk.LiftedAsync(new(at.X, at.Y, at.Z), feet, new(ahead.X, ahead.Y, ahead.Z));
    }

    enum Trust { There, Close, NoNearer, Cancelled, OnItsFloor, Fell }

    /// <summary>A walk where the region has a way the model hasn't got (<paramref name="why"/> says how it's known, for
    /// the log): no stuck spot marked, no way round planned on a model that lacks what she's on, but on toward
    /// <paramref name="goal"/> by the region's autopilot, watched for getting nearer (across and up or down alike, so
    /// climbing steps counts) by a tenth of a metre in 3 s. There: within <paramref name="within"/> across, and on its
    /// floor where <paramref name="itsFloor"/> (the walk's own goal: under or over it isn't there). No nearer: Close
    /// where it's the walk's <paramref name="end"/> and she's within 2.5 m of it (on its floor, as before), else
    /// NoNearer, the log saying what comes of that (<paramref name="otherwise"/>). With <paramref name="ontoItsFloor"/>
    /// (making for the walk's goal on another floor), on its floor is level with it (her middle within 0.6 m of its
    /// height, or her feet within 0.4 m: a point given at a floor's height), not within 2 m (OtherFloor); and OnItsFloor
    /// once she's climbed or come down half a metre or more and is on it, so the model, which has that floor, plans the
    /// rest; and Fell, let go at once, when she's come down more than a step instead, making for a goal above where she
    /// set out: off an edge, which is no way to it (another person's deck on Second Life: straight on from its
    /// north edge she came down off it and "as near as the way goes" was said 4 m under him). At: where she was last, in
    /// <paramref name="origin"/>'s frame.</summary>
    async Task<(Trust Got, Vector3 At)> TrustRegionAsync(Vector3 goal, string why, double within, bool itsFloor, bool end, string otherwise,
        CancellationToken ct, ulong origin, bool ontoItsFloor = false, bool watchFall = false)
    {
        if (_ops.Client is not { } c || ct.IsCancellationRequested) return (Trust.Cancelled, goal);
        WalkNote(string.Create(CultureInfo.InvariantCulture, $"go: trusting the region, {why}, on to {goal.X:0.00},{goal.Y:0.00},{goal.Z:0.00} by its autopilot"));
        var g = GlobalIn(goal, origin);
        AutoPilotTo(c, g.X, g.Y, g.Z, ct);
        long start = Environment.TickCount64, progressAt = start;
        double best = double.MaxValue;
        Vector3 at = MeIn(origin) ?? goal;
        float fromZ = at.Z;
        long longest = LongestFor(at, goal);
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(150, CancellationToken.None);
            if (ct.IsCancellationRequested) return (Trust.Cancelled, at);
            if (MeIn(origin) is not { } pos) continue;
            KeepLevel();
            at = pos;
            if ((ontoItsFloor || watchFall) && goal.Z > fromZ + 0.5f && pos.Z < fromZ - 0.6f)
            {
                CancelAutoPilot();
                WalkNote(string.Create(CultureInfo.InvariantCulture, $"go: trusting the region, came down instead: at {pos.X:0.00},{pos.Y:0.00},{pos.Z:0.00}, {pos.Z - fromZ:+0.0;-0.0} m from where it set out, {Flat(pos, goal):0.0} m off across, after {(Environment.TickCount64 - start) / 1000.0:0.0} s; off an edge, so it ends there"));
                return (Trust.Fell, pos);
            }
            double off = Flat(pos, goal), up = pos.Z - goal.Z;
            // (making for a goal on another floor, on its floor is level with it, her middle with its height or her feet
            // with a floor's: two metres either way, OtherFloor, had her "there" at the foot of a plinth a metre high)
            bool onIts = ontoItsFloor ? Math.Abs(up) < 0.6 || FeetZ?.Invoke() is { } herFeet && Math.Abs(herFeet - goal.Z) < 0.4 : !OtherFloor(pos, goal);
            if (off <= within && (!itsFloor || onIts))
            {
                WalkNote(string.Create(CultureInfo.InvariantCulture, $"go: trusting the region, there: at {pos.X:0.00},{pos.Y:0.00},{pos.Z:0.00}, {off:0.0} m off, after {(Environment.TickCount64 - start) / 1000.0:0.0} s"));
                return (Trust.There, pos);
            }
            if (ontoItsFloor && Math.Abs(pos.Z - fromZ) >= 0.5 && onIts)
            {
                WalkNote(string.Create(CultureInfo.InvariantCulture, $"go: trusting the region, on its floor: at {pos.X:0.00},{pos.Y:0.00},{pos.Z:0.00}, {pos.Z - fromZ:+0.0;-0.0} m from where it set out, {off:0.0} m off across, after {(Environment.TickCount64 - start) / 1000.0:0.0} s; planned again from here"));
                return (Trust.OnItsFloor, pos);
            }
            double d = Math.Sqrt(off * off + up * up);
            long now = Environment.TickCount64;
            if (d < best - 0.1) (best, progressAt) = (d, now);
            if (now - progressAt > 3000 || now - start > longest) break;
        }
        if (ct.IsCancellationRequested) return (Trust.Cancelled, at);
        CancelAutoPilot();
        double left = Flat(at, goal);
        bool close = end && left < 2.5 && !(itsFloor && OtherFloor(at, goal));
        float? feet = FeetZ?.Invoke();
        WalkNote(string.Create(CultureInfo.InvariantCulture, $"go: trusting the region, no nearer for 3 s: at {at.X:0.00},{at.Y:0.00},{at.Z:0.00}{(feet is { } ft ? $" (feet {ft:0.00})" : "")}, {left:0.0} m off across and {at.Z - goal.Z:+0.0;-0.0} up, after {(Environment.TickCount64 - start) / 1000.0:0.0} s; {(close ? "near enough: it ends there" : otherwise)}"));
        return (close ? Trust.Close : Trust.NoNearer, at);
    }

    /// <summary>How far a walk on from as near as the way goes to a goal out of reach may fall (OnFromAsync): off a deck
    /// or a storey (another person's deck stands 2.3 m over the ground, the ground under his floor 2.7 m under hers).</summary>
    const float OnFromDrop = 4f;
    /// <summary>How many more times a walk goes on by the region after it lifted her level with the goal and the model
    /// still has its floor out of reach from there (RouteAsync).</summary>
    const int Lifts = 3;

    /// <summary>As near as the way goes (<paramref name="standIn"/>, where she's got to) to a person or a point on a floor
    /// the model can't reach from hers: on to it straight by the region's autopilot, trusted (TrustRegionAsync), unless
    /// the model has a drop of more than OnFromDrop under her feet on the straight way there, or someone else stands on
    /// it. Short of its floor she isn't there, however near across (a plinth's foot). Another person up steps from
    /// a wooden deck that the model lacked (her logs of one day): with no trail of his to take (he'd gone up
    /// before she came), every walk ended at the deck's edge "as near as the way goes", while until lately a walk
    /// had aimed straight at him and the region had carried her up. Something the model hasn't got is the likeliest
    /// reason a floor someone stands on is out of reach from hers; a stage with no steps or a wall stops her in 3 s,
    /// where she'd have stopped anyway, and the worst is a fall of a few metres, which Second Life doesn't hurt and walk
    /// mode says. "Trying straight on to ..." once (not <paramref name="again"/>, after a lift short of its floor); on its
    /// floor (OnItsFloor) the model plans the rest: null. Else how the walk ended, said. <paramref name="under"/>: the
    /// goal's floor as the model has it (Plan.Under).</summary>
    async Task<bool?> OnFromAsync(Vector3 standIn, Vector3 target, string what, double near, CancellationToken ct, ulong origin, Bystanders people,
        float? under = null, bool again = false)
    {
        Task<bool> AsBefore()
        {
            if (again) CancelAutoPilot();   // (still going on to the goal from the lift before)
            return WatchWalkAsync(standIn, 0.8, ct, origin, (target, what), people);
        }
        if (WalkMode is not { } walk || _ops.Client?.Network.CurrentSim?.Handle != origin || MeIn(origin) is not { } at) return await AsBefore();
        float feet = FeetZ?.Invoke() ?? at.Z - 0.95f;
        // (looked down from over the goal's floor where that's above her: its edge is where she'd fall from. That floor
        // as the model has it, or where the goal's height puts it, whichever is higher: by the height alone, a route
        // resumed on her club's landing, a stair step under its floor, took the point at her own height (its line gives
        // none), the rays started under the floor and found the ground 9 m down, and the region wasn't trusted)
        float top = feet + (target.Z - at.Z) + 0.3f;
        if (under is { } floor && floor + 0.3f > top) top = floor + 0.3f;
        if (await walk.DropOnWayAsync(new(at.X, at.Y, at.Z), feet, new(target.X, target.Y, target.Z), OnFromDrop, top) is { } drop)
        {
            WalkNote($"go: as near as the way goes, and not on to the goal by the region: {drop}");
            return await AsBefore();
        }
        // (nor through someone standing on the straight way: the region's autopilot goes round nobody)
        if (HeedPeople && Others(people.To).Any(p => ToLine(at, target, p.Pos) < 0.8f + p.Wider && p.Pos.Z > Math.Min(at.Z, target.Z) - 1
                && p.Pos.Z < Math.Max(at.Z, target.Z) + 1))
        {
            WalkNote($"go: as near as the way goes, and not on to the goal by the region: someone standing on the straight way");
            return await AsBefore();
        }
        float rise = target.Z - at.Z;
        if (!again) _say($"Trying straight on to {what}{(Math.Abs(rise) >= 1 ? $", {(rise > 0 ? "up" : "down")} {Bearings.Metres(Math.Abs(rise))}" : "")}.");
        // (no nearer, never "close": short of its floor, she isn't there however near across, as at a plinth's foot)
        var trust = await TrustRegionAsync(target, $"as near as the way goes to a goal on a floor out of reach, and no drop of over {OnFromDrop:0} m the model has on the straight way",
            near, itsFloor: true, end: false, "so it ends as near as the way goes", ct, origin, ontoItsFloor: true);
        return trust.Got switch
        {
            Trust.Cancelled => false,
            Trust.OnItsFloor => null,
            Trust.There => await WatchWalkAsync(target, near, ct, origin, null, people),
            Trust.Fell => await FellAsync(at.Z, target, what, origin),
            // (where she stopped, its end logged and said as any walk's)
            _ => await WatchWalkAsync(trust.At, 0.8, ct, origin, (target, what), people),
        };
    }

    /// <summary>No way in the model to a point someone gave with its height (a trail card's, a route's): straight at it by the region
    /// before any teleport, as whoever wrote it went there. On the blind tester's trails of one day most of the teleports she
    /// was surprised by were for a step down of 4 m, a rock or a ramp the model has as a wall, 4 to 100 m on. Not up more than
    /// she could climb in the distance, nor over a drop well under both ends, nor through someone. Null: not tried, or she
    /// didn't get there, and it ends as no way does; else how the walk ended.</summary>
    async Task<bool?> StraightAtAsync(Vector3 target, string what, double near, CancellationToken ct, ulong origin, Bystanders people)
    {
        const float furthest = 130f, below = 3f;
        if (WalkMode is not { } walk || _ops.Client?.Network.CurrentSim?.Handle != origin || Beyond(target) || MeIn(origin) is not { } at) return null;
        float off = Flat(at, target), rise = target.Z - at.Z;
        if (off is < 1 or > furthest || rise > Math.Max(1.5f, 0.8f * off)) return null;
        float feet = FeetZ?.Invoke() ?? at.Z - 0.95f;
        if (await walk.DropOnWayAsync(new(at.X, at.Y, at.Z), feet, new(target.X, target.Y, target.Z), Math.Max(OnFromDrop, below - rise), feet + Math.Max(0, rise) + 0.3f) is { } drop)
        {
            WalkNote($"go: no way, and not straight at it by the region: {drop}");
            return null;
        }
        if (HeedPeople && Others(people.To).Any(p => ToLine(at, target, p.Pos) < 0.8f + p.Wider && p.Pos.Z > Math.Min(at.Z, target.Z) - 1 && p.Pos.Z < Math.Max(at.Z, target.Z) + 1))
        {
            WalkNote("go: no way, and not straight at it by the region: someone standing on the straight way");
            return null;
        }
        if (ct.IsCancellationRequested) return false;
        _say($"No way to {what} that I can see: trying straight at it{(Math.Abs(rise) >= 1.5f ? $", {(rise > 0 ? "up" : "down")} {Bearings.Metres(Math.Abs(rise))}" : "")}.");
        var trust = await TrustRegionAsync(target, "no way in the model to a point given with its height", near, itsFloor: true, end: true, "no way, so it ends as one", ct, origin, watchFall: true);
        switch (trust.Got)
        {
            case Trust.Cancelled: return false;
            case Trust.There: return await WatchWalkAsync(target, near, ct, origin, null, people);
            case Trust.Close:
                _say($"Finished walking, {OffWords(Flat(trust.At, target))} from the destination.");
                return true;
            default: return null;
        }
    }

    /// <summary>A walk on by the region toward a goal above her that took her down off an edge (Trust.Fell): once she's
    /// landed, said as what it was, and the walk ends there, not there. Until then it ended "as near as the way goes"
    /// under him (another person's deck). <paramref name="fromZ"/>: her middle where it set out.</summary>
    async Task<bool> FellAsync(float fromZ, Vector3 target, string what, ulong origin)
    {
        Vector3? at = MeIn(origin);
        // (landed: her height still between two looks, up to 3 s)
        for (int i = 0; i < 20; i++)
        {
            await Task.Delay(150, CancellationToken.None);
            if (MeIn(origin) is not { } now) continue;
            bool still = at is { } was && Math.Abs(now.Z - was.Z) < 0.05f && (_ops.Client is not { } c || Math.Abs(c.Self.Velocity.Z) < 0.3f);
            at = now;
            if (still) break;
        }
        var end = at ?? target;
        float? feet = FeetZ?.Invoke();
        WalkNote(string.Create(CultureInfo.InvariantCulture, $"go: walk over, came down {fromZ - end.Z:0.0} m off an edge on the way: at {end.X:0.00},{end.Y:0.00},{end.Z:0.00}{(feet is { } ft ? $" (feet {ft:0.00})" : "")}, {Flat(end, target):0.0} m off across and {end.Z - target.Z:+0.0;-0.0} up"));
        Heard($"Finished walking: you came down {Bearings.Metres(fromZ - end.Z)} off an edge on the way; {what} is {_ops.Where(target) ?? Bearings.Metres(Flat(end, target))}.");
        return false;
    }

    /// <summary>Where the stuck spot a walk marked left her no way and the model had one through it (RouteAsync): on to
    /// the walk's end <paramref name="end"/> straight by the region, trusted, the guards OnFromAsync has (a drop of more
    /// than OnFromDrop the model has on the straight way, someone standing on it). Null: not tried (the walk ends as
    /// with no way), or no nearer; else how the walk ended.</summary>
    async Task<bool?> OnThroughAsync(Route r, Vector3 end, Vector3 target, string what, double near, CancellationToken ct, ulong origin, Bystanders people)
    {
        if (WalkMode is not { } walk || _ops.Client?.Network.CurrentSim?.Handle != origin || MeIn(origin) is not { } at) return null;
        float feet = FeetZ?.Invoke() ?? at.Z - 0.95f;
        if (await walk.DropOnWayAsync(new(at.X, at.Y, at.Z), feet, new(end.X, end.Y, end.Z), OnFromDrop, feet + (end.Z - at.Z) + 0.3f) is { } drop)
        {
            WalkNote($"go: the stuck spot left no way, and not on by the region: {drop}");
            return null;
        }
        if (HeedPeople && Others(people.To).Any(p => ToLine(at, end, p.Pos) < 0.8f + p.Wider && p.Pos.Z > Math.Min(at.Z, end.Z) - 1 && p.Pos.Z < Math.Max(at.Z, end.Z) + 1))
        {
            WalkNote("go: the stuck spot left no way, and not on by the region: someone standing on the straight way");
            return null;
        }
        var trust = await TrustRegionAsync(end, "the stuck spot just marked left no way, the model's only way going on where she stuck: the spot taken back",
            r.Moved ? 0.6 : near, itsFloor: !r.Moved, end: true, "no way, so it ends as one", ct, origin, watchFall: true);
        switch (trust.Got)
        {
            case Trust.Cancelled: return false;
            // (straight on from mid-steps to an end above, off their side: said as a fall, not "as near as the way goes"
            // 2 m under it, as OnFromAsync's: the walking review of 2026-11-25)
            case Trust.Fell: return await FellAsync(at.Z, target, what, origin);
            case Trust.There:
                return r.Moved ? await WatchWalkAsync(end, 0.8, ct, origin, (target, what), people) : await WatchWalkAsync(target, near, ct, origin, null, people);
            case Trust.Close:
                if (r.Moved) _say($"Finished walking, as near to {what} as the way goes: {what} is {_ops.Where(target) ?? Bearings.Metres(Flat(trust.At, target))}.");
                else _say($"Finished walking, {OffWords(Flat(trust.At, end))} from the destination.");
                return true;
            default: return null;
        }
    }

    /// <summary>How far <paramref name="p"/> is across from the stretch <paramref name="a"/> to <paramref name="b"/>.</summary>
    static float ToLine(Vector3 a, Vector3 b, Vector3 p)
    {
        var ab = new Vector2(b.X - a.X, b.Y - a.Y);
        var ap = new Vector2(p.X - a.X, p.Y - a.Y);
        float t = ab.LengthSquared() > 1e-6f ? Math.Clamp(Vector2.Dot(ap, ab) / ab.LengthSquared(), 0, 1) : 0;
        return (ap - ab * t).Length();
    }

    /// <summary>A point in the frame of the region with handle <paramref name="origin"/> (where a walk began) as a
    /// global position, wherever she is now: PersonOps.Global puts it in the region she's in, 256 m off past a border.</summary>
    static Vector3d GlobalIn(Vector3 p, ulong origin)
    {
        Utils.LongToUInts(origin, out var ox, out var oy);
        return new Vector3d(ox + p.X, oy + p.Y, p.Z);
    }

    /// <summary>A walk to someone the plan can't take her to (<paramref name="planned"/>: their floor out of reach, or no
    /// way at all) by the way they walked there (TrailWaysAsync), said in the session log either way; null where
    /// there's none.</summary>
    async Task<Route?> TrailRouteAsync(UUID who, Vector3 from, Route planned)
    {
        if (Planner is not { CanAsk: true } planner) return null;
        float feet = FeetZ?.Invoke() ?? from.Z - 0.95f;
        var got = await TrailWaysAsync(who, planner, from, feet);
        var why = PlanSaid(planned.Of);
        var her = string.Create(CultureInfo.InvariantCulture, $"from {from.X:0.00},{from.Y:0.00},{from.Z:0.00} (feet {feet:0.00})");
        if (got.Ways is not { } ways || got.Way is not { } way)
        {
            WalkNote($"go: {why}, and no trail of theirs to take ({got.Said}), {her}");
            return null;
        }
        WalkNote($"go: by their trail, {why}, {her}: their trail {got.Said}");
        return new Route(ways, false) { Trail = true, Rise = way.Points[^1].Z - from.Z, Of = planned.Of };
    }

    /// <summary>Whether a point (a person's middle, a thing's, one given) is on a floor over or under hers: 2 m or more
    /// above or below her middle.</summary>
    public static bool OtherFloor(Vector3 her, Vector3 at) => Math.Abs(at.Z - her.Z) >= 2;

    /// <summary>The height whose floor a walk to a thing is to: where someone standing at its foot would have their
    /// middle, a metre over its lowest point (its linked set's boxes), or its own middle where that's lower. Its
    /// position is its middle, which for a building of two storeys in one mesh is upstairs, and for a tower or a big
    /// block high over anything. Reach: how far across it goes from that middle (the furthest of its boxes' corners
    /// seen from above), so the planner looks that far out for a spot beside a big one (PathPlanner.GoalReach).</summary>
    (float Z, float Reach) FootOf(UUID thing, Vector3 middle)
    {
        if (_s.Region is not { } w || w.PrimById(thing) is not { } root) return (middle.Z, 0);
        float low = float.MaxValue, reach = 0;
        void Add(Primitive p)
        {
            // (a box's reach from its middle along the world's axes: its half sizes as its rotation turns them)
            var q = w.RegionRotation(p);
            float Half(float a, float b, float c) => 0.5f * (Math.Abs(a) * p.Scale.X + Math.Abs(b) * p.Scale.Y + Math.Abs(c) * p.Scale.Z);
            float down = Half(2 * (q.X * q.Z - q.W * q.Y), 2 * (q.Y * q.Z + q.W * q.X), 1 - 2 * (q.X * q.X + q.Y * q.Y));
            float ex = Half(1 - 2 * (q.Y * q.Y + q.Z * q.Z), 2 * (q.X * q.Y - q.W * q.Z), 2 * (q.X * q.Z + q.W * q.Y));
            float ey = Half(2 * (q.X * q.Y + q.W * q.Z), 1 - 2 * (q.X * q.X + q.Z * q.Z), 2 * (q.Y * q.Z - q.W * q.X));
            if (!w.TryRegionPosition(p, out var at)) return;
            low = Math.Min(low, at.Z - down);
            reach = Math.Max(reach, new Vector2(Math.Abs(at.X - middle.X) + ex, Math.Abs(at.Y - middle.Y) + ey).Length());
        }
        Add(root);
        foreach (var (_, p) in w.Prims) if (p.ParentID == root.LocalID && !w.Avatars.ContainsKey(p.LocalID)) Add(p);
        return (low < float.MaxValue ? Math.Min(middle.Z, low + 1) : middle.Z, reach);
    }

    /// <summary>A point past the edge of the region whose frame it's in (a recorded route's step across a border).</summary>
    static bool Beyond(Vector3 p) => p.X < 0 || p.X >= 256 || p.Y < 0 || p.Y >= 256;

    /// <summary>How far she is from the edge of her region that <paramref name="target"/> lies past (the nearer, past a
    /// corner); 0 for a target inside it.</summary>
    static float ToEdge(Vector3 me, Vector3 target)
    {
        float d = float.MaxValue;
        if (target.X < 0) d = MathF.Min(d, me.X);
        if (target.X >= 256) d = MathF.Min(d, 256 - me.X);
        if (target.Y < 0) d = MathF.Min(d, me.Y);
        if (target.Y >= 256) d = MathF.Min(d, 256 - me.Y);
        return d == float.MaxValue ? 0 : MathF.Max(0, d);
    }

    /// <summary>The way straight over the edge of her region that <paramref name="target"/> lies past; past a corner, over
    /// the edge she's nearer, or both where she's within a metre of each.</summary>
    internal static Vector2 OverEdge(Vector3 me, Vector3 target)
    {
        float x = target.X < 0 ? -1 : target.X >= 256 ? 1 : 0, y = target.Y < 0 ? -1 : target.Y >= 256 ? 1 : 0;
        if (x != 0 && y != 0)
        {
            float toX = x < 0 ? me.X : 256 - me.X, toY = y < 0 ? me.Y : 256 - me.Y;
            if (toX < toY - 1) y = 0;
            else if (toY < toX - 1) x = 0;
        }
        return new(x, y);
    }

    /// <summary>The avatar's position in the frame of the region with this handle (where a walk began: its target stays
    /// in that frame after a crossing), or null between regions.</summary>
    Vector3? MeIn(ulong origin)
    {
        if (_ops.Me() is not { } me || _ops.Client?.Network.CurrentSim is not { } sim) return null;
        return InFrame(me.Pos, sim.Handle, origin);
    }

    /// <summary>A position in the region with handle <paramref name="sim"/>, in the frame of the one with <paramref name="origin"/>.</summary>
    static Vector3 InFrame(Vector3 pos, ulong sim, ulong origin)
    {
        if (sim == origin) return pos;
        Utils.LongToUInts(sim, out var cx, out var cy);
        Utils.LongToUInts(origin, out var ox, out var oy);
        return pos + new Vector3((float)((double)cx - ox), (float)((double)cy - oy), 0);
    }

    /// <summary>A planned way: its waypoints (the last the goal, or its stand-in when the goal was out of reach).</summary>
    readonly record struct Route(List<System.Numerics.Vector2> Legs, bool Moved)
    {
        /// <summary>The people it goes round, when they're all that keeps it from being straight (the first line's words).</summary>
        public IReadOnlyList<UUID>? Around { get; init; }
        /// <summary>Someone standing where the only way goes: it ends short of them (no legs: she's that near already).</summary>
        public UUID? InWay { get; init; }
        /// <summary>Not planned: one straight line (nothing in the way, or no model to plan by).</summary>
        public bool Straight { get; init; }
        /// <summary>How far the floor at its end is above the floor where it starts (below: less than 0), where the model
        /// has what she stands on: a walk upstairs says so.</summary>
        public float Rise { get; init; }
        /// <summary>The goal's floor out of reach from hers as the model has them, or as it guesses from her feet with
        /// nothing under her in it (its way ends as near as it goes on another floor).</summary>
        public bool Beyond { get; init; }
        /// <summary>The way the person walked to is the way they went there (Trails), not a plan.</summary>
        public bool Trail { get; init; }
        /// <summary>The plan it came from (null: none asked, or no way at all), for the log.</summary>
        public Walk.PathPlanner.Plan? Of { get; init; }
        /// <summary>Planned for a narrower body than the planner's (PathPlanner.Plan.Narrow): each stretch watched for her
        /// coming off the way (more than FellBy under the lowest floor the model has on it), which ends the walk.</summary>
        public bool Narrow { get; init; }
        /// <summary>To a person, ending at a spot beside them on its own line, walked to as a point (BesideThem).</summary>
        public bool Beside { get; init; }
    }

    static float Length(Vector3 from, List<System.Numerics.Vector2> legs)
    {
        float len = 0;
        var prev = new System.Numerics.Vector2(from.X, from.Y);
        foreach (var p in legs) { len += System.Numerics.Vector2.Distance(prev, p); prev = p; }
        return len;
    }

    /// <summary>The way around what's in the way; null: straight (no collision model, or nothing in the way); no legs:
    /// no way at all. <paramref name="foot"/>: a thing's foot and reach (FootOf), the height whose floor a walk to that
    /// thing is to and how far across it goes.</summary>
    async Task<Route?> PlanAsync(Vector3 from, Vector3 to, CancellationToken ct, Bystanders? people = null, (float Z, float Reach)? foot = null)
    {
        if (Planner is not { } planner) return null;
        // beyond this region's edge (a recorded route's crossing): straight, by the region's autopilot
        if (Beyond(to)) return null;
        var a = new System.Numerics.Vector2(from.X, from.Y);
        var b = new System.Numerics.Vector2(to.X, to.Y);
        float toZ = foot?.Z ?? to.Z;
        // (a point just over or under her on another floor is still a way to plan, by the stairs)
        if (System.Numerics.Vector2.Distance(a, b) < 2 && !OtherFloor(from, new Vector3(to.X, to.Y, toZ))) return null;
        try
        {
            var standing = people != null ? ToGoRound(people, from) : null;
            float feet = FeetZ?.Invoke() ?? from.Z - 0.95f;
            // (the plan and the planner's reasons go in the session log she sends: Walk/WalkMode.Stuck.cs)
            // (to a person or a point out of reach, the way may end where the floors meet by steps, and go on by the
            // region from there: OnFromAsync)
            // (with no way onto the goal's floor for the planner's body, planned again for a narrower one: PathPlanner's
            // narrower, the stretches then watched for her coming off the way)
            var plan = await planner.PlanAsync(a, feet, b, people?.Through, ct, toZ, standing, thing: foot?.Reach,
                why: WalkMode is { } wm ? d => wm.NoteWhy("go: why: ", d) : null, wayOn: foot == null, narrower: true);
            var line = $"go: {Walk.PathPlanner.Line(a, feet, b, toZ, plan, planner.CanAsk, standing, people?.Seated ?? 0)}";
            if (WalkMode is { } walk) walk.Note(line);
            else Walk.WalkMode.Log(line);
            // (a storey or more under it, where its floor meets hers only far off, as in the room under someone upstairs
            // whom a teleporter reaches: no way, as for a room upstairs behind a shut door, so the teleport where it lands)
            if (plan == null || plan.Beneath) return planner.CanAsk ? new Route(new(), false) { Of = plan } : null;
            float rise = plan.FloorKnown ? plan.GoalFloor - plan.StartFloor : 0;
            if (plan.InWay is { } inWay) return new Route(plan.Waypoints, false) { InWay = people!.Given[inWay], Rise = rise, Of = plan };
            return plan.Direct && !plan.GoalMoved ? null
                : new Route(plan.Waypoints, plan.GoalMoved)
                {
                    Around = plan.Around.Select(p => people!.Given[p]).ToList(), Rise = rise, Of = plan,
                    Beyond = !plan.OnGoalFloor, Narrow = plan.Narrow,
                };
        }
        catch (OperationCanceledException) { return null; }
    }

    /// <summary>How long a straight walk may take at most (ms): a minute, or for a long one its length at a metre a second, a
    /// third of a walk's pace. A walk that sticks ends by getting no nearer; a flat minute ended every point of a trail's
    /// card over 200 m on, midway along a clear road, as "something was in the way" (the blind tester, twice one day).</summary>
    static long LongestFor(Vector3 from, Vector3 to) => Math.Max(60_000, (long)(1000 * Flat(from, to)));

    enum Leg { Reached, Stalled, Cancelled, Met, Fell }

    /// <summary>A stretch ending nearer her than AimShort is sent AimAtLeast out (AimFor).</summary>
    const float AimShort = 1.2f, AimAtLeast = 1.4f;

    /// <summary>Where the region's autopilot is sent for a stretch ending at a corner <paramref name="end"/> (in the
    /// walk's frame): a corner nearer her than 1.2 m, and further than <paramref name="reach"/>, goes out to 1.4 m along
    /// the same line. From a standstill on Second Life the region's autopilot left her where she stood for 2 s, saying
    /// nothing, on stretches of 0.8 to 1.05 m, and walked her on 1.14 and 1.22 (her logs through 1212, read one day:
    /// access.md > Open threads), so a corner that near stuck and was marked a stuck spot. The next stretch is sent once
    /// she's within reach of the corner, so the point beyond it isn't walked to. Not for a walk's last stretch: the
    /// autopilot walks her nearly to the point it's sent (0.0 to 0.3 m off in her logs), and let go of at the end's reach
    /// she stopped short of a stand-in it would have walked her onto (the scripted test's tall block).</summary>
    Vector3 AimFor(Vector3 end, ulong origin, double reach)
    {
        if (MeIn(origin) is not { } me) return end;
        var d = new Vector2(end.X - me.X, end.Y - me.Y);
        float len = d.Length();
        if (len <= reach || len >= AimShort) return end;
        var far = d * (AimAtLeast / len);
        WalkNote(string.Create(CultureInfo.InvariantCulture, $"go: a corner {len:0.00} m from her, at {end.X:0.00},{end.Y:0.00}: the region's autopilot sent {AimAtLeast:0.0} m out along the stretch"));
        return new Vector3(me.X + far.X, me.Y + far.Y, end.Z);
    }

    /// <summary>How far under the lowest floor on a narrow way's stretch her feet may be before she's off it (LegAsync's
    /// fallUnder): more than the model's floor and her feet differ by on steps (up to 0.4 m in her logs), less than a
    /// fall off their side.</summary>
    const float FellBy = 1f;
    /// <summary>The highest her middle was on the last stretch walked (LegAsync), where a fall off it was from.</summary>
    float _legTop;

    /// <summary>A stretch on the way: until the avatar is within <paramref name="within"/> of its end (0.5 m at a corner:
    /// the next stretch starts without stopping, and a wider berth cut the corner into the wall), or it stops getting
    /// anywhere for two seconds, or (with <paramref name="people"/>) someone has stepped into it (Met, people.Met who).
    /// <paramref name="lead"/>: how much sooner it counts as there for each metre a second she's going over a walk's
    /// 3.2 (a stretch ending short of someone, where she's let go and has to have stopped before them).
    /// <paramref name="fallUnder"/>: her feet under this height, she's come off the way (Fell; a narrow way's).
    /// <paramref name="stopsShort"/>: having walked and come to a stand within AimShort of the end, it's stalled after 0.7 s
    /// rather than two (she's sent on from there, RouteAsync).</summary>
    async Task<Leg> LegAsync(Vector3 to, double within, CancellationToken ct, ulong origin, Bystanders? people = null, double lead = 0,
        float? fallUnder = null, bool stopsShort = false)
    {
        long start = Environment.TickCount64, progressAt = start;
        bool walked = false;
        double best = double.MaxValue;
        _legTop = MeIn(origin)?.Z ?? to.Z;
        long longest = LongestFor(MeIn(origin) ?? to, to);
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(150, CancellationToken.None);
            if (ct.IsCancellationRequested) return Leg.Cancelled;
            // (between regions for a moment, crossing a border: waited for, as WatchWalkAsync does, where it had ended
            // the walk without a word and left the autopilot going; gone 5 s, it's over)
            if (MeIn(origin) is not { } pos)
            {
                if (Environment.TickCount64 - Math.Max(progressAt, start) > 5000) return Leg.Cancelled;
                continue;
            }
            KeepLevel();
            _legTop = Math.Max(_legTop, pos.Z);
            if (fallUnder is { } under && FeetZ?.Invoke() is { } feet && feet < under) return Leg.Fell;
            double off = new Vector2(to.X - pos.X, to.Y - pos.Y).Length();
            if (lead > 0 && _ops.Client?.Self.Velocity is { } v) off -= lead * Math.Max(0, new Vector2(v.X, v.Y).Length() - 3.2);
            if (off <= within) return Leg.Reached;
            if (people != null && _ops.Client?.Network.CurrentSim?.Handle == origin && Stepped(people, pos, to) is { } who)
            {
                people.Met = who;
                return Leg.Met;
            }
            long now = Environment.TickCount64;
            if (off < best - 0.1) { best = off; progressAt = now; }
            bool going = _ops.Client?.Self.Velocity.Length() > 0.15f;
            walked |= going;
            if (stopsShort && walked && !going && off < AimShort && now - progressAt > 700) return Leg.Stalled;
            if (now - progressAt > 2000 || now - start > longest) return Leg.Stalled;
        }
        return Leg.Cancelled;
    }

    /// <summary>No way to walk there: said once, plainly. With walk_teleport_fallback on it teleports there instead, but
    /// only where that can land beside it (not where the region or the parcel sends teleports to a hub or landing point,
    /// which in Second Life is most clubs and shops), and only once: a teleport that landed elsewhere (or failed) isn't
    /// tried again for the same spot for a few minutes. Otherwise the line names the command that would try
    /// (<paramref name="tpHint"/>). Public: the assistant's walks (MainForm.RouteAsync) come here too.
    /// <paramref name="teleport"/>: false where a teleport within her region can't land there (a walk's target still
    /// over the border it crossed). <paramref name="round"/>: there's a way, this long, too long a way round to take on a
    /// recorded route's short stretch.</summary>
    public async Task<bool> NoWayAsync(Vector3 target, string what, string? tpHint, bool teleport = true, float? round = null, bool level = false)
    {
        var none = round is { } m ? $"Something's in the way to {what}, and the way round is {Bearings.Metres(m)}" : $"No way to walk to {what} found";
        CancelAutoPilot();
        var offer = tpHint != null ? $" {tpHint} would teleport you there." : "";
        if (!teleport || !TeleportFallback() || _ops.Me() is null)
        {
            Heard($"{none}.{offer}");
            return false;
        }
        if (TeleportWontLand(target) is { } why)
        {
            Heard($"{none}, and a teleport wouldn't land there: {why}. If it's a person, asking them to offer you a teleport may work.");
            return false;
        }
        _say($"{none}: teleporting there.");
        var (ok, line) = await TeleportNearAsync(target, what, fallback: true, level: level);
        // (why, with it: said before it alone, it was cut off in a second by "Teleported to the next point.", and the blind
        // tester asked who had moved her, and whether she'd joined an experience)
        if (ok) Heard($"{none}, so I teleported you there.{(line == $"Teleported to {what}." ? "" : " " + line)}{TeleportOff()}");
        else Heard(line);
        return ok;
    }

    int _teleportOffSaid;
    /// <summary>Where to turn that off, once a session.</summary>
    string TeleportOff() => Interlocked.Exchange(ref _teleportOffSaid, 1) == 1 ? "" : " Alt+0, under Walking, turns such teleports off.";

    (Vector3 At, long When, string Why)? _missed;

    /// <summary>Why a teleport to a spot in this region wouldn't land there, or null: the region's telehub, the parcel's
    /// landing point (its owner excepted, as the region does), or one there just now that didn't.</summary>
    string? TeleportWontLand(Vector3 at) =>
        _missed is { } m && Environment.TickCount64 - m.When < 5 * 60_000 && Flat(m.At, at) < 4 ? $"one just now didn't ({m.Why})" : SentElsewhere(at);

    /// <summary>Where the region or the parcel sends a teleport to that spot instead, in words, or null. A parcel's
    /// landing point is only for teleports from outside it: in a sewer at Region 8 a walk to another person 7 m
    /// off in the same parcel said a teleport wouldn't land there, and the assistant's teleport landed her 2 m from him
    /// three seconds later.</summary>
    string? SentElsewhere(Vector3 at)
    {
        if (_ops.Client is not { } c || c.Network.CurrentSim is not { } sim) return null;
        if ((sim.Flags & RegionFlags.AllowDirectTeleport) == 0) return "this region sends teleports to its telehub";
        int local = 0, mine = 0;
        try { local = c.Parcels.GetParcelLocalID(sim, at); } catch { }
        if (_ops.Me() is { } me) try { mine = c.Parcels.GetParcelLocalID(sim, me.Pos); } catch { }
        if (local != 0 && local != mine && sim.Parcels.TryGetValue(local, out var parcel) && parcel.Landing != LandingType.Direct && parcel.OwnerID != c.Self.AgentID)
            return "the parcel there sends teleports to its landing point";
        return null;
    }

    /// <summary>A teleport to a spot in this region (`//go tp`, the walk's fallback), and the line for how it went: where
    /// it really landed, since a landing point or telehub takes it elsewhere and the grid calls that a success. A miss
    /// is remembered (TeleportWontLand). Someone standing at the spot (`//go tp person`, a walk to them with no way, the
    /// assistant's walk to them) is landed beside, facing them, and said where they are (BesideAsync): sent to their
    /// own position, the region stood her on their head. Someone up on a stage before an audience is
    /// landed among the audience instead, facing them (AudienceAsync; walk_audience); where their floor wasn't in the
    /// model from afar, they're looked at again once she's beside them, as when an offer of theirs lands her there.
    /// A point given with its height (<paramref name="level"/>) is gone to at it, else at hers where that's higher: kept to
    /// hers, a teleport down a hillside set us on top of a tree over the point.</summary>
    async Task<(bool Ok, string Line)> TeleportNearAsync(Vector3 target, string what, bool fallback = false, bool level = false)
    {
        if (_ops.Me() is not { } me) return (false, "Not in a region yet.");
        var person = await PersonAtAsync(target);
        Show? show = null;
        if (person != null && AmongAudience())
        {
            show = await AudienceAsync(person.Id, me.Pos);
            AudienceNote(person.Name, person.Pos, show);
        }
        var at = show?.Spot ?? (person != null ? await BesideAsync(person.Pos, me.Pos, person.Id) : new Vector3(target.X, target.Y, level ? target.Z : Math.Max(target.Z, me.Pos.Z)));
        int gen = Interlocked.Increment(ref _landingGen);   // (a look after an offer is over: she's teleporting elsewhere)
        if (await TeleportThereAsync(at, target, what) is { } wrong) return (false, wrong);
        // (in a route it can come out of nowhere: one of hers, recorded where she'd got stuck following and teleported to
        // him, had her asking who had moved her)
        if (person == null || _ops.Me() is null) return (true, _route != null && !fallback ? $"Teleported to {what}: the route has a teleport here." : $"Teleported to {what}.");
        // (where they are now, seen from here)
        var them = await FaceAsync(person.Id) ?? person.Pos;
        if (show?.Spot != null)
            return (true, $"Teleported to {what}, among the audience: {person.Name} is up on the stage, {_ops.Where(them) ?? "near"}.{AudienceOff()}");
        if (show is { Known: false })
            _ = Task.Run(async () =>
            {
                try { await OnStageAsync(person.Id, person.Name, gen); }
                catch (Exception e) { WalkNote($"audience: after a teleport: {e.GetType().Name}: {e.Message}"); }
            });
        return (true, $"Teleported to {what}: {person.Name} is {_ops.Where(them) ?? "near"}.");
    }

    /// <summary>The teleport itself, to <paramref name="at"/> in her region: null once it has landed there, else the line
    /// for how it didn't (it failed, or landed elsewhere: a landing point, a telehub), the miss remembered for
    /// <paramref name="target"/> (TeleportWontLand).</summary>
    async Task<string?> TeleportThereAsync(Vector3 at, Vector3 target, string what)
    {
        if (_ops.Me() is not { } me) return "Not in a region yet.";
        OwnTeleport = true;
        JsonObject r;
        try
        {
            r = await _ops.DoAsync("LLAgent", "requestTeleport", new JsonObject
            {
                ["regionname"] = me.Region, ["x"] = (double)at.X, ["y"] = (double)at.Y, ["z"] = (double)at.Z,
                ["skip_confirmation"] = true, ["timeout"] = 20, ["told"] = true,
            });
        }
        finally { OwnTeleportDone(); }
        if (PersonOps.Error(r) is { } e)
        {
            _missed = (target, Environment.TickCount64, "it didn't work");
            return TeleportWrong(e, target);
        }
        await Task.Delay(1000);   // (the region's word on where it put the avatar)
        if (_ops.Me() is { } now && Flat(now.Pos, at) is var off && off > 3)
        {
            var landing = SentElsewhere(at) is { } why ? $" ({why})" : "";
            _missed = (target, Environment.TickCount64, "it landed elsewhere");
            return $"The teleport landed you away from {what}{landing}: {what} is {_ops.Where(target) ?? Bearings.Metres(off)}.";
        }
        return null;
    }

    /// <summary>Someone at a spot: within a metre of it across and two up or down, the nearest.</summary>
    async Task<PersonOps.Person?> PersonAtAsync(Vector3 at) =>
        (await _ops.PeopleAsync(512)).Where(p => Flat(p.Pos, at) < 1 && Math.Abs(p.Pos.Z - at.Z) < 2).MinBy(p => Flat(p.Pos, at));

    /// <summary>How far from someone a teleport to them lands (the assistant's go tool hops as far short).</summary>
    const float Beside = 2f;

    /// <summary>Where a teleport to someone lands: on their floor, a couple of metres off on the side she comes from, as
    /// the official viewer's teleport to a person roughly does. With the collision model, planned out from where they
    /// stand (PathPlanner): the nearest spot to that which their floor reaches in a near-straight line (back from a
    /// stage's edge, this side of a wall), at its height; another side when that one is off what they stand on or
    /// behind something; that first side if none is better. Without it, or where the model hasn't what they stand on,
    /// that side at their height, a little over it, so a person on a stage lands her on the stage, not the ground.
    /// Not among other people (a tester's friend left standing among dancers): a side with someone else
    /// within their disc and her own half width and a little of the spot (PathPlanner.Someone: further for someone
    /// dancing) is taken only where every side is, and a metre further out is tried before that.</summary>
    async Task<Vector3> BesideAsync(Vector3 them, Vector3 from, UUID who = default)
    {
        var away = new System.Numerics.Vector2(from.X - them.X, from.Y - them.Y);
        double toward = away.LengthSquared() > 0.01f ? Math.Atan2(away.Y, away.X) : 0;
        var centre = new System.Numerics.Vector2(them.X, them.Y);
        System.Numerics.Vector2 Side(int k, float apart) => centre + apart * new System.Numerics.Vector2((float)Math.Cos(toward + k * Math.PI / 4), (float)Math.Sin(toward + k * Math.PI / 4));
        var sides = new[] { 0, 1, -1, 2, -2, 3, -3, 4 };
        var rings = new[] { Beside, Beside + 1 };
        // (others on their floor, standing or sitting, as their discs: a spot this near one is among them)
        var others = HeedPeople && who != UUID.Zero ? Others(who).Where(p => Math.Abs(p.Pos.Z - them.Z) < 2).ToList() : new List<Near>();
        bool Clear(System.Numerics.Vector2 at) => !others.Any(p => System.Numerics.Vector2.Distance(new(p.Pos.X, p.Pos.Y), at) < p.R + AmongBy);
        var straight = new Vector3(Side(0, Beside).X, Side(0, Beside).Y, them.Z + 0.3f);
        // (no model to ask: the first side clear of others, nearest first, else her side)
        var clearSide = rings.SelectMany(a => sides.Select(k => Side(k, a))).Where(Clear).Select(at => (System.Numerics.Vector2?)at).FirstOrDefault();
        if (clearSide is { } cs) straight = new Vector3(cs.X, cs.Y, them.Z + 0.3f);
        if (Planner is not { CanAsk: true } planner || Beyond(them)) return straight;
        // her own middle over her feet: what's added to a floor to stand her on it
        float half = FeetZ?.Invoke() is { } feet && _ops.Me() is { } me ? Math.Clamp(me.Pos.Z - feet, 0.5f, 1.5f) : 0.95f;
        Vector3? first = null, crowded = null;
        foreach (var apartFrom in rings)
            foreach (int k in sides)
            {
                var side = Side(k, apartFrom);
                Walk.PathPlanner.Plan? plan;
                try { plan = await planner.PlanAsync(centre, them.Z - 0.95f, side, null, default, them.Z); }
                catch (Exception x) { Walk.WalkMode.Log($"beside: {x.Message}"); return first ?? crowded ?? straight; }
                if (plan is { FloorKnown: false }) return straight;
                if (plan is not { Waypoints.Count: > 0 }) continue;
                var end = plan.Waypoints[^1];
                float apart = System.Numerics.Vector2.Distance(end, centre);
                var spot = new Vector3(end.X, end.Y, plan.GoalFloor + half + 0.3f);
                bool open = apart >= 1 && plan.Length < apart + 1, level = Math.Abs(plan.GoalFloor - plan.StartFloor) < 0.5f, clear = Clear(end);
                Walk.WalkMode.Log($"beside {them}: side {k} at {end}, {apart:0.0} m off, {plan.Length:0.0} m round, floor {plan.GoalFloor:0.00} (theirs {plan.StartFloor:0.00}){(clear ? "" : ", among people")}");
                if (open && level && clear) return spot;
                if (open && clear) first ??= spot;
                else if (open && apartFrom == Beside) crowded ??= spot;
            }
        return first ?? crowded ?? straight;
    }

    /// <summary>How much further than someone's disc a spot she's set down at keeps from them (BesideAsync): her own half
    /// width and a little.</summary>
    const float AmongBy = 0.6f;

    /// <summary>Waits for the walk to end, then says Radegast's line; walking to a stand-in for a goal out of reach
    /// (<paramref name="outOfReach"/>), how near that is to it. It has ended when she has stopped near the target, stood
    /// still two seconds, got no nearer the target for three (below), or a minute has gone.
    /// No nearer: movement alone kept the wait going while she got nowhere (someone on the way slid ahead of her and she
    /// slid on 7 m past the point, then crept: the line came after 40 s). It's judged by the region's own
    /// updates of her, as each comes, not by the clock: the position here is carried on by her last velocity between
    /// them, and a walk going on through a gap in them (a steady walk has few, a slow region fewer) isn't given up on.
    /// Nearer is 0.1 m nearer than she has yet been, as a stretch's (LegAsync); a walk here is one straight line by the
    /// region's autopilot, whose push along anything it meets still closes on the target, so three seconds of updates
    /// with none nearer is a walk that isn't getting there. While she's still travelling (over 0.25 m/s between two
    /// updates: sliding on past the point, which the local grid's avatars do for 6 s, the region giving her velocity as
    /// zero meanwhile) it waits, ten seconds in all at most, so the distance said is where she stops.
    /// With <paramref name="dodge"/> it returns early, nothing said, when someone has stepped into the line more than
    /// 2 m from its end (people.Met who: the caller plans afresh). A walk that ends short up against someone says who
    /// in place of "something was in the way". <paramref name="recorded"/>: a recorded route's stretch walked straight,
    /// which ends unsaid, marked on it, where she falls off it or sticks well short of its point.</summary>
    /// <summary>A route's walk to a point that another walk to a point follows (PlayLinesAsync, FlowsOn): done within
    /// this of it while still walking, nothing said, the next walk's autopilot taking over (0: walked to its end). Each
    /// point had been a stop of a second or more, and her route of 171 points walked as a string of stops.
    /// RouteWay.FlowMost, or on a recorded route nearer where it turns (RouteWay.FlowWithin).</summary>
    volatile float _flowOn;
    /// <summary>The point walked on through is given with its height, so she's to be about at it too (RouteWay.Gentle).</summary>
    volatile bool _flowLevel;
    /// <summary>A route's walk to a point past a border that it may finish without crossing (PlayLinesAsync, CrossesLater).</summary>
    volatile bool _crossLater;

    async Task<bool> WatchWalkAsync(Vector3 target, double near, CancellationToken ct, ulong origin, (Vector3 At, string What)? outOfReach = null,
        Bystanders? people = null, bool dodge = false, (UUID Id, string What)? beside = null, Recorded? recorded = null)
    {
        long start = Environment.TickCount64, stillSince = start, nearerAt = start, noNearer = 0;
        bool moved = false, again = false, carried = false, pushed = false, letGo = false, nearer = false, travelling = false;
        float flowWithin = _flowOn;
        bool flowLevel = _flowLevel;
        bool flow = flowWithin > 0 && outOfReach == null && beside == null;
        var last = MeIn(origin) ?? target;
        double nearest = Flat(last, target), offLast = nearest;
        long longest = LongestFor(last, target);
        var heard = _ops.Client is { } c0 ? SelfUpdateGuard.LastArrival(c0) : null;   // (an update from before the walk)
        // (someone standing on the very spot, a walk too short to have been planned: let go within reach, as of a person walked to)
        bool taken = HeedPeople && people != null && Others(people.To).Any(p => Flat(p.Pos, target) < 0.9f && Math.Abs(p.Pos.Z - target.Z) < 2);
        while (!ct.IsCancellationRequested)
        {
            // (walking on through a point: looked at more often near it, so it's caught before the region slows her)
            await Task.Delay(flow && offLast < 4 ? 125 : 250, CancellationToken.None);
            if (ct.IsCancellationRequested || _ops.Client is not { } c) return false;
            if (MeIn(origin) is not { } pos) continue;   // (between regions a moment)
            KeepLevel();
            var me = (Pos: pos, Region: c.Network.CurrentSim?.Handle ?? origin);
            long now = Environment.TickCount64;
            bool going = c.Self.Velocity.Length() > 0.15f || Vector3.Distance(me.Pos, last) > 0.05f;
            last = me.Pos;
            if (going) { stillSince = now; moved = true; }
            var off = new Vector2(target.X - me.Pos.X, target.Y - me.Pos.Y).Length();
            offLast = off;
            long still = now - stillSince;
            recorded?.Saw(me.Pos, c.Self.Velocity.Z);
            if (recorded != null && recorded.Below(me.Pos))
            {
                recorded.Fell = true;
                CancelAutoPilot();
                WalkNote(string.Create(CultureInfo.InvariantCulture, $"go: off the way as recorded: at {me.Pos.X:0.00},{me.Pos.Y:0.00},{me.Pos.Z:0.00}, under {recorded.Low:0.00}, the lowest it goes; {off:0.0} m off across"));
                return false;
            }
            if (SelfUpdateGuard.LastArrival(c) is { } word && word.Ticks != heard?.Ticks)
            {
                var at = InFrame(word.Pos, me.Region, origin);
                travelling = heard is { } before
                    && Vector3.Distance(at, before.Pos) > 0.25 * System.Diagnostics.Stopwatch.GetElapsedTime(before.Ticks, word.Ticks).TotalSeconds;
                heard = (word.Ticks, at);
                double offHeard = Flat(at, target);
                if (offHeard < nearest - 0.1) { nearest = offHeard; nearerAt = now; nearer = true; noNearer = 0; }
                else noNearer = now - nearerAt;
            }
            // a goal past the border not crossed yet: a route's next line is in the next region's frame, so it isn't done
            // till then. The region's autopilot stops the avatar at the edge and doesn't cross it (seen on the local grid:
            // standing there 15 s, across a second after a forward press), so stood there, it's walked across by the
            // forward control, once. Only near the edge it's past: stuck 207 m short of such a point (a line read in the
            // wrong region's metres), her walk was pushed on 3 s and said not to have crossed
            bool crossing = Beyond(target) && me.Region == origin && !_crossLater && ToEdge(me.Pos, target) < 10;
            if (dodge && people != null && me.Region == origin && off > Math.Max(near, 2) && Stepped(people, me.Pos, target) is { } met)
            {
                people.Met = met;
                return false;
            }
            // a person or a thing (stopping 1.5 m short): the region's autopilot heads for its middle and pushed on into
            // the visitor's body, never still enough to finish (42 s, 2026-11-08), so it's let go once within reach
            if (!crossing && !letGo && (near >= 1.5 || taken) && off <= near)
            {
                letGo = true;
                CancelAutoPilot();
            }
            if (crossing && still > 1500 && !pushed)
            {
                pushed = true;
                await PushAcrossAsync(c, me.Pos, target, origin);
                stillSince = nearerAt = Environment.TickCount64;
                noNearer = 0;
                continue;
            }
            bool onTheMove = flow && !crossing && off <= flowWithin && still <= 700 && (!flowLevel || Math.Abs(me.Pos.Z - target.Z) < 1);
            bool arrived = !crossing && off <= near && still > 700 || onTheMove, late = recorded == null && now - start > longest;
            // (up to a border not crossed yet, the push across above is what a stop gets, as before)
            bool held = !crossing && noNearer > (nearer ? 3000 : 4000) && (!travelling || noNearer > 10_000);
            bool stalled = held || still > (crossing ? 3000 : moved || recorded != null ? 2000 : 4000);
            // a crossing on the way: the new region doesn't carry the old one's autopilot on, so asked again as soon as she
            // stands there (two seconds' stand past a border, another person seeing her turn in it), and once more
            // if that left her standing: it can come before the region has her
            bool stands = !carried && still > 500;
            if ((stalled || stands) && !arrived && !again && me.Region != origin && off > near)
            {
                if (stands) carried = true;
                else again = true;
                Utils.LongToUInts(origin, out var ox, out var oy);
                AutoPilotTo(c, ox + (double)target.X, oy + (double)target.Y, target.Z, ct);
                stillSince = nearerAt = now;
                noNearer = 0;
                moved = nearer = false;
                continue;
            }
            if (!arrived && !stalled && !late) continue;
            var over = string.Create(CultureInfo.InvariantCulture,
                $"go: walk over after {(now - start) / 1000.0:0.0} s, {(onTheMove ? "walking on through it" : arrived ? "arrived" : held ? $"no nearer for {noNearer / 1000.0:0.0} s" : late ? "a minute" : "stood still")}: {off:0.0} m off {target.X:0.00},{target.Y:0.00},{target.Z:0.00}, nearest {nearest:0.0}; at {me.Pos.X:0.00},{me.Pos.Y:0.00},{me.Pos.Z:0.00}{(FeetZ?.Invoke() is { } ft ? $" (feet {ft:0.00})" : "")}");
            if (WalkMode is { } wm) wm.Note(over);
            else Walk.WalkMode.Log(over);
            // (a recorded stretch short of its point, or under or over it: RouteAsync goes on from here, nothing said yet)
            if (!arrived && recorded != null && recorded.Short(me.Pos, off))
            {
                recorded.Stuck = true;
                CancelAutoPilot();
                return false;
            }
            // ended short, not up against someone nor at a border: what the model has there, so her log can say why
            if (!arrived && !crossing && off >= 2.5 && !(people != null && Against(people, me.Pos, target) != null))
                NoteStuck("go: ended short", InFrame(me.Pos, origin, me.Region), target, target, origin);
            if (!arrived) CancelAutoPilot();
            if (beside is { } b && off < 2.5 && !crossing)
            {
                _say(FinishedBeside(b.Id, b.What));
                return true;
            }
            if (outOfReach is { } o && off < 2.5)
            {
                _say($"Finished walking, as near to {o.What} as the way goes: {o.What} is {_ops.Where(o.At) ?? Bearings.Metres(Flat(me.Pos, o.At))}.");
                return true;
            }
            bool done = arrived || off < 2.5 && !crossing;
            if (flow && arrived) return true;   // (walking on: the route's next step says itself)
            var why = done ? "" : crossing ? " (it didn't cross into the next region)"
                : people != null && Against(people, me.Pos, target) is { } person ? $": {await InWayAsync(person, target)}" : " (something was in the way)";
            var line = string.Create(CultureInfo.InvariantCulture, $"Finished walking, {OffWords(off)} from the destination{why}.");
            if (done) Going(line);
            else _say(line);
            return done;
        }
        return false;
    }

    /// <summary>Walks the avatar across the border by the forward control, facing straight over the edge the goal is past:
    /// held until the region changes (3 s at most), then let go. Facing the goal, as until lately, she was walked back
    /// from the border when the region had let her a step past the goal without handing her over: 256.88, 198.12 for a goal
    /// at 256.80, 198.20, her route paused there twice.</summary>
    async Task PushAcrossAsync(GridClient c, Vector3 from, Vector3 target, ulong origin)
    {
        var mv = c.Self.Movement;
        var over = OverEdge(from, target);
        mv.BodyRotation = mv.HeadRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.Atan2(over.Y, over.X));
        WalkNote(string.Create(CultureInfo.InvariantCulture, $"go: standing at the border, not handed over: walked straight over it from {from.X:0.00},{from.Y:0.00} ({Bearings.Point(90 - Math.Atan2(over.Y, over.X) * 180 / Math.PI)}), for {target.X:0.00},{target.Y:0.00}"));
        mv.AtPos = true;
        mv.SendUpdate(true);
        for (int i = 0; i < 30 && c.Network.CurrentSim?.Handle == origin; i++)
        {
            await Task.Delay(100, CancellationToken.None);
            if (i % 2 == 1) mv.SendUpdate(false);   // (held, as a held key's flags are sent)
        }
        mv.AtPos = false;
        mv.SendUpdate(true);
    }

    /// <summary>The person takes over by hand (walk mode's keys): a walk, a follow and a route all stop, the follow's
    /// and the route's end said.</summary>
    public void StopAll()
    {
        bool route = _route != null;
        _route?.Cancel();
        StopWalking();
        EndFollowSaid();
        // (a drive's step: the route says it stopped, with how to go on, and she's at the wheel, not walking)
        if (route && !_driving) _say("Route stopped: you're walking by hand. //route resume goes on; //route skip goes on without the step it was on.");
    }

    void StopWalking()
    {
        _heading = null;
        // (taken once: the walk's own end clears it too, and read twice it could be gone between the two)
        if (Interlocked.Exchange(ref _walk, null) is not { } walk) return;
        walk.Cancel();
        CancelAutoPilot();
    }

    /// <summary>The region's autopilot cancelled. LibreMetaverse cancels it by a press of forward (AtPos on, sent, then
    /// off), which a vehicle whose script takes the keys hears as Up: a train's throttle opened a step by the person's
    /// first tap after a //go (walk mode's keys stop the walk first). Seated there's no autopilot to cancel, so nothing
    /// is sent.</summary>
    void CancelAutoPilot()
    {
        lock (_pilotLock)
        {
            _aim = null;
            if (_ops.Client is not { } c || c.Self.SittingOn != 0) return;
            c.Self.AutoPilotCancel();
        }
        WalkMode?.OwnCancel();   // (the region answers it with its word that its autopilot stopped: not news for a stuck line)
    }

    /// <summary>//beacon NAME: walk mode's beacon on the nearest person (by name) or thing (by name) to walk to; off; or where.</summary>
    async Task BeaconAsync(List<string> a)
    {
        if (WalkMode is not { } walk) { _say("Not in a region yet."); return; }
        var arg = string.Join(" ", a);
        if (arg.Length == 0) { walk.BeaconLine(); return; }
        if (arg.ToLowerInvariant() is "off" or "stop") { walk.BeaconOff(); return; }
        var kind = a[0].ToLowerInvariant();
        bool person = kind == "person", obj = kind == "object";
        var name = string.Join(" ", (person || obj) ? a.Skip(1) : a);
        if (!obj && await _ops.FindPersonAsync(name) is { } p) { walk.BeaconOn(p.Name, p.Id); return; }
        var (things, within, unnamed) = person ? (new List<PersonOps.Thing>(), 0, 0) : await NamedThingsAsync(name, 5);
        if (things.FirstOrDefault() is { } t) { walk.BeaconOn(t.Name, t.Id); return; }
        _say(NoneCalled(person ? "one" : obj ? "object" : "one or nothing", name, within, unnamed));
    }

    /// <summary>How far Objects nearby lists (the person's setting): a command that names a thing looks that far too.</summary>
    public Func<int> ObjectsRange { get; set; } = () => 96;

    /// <summary>Things by words in their name, for a command that names one (//go, //beacon, //face, //find): among the
    /// nearest within 96 m first, which answers at once; none there, everything as far as Objects nearby lists (96 m at
    /// least), names asked for up to 8 s, with "Looking for ..." said, those that take touches first for a touch. With what it found, the best fitting first (NameWords): how far it looked, and how
    /// many things in range had no name yet. It looked only within 96 m, among the nearest 200, whatever the list was
    /// set to: the blind tester, her list at 512 m at a fair with 8,000 things in reach, was told there was no Ferris
    /// wheel nearby.</summary>
    internal async Task<(List<PersonOps.Thing> Things, int Within, int Unnamed)> NamedThingsAsync(string name, int limit, bool touch = false)
    {
        name = Typed.Name(name);
        List<PersonOps.Thing> Best(List<PersonOps.Thing> found) => found.OrderBy(t => Sojourn.Core.NameWords.Fit(t.Name, name) ?? 1).ToList();
        var near = Best(await _ops.ObjectsAsync(96, limit, name));
        // (a number that's only part of a nearer thing's own, 24 for "Booth 240": looked for further first)
        if (near.Count > 0 && Sojourn.Core.NameWords.Fit(near[0].Name, name) != 2) return (near, 96, 0);
        int far = Math.Max(96, ObjectsRange());
        var looking = _ops.NearbyAsync(far, limit, name, scan: true, wait: 8, touchFirst: touch);
        if (await Task.WhenAny(looking, Task.Delay(1500)) != looking) _say($"Looking for {name}.");
        var wide = await looking;
        var things = wide.Things.Count > 0 ? Best(wide.Things) : near;
        return (things, far, things.Count > 0 ? 0 : wide.Unnamed);
    }

    /// <summary>"No object called X within 512 metres.", and when things in range have no name yet, that it may be
    /// among them and what goes on asking. A person alone is "nearby", as before.</summary>
    internal static string NoneCalled(string what, string name, int within, int unnamed) =>
        what == "one" ? $"No one called {name} nearby."
        : $"No {what} called {name} within {within} metres."
            + (unnamed > 0 ? $" {unnamed} thing{(unnamed == 1 ? "" : "s")} in range {(unnamed == 1 ? "has" : "have")} no name from Second Life yet, so it may be among them:"
                + " the same again asks for more, and Control+F in Objects nearby goes on asking by itself." : "");

    // --- find, face -----------------------------------------------------------------------------------------------

    async Task<(string Name, Vector3 Pos)?> TargetAsync(List<string> a, string verb)
    {
        if (a.Count == 0) { Help(verb); return null; }
        var kind = a[0].ToLowerInvariant();
        bool person = kind == "person", obj = kind == "object";
        var name = string.Join(" ", (person || obj) ? a.Skip(1) : a);
        if (name.Length == 0) { Help(verb); return null; }
        if (!obj && await _ops.FindPersonAsync(name) is { } p) return (p.Name, p.Pos);
        var (things, within, unnamed) = person ? (new List<PersonOps.Thing>(), 0, 0) : await NamedThingsAsync(name, 5);
        if (things.FirstOrDefault() is { } t) return (t.Name, t.Pos);
        _say(NoneCalled(person ? "one" : obj ? "object" : "one or nothing", name, within, unnamed));
        return null;
    }

    /// <summary>//find: everyone or everything that matches, nearest first, as Radegast's says each; the first eight, and how many more.</summary>
    async Task FindAsync(List<string> a)
    {
        if (a.Count == 0) { Help("find"); return; }
        var kind = a[0].ToLowerInvariant();
        bool person = kind == "person", obj = kind == "object";
        var name = string.Join(" ", person || obj ? a.Skip(1) : a);
        if (name.Length == 0) { Help("find"); return; }
        var hits = new List<(string Name, Vector3 Pos, double Dist)>();
        if (!obj) hits.AddRange((await _ops.FindPeopleAsync(name)).Select(p => (p.Name, p.Pos, p.Dist)));
        int within = 0, unnamed = 0;
        if (!person)
        {
            // (people found: things only as near as before, so a name said for someone isn't held 3 s for things far off)
            var (things, w, u) = hits.Count > 0 ? (await _ops.ObjectsAsync(96, 40, name), 96, 0) : await NamedThingsAsync(name, 40);
            hits.AddRange(things.Select(t => (t.Name, t.Pos, t.Dist)));
            (within, unnamed) = (w, u);
        }
        if (hits.Count == 0) { _say(NoneCalled(person ? "one" : obj ? "object" : "one or nothing", name, within, unnamed)); return; }
        const int Most = 8;
        var said = hits.OrderBy(h => h.Dist).Take(Most).Select(h => $"{h.Name} is {_ops.Where(h.Pos, full: true) ?? "somewhere"}.").ToList();
        if (hits.Count > Most) said.Add($"And {hits.Count - Most} more.");
        _say(string.Join(" ", said));
    }

    async Task FaceAsync(List<string> a)
    {
        if (a.Count == 0) { Help("face"); return; }
        if (_ops.Me() is not { } me) return;
        double compass;
        string to;
        if (double.TryParse(a[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var sl) && a.Count == 1) { compass = Bearings.FromSl(sl); to = ""; }
        else if (a.Count == 1 && Bearings.ParsePoint(a[0]) is { } b) { compass = b; to = ""; }
        else if (a.Count == 1 && a[0].ToLowerInvariant() is "left" or "right" or "back" or "around")
        {
            compass = me.Heading + (a[0].ToLowerInvariant() switch { "left" => -90, "right" => 90, _ => 180 });
            to = "";
        }
        else
        {
            if (await TargetAsync(a, "face") is not { } t) return;
            await FacePointAsync(t.Pos, t.Name);
            return;
        }
        await TurnAsync(compass, to);
    }

    /// <summary>Turns toward a point (someone, something).</summary>
    public async Task FacePointAsync(Vector3 pos, string name)
    {
        if (_ops.Me() is not { } me) return;
        await TurnAsync(Bearings.Compass(me.Pos.X, me.Pos.Y, pos.X, pos.Y), $" {name}");
    }

    async Task TurnAsync(double compass, string to)
    {
        if (await FaceSeatAsync(compass, to)) return;
        var r = await _ops.DoAsync("TesselAgent", "move", new JsonObject { ["face"] = Bearings.Norm(compass), ["secs"] = 0.3, ["wait"] = true });
        if (PersonOps.Error(r) is { } e) { _say($"Can't turn: {e}"); return; }
        _say(to.Length > 0 ? $"Facing{to}, to the {Bearings.Point(compass)}." : $"Facing {Bearings.Point(compass)}, {Bearings.ToSl(compass)} degrees.");
    }

    // --- sit, stand -------------------------------------------------------------------------------------------------

    async Task SitAsync(List<string> a)
    {
        var name = string.Join(" ", a);
        if (name.Length == 0) { Help("sit"); return; }
        if (name.Equals("ground", StringComparison.OrdinalIgnoreCase))
        {
            await _ops.DoAsync("LLAgent", "requestSit");
            _say("Sitting on the ground.");
            return;
        }
        var t = (await _ops.ObjectsAsync(96, 5, name)).FirstOrDefault();
        if (t == null) { _say($"Nothing called {name} nearby."); return; }
        _sitAskedAt = Environment.TickCount64;
        var r = await _ops.DoAsync("LLAgent", "requestSit", new JsonObject { ["obj_uuid"] = t.Id.ToString() });
        _say(PersonOps.Error(r) is { } e ? $"Couldn't sit on {t.Name}: {e}{SeatLandWords(t.Id)}" : $"Sitting on {t.Name}.");
    }

    async Task StandAsync()
    {
        // first, or the vehicle's keys going as she stands are heard as the vehicle letting go of them
        if (WalkMode is { DrivingWords: { } doing } w) w.EndConvoy($"No longer {doing}.");
        WalkMode?.StandAsked();
        await _ops.DoAsync("LLAgent", "requestStand");
        _say("Standing.");
    }

    // --- follow -----------------------------------------------------------------------------------------------------

    string? _following;
    /// <summary>A follow is going (its loop logs its own stuck line: the session autopilot's giving up isn't one).</summary>
    public bool Following => _following != null;
    CancellationTokenSource? _followStop;

    async Task FollowAsync(List<string> a)
    {
        var name = string.Join(" ", a);
        if (name.Length == 0) { _say(WalkMode?.DrivingWords is { } doing ? $"{char.ToUpperInvariant(doing[0])}{doing[1..]}." : _following != null ? $"Following {_following}." : "Not following anyone."); return; }
        if (name.Equals("stop", StringComparison.OrdinalIgnoreCase))
        {
            if (WalkMode is { DrivingWords: { } doing } w) w.EndConvoy($"No longer {doing}.");
            else StopFollowing(quiet: false);
            return;
        }
        // a last word that's a number, unless it's in their name: how far behind, when driving after them
        float? gap = null;
        var p = await _ops.FindPersonAsync(name);
        if (p == null && a.Count > 1 && float.TryParse(a[^1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var metres))
        {
            gap = Math.Clamp(metres, 1f, 50f);
            p = await _ops.FindPersonAsync(string.Join(" ", a.SkipLast(1)));
        }
        // (the name without the gap: one day she heard "Nobody called NAME 3 nearby.")
        if (p == null) { _say(await NobodyNearAsync(gap != null ? string.Join(" ", a.SkipLast(1)) : name)); return; }
        // following walks; seated, a vehicle steered by its keys is driven after them, else a beacon (DriveAfter says which)
        if (_ops.Client is { Self.SittingOn: not 0 } && WalkMode is { } walk)
        {
            StopFollowing(quiet: true);
            walk.DriveAfter(p.Name, p.Id, gap);
            return;
        }
        Follow(p);
    }

    /// <summary>Follows someone as they move (M3): the session's own autopilot steered ten times a second toward a spot
    /// 2.5 m short of where they'll be in a moment (their pace measured as they go), around what's in the way when the
    /// straight line is blocked (PathPlanner, every 1.5 s: its corners in turn, and up or down the stairs to someone on
    /// another floor; the way they walked where the plan has none to their floor: FollowLoopAsync), standing still once
    /// close on their floor. Said as it goes (the "follow"
    /// cue's text): when they stop and you're with them, when they sit, when they're getting away, when their floor is
    /// out of reach from where she can get to (hovering, up on a stage with no steps, a balcony a teleporter goes to),
    /// and when they're gone (a teleport or logging off) or out of range.</summary>
    public void Follow(PersonOps.Person p)
    {
        StopFollowing(quiet: true);
        StopWalking();
        _following = p.Name;
        _heading = new Walk.WalkMode.Target(p.Name, () => _s.Region is { } w && w.AvatarById(p.Id) is { } av
            ? new System.Numerics.Vector3(w.RegionPosition(av).X, w.RegionPosition(av).Y, w.RegionPosition(av).Z) : null, false);
        var stop = _followStop = new CancellationTokenSource();
        _say($"Following {p.Name}. //follow stop to stop.");
        _ = Task.Run(async () =>
        {
            try { await FollowLoopAsync(p, stop.Token); }
            catch (Exception e) when (!stop.IsCancellationRequested) { _say($"Following stopped: {e.Message}"); StopFollowing(quiet: true); }
        });
    }

    /// <summary>Following them: see <see cref="Follow"/>. Where the plan has no way to their floor (out of reach,
    /// beneath them, no way at all), or only a guess from what the model hasn't got under her (carried on level from her
    /// feet) while she's on their trail, she goes the way they walked there (Trails; TrailWaysAsync), as a person
    /// walking behind them would: the blind tester's partner went up steps the collision model lacks and
    /// every follow said "no way up from here" and stood. Until lately the follow aimed 2.5 m short of them whatever
    /// their height and steered straight at them where the plan found no way, and the region's own physics carried her
    /// up; planned to their height since, it stopped where the model had no way. Their trail is left when she's with
    /// them, when the plan has a way to their floor, or when she makes no half metre on it in 3 s (then not taken
    /// again for 20 s, or till they've gone 3 m on; again after that, twice as long each time, up to 160 s), and "no way
    /// up from here" is said only with neither, and once until they're in reach. On it, each plan's look at it again
    /// (for where they've gone since) takes it only from the last of its points she has passed: joined by nearness
    /// afresh, it could go back to an earlier part of it and round a lap they walked again.</summary>
    async Task FollowLoopAsync(PersonOps.Person p, CancellationToken ct)
    {
        const float Behind = 2.5f, Restart = 3.6f, Corner = 1f, TrailCorner = 0.7f;
        const long TrailRetry = 20_000;
        int lost = 0;
        Vector3? lastPos = null;
        long lastAt = 0, toldFarAt = 0, planAt = 0;
        var vel = Vector3.Zero;
        bool toldWith = false, toldSat = false;
        double lastDist = 0, farDist = 0;
        List<System.Numerics.Vector2>? ways = null;   // the way's corners while the straight line is blocked
        int wayAt = 0;
        // their floor out of reach from here: the way goes as near as it can, and that's said once she's there; noWay:
        // plans in a row that found no way at all
        bool beyond = false, toldBeyond = false;
        int noWay = 0;
        // on their trail (ways its points); when it last stuck, and where they were; the log told there's none to take
        bool onTrail = false, toldNoTrail = false;
        List<long>? trailTimes = null;   // (on it: when they were at each of ways' points)
        (long At, Vector3 Them)? trailStuck = null;
        // (how many times in a row it has: each waits twice as long before it's taken again, 20 s to 160 s, and only the
        // first is taken again once they've gone 3 m on, as a way she can't walk stays one; with them, or the plan
        // reaching them, starts afresh)
        int trailSticks = 0;
        long TrailWait() => TrailRetry << Math.Clamp(trailSticks - 1, 0, 3);
        long toldTrailAt = -60_000;   // (said once in a while: a plan and the trail can take turns on stairs both have)
        // stuck while steering after them, for the session log: where she was when she last made half a metre, and when
        (Vector3 At, long Since)? stuckFrom = null;
        long steeredAt = 0, stuckNoted = 0, seatedSince = 0;
        bool Say(string text) { if (CueText("follow")) _say(text); return true; }
        static float Off(System.Numerics.Vector2 w, Vector3 at) => new Vector2(w.X - at.X, w.Y - at.Y).Length();
        void OffTrail(string why, Vector3 at)
        {
            if (!onTrail) return;
            onTrail = false;
            WalkNote(string.Create(CultureInfo.InvariantCulture, $"follow: off their trail, {why}: she at {at.X:0.00},{at.Y:0.00},{at.Z:0.00}"));
        }
        // the last stretch of their trail while they stand at its end (its last point within a metre of them, on her
        // floor): toward them, the autopilot itself letting go Behind short of them, as with the spot behind them off
        // it. Steered on through to their end, she was let go of only by a look's "with": with the app stalled 2.5 s as
        // she came down steps behind the scripted test's visitor, she walked on into it and it was flung across the
        // region. Walking on, they're followed through to it as before.
        float theirSpeed = 0;
        bool TheirEnd(Vector3 them, Vector3 her) => onTrail && theirSpeed < 0.3f && ways is { Count: > 0 } w && wayAt >= w.Count - 1 && Off(w[^1], them) < 1f && !OtherFloor(her, them);
        void ToThem(GridClient cl, Vector3 them, Vector3 her)
        {
            if (_ops.Global(new Vector3(them.X, them.Y, her.Z)) is { } g) SteerFollowing(cl, g, false, ct, Behind);
        }
        while (!ct.IsCancellationRequested)
        {
            // a look at them every 400 ms; meanwhile, ten times a second, a corner of the way she has come within a metre
            // of is left for the next (looked at only every 400 ms, the autopilot had stopped her at each, a stutter at
            // every turn and every flight of stairs); on their trail its last point too, then the spot behind them
            for (int k = 0; k < 4 && !ct.IsCancellationRequested; k++)
            {
                await Task.Delay(100, CancellationToken.None);
                if (ways == null || wayAt >= ways.Count - 1 || _ops.Client is not { } cc || _ops.Me() is not { } at || Off(ways[wayAt], at.Pos) >= (onTrail ? TrailCorner : Corner)) continue;
                wayAt++;
                bool more = wayAt < ways.Count - 1;
                if (!more && !beyond && !onTrail) break;   // (the last stretch: to the spot behind them, worked out below)
                if (!more && lastPos is { } them && TheirEnd(them, at.Pos)) ToThem(cc, them, at.Pos);
                else if (_ops.Global(new Vector3(ways[wayAt].X, ways[wayAt].Y, at.Pos.Z)) is { } gc) SteerFollowing(cc, gc, more || onTrail, ct);
            }
            if (ct.IsCancellationRequested) break;
            if (_ops.Client is not { } c || _ops.Me() is not { } me) continue;
            // she sat down (a chair, a vehicle): a follow on foot can't take her on from a seat, and kept steering, it
            // logged itself stuck every 10 s for the four minutes she sat at a restaurant's table; a second
            // first, for a sit that's only a moment (a teleporter's)
            if (c.Self.SittingOn != 0)
            {
                if (seatedSince == 0) seatedSince = Environment.TickCount64;
                else if (Environment.TickCount64 - seatedSince > 1000)
                {
                    WalkNote("follow: ended, she's seated");
                    StopFollowing(quiet: true);
                    _say($"No longer following {p.Name}: you're seated.");
                    break;
                }
                continue;
            }
            seatedSince = 0;
            var now = (await _ops.PeopleAsync(512)).FirstOrDefault(x => x.Id == p.Id);
            if (now == null)
            {
                if (++lost < 5) continue;
                _say(lastDist < 30 ? $"{p.Name} is gone, a teleport or logging off; stopped following." : $"Lost {p.Name}, out of reach; stopped following.");
                StopFollowing(quiet: true);
                break;
            }
            lost = 0;
            long t = Environment.TickCount64;
            // where they are now: regions send a walking avatar's position only now and then (OpenSim: when its
            // velocity changes), so it's carried on by their velocity since it last changed, as a viewer draws them
            if (lastPos is not { } lp || lp != now.Pos)
            {
                if (lastPos is { } prev && t > lastAt)
                {
                    var v = (now.Pos - prev) / ((t - lastAt) / 1000f);
                    vel = v.Length() > 15 ? Vector3.Zero : v;   // a jump (a region change, a teleport) isn't a pace
                }
                lastPos = now.Pos;
                lastAt = t;
            }
            if (_s.Region?.AvatarById(p.Id) is { } seen)
            {
                float rv = new Vector2(seen.Velocity.X, seen.Velocity.Y).Length();
                if (rv > 0.1f || t - lastAt > 1500) vel = seen.Velocity;
            }
            float age = Math.Min(2f, (t - lastAt) / 1000f);
            var there = now.Pos + new Vector3(vel.X, vel.Y, 0) * age;
            lastDist = now.Dist;
            float speed = theirSpeed = new Vector2(vel.X, vel.Y).Length();
            if (_s.Region?.AvatarById(p.Id) is { ParentID: not 0 })
            {
                if (!toldSat) toldSat = Say($"{p.Name} sat down, {_ops.Where(now.Pos) ?? "nearby"}.");
                if (_s.Motion.Moving) _s.Motion.StopAutoPilot(c, true);
                OffTrail("they sat down", me.Pos);
                (ways, planAt) = (null, 0);   // (no corner for the looks between to walk her on to; planned afresh once she goes on)
                continue;
            }
            toldSat = false;
            var ahead = there + new Vector3(vel.X, vel.Y, 0) * 0.6f;
            var to = new Vector2(ahead.X - me.Pos.X, ahead.Y - me.Pos.Y);
            float d = to.Length();
            // (right over or under her on another floor isn't with her: the way there is by the stairs)
            if (d <= Restart && (!_s.Motion.Moving || d <= Behind + 0.3f) && !OtherFloor(me.Pos, there))
            {
                if (_s.Motion.Moving) _s.Motion.StopAutoPilot(c, true);
                if (speed < 0.3f && !toldWith) toldWith = Say($"With {p.Name}, {_ops.Where(there) ?? "here"}.");
                OffTrail("with them", me.Pos);
                (ways, planAt, trailStuck, trailSticks) = (null, 0, null, 0);
                continue;
            }
            if (speed > 0.5f) toldWith = false;
            var dir = to / Math.Max(d, 0.01f);
            var aim = new Vector3(ahead.X - dir.X * Behind, ahead.Y - dir.Y * Behind, ahead.Z);
            // around what's in the way, and up or down the stairs: planned to where they'll be, at their height (the spot
            // short of them can be in the air beside a balcony they're on, over the ground)
            if (Planner is { } planner && t - planAt > 1500)
            {
                planAt = t;
                float feet = FeetZ?.Invoke() ?? me.Pos.Z - 0.95f;
                var plan = await planner.PlanAsync(new(me.Pos.X, me.Pos.Y), feet, new(ahead.X, ahead.Y), null, CancellationToken.None, ahead.Z);
                noWay = plan == null && planner.CanAsk ? noWay + 1 : 0;
                beyond = plan is { FloorKnown: true, OnGoalFloor: false };
                // a way to their floor; from what the model hasn't got under her it's a guess, which their trail beats
                bool planned = plan is { OnGoalFloor: true } && !(onTrail && !plan.FloorKnown);
                bool trailed = false;
                if (planned) (trailStuck, trailSticks) = (null, 0);
                if (!planned && planner.CanAsk && (trailStuck is not { } ts || t - ts.At > TrailWait() || trailSticks == 1 && Flat(ts.Them, there) > 3))
                {
                    long passed = onTrail && trailTimes is { } tt && ways is { } tw0 && tt.Count == tw0.Count ? tt[Math.Clamp(wayAt - 1, 0, tt.Count - 1)] : 0;
                    var got = await TrailWaysAsync(p.Id, planner, me.Pos, feet, passed);
                    if (got.Ways is { } tw)
                    {
                        if (!onTrail)
                        {
                            WalkNote(string.Create(CultureInfo.InvariantCulture, $"follow: by their trail, {PlanSaid(plan)}: she at {me.Pos.X:0.00},{me.Pos.Y:0.00},{me.Pos.Z:0.00} (feet {feet:0.00}), they at {there.X:0.00},{there.Y:0.00},{there.Z:0.00}; their trail {got.Said}"));
                            float up = there.Z - me.Pos.Z;
                            if (t - toldTrailAt > 30_000)
                            {
                                toldTrailAt = t;
                                Say($"Going the way {p.Name} went{(Math.Abs(up) >= 1 ? $", {(up > 0 ? "up" : "down")} {Bearings.Metres(Math.Abs(up))}" : "")}.");
                            }
                        }
                        // ("no way up" said already stays said: it and the trail took turns, every 20 to 30 s, at a
                        // trail she couldn't walk)
                        (onTrail, trailed, toldNoTrail) = (true, true, false);
                        (ways, wayAt, trailTimes) = (tw, 0, got.Times);
                    }
                    else
                    {
                        if (!toldNoTrail)
                        {
                            toldNoTrail = true;
                            WalkNote(string.Create(CultureInfo.InvariantCulture, $"follow: {PlanSaid(plan)}, and no trail of theirs to take ({got.Said}): she at {me.Pos.X:0.00},{me.Pos.Y:0.00},{me.Pos.Z:0.00} (feet {feet:0.00}), they at {there.X:0.00},{there.Y:0.00},{there.Z:0.00}"));
                        }
                        // on it, and the rest of it is past a step up or down from where she has come (they jumped up onto
                        // something there): as one she couldn't walk. Left only as gone, the next look took it afresh from
                        // its start behind her, and she was walked back and forth between there and the plan's nearest
                        // spot every few seconds for a minute and a half, by a pit another person jumped up to the rim of
                        // (Region 8)
                        if (onTrail && got.OffLevel)
                        {
                            trailSticks++;
                            OffTrail($"the rest of it off her level (not taken again for {TrailWait() / 1000} s{(trailSticks == 1 ? ", or till they've gone 3 m on" : "")})", me.Pos);
                            trailStuck = (t, there);
                        }
                    }
                }
                if (!trailed)
                {
                    OffTrail(planned ? "the plan has a way to their floor" : "their trail gone", me.Pos);
                    if (plan != null && !beyond) (toldBeyond, toldNoTrail) = (false, false);
                    (ways, wayAt) = (plan is { Waypoints.Count: > 0 } && (beyond || plan is { Direct: false, Waypoints.Count: > 1 }) ? plan.Waypoints : null, 0);
                }
            }
            // its corners in turn (up a stair's flight, round a corner), then the spot behind them; or, their floor out of
            // reach, as near as the way goes, said once she's there (or when there's no way at all); on their trail, its
            // points in turn, the last too, then the spot behind them
            float pass = onTrail ? TrailCorner : Corner;
            while (ways != null && wayAt < ways.Count - 1 && Off(ways[wayAt], me.Pos) < pass) wayAt++;
            bool corner = ways != null && (wayAt < ways.Count - 1 || onTrail && Off(ways[^1], me.Pos) >= pass);
            bool standIn = beyond && !onTrail && ways != null && !corner;
            // (there: stopped within reach of the stand-in, which the autopilot lets go of up to a metre short at a walk)
            bool arrived = standIn && Off(ways![^1], me.Pos) is var left && (left < 0.6f || left < 1.5f && !_s.Motion.Moving);
            if (!toldBeyond && !onTrail && (arrived || noWay >= 2)) toldBeyond = Say(OutOfReach(p.Name, there, me.Pos, me.Heading) + JumpedUp(p.Id, there, me.Pos, me.Heading));
            var goal = corner || standIn ? new Vector3(ways![wayAt].X, ways[wayAt].Y, me.Pos.Z) : aim;
            if (arrived) { if (_s.Motion.Moving) _s.Motion.StopAutoPilot(c, true); }
            else if (corner && TheirEnd(now.Pos, me.Pos)) ToThem(c, now.Pos, me.Pos);
            else if (_ops.Global(goal) is { } g) SteerFollowing(c, g, corner, ct);
            // stuck: steering after them, for a point over a metre off, through the last 3 s and no half metre made. The
            // session autopilot's own giving up never comes in a follow (each look moves its target on, its progress
            // counted afresh), so the follow says what the model has there itself, once in 10 s; on their trail, it's
            // left (the plan's way, or as near as it goes, again)
            bool pushing = !arrived && Flat(goal, me.Pos) > 1f;
            if (!pushing || t - steeredAt > 1000) stuckFrom = null;
            steeredAt = pushing ? t : 0;
            if (pushing && (stuckFrom is not { } sf || Flat(sf.At, me.Pos) > 0.5f)) stuckFrom = (me.Pos, t);
            else if (stuckFrom is { } held && t - held.Since > 3000)
            {
                if (t - stuckNoted > 10_000)
                {
                    stuckNoted = t;
                    NoteStuck(string.Create(CultureInfo.InvariantCulture, $"follow: stuck{(onTrail ? " on their trail" : "")}, no half metre made in {(t - held.Since) / 1000.0:0.0} s, {d:0.0} m from where they'll be"),
                        me.Pos, goal, there, _ops.Client?.Network.CurrentSim?.Handle ?? 0);
                }
                if (onTrail)
                {
                    trailSticks++;
                    OffTrail($"no half metre made on it in 3 s (not taken again for {TrailWait() / 1000} s{(trailSticks == 1 ? ", or till they've gone 3 m on" : "")})", me.Pos);
                    trailStuck = (t, there);
                    (ways, planAt, stuckFrom) = (null, 0, null);
                }
            }
            if (now.Dist > 20 && now.Dist > farDist + 2 && t - toldFarAt > 10_000)
            {
                toldFarAt = t;
                farDist = now.Dist;
                Say($"{p.Name} is getting away: {_ops.Where(now.Pos)}.");
            }
            else if (now.Dist < 15) farDist = 0;
        }
    }

    /// <summary>A walk's line in the session log she sends and the walk log.</summary>
    void WalkNote(string line)
    {
        if (WalkMode is { } wm) wm.Note(line);
        else Walk.WalkMode.Log(line);
    }

    /// <summary>Why a plan to someone (a follow's, a walk's) took their trail, for the log: no way, beneath them, their
    /// floor out of reach and how far short the way ends, or a guess from nothing under her in the model.</summary>
    static string PlanSaid(Walk.PathPlanner.Plan? plan) => plan == null ? "no way planned"
        : plan.Beneath ? "the plan's way ending a storey or more under them"
        : plan.Narrow ? "their floor out of reach but for a narrower body than the planner's"
        : !plan.OnGoalFloor ? "their floor out of reach" + (plan.Meets is { } mt and > 0 ? string.Create(CultureInfo.InvariantCulture, $" (the floors meeting {mt:0.0} m from them)") : "")
            + (plan.FloorKnown ? "" : ", reckoned on level from her feet with nothing under her in the model")
        : "the plan's way a guess, reckoned on level from her feet with nothing under her in the model";

    /// <summary>Someone's trail (Trails.Find: from where they last left her floor within TrailJoin, from a little way
    /// back along it before that, else where it passes nearest her on her level; from <paramref name="after"/> on), the
    /// way through its points from there to where they are, got onto by the plan (a wall the model has between, or a
    /// gap: until lately straight within 3 m, unchecked): on its floor, or, where the model's floor of hers ends
    /// within TrailEdge of it (the top of steps it lacks), to there and on. Within TrailBeside she's on it already. Times:
    /// when they were at each of the way's points (TickCount64; the plan's stretches onto it, at its first). Null and why
    /// not (for the log) where they haven't one here, or it can't be got onto; a way taken after another that couldn't
    /// be says so. OffLevel: none for the steps they took all being off her level (Trails.Find).</summary>
    async Task<(List<System.Numerics.Vector2>? Ways, List<long>? Times, Walk.Trails.Way? Way, string Said, bool OffLevel)> TrailWaysAsync(UUID who, Walk.PathPlanner planner, Vector3 her, float feet, long after = 0)
    {
        const float TrailJoin = 30f, TrailBeside = 0.5f, TrailEdge = 1f;
        if (Trails is not { } trails) return (null, null, null, "no trails kept", false);
        var (found, why) = trails.Find(who, new(her.X, her.Y, her.Z), feet, TrailJoin, out bool offLevel, after);
        var missed = new List<string>();
        string Before() => missed.Count > 0 ? $" ({string.Join("; ", missed)})" : "";
        foreach (var way in found)
        {
            var pts = way.Points.Select(v => new System.Numerics.Vector2(v.X, v.Y)).ToList();
            if (way.Off <= TrailBeside) return (pts, way.Times, way, Walk.Trails.Said(way) + Before(), false);
            var plan = await planner.PlanAsync(new(her.X, her.Y), feet, pts[0], null, CancellationToken.None, way.Join.Z);
            if (plan is { InWay: null, Waypoints.Count: > 0 }
                && (plan is { OnGoalFloor: true, GoalMoved: false } || System.Numerics.Vector2.Distance(plan.Waypoints[^1], pts[0]) <= TrailEdge))
            {
                var onto = Enumerable.Repeat(way.Times[0], plan.Waypoints.Count);
                int skip = plan.GoalMoved ? 0 : 1;
                return (plan.Waypoints.Concat(pts.Skip(skip)).ToList(), onto.Concat(way.Times.Skip(skip)).ToList(), way,
                    $"{Walk.Trails.Said(way)}, the plan's {plan.Waypoints.Count} {(plan.Waypoints.Count == 1 ? "stretch" : "stretches")} onto it{(plan.GoalMoved ? " to its floor's edge" : "")}{Before()}", false);
            }
            missed.Add(string.Create(CultureInfo.InvariantCulture, $"no way planned onto it at {way.Join.X:0.0},{way.Join.Y:0.0},{way.Join.Z:0.0}, {way.Off:0.0} m off"));
        }
        if (why.Length > 0) missed.Add(why);
        return (null, null, found.FirstOrDefault(), string.Join("; ", missed), offLevel);
    }

    /// <summary>Where people around have walked lately (MainForm starts it): following and a walk to someone take it
    /// where the plan has no way to their floor.</summary>
    public Walk.Trails? Trails { get; set; }

    /// <summary>The session's autopilot, following, toward a point. Toward a corner of the way it never counts as there
    /// (TickPilot stops within its stop distance and her speed's lead): the follow moves it on to the next corner as she
    /// comes within a metre of this one, so she turns there without stopping. <paramref name="stop"/>: let go that far
    /// short of it, not a corner (someone at the end of their trail).</summary>
    /// <summary>A follow's steer, unless it has been stopped: checked under the lock StopFollowing cancels it under, so
    /// a steer either lands before that stop's own (which stops it) or not at all. Checked only before each look's
    /// steer, a stop arriving during the look's awaits (the people, a plan, their trail) or the 100 ms between corners
    /// was followed by a steer that started the session's autopilot afresh, nothing left to stop it: "Stopped
    /// following" said, and she walked on to the next corner (the walking review of one day).</summary>
    void SteerFollowing(GridClient c, Vector3d to, bool corner, CancellationToken ct, double stop = 0.5)
    {
        lock (_followSteer)
            if (!ct.IsCancellationRequested) Steer(c, to, corner, stop);
    }

    readonly object _followSteer = new();

    void Steer(GridClient c, Vector3d to, bool corner, double stop = 0.5)
    {
        const double Through = -10;
        if (_s.Motion.RetargetAutoPilot(c, to, corner ? Through : stop)) return;
        _s.Motion.StartAutoPilot(c, to, stop, null, route: false);
        if (corner) _s.Motion.RetargetAutoPilot(c, to, Through);
    }

    /// <summary>Someone followed whose floor is out of reach from here, said once she's as near as the way goes: "Kestrel
    /// is 4 metres above you; no way up from here.", with how far off and which way when they aren't overhead.</summary>
    static string OutOfReach(string name, Vector3 them, Vector3 me, double heading)
    {
        float dx = them.X - me.X, dy = them.Y - me.Y, dz = them.Z - me.Z, flat = new Vector2(dx, dy).Length();
        if (Math.Abs(dz) < 1) return $"No way to {name} from here: {Bearings.Relative(dx, dy, dz, heading)}.";
        var off = flat >= 2 ? $", {Bearings.Metres(flat)} away at {Bearings.Clock(Bearings.Compass(0, 0, dx, dy) - heading)}" : "";
        return $"{name} is {Bearings.Metres(Math.Abs(dz))} {(dz > 0 ? "above" : "below")} you{off}; no way {(dz > 0 ? "up" : "down")} from here.";
    }

    /// <summary>After "no way up from here": where they jumped up, when that's how they went (their last break a jump,
    /// begun on her level within 8 m of her, and they're 0.4 to 3 m above her now), and how she can: " They jumped up
    /// there, 3 metres, twelve o'clock. In walk mode, Page Up jumps; hold Up too to jump forward." Else empty. Another
    /// person jumped up onto a pit's rim and she asked those around how to jump (Region 8). The follow
    /// doesn't jump for her: how high Second Life's avatar jumps from a walk, and whether it lands where they did,
    /// isn't known here.</summary>
    string JumpedUp(UUID who, Vector3 them, Vector3 me, double heading)
    {
        if (Trails?.JumpedAt(who) is not { } j) return "";
        float feet = FeetZ?.Invoke() ?? me.Z - 0.95f, dx = j.X - me.X, dy = j.Y - me.Y;
        if (new Vector2(dx, dy).Length() > 8 || MathF.Abs(j.Z - 0.95f - feet) > 1.2f || them.Z - me.Z is < 0.4f or > 3f) return "";
        var where = new Vector2(dx, dy).Length() < 1.5f ? "here" : $"there, {Bearings.Metres(new Vector2(dx, dy).Length())}, {Bearings.Clock(Bearings.Compass(0, 0, dx, dy) - heading)}";
        return $" They jumped up {where}. In walk mode, Page Up jumps; hold Up too to jump forward.";
    }

    /// <summary>A line read in turn, after what's being answered (an answer of its own would cut it off or be cut off).</summary>
    public Action<string>? After { get; set; }

    /// <summary>A follow ended by something else she did (a walk, her own arrow key): said, after that thing's own line.
    /// Quiet until lately, when a walk to a rug 4 s into following another person left the blind tester not knowing why
    /// it had stopped.</summary>
    void EndFollowSaid()
    {
        if (_following is not { } who) return;
        StopFollowing(quiet: true);
        After?.Invoke($"No longer following {who}.");
    }

    void StopFollowing(bool quiet)
    {
        if (_following == null) { if (!quiet) _say("Not following anyone."); return; }
        lock (_followSteer) _followStop?.Cancel();
        var who = _following;
        _following = null;
        _heading = null;
        CancelAutoPilot();
        if (_ops.Client is { } c && _s.Motion.Moving) _s.Motion.StopAutoPilot(c, false);
        if (!quiet) _say($"Stopped following {who}.");
    }

    // --- tp -----------------------------------------------------------------------------------------------------------

    async Task<bool> TeleportAsync(List<string> a)
    {
        var arg = string.Join(" ", a);
        if (arg.Length == 0) { Help("tp"); return false; }
        if (Places.Parse(arg) is { } place) return await GoToAsync(place);
        var marks = await LandmarksAsync();
        if (arg.Equals("list", StringComparison.OrdinalIgnoreCase))
        {
            _say(marks.Count == 0 ? "No landmarks (in Radegast Landmarks or Landmarks)."
                : string.Join(" ", marks.Select((m, i) => $"{i + 1}, {m.Name}.")));
            return true;
        }
        int at = FindLandmark(marks, arg);
        if (at < 0) { _say($"No landmark {arg}. //tp list lists them; //tp Region/X/Y/Z goes to a place."); return false; }
        return await TeleportLandmarkAsync(marks[at].Id, marks[at].Name);
    }

    /// <summary>`//tp N` or `//tp NAME`'s landmark: by its number in the list, else the first whose name starts so; -1 for none.</summary>
    static int FindLandmark(List<(UUID Id, string Name)> marks, string arg) =>
        int.TryParse(arg, out var n) && n >= 1 && n <= marks.Count ? n - 1
            : marks.FindIndex(m => m.Name.StartsWith(arg, StringComparison.OrdinalIgnoreCase));

    /// <summary>The region a `//tp` goes to: a place's, or its landmark's; null when that can't be told.</summary>
    async Task<string?> TeleportRegionAsync(string arg)
    {
        if (Places.Parse(arg) is { } place) return place.Region;
        var marks = await LandmarksAsync();
        if (FindLandmark(marks, arg) is not (>= 0 and var at)) return null;
        var where = await _ops.ReadAsync("TesselInventory", "landmark", new JsonObject { ["item_id"] = marks[at].Id.ToString() });
        return where.Str("region") is { Length: > 0 } region ? region : null;
    }

    /// <summary>Teleport by a landmark: said as it goes, and the arrival with where.</summary>
    public async Task<bool> TeleportLandmarkAsync(UUID item, string name)
    {
        if (_ops.Client is not { } c) return false;
        _say($"Teleporting to {name}.");
        OwnTeleport = true;
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Progress(object? _, TeleportEventArgs e)
        {
            if (e.Status == TeleportStatus.Finished) done.TrySetResult(null);
            else if (e.Status is TeleportStatus.Failed or TeleportStatus.Cancelled) done.TrySetResult(string.IsNullOrWhiteSpace(e.Message) ? "it failed" : TeleportWatch.Plain(e.Message));
        }
        // where it points: a teleport within the region may never report finishing (LibreMetaverse, as with
        // AgentSession.TeleportAsync), so being there counts as arrived too
        var where = await _ops.ReadAsync("TesselInventory", "landmark", new JsonObject { ["item_id"] = item.ToString() });
        var target = where["pos"] is JsonArray tp && tp.Count >= 2 ? new Vector2((float)(Json.AsDouble(tp[0]) ?? 0), (float)(Json.AsDouble(tp[1]) ?? 0)) : (Vector2?)null;
        var height = where["pos"] is JsonArray { Count: >= 3 } th ? (float?)Json.AsDouble(th[2]) : null;
        var region = where.Str("region");
        var from = _ops.Me()?.Pos;
        c.Self.TeleportProgress += Progress;
        var quietly = _s.Teleports.Quietly();
        try
        {
            var r = await _ops.DoAsync("TesselAgent", "teleportLandmark", new JsonObject { ["item_id"] = item.ToString() });
            if (PersonOps.Error(r) is { } e) { _say($"Teleport didn't work: {e}"); return false; }
            var deadline = Environment.TickCount64 + 45_000;
            while (!done.Task.IsCompleted && Environment.TickCount64 < deadline)
            {
                await Task.WhenAny(done.Task, Task.Delay(250));
                if (target is { } t && _ops.Me() is { } me && (region == null || string.Equals(me.Region, region, StringComparison.OrdinalIgnoreCase))
                    && Vector2.Distance(new Vector2(me.Pos.X, me.Pos.Y), t) < 5
                    && (from is not { } f || Vector2.Distance(new Vector2(f.X, f.Y), t) >= 5 || Environment.TickCount64 > deadline - 40_000))
                    done.TrySetResult(null);
            }
            if (!done.Task.IsCompleted) { _say("Still on the way."); return false; }
            if (done.Task.Result is { } why)
            {
                bool here = target != null && region != null && string.Equals(_ops.Me()?.Region, region, StringComparison.OrdinalIgnoreCase);
                _say(TeleportWrong(why, here ? new Vector3(target!.Value.X, target.Value.Y, height ?? _ops.Me()!.Value.Pos.Z) : null));
                return false;
            }
            _s.Places.TeleportArrived(c);   // (for the history: one counted by being there may never report finishing)
            await Task.Delay(500);
            _say(ArrivedLine());
            return true;
        }
        finally
        {
            c.Self.TeleportProgress -= Progress;
            quietly.Dispose();
            OwnTeleportDone();
            // (over, by its end or by her being there: one counted by being there may never have said it's finished, and was
            // taken as on its way for 90 s, every teleport by region refused meanwhile, as AgentSession.TeleportAsync's are not)
            if (done.Task.IsCompleted) Sojourn.Core.World.TeleportOrder.Done(c);
        }
    }

    /// <summary>"Arrived in Bay City, at 128, 128, 22."</summary>
    public string ArrivedLine() => _ops.Me() is { } me
        ? string.Create(CultureInfo.InvariantCulture, $"Arrived in {me.Region}, at {Math.Round(me.Pos.X):0}, {Math.Round(me.Pos.Y):0}, {Math.Round(me.Pos.Z):0}.")
        : "Arrived.";

    /// <summary>The line for a teleport that didn't work, and where the place is when it's one she's as near to as a teleport
    /// gets (<paramref name="there"/>, in her region).</summary>
    string TeleportWrong(string why, Vector3? there)
    {
        why = System.Text.RegularExpressions.Regex.Replace(why, @"^teleport to .+? failed: ", "").TrimEnd('.');
        return $"Teleport didn't work: {why}{(why == TeleportWatch.CantGetCloser && there is { } p && _ops.Where(p) is { } where ? $". It's {where}" : "")}.";
    }

    /// <summary>Teleport to a place (an SLurl, Region/x/y/z): said as it goes, with what it is when there's more to say
    /// ("Teleporting to Pier Party, an event on now: Bay City 62, 58, 24."), and the arrival with where.
    /// <paramref name="heard"/>: a route's own, heard to its end (while a note is, only the newest of the other lines is kept, and the
    /// teleport went unsaid).</summary>
    public async Task<bool> GoToAsync(Place place, string? what = null, bool heard = false)
    {
        Action<string> say = heard ? t => Heard(t) : _say;
        say(what != null ? $"Teleporting to {what}: {place}." : $"Teleporting to {place}.");
        OwnTeleport = true;
        try
        {
            var r = await _ops.DoAsync("LLAgent", "requestTeleport", new JsonObject
            {
                ["regionname"] = place.Region, ["x"] = place.X, ["y"] = place.Y, ["z"] = place.Z, ["skip_confirmation"] = true, ["timeout"] = 45, ["told"] = true,
            });
            if (PersonOps.Error(r) is { } e)
            {
                say(TeleportWrong(e, string.Equals(_ops.Me()?.Region, place.Region, StringComparison.OrdinalIgnoreCase) ? new Vector3((float)place.X, (float)place.Y, (float)place.Z) : null));
                return false;
            }
            if (r["teleported"] is not null) { say(ArrivedLine()); return true; }
            say("Still on the way.");
            return false;
        }
        finally { OwnTeleportDone(); }
    }

    async Task<List<(UUID Id, string Name)>> LandmarksAsync()
    {
        var inv = _s.Inventory;
        var store = _ops.Client?.Inventory.Store;
        if (store == null) return new();
        var root = inv.FolderFor(FolderType.Root);
        await inv.EnsureLoadedAsync(root, CancellationToken.None);
        var folder = store.GetContents(root).OfType<InventoryFolder>().FirstOrDefault(f => f.Name == "Radegast Landmarks")?.UUID
                     ?? inv.FolderFor(FolderType.Landmark);
        // (off the window's thread: the collecting after the fetch is a walk of every folder under it)
        var found = await Task.Run(() => inv.CollectAsync(folder, null, null, null, null, 500, CancellationToken.None));
        return (found["items"] as JsonObject ?? new()).Select(kv => kv.Value as JsonObject).OfType<JsonObject>()
            .Where(j => j.Str("inv_type") == "landmark" || j.Str("asset_type") == "landmark")
            .OrderBy(j => j["creation_date"]?.GetValue<long>() ?? 0)
            .Select(j => (UUID.Parse(j.Str("id")!), j.Str("name") ?? "landmark")).ToList();
    }

    // --- route ---------------------------------------------------------------------------------------------------------

    /// <summary>The clipboard's text (the window's thread reads it), for `//route` with nothing after it.</summary>
    public Func<string?>? Clipboard { get; set; }

    /// <summary>`//about`: the version and where the data lives (AppInfo).</summary>
    public Func<string>? About { get; set; }
    public Action? Links { get; set; }

    /// <summary>Said like the rest, for words that quote someone (a parcel's description, a route notecard's note): the
    /// session log marks them so, and a log sent to the studio leaves out the quoted part (<see cref="Theirs"/>), or the
    /// whole line where none is marked.</summary>
    public Action<string>? Quote { get; set; }

    void Quoted(string text) => (Quote ?? _say)(text);

    /// <summary>A line heard to its end, what's said by itself after it waiting (Announcer.HearOut): a route's note, why a walk
    /// ended in a teleport. The bools: someone's words are in it; what follows waits for it. And how long those being heard still have (ms).</summary>
    public Action<string, bool, bool>? HearOut { get; set; }
    public Func<long>? HeardOutLeft { get; set; }

    /// <summary>A line only written in the chat history, not said (MainForm).</summary>
    public Action<string>? Unsaid { get; set; }
    /// <summary>Every walk and step of a route or a trail card said (the walk_every_step setting).</summary>
    public Func<bool> EveryStep { get; set; } = () => false;

    // in what a route or a trail card walks by itself
    readonly AsyncLocal<bool> _byItself = new();

    /// <summary>A line of a walk that's going as it should ("Walking 4 metres to ...", "2 of 3: ...", "Finished walking, ..."): said for a walk
    /// she asked for; in a route or a card, whose next follows at once, only written, unless she wants them all (the blind
    /// tester: less of the metres, to hear the notes and the world).</summary>
    void Going(string text)
    {
        if (_byItself.Value && !EveryStep() && Unsaid is { } write) write(text);
        else _say(text);
    }

    void Heard(string text, bool theirs = false, bool holds = true)
    {
        if (HearOut is { } whole) whole(text, theirs, holds);
        else if (theirs) Quoted(text);
        else _say(text);
    }

    /// <summary>The quoted part of such a line marked, so the log leaves out only that.</summary>
    static string Theirs(string words) => Sojourn.Core.Access.LineSources.Theirs(words);

    /// <summary>`//sendlog`: the window for sending a session's log to the studio (SendLog.cs).</summary>
    public Action? SendLog { get; set; }

    /// <summary>`//describe`'s words, to the app's describing (MainForm.Describe.cs).</summary>
    public Func<string, Task>? Describe { get; set; }

    /// <summary>`//record`'s words as typed, to the app's route recording (MainForm.Routes.cs).</summary>
    public Func<string, Task>? Record { get; set; }

    /// <summary>`//touch`'s words, to the app's parts (MainForm.Parts.cs).</summary>
    public Func<string, Task>? Touch { get; set; }
    public Func<string, Task>? Details { get; set; }
    public Func<string, Task>? Block { get; set; }
    public Func<string, Task>? Report { get; set; }
    public Func<string, Task>? Profile { get; set; }
    public Func<string, Task>? Notes { get; set; }
    public Action<string>? ChatLog { get; set; }
    public Action? DeleteIms { get; set; }
    /// <summary>//join: the group whose link she last opened (MainForm.JoinLastGroup).</summary>
    public Action? JoinGroup { get; set; }
    public Action? LogOut { get; set; }
    /// <summary>`//update`'s words (MainForm.Updates.cs).</summary>
    public Func<string, Task>? Update { get; set; }
    public Func<string, string, Task>? Self { get; set; }
    /// <summary>The last of those didn't do it (`//take`, a route's step: it pauses there).</summary>
    public volatile bool SelfFailed;
    public Func<string, Task>? Friend { get; set; }
    public Func<string, Task>? Unblock { get; set; }
    public Func<string, Task>? Pay { get; set; }
    public Func<string, Task>? Buy { get; set; }

    /// <summary>`//switch`'s words, to walk mode's rail switches (Walk/WalkMode.Switches.cs).</summary>
    public Func<string, Task>? Switch { get; set; }

    /// <summary>`//ride`'s words, to the app's ride recording (MainForm.Rides.cs).</summary>
    public Func<string, Task>? Ride { get; set; }

    /// <summary>`//text [NAME]`: the seat's floating text (as Shift+V in walk mode), or the nearest thing's with that name
    /// within 30 m (its root's, as Objects lists it).</summary>
    async Task TextAsync(string name)
    {
        name = name.Trim();
        if (name.Length == 0)
        {
            if (WalkMode is { } walk) walk.SeatTextLine(); else _say("Not in a region yet.");
            return;
        }
        var hit = (await _ops.ObjectsAsync(30, 40, name)).FirstOrDefault(t => t.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
        if (hit == null) { _say($"Nothing called {name} within 30 metres."); return; }
        _say(Walk.WalkMode.FloatingText(hit.Text) is { } text ? $"{hit.Name} shows: {Walk.WalkMode.Sentence(text)}" : $"{hit.Name} shows no floating text.");
    }

    /// <summary>//upload [PATH]: the words after the verb as typed (a Windows path's backslashes and spaces kept).</summary>
    public Func<string, Task>? Upload { get; set; }
    /// <summary>//export [NAME] [as KIND], //import [PATH] (MainForm.Exports.cs); //autosit WORDS (MainForm.AutoSit.cs).</summary>
    public Func<string, Task>? Export { get; set; }
    public Func<string, Task>? Import { get; set; }
    public Func<string, Task>? AutoSit { get; set; }

    static string AfterVerb(string line)
    {
        var t = line.TrimStart()[2..].TrimStart();
        int sp = t.IndexOfAny(new[] { ' ', '\t' });
        return sp < 0 ? "" : t[(sp + 1)..].Trim();
    }

    /// <summary>`//build`'s words as typed, to the build editor (MainForm.Build.cs).</summary>
    public Func<string, Task>? Build { get; set; }

    /// <summary>`//land`'s words as typed, to About Land (MainForm.Land.cs).</summary>
    public Func<string, Task>? Land { get; set; }

    /// <summary>`//imsound`'s words (MainForm.ImSounds.cs).</summary>
    public Func<string, Task>? ImSound { get; set; }

    /// <summary>`//pointing`'s words: whose pointing is heard (MainForm.Pointing.cs).</summary>
    public Func<string, Task>? Pointing { get; set; }

    /// <summary>`//point`'s words: her own pointing (MainForm.PointAt.cs).</summary>
    public Func<string, Task>? PointAt { get; set; }

    /// <summary>`//outfit`: what's worn by name (MainForm.Outfit.cs).</summary>
    public Func<Task>? Outfit { get; set; }

    /// <summary>`//voice`'s words (MainForm.Voice.cs).</summary>
    public Func<string, Task>? Voice { get; set; }
    public Func<string, Task>? Media { get; set; }

    /// <summary>`//log`, `//clearcache`, `//newwindow` (MainForm.Session.cs).</summary>
    public Action? SessionLog { get; set; }
    public Action<string>? ClearCache { get; set; }
    public Action? NewWindow { get; set; }

    /// <summary>`//status music`: the parcel's stream and what it's playing, or null when this parcel has none.</summary>
    public Func<string?>? Music { get; set; }

    CancellationTokenSource? _route;
    /// <summary>A route paused or stopped: its lines, the line it goes on from, and the region whose coordinates that
    /// line is in (where its step began: a `//go xyz` is in the frame of the region the step before it ended in); and the
    /// height that line was taken at, when its line gives none (PlayLinesAsync's carry), and how many such in a row.
    /// Kept on disk as it changes (Commands.RouteKept.cs).</summary>
    (string Name, List<string> Lines, int Next, ulong Frame, (float Z, int Count)? Carry)? _routeAt
    {
        get => _routeAtNow;
        set { _routeAtNow = value; _routeAsked++; KeepRoute(); }
    }
    /// <summary>The last route put away by //route stop, for //route resume; kept on disk too.</summary>
    (string Name, List<string> Lines, int Next, ulong Frame, (float Z, int Count)? Carry)? _routeWas
    {
        get => _routeWasNow;
        set { _routeWasNow = value; _routeAsked++; KeepRoute(); }
    }
    (string Name, List<string> Lines, int Next, ulong Frame, (float Z, int Count)? Carry)? _routeAtNow, _routeWasNow;
    /// <summary>Counted on by whatever changes what a route does next (a pause or stop kept, a play begun, a resume or skip
    /// asked): one teleporting to its step goes on there only if nothing has meanwhile (ToStepAsync).</summary>
    int _routeAsked;
    /// <summary>The route playing now and the step it's on (//threads).</summary>
    volatile string? _playing;
    public bool RoutePlaying => _route != null;
    /// <summary>The route playing (PlayLinesAsync), for `//route skip` to wait out.</summary>
    Task _played = Task.CompletedTask;
    /// <summary>`//route skip` while a route plays: it stops quietly where it is, and the skip goes on from there.</summary>
    volatile bool _skipping;

    async Task RouteAsync(List<string> a)
    {
        var arg = string.Join(" ", a).Trim();
        arg = RouteWordNamed(arg) ?? arg;
        // (pause too: a route's own words call where it stops "paused", and the blind tester typed //route pause three
        // times at 17 m/s, each "No notecard called pause.", before //route stop)
        // a drive's waypoints under way (Walk/WalkMode.Leg.cs), and no route: the same words for them
        if (_route == null && WalkMode is { LegName: not null } leg)
            switch (arg.ToLowerInvariant())
            {
                case "": leg.LegLine(); return;
                case "stop" or "pause": leg.LegStop(); return;
                case "skip" or "next": leg.LegSkip(); return;
                case "resume" or "again": leg.LegKey(give: false); return;
            }
        if (arg.Equals("stop", StringComparison.OrdinalIgnoreCase) || arg.Equals("pause", StringComparison.OrdinalIgnoreCase))
        {
            if (_route == null)
            {
                // (put away, but //route resume still finds it: the blind tester, stopping her bike, typed it once more than she
                // thought and had lost her place 18.5 km along)
                if (_routeAt is { } paused) { (_routeWas, _routeAt) = (paused, null); _say($"Route ended: {paused.Name}. //route resume still goes on with it."); }
                // (one put away, resumed by teleport to its step: it doesn't go on once she's there. It said "No route playing."
                // and went on, Neon's audit)
                else if (_toStep is { } toStep) { _routeAsked++; _say($"Route ended: {toStep.Name}. //route resume still goes on with it."); }
                else _say("No route playing.");
                return;
            }
            _route.Cancel();
            StopWalking();
            return;
        }
        if (arg.Equals("resume", StringComparison.OrdinalIgnoreCase) || arg.Equals("again", StringComparison.OrdinalIgnoreCase))
        {
            // (playing, it isn't stopped: said so, as a walk's trouble can sound like the route's end)
            if (_route != null)
            {
                _say(_driving && WalkMode?.AtRouteStop == true
                    ? $"Still playing {_playing ?? "a route"}, waiting at one of the drive's stops. //route skip drives on without the wait; //route stop stops it."
                    : _driving && WalkMode?.RouteLine() is { } going ? $"It hasn't stopped. {going} //route stop stops it."
                    : $"Still playing {_playing ?? "a route"}. //route skip leaves out the step it's on; //route stop stops it.");
                return;
            }
            if (_toStep is { } toStep)
            {
                _say($"Already on the way to step {toStep.Step} of {toStep.Name}, by teleport; it goes on from there. //route stop ends it instead.");
                return;
            }
            if ((_routeAt ?? _routeWas) is not { } at) { _say("No route to resume."); return; }
            // (logged in elsewhere since, or teleported away: there first, Commands.RouteKept.cs; stopped, skipped or
            // played again meanwhile, that's what goes)
            int asked = ++_routeAsked;
            if (await ToStepAsync(at.Name, at.Lines, at.Next, at.Frame, 0, at.Carry?.Z, asked) is not { } sure || _routeAsked != asked) return;
            await PlayAsync(at.Name, at.Lines, at.Next, at.Frame, carry: at.Carry, sure: sure);
            return;
        }
        if (arg.Equals("skip", StringComparison.OrdinalIgnoreCase) || arg.Equals("next", StringComparison.OrdinalIgnoreCase))
        {
            await SkipAsync();
            return;
        }
        // backwards: "//route back NAME" (or backwards, reverse), "//route NAME backwards"; a notecard whose name is what was
        // typed, or starts with it ("Back porch"), still plays forward
        var back = Backwards(arg);
        var named = back != null ? await FindNotecardAsync(arg, contains: false) : null;
        if (back != null && named == null) { await RouteBackAsync(back); return; }
        if (await OtherWayAsync(arg) || await JoinAsync(arg)) return;
        // playing: what to type to stop it, before anything else the words could mean
        string playing = _route != null ? $" Playing {_playing ?? "a route"}: //route stop stops it." : "";
        if (arg.Length == 0 && _route != null)
        {
            _say(_driving && WalkMode?.RouteLine() is { } going ? $"{going} Playing {_playing ?? "a route"}. //route stop stops it."
                : $"Playing {_playing ?? "a route"}. //route stop stops it; //route skip leaves out the step it's on.");
            return;
        }
        if (arg.Length == 0)
        {
            var clip = Clipboard?.Invoke() ?? "";
            var lines = RouteLines(clip);
            if (Walk.WaypointCard.Parse(clip) is { Hud: true } || !lines.Any(IsCommand))
            {
                if (!await PlayWaypointsAsync("The clipboard's card", clip))
                    _say("//route NOTECARD plays a notecard's route, or a drive's card of waypoints; with no name, the // lines or the card on the clipboard (there are none).");
                return;
            }
            await PlayAsync("the clipboard's route", lines, 0);
            return;
        }
        string? loop = null;
        if ((named ?? await FindNotecardAsync(arg)) is not { } card)
        {
            if (await FindLoopAsync(arg) is not { } one) { _say($"No notecard called {arg}.{playing}"); return; }
            (card, loop) = (one.Card, one.Loop);
        }
        var r = await _ops.ReadAsync("TesselInventory", "readNotecard", new JsonObject { ["item_id"] = card.Id.ToString() });
        if (PersonOps.Error(r) is { } e) { _say($"Couldn't read {card.Name}: {e}"); return; }
        if (loop != null) await PlayLoopAsync(card.Name, r.Str("text") ?? "", loop);
        else await PlayRouteAsync(card.Name, r.Str("text") ?? "", card: card.Id);
    }

    /// <summary>"NAME loop 2" as a notecard and which of its loops (Walk/RouteLoops.cs); null when no notecard has such a name.</summary>
    async Task<((UUID Id, string Name) Card, string Loop)?> FindLoopAsync(string typed)
    {
        foreach (var (name, loop) in Walk.RouteLoops.Asked(typed))
            if (await FindNotecardAsync(name) is { } card) return (card, loop);
        return null;
    }

    /// <summary>One loop of a card that has several, played by itself, or backwards; the loops there are, said, where
    /// <paramref name="which"/> isn't one of them.</summary>
    public async Task PlayLoopAsync(string name, string text, string which, bool backwards = false)
    {
        var lines = RouteLines(text);
        var loops = Walk.RouteLoops.Of(lines);
        if (loops.Count == 0) { _say($"{name} is one route, with no loops or parts to choose from. //route {name} plays it."); return; }
        if (Walk.RouteLoops.Find(loops, which) is not { } loop)
        {
            _say($"Which part of {name}? It has {loops.Count}: {Theirs(string.Join("; ", loops.Select(l => l.Title)))}.");
            return;
        }
        var own = string.Join("\n", Walk.RouteLoops.Lines(lines, loop));
        if (backwards) await PlayRouteBackAsync($"{name}, {loop.Short}", own);
        else await PlayRouteAsync($"{name}, {loop.Short}", own);
    }

    /// <summary>`//route resume h2ff` (or stop, pause, skip), with the name of the route playing or paused after its word, as
    /// the word alone; null for anything else. The blind tester's one day heard "No notecard called resume h2ff."</summary>
    string? RouteWordNamed(string arg)
    {
        var at = arg.IndexOf(' ');
        if (at < 0 || arg[..at].ToLowerInvariant() is not ("stop" or "pause" or "resume" or "again" or "skip" or "next")) return null;
        var name = arg[at..].Trim();
        bool Is(string? going) => going != null && going.Contains(name, StringComparison.OrdinalIgnoreCase);
        return Is(_playing) || Is(_routeAt?.Name) || Is(_toStep?.Name) || Is(WalkMode?.LegName) ? arg[..at] : null;
    }

    /// <summary>`//route`'s words for a route backwards: what's left once a first word back, backwards or reverse (or a
    /// last word backwards or reversed) is taken off; null when there's none.</summary>
    static string? Backwards(string arg)
    {
        var words = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return null;
        if (words[0].ToLowerInvariant() is "back" or "backwards" or "backward" or "reverse" or "reversed") return string.Join(" ", words.Skip(1));
        if (words.Length > 1 && words[^1].ToLowerInvariant() is "backwards" or "backward" or "reversed") return string.Join(" ", words[..^1]);
        return null;
    }

    /// <summary>`//route back NAME`: the notecard's route played backwards; with no name, the clipboard's.</summary>
    async Task RouteBackAsync(string name)
    {
        if (name.Length == 0)
        {
            var clip = Clipboard?.Invoke() ?? "";
            if (!RouteLines(clip).Any(IsCommand)) { _say("//route back NOTECARD plays a notecard's route backwards; with no name, the // lines on the clipboard (there are none)."); return; }
            await PlayRouteBackAsync("the clipboard's route", clip);
            return;
        }
        string? loop = null;
        if (await FindNotecardAsync(name, lastPart: true) is not { } card)
        {
            if (await FindLoopAsync(name) is not { } one) { _say($"No notecard called {name}."); return; }
            (card, loop) = (one.Card, one.Loop);
        }
        var r = await _ops.ReadAsync("TesselInventory", "readNotecard", new JsonObject { ["item_id"] = card.Id.ToString() });
        if (PersonOps.Error(r) is { } e) { _say($"Couldn't read {card.Name}: {e}"); return; }
        if (loop != null) await PlayLoopAsync(card.Name, r.Str("text") ?? "", loop, backwards: true);
        else await PlayRouteBackAsync(card.Name, r.Str("text") ?? "");
    }

    /// <summary>A route played backwards, from its end to its start (Walk/RouteReverse.cs): its lines turned round and
    /// played as any route, as "NAME backwards", so resume and skip go on with them; said as it starts, with any jump its
    /// drives take from the side they landed on. One it can't turn round (a ride, a line it doesn't know, a teleport back
    /// to a region the map can't name) says why, with the step. A part of a route in parts goes on backwards with the
    /// part before it when it's done (<paramref name="after"/>: the part it goes on from, said as it starts).</summary>
    public async Task PlayRouteBackAsync(string name, string text, string? after = null)
    {
        var lines = RouteLines(text);
        if (!lines.Any(IsCommand)) { _say(Walk.WaypointCard.Parse(text) != null ? $"{name} is a drive's waypoints, and they only play forward." : $"{name} has no // lines to play."); return; }
        // (turned round as one, a second loop's points would be read in the first's region)
        if (Walk.RouteLoops.Of(lines) is { Count: > 0 } loops && loops.Skip(1).Any(l => lines.Skip(l.From).Take(l.To - l.From).Any(x => Walk.RouteLoops.Starts.IsMatch(x))))
        {
            _say($"{name} has {loops.Count} parts that start in different places, so it can't all be played backwards. One can: //route back {name}, {loops[^1].Short}.");
            return;
        }
        var back = await Walk.RouteReverse.ReverseAsync(lines, RegionNameAsync);
        if (back.Lines is not { } turned)
        {
            WalkNote("route: can't be played backwards, said why");   // (the words, which can name a seat or a person, are the answer's)
            _say($"{name} can't be played backwards: {back.Why}");
            return;
        }
        if (Walk.RouteParts.ComesAfterOf(lines) is { } before) turned.Add(Walk.RouteParts.GoesOn(before, backwards: true));
        int steps = turned.Count(IsCommand);
        WalkNote($"route: played backwards, {steps} steps from {lines.Count(IsCommand)}: {back.Moved} touches done further back along the way, {back.LeftOut} before a teleport left out, "
                 + $"{back.Shortened} walks to a seat's place stopped short, {back.Jumps} jumps taken from their landing side");
        var jumps = back.Jumps switch
        {
            0 => "",
            1 => " Going back, its jump is taken from the side it landed on, so it may not work.",
            var n => $" Going back, its {n} jumps are taken from the side they landed on, so they may not work.",
        };
        var playing = after != null ? $"Finished {after}; going on with {name} backwards" : $"Playing {name} backwards";
        await PlayAsync($"{name} backwards", turned, 0, opening: $"{playing}: {steps} {(steps == 1 ? "step" : "steps")}.{jumps} //route stop stops.");
    }

    /// <summary>The name of the region <paramref name="east"/> and <paramref name="north"/> regions from the one called
    /// <paramref name="region"/> (a route played backwards teleports back to where it left from; a route saved in parts
    /// names where each part starts), from the regions in view or the map; null when it can't say within 8 s.</summary>
    internal async Task<string?> RegionNameAsync(string region, int east, int north)
    {
        if (_ops.Client is not { } c) return null;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var sims = c.Network.Simulators.ToArray();
            ulong from = sims.FirstOrDefault(s => s.Name.Equals(region, StringComparison.OrdinalIgnoreCase))?.Handle ?? 0;
            if (from == 0 && await c.Grid.GetGridRegionAsync(region, GridLayerType.Objects, cts.Token) is { } g) from = g.RegionHandle;
            if (from == 0) return null;
            Utils.LongToUInts(from, out var x, out var y);
            long gx = x + 256L * east, gy = y + 256L * north;
            if (gx < 0 || gy < 0 || gx > uint.MaxValue || gy > uint.MaxValue) return null;
            ulong h = Utils.UIntsToLong((uint)gx, (uint)gy);
            if (sims.FirstOrDefault(s => s.Handle == h)?.Name is { Length: > 0 } seen) return seen;
            if (c.Grid.RegionsByHandleReadOnly.TryGetValue(h, out var known) && known.Name is { Length: > 0 }) return known.Name;
            return await c.Grid.GetGridRegionAsync(h, GridLayerType.Objects, cts.Token) is { } r && r.Name is { Length: > 0 } ? r.Name : null;
        }
        catch (OperationCanceledException) { return null; }
    }

    /// <summary>A notecard's (or any text's) route played: its `//` lines run one at a time, each walk or teleport
    /// finished before the next; other lines are read as notes. Stops where a step didn't get there, said, and
    /// `//route resume` goes on from that step, `//route skip` from the one after (SkipAsync). A part of a route in parts
    /// goes on with the next when it's done (<paramref name="after"/>: the part it goes on from, said as it starts).
    /// A group drive's card of waypoints is played as one (PlayWaypointsAsync); <paramref name="card"/>, the notecard's
    /// item, for its drive's *defaults beside it.</summary>
    public async Task PlayRouteAsync(string name, string text, string? after = null, UUID card = default)
    {
        var lines = RouteLines(text);
        // (a drive HUD's card can have comments, which begin as a command does)
        bool hud = Walk.WaypointCard.Parse(text) is { Hud: true };
        if (hud || !lines.Any(IsCommand))
        {
            if (await PlayWaypointsAsync(name, text, await DefaultsBesideAsync(card))) return;
            _say($"{name} can't be played: it has no // lines, and no points of a way, such as Atelier/120/34/22. A card can be only about a trail, without the way itself.");
            return;
        }
        // riding, a route that's all walks: ridden
        if (after == null && WalkMode?.ReadyToDrive == true && !Walk.RouteOtherWay.Drives(lines) && await RideRouteAsync(name, lines, asked: false)) return;
        int steps = lines.Count(IsCommand);
        var loops = after == null ? Walk.RouteLoops.Of(lines) : [];
        string? whole = loops.Count == 0 ? null : $"Playing {name}: {steps} steps, in {loops.Count} parts. //route stop stops."
            + (_loopsTold.Add(name) ? $" To play one part by itself: //route {name}, {loops[^1].Short}." : "");
        await PlayAsync(name, lines, 0, opening: after == null ? whole
            : $"Finished {after}; going on with {name}: {steps} {(steps == 1 ? "step" : "steps")}. //route stop stops.");
    }

    /// <summary>The cards whose loops have been told of this session.</summary>
    readonly HashSet<string> _loopsTold = new();

    /// <summary>A notecard (or the clipboard) that's a group drive's waypoints (Walk/WaypointCard.cs), told and driven to by
    /// walk mode (Walk/WalkMode.Leg.cs); a point given in its region's own metres is placed by the map first. False when it isn't
    /// such a card.</summary>
    async Task<bool> PlayWaypointsAsync(string name, string text, string? defaults = null)
    {
        string? wearer = _ops.Client is { } me ? _s.Names.DisplayName(me.Self.AgentID) ?? me.Self.Name : null;
        if (WalkMode is not { } walk || Walk.WaypointCard.Parse(text, defaults, wearer) is not { } card) return false;
        var corners = new Dictionary<string, (uint X, uint Y)?>(StringComparer.OrdinalIgnoreCase);
        var regions = card.Points.Where(p => !p.Global).Select(p => p.Region).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (regions.Count > 0)
        {
            if (_ops.Client is not { } c) return false;
            var asked = regions.Select(r => CornerAsync(c, r)).ToList();
            var all = Task.WhenAll(asked);
            if (await Task.WhenAny(all, Task.Delay(2000)) != all) _say("Looking the regions up on the map.");
            var got = await all;
            for (int i = 0; i < regions.Count; i++) corners[regions[i]] = got[i];
        }
        var points = new List<Walk.Waypoint>();
        foreach (var p in card.Points)
            if (p.Global) points.Add(p);
            else if (corners[p.Region] is var (x, y)) points.Add(p with { X = p.X + x, Y = p.Y + y, Global = true });
        var lost = corners.Where(kv => kv.Value == null).Select(kv => kv.Key).ToList();
        if (points.Count < 2) { _say($"The map doesn't have this card's regions: {Theirs(string.Join(", ", lost.Take(3)))}."); return true; }
        string note = (lost.Count == 0 ? "" : $" Left out {(lost.Count == 1 ? "a region" : $"{lost.Count} regions")} the map doesn't have: {Theirs(string.Join(", ", lost.Take(5)))}.")
            + (card.Unread == 0 ? "" : $" {(card.Unread == 1 ? "1 point" : $"{card.Unread} points")} I couldn't read, so left out.");
        _route?.Cancel();
        _routeAt = null;
        walk.LegStart(name, new Walk.WaypointCard
        {
            Points = points, Hud = card.Hud, To = card.To, NextCard = card.NextCard, NearSaid = card.NearSaid, NoAutopilot = card.NoAutopilot, Unread = card.Unread, Unknown = card.Unknown,
        }, note);
        return true;
    }

    /// <summary>The text of the card called *defaults in the same folder as a notecard: what a drive's HUD reads before each of its
    /// legs' cards. Null without one.</summary>
    async Task<string?> DefaultsBesideAsync(UUID card)
    {
        if (card == UUID.Zero || _ops.Client?.Inventory.Store is not { } store || !store.TryGetValue<InventoryItem>(card, out var item) || item == null) return null;
        var beside = store.GetContents(item.ParentUUID).OfType<InventoryItem>()
            .FirstOrDefault(i => i.AssetType == AssetType.Notecard && i.UUID != card && i.Name.Trim().Equals("*defaults", StringComparison.OrdinalIgnoreCase));
        if (beside == null) return null;
        var r = await _ops.ReadAsync("TesselInventory", "readNotecard", new JsonObject { ["item_id"] = beside.UUID.ToString() });
        WalkNote($"route: the card's drive has a *defaults beside it{(PersonOps.Error(r) != null ? ", which couldn't be read" : "")}");
        return r.Str("text");
    }

    /// <summary>A region's corner in the grid's metres, by the map; null when it hasn't said within 10 s, or has none.</summary>
    static async Task<(uint X, uint Y)?> CornerAsync(GridClient c, string region)
    {
        ulong at = c.Network.Simulators.FirstOrDefault(s => s.Name.Equals(region, StringComparison.OrdinalIgnoreCase))?.Handle ?? 0;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            if (at == 0 && await c.Grid.GetGridRegionAsync(region, GridLayerType.Objects, cts.Token) is { } g && region.Equals(g.Name, StringComparison.OrdinalIgnoreCase)) at = g.RegionHandle;
        }
        catch (OperationCanceledException) { }
        if (at == 0) return null;
        Utils.LongToUInts(at, out var x, out var y);
        return (x, y);
    }

    // (drives that meet one after another as one: a route recorder HUD's pages, DriveTrack.JoinMeeting)
    static List<string> RouteLines(string text) => Walk.DriveTrack.JoinMeeting(text.Replace("\r\n", "\n").Split('\n')
        .Select(l => l.Trim()).Where(l => l.Length > 0).ToList());

    Task PlayAsync(string name, List<string> lines, int from, ulong frame = 0, string? opening = null, ulong frameBefore = 0,
        (float Z, int Count)? carry = null, ulong sure = 0) =>
        _played = PlayLinesAsync(name, lines, from, frame, opening, frameBefore, carry, sure);

    /// <param name="frame">The region whose coordinates the line at <paramref name="from"/> is in; 0, hers.</param>
    /// <param name="opening">Said first, instead of that it's playing or resuming.</param>
    /// <param name="frameBefore">The frame the step before <paramref name="from"/> was read in, when a skip moved the
    /// frame on past it (InFrameBefore); 0, none.</param>
    /// <param name="resumed">Resumed: the height the line at <paramref name="from"/> was taken at when it paused, its
    /// line giving none, and how many in a row.</param>
    /// <param name="sure">A frame the first step's line is read in though its region isn't in view (LineFrame): the one its
    /// point was found by as she was taken there, or found near (ToStepAsync); 0, none.</param>
    async Task PlayLinesAsync(string name, List<string> lines, int from, ulong frame, string? opening, ulong frameBefore = 0,
        (float Z, int Count)? resumed = null, ulong sure = 0)
    {
        // a route chosen while another's drive goes on, that can't start from here on her seat: said, and the drive left
        // going, where it used to be stopped first (the blind tester picked the next piece 2527 m into a 3956 m drive: the drive stopped, the new one refused, her place in the first lost)
        if (from == 0 && frame == 0 && WalkMode?.DrivingWords is { } driving && _route is { IsCancellationRequested: false }
            && StartsElsewhere(lines) is var (first0, written0, _, region0, _)
            && !(Walk.RouteReverse.StartsLine.IsMatch(written0) && _s.VisibleRegions().Any(w => w.Name.Equals(region0, StringComparison.OrdinalIgnoreCase)))
            && await RidingStartAsync(lines, first0, region0) == 0)
        {
            WalkNote($"route: {name} chosen while {driving}: it starts in {region0}, not on her way, so not played; the drive goes on");
            Heard($"{name} starts in {region0}, and a teleport there would take you off {WalkMode?.Me()?.SeatName ?? "what you're riding"}, so I haven't played it. Still {driving}.");
            return;
        }
        WalkMode?.LegEnd();   // (one thing played at a time)
        _route?.Cancel();
        var stop = _route = new CancellationTokenSource();
        _routeAt = _routeWas = null;   // (playing, nothing's paused)
        if (from == 0) _reachedIn = 0;
        _routeOnFoot = name.Contains(" on foot", StringComparison.OrdinalIgnoreCase);
        int steps = lines.Count(IsCommand);
        int step = lines.Take(from).Count(IsCommand);
        _playing = $"the route {name}";
        _byItself.Value = true;   // (this play's own flow only)
        // (resumed at its end, a part stopped before the next began: the next says itself)
        if (opening != null || from < lines.Count)
            Heard(opening ?? (from == 0 ? $"Playing {name}: {steps} {(steps == 1 ? "step" : "steps")}. //route stop stops." : $"Resuming {name} at step {step + 1} of {steps}."));
        // a point whose line gives no height, after a point given one that she ended half a metre or more under or
        // over: taken at that point's height, not hers, for up to three such points in a row. The recorder writes a
        // height only where it changes by over a metre, so a point without one is within a metre of the point
        // before; her own height there was 1.1 m under it, part way up stairs the region stopped her on, and the
        // club floor the route's last three points were on (by its heights) fell outside the floor looked for
        // under her height: they were walked 8 m down on the ground under it (her club route). Kept
        // where it pauses for a resume: resumed at her own height, a step paused short of the club's floor on its
        // stairs would have been looked for on the ground too
        float? carry = resumed?.Z;
        int carried = resumed?.Count ?? 0;
        (float, int)? Carried() => carry is { } cz ? (cz, carried) : null;
        // stopped (by //route stop, walking by hand, //kill) or by //route skip, which says what comes next itself
        void Stopped(int i, ulong at, string said)
        {
            _routeAt = (name, lines, i, at, Carried());
            if (!_skipping) _say(BanStoppedWords() + said);   // (a walk stopped for a ban line: why, first)
        }
        ulong before = frameBefore;   // (the frame the step before was read in)
        try
        {
            // played from the top in another region than the one it starts in: its first lines are in that one's metres
            if (frame == 0 && from == 0 && await ToStartAsync(lines) is { } start)
            {
                if (start == 0) { _routeAt = (name, lines, 0, 0, null); return; }   // (the teleport said why; resume tries again)
                frame = start;
            }
            if (frame == 0) frame = Here();
            // resumed (or skipped to) where she's already at a later point of the walks ahead: on from there
            if (from > 0 && AlreadyAt(lines, from, frame) is { } past)
            {
                int at = lines.Take(past.Line + 1).Count(IsCommand);
                WalkNote($"route: at line {past.Line + 1}'s point already, so on from line {past.Line + 2}");
                Heard($"You're at step {at}'s point already: going on from there.");
                (from, frame, before, step) = (past.Line + 1, Here(), past.Frame, at);
                (carry, carried) = (null, 0);
            }
            bool played = false;   // (a step of this play's begun)
            float? landed = null;
            bool oldEdges = OldEdgePoints(lines);
            var way = Walk.RouteWay.Of(lines);
            for (int i = from; i < lines.Count; i++)
            {
                if (stop.IsCancellationRequested) { Stopped(i, frame, $"Route stopped before step {step + 1} of {steps}. //route resume goes on; //route skip goes on without it."); return; }
                var line = lines[i];
                if (!IsCommand(line))
                {
                    if (!Walk.RouteParts.Marker(lines, i)) Heard($"Note: {Theirs(Walk.RouteLoops.Words(line))}", theirs: true);
                    // a later loop's own start: its points are in that region's metres. Until lately the line was only read out,
                    // and the blind tester's two-loop trail stalled at the second loop's first point, looked for in the first's region
                    if (Walk.RouteLoops.Starts.Match(line) is { Success: true } starts && lines.Take(i).Any(IsCommand))
                    {
                        if (!await ToLoopAsync(starts)) { _routeAt = (name, lines, i, frame, null); return; }
                        (frame, before, carry, carried, landed) = (Here(), 0, null, 0, null);
                    }
                    continue;
                }
                // seated already where the route walks to a seat and sits on it before a drive (she sat on her vehicle
                // herself, maybe not where it was): straight on to the drive, which starts from the nearest of its track.
                // A stand on the way too, in the steps it's played or resumed from, on something she drives: a recording
                // that took back its first sit, then stood and sat again, began with a walk and a stand, and played on her
                // own bike stood her up. Not on a seat that isn't driven (a couch the route begins on), nor
                // after a step has been played or the route's first drive (the stand after a drive, before a walk to
                // another vehicle). Touches of the vehicle it was recorded on too, which may not be here (her horses are each called
                // something else)
                string seated = "";
                bool first = !played;
                played = true;
                if (LineVerb(line) is "go" or "sit" or "stand" && _ops.Client?.Self.SittingOn is not (null or 0)
                    && DriveAhead(lines, i, stands: first && WalkMode?.ReadyToDrive == true && !lines.Take(i).Any(l => IsCommand(l) && LineVerb(l) == "drive"), things: first && WalkMode?.ReadyToDrive == true) is int d)
                {
                    WalkNote($"route: seated already, so on from line {i + 1} to the drive at line {d + 1}");
                    step = lines.Take(d).Count(IsCommand);
                    (i, line, seated) = (d, lines[d], ", as you're seated already");
                }
                if (way?.TurnsBack(i) is { } backTo)
                {
                    int left = lines.Skip(i).Take(backTo - i + 1).Count(IsCommand);
                    WalkNote($"route: lines {i + 1} to {backTo + 1} only turn back over a border and forward again: left out");
                    Heard($"{(left == 2 ? $"Steps {step + 1} and {step + 2}" : $"Steps {step + 1} to {step + left}")} only go back over the border and forward again: left out.");
                    (i, step) = (backTo, step + left);
                    continue;
                }
                step++;
                var verb = line.TrimStart()[2..].TrimStart();
                if (verb.StartsWith("route", StringComparison.OrdinalIgnoreCase) || verb.StartsWith("record", StringComparison.OrdinalIgnoreCase)) continue;
                _playing = $"the route {name}, at step {step} of {steps}";
                // a drive resumed goes on from where it got to along its track
                bool drive = LineVerb(line) == "drive";
                float? driveFrom = drive && i == from && _driveAt is { } da && da.Lines == lines && da.Index == i ? da.Along : null;
                // a wait says so where it starts, or a listener takes the quiet for a stall; a run of //pause lines (a
                // long wait, ten minutes a line) is said once as its total, and a wait under a second isn't said
                bool waitGoingOn = PauseOf(line) != null && i > from && PauseOf(lines[i - 1]) != null;
                // (her keys at the wheel are in it, so not lost behind a note; nor waited for, as the drive's own warnings follow)
                if (drive) Heard(DriveStepWords(line, step, steps, driveFrom != null, seated), holds: false);
                else if (!waitGoingOn)
                {
                    double wait = lines.Skip(i).Select(PauseOf).TakeWhile(s => s != null).Sum(s => s!.Value);
                    if (wait >= 1) _say($"Step {step} of {steps}: waiting {Walk.RouteRecorder.WaitWords((int)Math.Round(wait))}.");
                    else if (step % 10 == 0 || step == steps) _say($"Step {step} of {steps}.");
                    else Going($"Step {step} of {steps}.");
                }
                _pointEnd = null;
                ulong at = frame, began = Here();
                if (!drive && before != 0 && before != at && InFrameBefore(line, at, before))
                {
                    WalkNote($"route: line {i + 1} ({line.Trim()}) read in the frame of the step before, as its point is outside the region it's in and inside it from there");
                    at = before;
                }
                else if (!drive && oldEdges && before != 0 && before != at && NearerInFrameBefore(line, at, before))
                {
                    WalkNote($"route: line {i + 1} ({line.Trim()}) read in the frame of the step before, as the route was recorded through 0.1.0.1527 and its point is far off here and a few metres off there");
                    at = before;
                }
                if (_route == stop) KeepPlaying((name, lines, i, at, Carried()));   // (closed now, it's paused here)
                bool gentle = !drive && way?.Gentle(i) == true;
                bool flowing = !drive && FlowsOn(lines, i, gentle);
                _flowOn = flowing ? way?.FlowWithin(i) ?? Walk.RouteWay.FlowMost : 0;
                _flowLevel = flowing && gentle;
                _walkedFrom = drive ? null : way?.From(i);
                _crossLater = !drive && CrossesLater(lines, i);
                bool given = false, point = !drive && WalkToPoint(line, out given);
                _routeZ = point && !given ? carry : null;
                bool carriedHere = _routeZ != null;
                _routeLanded = carriedHere && landed != null;
                if (_routeZ is { } rz)
                    WalkNote(string.Create(CultureInfo.InvariantCulture, $"route: line {i + 1} ({line.Trim()}) gives no height: taken at {rz:0.00}, the height of the point before, which she ended off by half a metre or more"));
                bool ok;
                // (the last thing the step said, for a pause to say with it: said on its own just before, it's cut off by the
                // pause's line, or left out where a note's being heard. Four times one day the blind tester heard only "Route paused")
                (string Text, long At)? lastSaid = null;
                var overheard = _overhear.Value;
                _overhear.Value = t => { lastSaid = (t, Environment.TickCount64); overheard?.Invoke(t); };
                // (the first step of a play from the top, the last that moves: played where it finishes, it's said so)
                bool fresh = drive && first && from == 0 && driveFrom == null && Walk.RouteParts.GoesOnFrom(lines) == null
                    && !lines.Skip(i + 1).Any(l => IsCommand(l) && Moves(l));
                try { ok = drive ? await DriveAsync(Split(line.TrimStart()[2..].TrimStart('/')).Skip(1).ToList(), at, driveFrom, fresh) : await RunAsync(line, LineFrame(at, sure)); }
                finally { (_flowOn, _flowLevel, _crossLater) = (0, false, false); (_routeZ, _walkedFrom) = (null, null); _overhear.Value = overheard; sure = 0; }
                string reason = !ok && lastSaid is { } ls && Environment.TickCount64 - ls.At < 2500 ? ls.Text.TrimEnd() + " " : "";
                if (reason.Length > 0 && !".!?".Contains(reason[^2])) reason = reason.TrimEnd() + ". ";
                // a wait lasts till the notes before it have been read: they're what it was written for
                if (ok && PauseOf(line) != null && (i + 1 >= lines.Count || PauseOf(lines[i + 1]) == null))
                    while (!stop.IsCancellationRequested && HeardOutLeft?.Invoke() > 0) await Task.Delay(200);
                // (what ended a drive: the route says it, with how to go on from where it got to)
                string why = drive && _driveEnd?.Why is { } w ? " " + w : "";
                // (one that couldn't start, too far from the track, keeps where the last got to: resumed from a lap's pass
                // further on, it went on from the first lap)
                if (drive && _driveEnd is { } de) _driveAt = de.Finished ? null : (lines, i, de.Along);
                if (drive && _driveAtEnd is { } back && !stop.IsCancellationRequested)
                {
                    WalkNote($"route: played where it finishes, {back:0} m along its drive: not driven");
                    _say(AtEndWords(name, back));
                    return;
                }
                if (stop.IsCancellationRequested)
                {
                    Stopped(i, at, drive ? $"Route stopped at step {step} of {steps}.{why} //route resume drives on from where you are; //route skip goes on without it."
                        : $"Route stopped at step {step} of {steps}. //route resume does it again; //route skip goes on without it.");
                    return;
                }
                // (a step to a point that the walk called done well off it: as one that didn't get there)
                var missed = ok ? await PointMissedAsync() : null;
                // a point that couldn't be reached where she's at a later one already (gone on past it): on from there
                if ((!ok || missed != null) && !drive && AlreadyAt(lines, i, at) is { } gone)
                {
                    int there = lines.Take(gone.Line + 1).Count(IsCommand);
                    WalkNote($"route: line {i + 1}'s point not reached, at line {gone.Line + 1}'s already, so on from line {gone.Line + 2}");
                    Heard($"Step {step}'s point couldn't be reached, but you're at step {there}'s already: going on from there.");
                    (i, frame, before, step) = (gone.Line, Here(), gone.Frame, there);
                    carry = null;
                    continue;
                }
                if (!ok || missed != null)
                {
                    _routeAt = (name, lines, i, at, Carried());
                    // (nothing to ride: the rest can be walked)
                    bool afoot = _ops.Client?.Self.SittingOn is null or 0 && LineVerb(line) != "go" && DriveAhead(lines, i, stands: true, things: true) != null;
                    string walk = afoot ? " To walk it instead, //route on foot." : "";
                    Heard(drive ? $"{reason}Route paused at step {step} of {steps}.{why} //route resume drives on from where you are; //route skip goes on without it; //route stop ends it.{walk}"
                        : $"{reason}Route paused at step {step} of {steps}{(missed != null ? $": {missed}" : "")}. //route resume tries it again; //route skip goes on without it; //route stop ends it.{walk}");
                    return;
                }
                if (point) _reachedIn = Here();
                // the next line is in the coordinates of the region this step left her in, as Radegast reads it in the
                // one she's in (a wait while seated on a ride counts, carried across a border)
                // (sitting or standing where she is takes her nowhere: a route begun from the region next door, on the horse she was
                // on already, had its drive read in that region's metres after it, 66 m off)
                before = at;
                if (Moves(line) && !(LineVerb(line) is "sit" or "stand" or "unsit" && Here() == began) || Here() != began) frame = Here();
                // (the height a point after this one without its own is taken at: above; a wait or a touch keeps it)
                if (point || Moves(line))
                {
                    bool off = (given || carriedHere) && _pointEnd is { At: { } end } pe && Math.Abs(end.Z - pe.Point.Z) >= 0.5f;
                    carried = given ? 0 : carried + (carriedHere ? 1 : 0);
                    carry = off && carried < 3 ? _pointEnd!.Value.Point.Z : null;
                }
                // (a drive held up over its end: the next point, once she's stood up, is at the height it would have come down to)
                if (drive) landed = _driveEnd?.HeldOver;
                else if (landed != null && LineVerb(line) is "stand" or "unsit") (carry, carried) = (landed, 0);
                else landed = null;
                if (!flowing) await Task.Delay(300);
            }
            _routeAt = null;
            if (Walk.RouteParts.GoesOnFrom(lines) is { } on) { await GoOnAsync(name, lines, frame, on, stop); return; }
            _say($"Route finished: {name}.");
        }
        finally { if (_route == stop) { _route = null; _playing = null; KeepPlaying(null); } }
    }

    /// <summary>A part of a route saved in parts finished (Walk/RouteParts.cs): the next played on, as `//route NAME`
    /// plays it, its "Starts in" line naming where this one ended; backwards, the part before played backwards. Said as
    /// it goes on; the notecard missing or unreadable, said with how to go on by hand. Stopped meanwhile, it's paused at
    /// this part's end, and `//route resume` goes on.</summary>
    async Task GoOnAsync(string name, List<string> lines, ulong frame, (string Card, bool Back, bool OnFoot) on, CancellationTokenSource stop)
    {
        var next = on.Back ? $"{on.Card} backwards" : on.Card;
        var card = await FindNotecardAsync(on.Card, contains: false, exact: true);
        var r = card is { } c ? await _ops.ReadAsync("TesselInventory", "readNotecard", new JsonObject { ["item_id"] = c.Id.ToString() }) : null;
        if (stop.IsCancellationRequested)
        {
            _routeAt = (name, lines, lines.Count, frame, null);
            if (!_skipping) _say($"Route stopped: {name} finished, and {next} wasn't begun. //route resume goes on with it.");
            return;
        }
        string? why = r == null ? "there's no notecard called that" : PersonOps.Error(r) is { } e ? $"it couldn't be read: {e}" : null;
        if (why != null)
        {
            WalkNote($"route: {name} goes on in {on.Card}, which {(r == null ? "isn't in the inventory" : "couldn't be read")}");
            _say($"Route finished: {name}. It goes on in {on.Card}, but {why}.");
            return;
        }
        WalkNote($"route: {name} finished, going on in {on.Card}{(on.Back ? " backwards" : "")}");
        var text = r!.Str("text") ?? "";
        if (on.Back) await PlayRouteBackAsync(on.Card, text, after: name);
        else if (on.OnFoot) await PlayOnFootAsync(on.Card, RouteLines(text), after: name);
        else await PlayRouteAsync(on.Card, text, after: name);
    }

    /// <summary>`//route skip`: the route goes on without the step it's paused or stopped at, from where she is; playing,
    /// without the step it's on (a walk stopped, a wait cut short, a teleport under way left out once it's over). Said
    /// with the step it goes on with and what leaving this one out means: a wait goes whole (a long one is several
    /// lines); a teleport elsewhere takes the steps there with it, up to the route's next teleport, unless she's there
    /// already (with no teleport after them, nothing's left out, and it says how to go on from there); sitting down,
    /// standing, takes the ride after it and standing up; a walk across a border leaves the next line in the coordinates
    /// of the region it went into.</summary>
    long _skipAsked;
    /// <summary>A drive with more than this left (m) is left out only when asked twice.</summary>
    const float SkipAsks = 200f;
    async Task SkipAsync()
    {
        // a resume or skip teleporting to its step, no route playing: that step is left out once she's there, as a playing
        // route's. Until Neon's audit, a skip here of a paused route sent a second teleport after the first, and
        // of one put away said no route and let the resume play the step anyway
        if (_route == null && _toStep is { } toStep)
        {
            _say($"On the way to step {toStep.Step} of {toStep.Name} by teleport. Once you're there, //route skip leaves it out; //route stop ends it instead.");
            return;
        }
        bool wasPlaying = _route != null;
        if (_route is { } playing)
        {
            // a drive at one of its stops on the way: only the wait goes, and it drives on (on her sky track's drive, most
            // stops were where she waited for another person, recorded behind him)
            if (_driving && WalkMode?.SkipRouteWait() == true) { _say("Skipped the wait; driving on."); return; }
            if (_driving && WalkMode?.RouteWaitJustOver == true) { _say("The wait's over: it's driving on already."); return; }
            // (typed for a wait that had just run out, it left out a whole flight and stood her up 60 m in the air)
            long now = Environment.TickCount64;
            if (_driving && now - _skipAsked > 15_000 && WalkMode?.RouteLeft is > SkipAsks and var left)
            {
                _skipAsked = now;
                _say($"It's driving now, and that would leave out the rest of the drive, {Walk.DriveTrack.LengthWords(left)}. To do it, type //route skip again.");
                return;
            }
            _skipAsked = 0;
            _skipping = true;
            try { playing.Cancel(); StopWalking(); await _played; }
            finally { _skipping = false; }
        }
        if (_routeAt is not { } paused) { _say("No route playing or paused, so no step to skip."); return; }
        // paused or stopped at a drive, more than 200 m of it left out only when asked twice, as while it plays (not again
        // for one that was playing: that asked already). Her skip after a //route stop threw away the last 340 m of her
        // trail, which //route resume would have driven on from where she was
        int next0 = paused.Next;
        while (next0 < paused.Lines.Count && !IsCommand(paused.Lines[next0])) next0++;
        if (!wasPlaying && next0 < paused.Lines.Count && DriveSkipped(paused.Lines, next0) is { } driveOut && driveOut.Out > SkipAsks
            && Environment.TickCount64 - _skipAsked > 15_000)
        {
            _skipAsked = Environment.TickCount64;
            int driveStep = paused.Lines.Take(next0 + 1).Count(IsCommand), allSteps = paused.Lines.Count(IsCommand);
            _say(driveOut.Partway
                ? $"That would leave out the rest of the drive at step {driveStep} of {allSteps}, {Walk.DriveTrack.LengthWords(driveOut.Out)} of its {Walk.DriveTrack.LengthWords(driveOut.Length)}. "
                  + "//route resume drives on from where you are; to leave it out, type //route skip again."
                : $"That would leave out step {driveStep} of {allSteps}, a drive of {Walk.DriveTrack.LengthWords(driveOut.Length)}. //route resume drives it; to leave it out, type //route skip again.");
            return;
        }
        _skipAsked = 0;
        int asked = ++_routeAsked;
        var (name, lines, i, frame, _) = paused;
        // (stopped between steps: the notes before the next are read, as resuming would)
        for (; i < lines.Count && !IsCommand(lines[i]); i++)
        {
            if (!Walk.RouteParts.Marker(lines, i)) Heard($"Note: {Theirs(Walk.RouteLoops.Words(lines[i]))}", theirs: true);
            // (a loop's start left out, its teleport refused maybe: its points are in the region she's gone to it in)
            if (Walk.RouteLoops.Starts.IsMatch(lines[i]) && lines.Take(i).Any(IsCommand)) frame = Here();
        }
        if (i >= lines.Count)
        {
            // (a part of a route in parts: on with the next)
            if (Walk.RouteParts.GoesOnFrom(lines) != null) { await PlayAsync(name, lines, lines.Count, frame); return; }
            _routeAt = null;
            _say($"Route finished: {name}.");
            return;
        }
        var line = lines[i];
        var words = Split(line.TrimStart()[2..].TrimStart('/'));
        var rest = words.Skip(1).ToList();
        var sim = _ops.Client?.Network.CurrentSim;
        int steps = lines.Count(IsCommand), first = lines.Take(i + 1).Count(IsCommand), next = i + 1;
        string what = "", after = "";
        ulong frameBefore = 0;
        bool moved = Moves(line);   // (the next step starts from where she is, not where this one would have left her)
        bool partway = false;       // (a drive left partway)
        switch (LineVerb(line))
        {
            case "pause":
                while (next < lines.Count && PauseOf(lines[next]) != null) next++;
                break;
            case "tp" when rest.Count > 0 && lines.Skip(next).Any(IsCommand):
                var region = await TeleportRegionAsync(string.Join(" ", rest));
                if (region == null) { what = ", a teleport"; after = $": the steps after it were written for where it goes, and you're still in {sim?.Name}"; break; }
                what = $", the teleport to {region}";
                if (sim != null && sim.Name.Equals(region, StringComparison.OrdinalIgnoreCase)) { after = ": you're there already"; frame = sim.Handle; break; }
                // not there: what the route does there can't be done from here
                int to = next;
                while (to < lines.Count && LineVerb(lines[to]) != "tp") to++;
                if (to >= lines.Count)
                {
                    _say($"Step {first} of {steps} is the teleport to {region}, and the rest of the route is there; you're in {sim?.Name}. "
                         + $"//route resume tries the teleport again; once you're in {region} another way, //route skip goes on with step {first + 1}.");
                    return;
                }
                if (lines.Skip(next).Take(to - next).Any(IsCommand)) what += " and the steps there";
                next = to;
                after = $": you're in {sim?.Name}";
                moved = false;
                break;
            case "go" when rest.FirstOrDefault()?.Equals("tp", StringComparison.OrdinalIgnoreCase) == true:
                what = ", a teleport within the region";
                break;
            case "drive":
                what = ", the drive";
                // left partway, how much went: her skip at a stuck spot of her sky track's drive left out its last 15.8 of
                // 51.5 km, said only as "Skipped step 2 of 2, the drive." and "Route finished: sor."
                if (DriveSkipped(lines, i) is { Partway: true } drove)
                {
                    what = $", the rest of the drive, {Walk.DriveTrack.LengthWords(drove.Out)} of its {Walk.DriveTrack.LengthWords(drove.Length)}";
                    partway = true;
                }
                break;
            case "go" when GoPoint(rest) is { } p && sim != null:
                // a walk across a border: the lines after it are in the coordinates of the region it went into
                var g = InFrame(p, frame, 0);
                var into = _s.VisibleRegions().FirstOrDefault(w =>
                {
                    Utils.LongToUInts(w.Handle, out var wx, out var wy);
                    return g.X >= wx && g.X < wx + w.SizeX && g.Y >= wy && g.Y < wy + w.SizeY;
                });
                if (into == null || into.Handle == frame) break;
                // (a route recorded through 0.1.0.1527 may have kept that point just past the border in the region left,
                // its next line then in that region's frame: the first line played reads it there when that fits, as
                // a line after a step does. Without it, her skip at a border sent her 256 m on)
                frameBefore = frame;
                frame = into.Handle;
                if (into.Handle != sim.Handle) { what = $", the walk across into {into.Name}"; after = $": you're still in {sim.Name}"; }
                break;
            case "sit":
                var seat = string.Join(" ", rest);
                what = seat.Equals("ground", StringComparison.OrdinalIgnoreCase) ? ", sitting on the ground" : $", sitting on {seat}";
                if (_ops.Client?.Self.SittingOn is not 0) break;   // (seated already: what follows goes on as written)
                // standing: a ride after it (waits and notes before standing up) and the standing up go with it
                int up = next;
                while (up < lines.Count && (!IsCommand(lines[up]) || PauseOf(lines[up]) != null)) up++;
                if (up >= lines.Count || LineVerb(lines[up]) is not ("stand" or "unsit")) break;
                what += lines.Skip(next).Take(up - next).Any(l => PauseOf(l) != null) ? " and the ride after it" : " and standing up";
                next = up + 1;
                break;
        }
        int last = lines.Take(next).Count(IsCommand);
        var which = first == last ? $"step {first} of {steps}" : last == first + 1 ? $"steps {first} and {last} of {steps}" : $"steps {first} to {last} of {steps}";
        var said = (LineVerb(line) == "pause" ? $"Skipped the wait at {which}." : $"Skipped {which}{what}{after}.")
                   + (lines.Skip(next).Any(IsCommand) ? $" Going on with step {last + 1}{(moved ? " from where you are" : "")}." : "");
        WalkNote($"route: skipped {which} ({line}), on from line {next + 1} of {lines.Count}");
        // (the rest of a drive that was the last step: not "Route finished", which said she'd got to its end)
        if (partway && !lines.Skip(next).Any(IsCommand) && Walk.RouteParts.GoesOnFrom(lines) == null)
        {
            _routeAt = null;
            _say(said + $" That was its last step, so {name} ends here.");
            return;
        }
        // (the lines after it without a height taken at the skipped point's, as after it walked, not hers: on her walk of a
        // motorbike's sky track, a skip from 3 m under a point had the next taken at her height, the model had nothing there,
        // and the teleport for no way dropped her 57 m to the turn below)
        // (a walk's point, not a teleport's, whose numbers PointHeight doesn't read; past a move of another kind, none)
        (float Z, int Count)? carry = next == i + 1 && WalkToPoint(line, out bool skippedLevel) && skippedLevel && PointHeight(line) is { } skippedZ ? (skippedZ, 0)
            : Moves(line) && !WalkToPoint(line, out _) ? null : paused.Carry;
        // (logged in elsewhere since, or teleported away: to the next step's point first, Commands.RouteKept.cs. Stopped, skipped
        // again or another played while it teleports, that's what goes: until Neon's audit, 2026-12-31, the skip played on over it)
        if (await ToStepAsync(name, lines, next, frame, frameBefore, carry?.Z, asked) is not { } sure)
        {
            if (_routeAsked == asked) _routeAt = (name, lines, next, frame, carry);
            return;
        }
        if (_routeAsked != asked) return;
        await PlayAsync(name, lines, next, frame, said, frameBefore, carry, sure);
    }

    ulong Here() => _ops.Client?.Network.CurrentSim?.Handle ?? 0;

    /// <summary>What //route skip leaves out of the drive at line <paramref name="i"/> (m): the rest of it where a play left
    /// it partway (_driveAt; Partway with over 10 m of it left), else all of it; and its length. Null for a line that
    /// isn't a drive.</summary>
    (double Out, double Length, bool Partway)? DriveSkipped(List<string> lines, int i)
    {
        if (LineVerb(lines[i]) != "drive" || Walk.DriveTrack.Parse(Split(lines[i].TrimStart()[2..].TrimStart('/')).Skip(1), 0)?.Played(out _) is not { } track) return null;
        double? along = _driveAt is { } da && da.Lines == lines && da.Index == i && da.Along > 1 ? da.Along : null;
        double left = along is { } a ? Math.Max(0, track.Length - a) : track.Length;
        return (left, track.Length, along != null && left > 10);
    }

    /// <summary>A `//go xyz` line written in the frame of the step before's region rather than the one that step left her
    /// in: read in <paramref name="at"/> its point is outside that region, read in <paramref name="before"/> inside it.
    /// Routes recorded through 0.1.0.1527 kept a point past a border she'd just walked over (still in the region left,
    /// for a moment), so the recorder's frame stayed there while playing it moved on: the line after was read 256 m off
    /// (her route of one day, step 11). A route written right never meets this: there the frame before is the same,
    /// or puts the point outside too.</summary>
    bool InFrameBefore(string line, ulong at, ulong before)
    {
        if (LineVerb(line) != "go" || GoPoint(Split(line.TrimStart()[2..].TrimStart('/')).Skip(1).ToList()) is not { } p) return false;
        var w = _s.VisibleRegions().FirstOrDefault(r => r.Handle == at);
        float sx = w?.SizeX ?? 256, sy = w?.SizeY ?? 256;
        bool Inside(Vector3 v) => v.X >= 0 && v.X < sx && v.Y >= 0 && v.Y < sy;
        return !Inside(p) && Inside(InFrame(p, before, at));
    }

    /// <summary>A `//go xyz` line the older recorder wrote in the frame of the region she'd just left while she walked
    /// along its edge, whose point read in <paramref name="at"/> falls inside it but at its far side: read there over
    /// 128 m off, read in <paramref name="before"/> within 10 m of her. Her route to another tester's, recorded on 1527,
    /// crossed into Region 18 and recorded three more points either side of Region 21's edge in Region 21's metres; the
    /// first, 0.8 m inside Region 21, read in Region 18 was 254 m across it, "no way", and the next two after a skip sent
    /// her walking 255 m (twice). Only for a route OldEdgePoints says that recorder wrote: today's writes the
    /// same text where she walks straight across a whole region after a border (its edge point at 255.5, the next
    /// region's first at 256.5), and nothing else here tells the two apart (a reviewer's read; asking the
    /// plan was tried first, but right after a crossing the model has little of the region and says "no way" to
    /// good points too).</summary>
    bool NearerInFrameBefore(string line, ulong at, ulong before)
    {
        if (LineVerb(line) != "go" || GoPoint(Split(line.TrimStart()[2..].TrimStart('/')).Skip(1).ToList()) is not { } p) return false;
        if (_ops.Me() is not { } me || Here() is not (> 0 and var here)) return false;
        static float Flat(Vector3 a, Vector3 b) => new System.Numerics.Vector2(a.X - b.X, a.Y - b.Y).Length();
        return Flat(InFrame(p, at, here), me.Pos) > 128 && Flat(InFrame(p, before, here), me.Pos) <= 10;
    }

    /// <summary>Two walks' points running (notes between them aside) past the same edge of the frame they're written in:
    /// only the recorder through 0.1.0.1527 wrote that (its frame stayed on the region left while she walked along its
    /// edge; her route to another tester's has five such pairs). Today's never does: after the first point past an edge, the
    /// next is in the new region's metres, and its own edge point is kept 255 m before the next crossing's. (RouteReverse
    /// reads such a route as the player does.)</summary>
    internal static bool OldEdgePoints(IReadOnlyList<string> lines)
    {
        Vector3? prev = null;
        foreach (var l in lines)
        {
            if (!IsCommand(l)) continue;
            if (LineVerb(l) != "go" || GoPoint(Split(l.TrimStart()[2..].TrimStart('/')).Skip(1).ToList()) is not { } p) { prev = null; continue; }
            if (prev is { } q && PastSameEdge(q, p)) return true;
            prev = p;
        }
        return false;
    }

    /// <summary>A route whose first step is read in a region its "Starts in" line names, not hers (ToStartAsync): its first
    /// command's line, that line, its match, the region, and hers; null otherwise.</summary>
    (int First, string Written, System.Text.RegularExpressions.Match M, string Region, Simulator Sim)? StartsElsewhere(List<string> lines)
    {
        int first = lines.FindIndex(IsCommand);
        if (first < 0 || LineVerb(lines[first]) == "tp" || _ops.Client?.Network.CurrentSim is not { } sim) return null;
        var written = lines.Take(first).FirstOrDefault(l => Walk.RouteLoops.Starts.IsMatch(l));
        if (written == null) return null;
        var m = Walk.RouteLoops.Starts.Match(written);
        var region = m.Groups[1].Value;
        return sim.Name.Equals(region, StringComparison.OrdinalIgnoreCase) ? null : (first, written, m, region, sim);
    }

    /// <summary>Riding with a drive to come in a route that starts in another region (ToStartAsync): the start region's corner
    /// when the drive passes where she is (it's driven from here), else 0 (it can't start: a teleport would stand her up off
    /// her seat); null when she isn't riding or no drive comes.</summary>
    async Task<ulong?> RidingStartAsync(List<string> lines, int first, string region)
    {
        if (WalkMode is not { ReadyToDrive: true } riding || DriveAhead(lines, first, stands: true, things: true) is not { } d || _ops.Client is not { } c) return null;
        if (await CornerAsync(c, region) is var (cx, cy))
        {
            var corner = Utils.UIntsToLong(cx, cy);
            bool plain = !lines.Take(d).Any(l => IsCommand(l) && LineVerb(l) == "go");
            if (plain && Walk.DriveTrack.Parse(Split(lines[d].TrimStart()[2..].TrimStart('/')).Skip(1), corner) is { } way && riding.OffTrack(way) < 25)
                return corner;
        }
        return 0;
    }

    /// <summary>Both points past the same edge of a 256 m region's square they're read in.</summary>
    static bool PastSameEdge(Vector3 q, Vector3 p) => q.X >= 256 && p.X >= 256 || q.X < 0 && p.X < 0 || q.Y >= 256 && p.Y >= 256 || q.Y < 0 && p.Y < 0;

    /// <summary>A route played from its first line while she's in another region than the one its "Starts in" line names
    /// (RouteRecorder writes it first, RouteReverse too): its lines are in that region's metres, and read in hers they
    /// teleported her round the wrong region (her route from home started again in Region 14). That region in
    /// view: its frame, the walk to the first point going over. Further: a teleport to the start first, said; 0 when it
    /// didn't work (said). Null where there's nothing to do: no such line (a hand-written route), she's there, or the
    /// route's first step is a teleport to a region anyway.</summary>
    async Task<ulong?> ToStartAsync(List<string> lines)
    {
        if (StartsElsewhere(lines) is not var (first, written, m, region, sim)) return null;
        // (by hand: whoever wrote it needn't have walked over from here, and the maker of the first such cards was bounced back)
        if (Walk.RouteReverse.StartsLine.IsMatch(written) && _s.VisibleRegions().FirstOrDefault(w => w.Name.Equals(region, StringComparison.OrdinalIgnoreCase)) is { } near)
        {
            WalkNote($"route: starts in {region}, beside {sim.Name}: its first line read there");
            return near.Handle;
        }
        var place = StartPlace(m);
        // riding, with a drive to come: a teleport would stand her up off it. From where she is, if the drive passes there
        if (await RidingStartAsync(lines, first, region) is { } corner)
        {
            if (corner != 0)
            {
                WalkNote($"route: starts in {region}, she's in {sim.Name} on its drive's way: from here");
                return corner;
            }
            WalkNote($"route: starts in {region}, she's riding in {sim.Name}, not on its way: not teleported off it");
            Heard($"This route starts in {region}, and you're riding in {sim.Name}. A teleport would take you off {WalkMode?.Me()?.SeatName ?? "what you're riding"}, so I haven't done it. Ride there first, or stand up, and //route resume.");
            return 0;
        }
        WalkNote($"route: starts in {region}, and she's in {sim.Name}: teleporting to its start");
        Heard($"It starts in {region}, and you're in {sim.Name}.");
        if (!await GoToAsync(place, "the route's start", heard: true)) { Heard("Route paused before step 1. //route resume tries the teleport again."); return 0; }
        return Here();
    }

    static Place StartPlace(System.Text.RegularExpressions.Match starts)
    {
        double N(int g, double or) => starts.Groups[g].Success ? double.Parse(starts.Groups[g].Value, CultureInfo.InvariantCulture) : or;
        return new Place(starts.Groups[1].Value, N(2, 128), N(3, 128), N(4, 30));
    }

    /// <summary>To where a card's next loop starts, by teleport, when that's another region than hers; false when it didn't work (said).</summary>
    async Task<bool> ToLoopAsync(System.Text.RegularExpressions.Match starts)
    {
        var place = StartPlace(starts);
        if (_ops.Client?.Network.CurrentSim is not { } sim || sim.Name.Equals(place.Region, StringComparison.OrdinalIgnoreCase)) return true;
        WalkNote($"route: its next loop starts in {place.Region}, and she's in {sim.Name}: teleporting there");
        if (await GoToAsync(place, "where the next part starts", heard: true)) return true;
        Heard("Route paused before the next part. //route resume tries the teleport again.");
        return false;
    }

    /// <summary>Where a route's walk to a point (line i, read in <paramref name="frame"/>) didn't get there, or the route
    /// goes on from it, and she's at a later point of the walks that follow already: within reach of it (2.5 m across, as a
    /// walk's end counts done, and 2 m up or down where the line gives a height), the furthest such of the next five,
    /// with only walks to points and notes between. That line and the frame it's read in, or null. Her route's point
    /// just past a border couldn't be reached from where the crossing left her, 2.4 m from the point two steps on, and
    /// four resumes walked into "no way". Not looked for as each step starts: dense points would be cut.</summary>
    (int Line, ulong Frame)? AlreadyAt(List<string> lines, int i, ulong frame)
    {
        if (i >= lines.Count || !WalkToPoint(lines[i], out _) || _ops.Me() is not { } me || _ops.Client?.Network.CurrentSim is not { } sim) return null;
        var regions = _s.VisibleRegions().ToList();
        static (double X, double Y) Corner(ulong h) { Utils.LongToUInts(h, out var x, out var y); return (x, y); }
        var (hx, hy) = Corner(sim.Handle);
        (double X, double Y) her = (hx + me.Pos.X, hy + me.Pos.Y);
        (int, ulong)? found = null;
        ulong f = frame, before = 0;
        for (int j = i, walks = 0; j < lines.Count && walks < 5; j++)
        {
            if (!IsCommand(lines[j]))
            {
                if (j > i && Walk.RouteLoops.Starts.IsMatch(lines[j])) break;   // (another loop's, in a region of its own maybe)
                continue;
            }
            if (!WalkToPoint(lines[j], out _) || GoPoint(Split(lines[j].TrimStart()[2..].TrimStart('/')).Skip(1).ToList()) is not { } p) break;
            ulong at = j > i && before != 0 && before != f && InFrameBefore(lines[j], f, before) ? before : f;
            var (cx, cy) = Corner(at);
            (double X, double Y) g = (cx + p.X, cy + p.Y);
            if (j > i)
            {
                walks++;
                bool level = PointHeight(lines[j]) is not { } z || Math.Abs(z - me.Pos.Z) < 2;
                if (Math.Sqrt((g.X - her.X) * (g.X - her.X) + (g.Y - her.Y) * (g.Y - her.Y)) <= 2.5 && level) found = (j, at);
            }
            // (the next line is in the metres of the region this point is in, where walking it leaves her)
            var into = regions.FirstOrDefault(w => { var (wx, wy) = Corner(w.Handle); return g.X >= wx && g.X < wx + w.SizeX && g.Y >= wy && g.Y < wy + w.SizeY; });
            if (into == null) break;
            (before, f) = (at, into.Handle);
        }
        return found;
    }

    /// <summary>A `//go xyz X,Y,Z` line's height; null without one.</summary>
    internal static float? PointHeight(string line)
    {
        var a = Split(line.TrimStart()[2..].TrimStart('/')).Skip(1).ToList();
        if (a.Count == 0) return null;
        bool xyz = a[0].Equals("xyz", StringComparison.OrdinalIgnoreCase);
        var nums = string.Join(",", xyz ? a.Skip(1) : a).Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        return nums.Length >= 3 && float.TryParse(nums[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var z) ? z : null;
    }

    /// <summary>A route's walk to a point past the edge of the region it's read in, where the next walk's point is past it
    /// too, read in the same region: the route goes on in that region's metres, so this walk needn't have crossed before
    /// it's done (_crossLater), and the next walk crosses. Routes recorded through 0.1.0.1527 kept such a point just past
    /// each border walked over; the region, holding her at its edge within half a metre of one, paused her route there
    /// two evenings running. A route written right goes on in the next region's metres after a point
    /// past a border, which read here would be inside, so that one still has to cross first. The next point past the
    /// same edge only: a route written right that steps a metre over a border and back (her club route turned round,
    /// along Region 21's edge with Region 18) has its point back over the far edge, in the metres of the region stepped
    /// into, and read here that's past the other edge; taken for "crosses later", a walk ending short of the border
    /// would go on with the next line read in this region's metres, 256 m off.</summary>
    static bool CrossesLater(List<string> lines, int i)
    {
        if (!WalkToPoint(lines[i], out _) || GoPoint(Split(lines[i].TrimStart()[2..].TrimStart('/')).Skip(1).ToList()) is not { } p || !Beyond(p)) return false;
        for (int j = i + 1; j < lines.Count; j++)
        {
            if (!IsCommand(lines[j])) continue;
            return WalkToPoint(lines[j], out _) && GoPoint(Split(lines[j].TrimStart()[2..].TrimStart('/')).Skip(1).ToList()) is { } q && PastSameEdge(p, q);
        }
        return false;
    }

    /// <summary>The frame a route's line is run in (RunAsync): the region whose coordinates it's in, when she's in another
    /// and that one is in view (a neighbour), or is <paramref name="sure"/>; 0 otherwise, the line taken in hers, as before
    /// (gone far, by a teleport since it paused, a point there would be far off). Sure: a resume or skip took her to the
    /// step's point by that frame, into the region next to it, whose neighbours come a moment after she arrives: read in
    /// hers meanwhile, a point 4 m over the border was walked to 256 m on (Neon's audit).</summary>
    ulong LineFrame(ulong frame, ulong sure = 0) => frame != 0 && frame != Here() && (frame == sure || _s.VisibleRegions().Any(w => w.Handle == frame)) ? frame : 0;

    /// <summary>A `//` line's command word, as RunAsync reads it.</summary>
    static string LineVerb(string line)
    {
        var words = Split(line.TrimStart()[2..].TrimStart('/'));
        return words.Count == 0 ? "" : words[0].ToLowerInvariant().TrimEnd(':');
    }

    /// <summary>A route's walk to a point that the next step (notes between are read on the way) walks on from to
    /// another point: walked on through rather than stopped at (_flowOn). Not a point given with its height (the top of
    /// steps, arrived at whole) unless <paramref name="gentle"/> (RouteWay.Gentle), and not before a teleport, a wait, a seat or a touch, where she stops as before.</summary>
    static bool FlowsOn(List<string> lines, int i, bool gentle)
    {
        if (!WalkToPoint(lines[i], out bool level) || level && !gentle) return false;
        for (int j = i + 1; j < lines.Count; j++)
            if (IsCommand(lines[j])) return WalkToPoint(lines[j], out _);
        return false;
    }

    /// <summary>A `//go xyz X,Y[,Z]` (or bare `//go X,Y[,Z]`) line, and whether it gives the height.</summary>
    static bool WalkToPoint(string line, out bool level)
    {
        level = false;
        if (!IsCommand(line) || LineVerb(line) != "go") return false;
        var a = Split(line.TrimStart()[2..].TrimStart('/')).Skip(1).ToList();
        if (GoPoint(a) is null) return false;
        bool xyz = a[0].Equals("xyz", StringComparison.OrdinalIgnoreCase);
        level = string.Join(",", xyz ? a.Skip(1) : a).Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries).Length >= 3;
        return true;
    }

    /// <summary>A step that takes her somewhere (as RouteRecorder keeps the frame: a walk, a teleport, sitting, standing, a drive).</summary>
    static bool Moves(string line) => LineVerb(line) is "go" or "tp" or "sit" or "stand" or "unsit" or "drive";

    // --- drive ------------------------------------------------------------------------------------------------------

    /// <summary>A drive under way (StopAll says nothing of walking by hand over it: the route says it stopped); how the
    /// last one ended; and a route's drive left unfinished, to resume from where it got to along its track.</summary>
    volatile bool _driving;
    long _sitAskedAt = long.MinValue / 2;
    Walk.WalkMode.RouteDriveEnd? _driveEnd;
    float? _driveAtEnd;
    (List<string> Lines, int Index, float Along)? _driveAt;

    /// <summary>`//drive POINTS` (a route's line, written where she drove while it recorded): the vehicle she's on driven
    /// along the track at its pace (Walk/DriveTrack, WalkMode.Replay.cs), its points in <paramref name="frame"/>'s metres
    /// (0: her region's), from <paramref name="from"/> along it when a route resumes it. True once it reached its end and
    /// the vehicle stopped; false when it can't start (said why) or something ended it (its words in _driveEnd, for the
    /// route to say).</summary>
    /// <param name="fresh">The route's first step, played from the top: found at its far end, it isn't driven, and
    /// _driveAtEnd says how far along it she is.</param>
    async Task<bool> DriveAsync(List<string> a, ulong frame, float? from = null, bool fresh = false)
    {
        (_driveEnd, _driveAtEnd) = (null, null);
        if (WalkMode is not { } walk) { _say("Not in a region yet."); return false; }
        if (frame == 0) frame = Here();
        if (Walk.DriveTrack.Parse(a, frame) is not { } track) { _say("//drive takes a recorded drive's points, as a route recorded while you drive writes them."); return false; }
        // (a route's //sit just before: the region seats her and the seat's script asks for her keys a moment after)
        for (int i = 0; i < 40 && !walk.ReadyToDrive && (_ops.Client?.Self.SittingOn is not (null or 0) || Environment.TickCount64 - _sitAskedAt < 10_000); i++)
            await Task.Delay(200);
        bool flown = await walk.WasFlown(track);
        var done = walk.DriveRoute(track, from, flown, fresh, out var why, out _driveAtEnd);
        if (done == null) { if (_driveAtEnd == null) _say(why ?? "Couldn't drive it."); return false; }
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_route?.Token ?? CancellationToken.None, _kill.Token);
        _driving = true;
        try
        {
            var end = await done.WaitAsync(stop.Token);
            _driveEnd = end;
            return end.Finished;
        }
        catch (OperationCanceledException)
        {
            walk.EndRouteDrive();
            if (done.IsCompletedSuccessfully) _driveEnd = done.Result;
            return false;
        }
        finally { _driving = false; }
    }

    /// <summary>A route played from the top where its drive finishes, <paramref name="back"/> metres along it: so said, with
    /// the way round that starts here.</summary>
    internal static string AtEndWords(string name, float back)
    {
        const string turned = " backwards";
        string other = name.EndsWith(turned, StringComparison.OrdinalIgnoreCase)
            ? $"Played forwards, it starts here: //route {name[..^turned.Length]}."
            : $"Played backwards, it starts here: //route {name} backwards.";
        return $"You're where {name} finishes, so there's nothing of it to drive from here: it starts {Walk.DriveTrack.LengthWords(back)} back along the way. {other}";
    }

    /// <summary>What a route says as a drive's step starts: how far and how long, or that it goes on from where she is.</summary>
    static string DriveStepWords(string line, int step, int steps, bool resuming, string seated)
    {
        var track = Walk.DriveTrack.Parse(Split(line.TrimStart()[2..].TrimStart('/')).Skip(1), 0);
        string what = resuming || track == null ? "driving on from where you are"
            : $"driving {Walk.DriveTrack.LengthWords(track.Length)}, about {Walk.RouteRecorder.WaitWords(Math.Max(1, (int)Math.Round(track.Secs)))}, as recorded";
        return $"Step {step} of {steps}{seated}: {what}; an arrow key or Space takes the wheel.";
    }

    /// <summary>The route's next //drive from line i, when only walks, sitting and notes come before it (a route recorded
    /// from standing to a vehicle, or begun on it with its start point first), and standing up with
    /// <paramref name="stands"/>; else null.</summary>
    /// <param name="things">Touches and waits may come before it too.</param>
    static int? DriveAhead(List<string> lines, int i, bool stands = false, bool things = false)
    {
        for (; i < lines.Count; i++)
        {
            if (!IsCommand(lines[i])) continue;
            var verb = LineVerb(lines[i]);
            if (verb == "drive") return i;
            if (verb is not ("go" or "sit") && !(stands && verb == "stand") && !(things && verb is "touch" or "pause")) return null;
        }
        return null;
    }

    /// <summary>A `//go xyz X,Y[,Z]` line's point (or bare `//go X,Y[,Z]`, as GoAsync reads them), from the words after go;
    /// null for any other.</summary>
    static Vector3? GoPoint(List<string> a)
    {
        if (a.Count == 0) return null;
        bool xyz = a[0].Equals("xyz", StringComparison.OrdinalIgnoreCase);
        if (!xyz && a.Count == 1 && !a[0].Contains(',')) return null;
        var nums = string.Join(",", xyz ? a.Skip(1) : a).Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(n => double.TryParse(n, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : double.NaN).ToList();
        if (nums.Count < 2 || (!xyz && nums.Count > 3) || nums.Any(double.IsNaN)) return null;
        return new Vector3((float)nums[0], (float)nums[1], 0);
    }

    /// <summary>A notecard by name: the exact name; else a route saved in parts under that name (Walk/RouteParts.cs), its
    /// first part (<paramref name="lastPart"/>: its last, to play it all backwards); else the first starting with it, else
    /// containing it. <paramref name="exact"/>: the exact name only.</summary>
    async Task<(UUID Id, string Name)?> FindNotecardAsync(string name, bool contains = true, bool exact = false, bool lastPart = false)
    {
        var inv = _s.Inventory;
        var root = inv.FolderFor(FolderType.Root);
        // (off the window's thread: it walks the whole inventory, Trash aside)
        var found = await Task.Run(() => inv.CollectAsync(root, null, null, "notecard", null, 2000, CancellationToken.None));
        var cards = (found["items"] as JsonObject ?? new()).Select(kv => kv.Value as JsonObject).OfType<JsonObject>()
            .Select(j => (Id: UUID.TryParse(j.Str("id"), out var id) ? id : UUID.Zero, Name: j.Str("name") ?? "")).Where(c => c.Id != UUID.Zero).ToList();
        var hit = cards.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (exact) return hit.Id == UUID.Zero ? null : hit;
        if (hit.Id == UUID.Zero)
        {
            var part = new System.Text.RegularExpressions.Regex($@"^{System.Text.RegularExpressions.Regex.Escape(name)} part (\d+)$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
            var parts = cards.Select(c => (Card: c, M: part.Match(c.Name))).Where(p => p.M.Success && int.TryParse(p.M.Groups[1].Value, out _))
                .OrderBy(p => int.Parse(p.M.Groups[1].Value)).ToList();
            if (parts.Count > 0) hit = lastPart ? parts[^1].Card : parts[0].Card;
        }
        if (hit.Id == UUID.Zero) hit = cards.FirstOrDefault(c => c.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase));
        if (hit.Id == UUID.Zero && contains) hit = cards.FirstOrDefault(c => c.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
        return hit.Id == UUID.Zero ? null : hit;
    }

    // --- pause, siminfo, parcelinfo, scriptinfo -----------------------------------------------------------------------

    static double PauseSecs(List<string> a) =>
        a.Count > 0 && double.TryParse(a[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? Math.Clamp(v, 0, 600) : 1;

    /// <summary>How long a `//pause` line waits; null for any other line.</summary>
    static double? PauseOf(string line)
    {
        if (!IsCommand(line)) return null;
        var words = Split(line.TrimStart()[2..].TrimStart('/'));
        return words.Count > 0 && words[0].ToLowerInvariant().TrimEnd(':') == "pause" ? PauseSecs(words.Skip(1).ToList()) : null;
    }

    async Task<bool> PauseAsync(List<string> a)
    {
        double secs = PauseSecs(a);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_route?.Token ?? CancellationToken.None, _kill.Token);
        var until = DateTime.UtcNow.AddSeconds(secs);
        lock (_pauses) _pauses.Add(until);
        try { await Task.Delay(TimeSpan.FromSeconds(secs), stop.Token); }
        catch (OperationCanceledException) { return false; }
        finally { lock (_pauses) _pauses.Remove(until); }
        return true;
    }

    // --- thread, threads, kill (Radegast's ThreadCommand) --------------------------------------------------------------
    // Radegast runs typed commands one at a time on a worker, so //thread is how one runs beside the rest, and //kill
    // stops those threads and empties the queue. Here a typed command never holds the next one; what waits is a route's
    // next line, so //thread lets a route go on at once. What //kill can stop is what runs on: a route, a walk (with its
    // autopilot), following, pauses, asking a region about its parcels (//rezzones, //parcelinfo: a minute at most). A
    // teleport under way and the rest, which end by themselves, can't be.

    readonly List<(string Line, Task<bool> Task)> _threaded = new();
    readonly List<DateTime> _pauses = new();
    CancellationTokenSource _kill = new();

    /// <summary>`//thread COMMAND`: the command started and not waited for (true at once, so a route goes on).</summary>
    bool ThreadCommand(string rest)
    {
        var cmd = rest.Trim().TrimStart('/').Trim();
        var verb = cmd.Split(' ', 2)[0].ToLowerInvariant();
        if (cmd.Length == 0) { _say("//thread COMMAND runs it without waiting: //thread go 20, or //thread //follow Kestrel."); return false; }
        if (verb is "thread" or "threads" or "kill" or "route" or "record") { _say($"//{verb} isn't one to run alongside: type it as it is."); return false; }
        var line = "//" + cmd;
        var task = RunAsync(line);
        if (task.IsCompleted) return true;   // (done already: nothing running alongside)
        lock (_threaded) _threaded.Add((line, task));
        _ = task.ContinueWith(_ => { lock (_threaded) _threaded.RemoveAll(t => t.Task == task); }, TaskScheduler.Default);
        return true;
    }

    /// <summary>`//threads`: what's running now.</summary>
    void Threads()
    {
        var running = Running();
        lock (_threaded)
            foreach (var (line, _) in _threaded) running.Add($"{line}, started by //thread");
        if (OwnTeleport) running.Add("a teleport");
        _say(running.Count == 0 ? "Nothing running." : $"Running: {string.Join("; ", running)}. //kill stops it all.");
    }

    /// <summary>What //kill stops, in words.</summary>
    List<string> Running()
    {
        var list = new List<string>();
        if (_route != null) list.Add(_playing ?? "a route");
        if (_walk != null && _following == null) list.Add(_heading is { } h ? $"the walk to {h.Name}" : "a walk");
        if (_following != null) list.Add($"following {_following}");
        if (WalkMode?.LegName is { } leg) list.Add($"the waypoints of {leg}");
        if (WalkMode?.Rez.Surveying is { } asking) list.Add($"asking {asking} about its parcels");
        int pauses;
        double longest;
        lock (_pauses) { pauses = _pauses.Count; longest = pauses == 0 ? 0 : (_pauses.Max() - DateTime.UtcNow).TotalSeconds; }
        if (pauses > 0) list.Add(pauses == 1 ? $"a pause, {Math.Max(1, Math.Round(longest)):0} seconds left" : $"{pauses} pauses");
        return list;
    }

    /// <summary>`//kill`: everything running stopped, said.</summary>
    void Kill()
    {
        var stopped = Running();
        int threaded;
        lock (_threaded) threaded = _threaded.Count;
        var kill = _kill;
        _kill = new CancellationTokenSource();
        kill.Cancel();
        _route?.Cancel();
        StopWalking();
        StopFollowing(quiet: true);
        WalkMode?.LegEnd();
        var said = stopped.Count == 0 && threaded == 0 ? "Nothing was running."
            : stopped.Count == 0 ? "Stopped what //thread started."
            : $"Stopped {string.Join(", ", stopped)}.";
        _say(said + (OwnTeleport ? " A teleport under way can't be stopped." : ""));
    }

    async Task SimInfoAsync()
    {
        if (_ops.Client?.Network.CurrentSim is not { } sim) { _say("Not in a region yet."); return; }
        var r = await _ops.ReadAsync("SojournLand", "region");
        var st = sim.Stats;
        var parts = new List<string>();
        var name = r.Str("name") is { Length: > 0 } n ? n : sim.Name;
        var type = r.Str("type") is { Length: > 0 } t ? $", {t}" : "";
        var maturity = r.Str("maturity") is { Length: > 0 } m ? $", {m.ToLowerInvariant()}" : "";
        parts.Add($"Region {name}{type}{maturity}.");
        var limit = Json.AsDouble(r["agent_limit"]) is { } lim && lim > 0 ? $" of {lim:0}" : "";
        parts.Add($"{st.Agents}{limit} {(st.Agents == 1 ? "person" : "people")} here{(st.ChildAgents > 0 ? $", {st.ChildAgents} nearby" : "")}.");
        parts.Add(string.Create(CultureInfo.InvariantCulture,
            $"{st.ActiveScripts} active scripts, {st.Objects} objects; time dilation {st.Dilation:0.00}, {st.FPS} frames a second, physics {st.PhysicsFPS:0}."));
        if (r["debug"] is JsonObject d && (d["scripts_disabled"]?.GetValue<bool>() == true || d["physics_disabled"]?.GetValue<bool>() == true))
            parts.Add("Scripts or physics are switched off here.");
        // its server, as the region's handshake gives it (RegionInfo3): empty or zero where a grid leaves it out
        var server = new List<string>();
        if (sim.CPUClass > 0) server.Add($"CPU class {sim.CPUClass}");
        if (sim.CPURatio > 1) server.Add($"{sim.CPURatio} regions per CPU");
        else if (sim.CPURatio == 1) server.Add("a CPU of its own");
        if (!string.IsNullOrWhiteSpace(sim.ColoLocation)) server.Add($"data centre {sim.ColoLocation.Trim()}");
        if (server.Count > 0) parts.Add($"Its server: {string.Join(", ", server)}.");
        _say(string.Join(" ", parts));
    }

    async Task ParcelInfoAsync()
    {
        if (_ops.Client is not { } c || c.Network.CurrentSim is not { } sim || _ops.Me() is not { } me || WalkMode is not { } walk) { _say("Not in a region yet."); return; }
        // (the region's parcels as //rezzones asks for them, by its overlay, each once: Walk/RezLand.cs. Until 2026-12-31 it
        // asked only when none was known, and listed what was: once ban lines or the road log had asked of a parcel or two,
        // just those)
        if (await SurveyHereAsync(c, sim, walk, new System.Numerics.Vector2(me.Pos.X, me.Pos.Y), "//parcelinfo") is not { } survey) return;
        if (_ops.Me() is { } moved) me = moved;   // (where she is now: she may have walked on while it asked)
        var here = walk.Rez.At(sim, me.Pos.X, me.Pos.Y)?.LocalID ?? 0;
        var parcels = survey.Parcels.OrderByDescending(p => p.LocalID == here).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (parcels.Count == 0) { _say("The region hasn't said what its parcels are."); return; }
        var (traffic, lists) = await ParcelCountsAsync(c, sim, parcels);
        static string Count(int n, string what) => n == 0 ? $"nobody {what}" : $"{n} {what}";
        var lines = parcels.Select(p =>
        {
            var name = string.IsNullOrWhiteSpace(p.Name) ? "unnamed" : p.Name;
            var who = (p.Flags & ParcelFlags.UseAccessList) != 0 ? ", allowed list only" : (p.Flags & ParcelFlags.UseAccessGroup) != 0 ? ", its group only" : "";
            var visits = traffic.TryGetValue(p.LocalID, out var t) ? string.Create(CultureInfo.InvariantCulture, $", traffic {t:0}") : "";
            var listed = lists.TryGetValue(p.LocalID, out var l) ? $", {Count(l.Allowed, "allowed")} and {Count(l.Banned, "banned")}" : "";
            var desc = string.IsNullOrWhiteSpace(p.Desc) ? "" : $": {Theirs(p.Desc.Trim())}";
            return $"{(p.LocalID == here ? "Here, " : "")}{name}, {p.Area} square metres{who}{visits}{listed}{desc}.";
        });
        // the parcels' descriptions are their owners' words: the session log marks the line as quoting someone
        Action<string> say = parcels.Any(p => !string.IsNullOrWhiteSpace(p.Desc)) ? Quoted : _say;
        var unknown = survey.UnknownArea <= 0 ? "" : survey.UnknownPieces > 0
            ? $" The region didn't describe {(survey.UnknownPieces == 1 ? "one more of its parcels" : $"{survey.UnknownPieces} more of its parcels")}."
            : string.Create(CultureInfo.InvariantCulture, $" The region didn't describe {survey.UnknownArea} square metres of its land.");
        say($"{parcels.Count} {(parcels.Count == 1 ? "parcel" : "parcels")}. " + string.Join(" ", lines) + unknown);
    }

    /// <summary>Each parcel's traffic (asked of the region: viewers don't keep it) and the sizes of its allowed and banned
    /// lists, which the region sends only to whoever may see them (the parcel's owner, or its group's managers), so only
    /// those parcels say them. Asked of every parcel at once, then what came in up to 3 seconds (Radegast's said 0 for the
    /// rest, which read as nobody).</summary>
    async Task<(Dictionary<int, float> Traffic, Dictionary<int, (int Allowed, int Banned)> Lists)> ParcelCountsAsync(GridClient c, Simulator sim, List<Parcel> parcels)
    {
        var traffic = new System.Collections.Concurrent.ConcurrentDictionary<int, float>();
        var allowed = new System.Collections.Concurrent.ConcurrentDictionary<int, int>();
        var banned = new System.Collections.Concurrent.ConcurrentDictionary<int, int>();
        void Dwell(object? _, PacketReceivedEventArgs e)
        {
            if (e.Simulator == sim && e.Packet is LibreMetaverse.Packets.ParcelDwellReplyPacket d) traffic[d.Data.LocalID] = d.Data.Dwell;
        }
        void Access(object? _, PacketReceivedEventArgs e)
        {
            if (e.Simulator != sim || e.Packet is not LibreMetaverse.Packets.ParcelAccessListReplyPacket r) return;
            // an empty list comes as one blank entry; a long one in several packets
            int n = r.List.Count(t => t.ID != UUID.Zero);
            var into = (r.Data.Flags & (uint)AccessList.Ban) != 0 ? banned : (r.Data.Flags & (uint)AccessList.Access) != 0 ? allowed : null;
            into?.AddOrUpdate(r.Data.LocalID, n, (_, was) => was + n);
        }
        c.Network.RegisterCallback(LibreMetaverse.Packets.PacketType.ParcelDwellReply, Dwell);
        c.Network.RegisterCallback(LibreMetaverse.Packets.PacketType.ParcelAccessListReply, Access);
        try
        {
            foreach (var p in parcels)
            {
                c.Parcels.RequestDwell(sim, p.LocalID);
                c.Parcels.RequestParcelAccessList(sim, p.LocalID, AccessList.Access, 0);
                c.Parcels.RequestParcelAccessList(sim, p.LocalID, AccessList.Ban, 0);
            }
            // every parcel's traffic in (an owner's lists come with it) and a moment more, or 3 s at most
            var asked = Environment.TickCount64;
            while (Environment.TickCount64 - asked < 3000 && !(traffic.Count >= parcels.Count && Environment.TickCount64 - asked > 800))
                await Task.Delay(100);
        }
        finally
        {
            c.Network.UnregisterCallback(LibreMetaverse.Packets.PacketType.ParcelDwellReply, Dwell);
            c.Network.UnregisterCallback(LibreMetaverse.Packets.PacketType.ParcelAccessListReply, Access);
        }
        var lists = new Dictionary<int, (int, int)>();
        foreach (var p in parcels)
            if (allowed.TryGetValue(p.LocalID, out var a) && banned.TryGetValue(p.LocalID, out var b)) lists[p.LocalID] = (a, b);
        return (new Dictionary<int, float>(traffic), lists);
    }

    async Task ScriptInfoAsync(List<string> a)
    {
        if (a.Count > 0 && a[0].Equals("parcel", StringComparison.OrdinalIgnoreCase)) { await ParcelScriptsAsync(); return; }
        if (a.Count > 0 && !a[0].Equals("avatar", StringComparison.OrdinalIgnoreCase)) { Help("scriptinfo"); return; }
        if (_ops.Client is not { } c || _s.Region is not { } w) { _say("Not in a region yet."); return; }
        var me = w.Avatars.Values.FirstOrDefault(a => a.ID == c.Self.AgentID);
        var worn = me == null ? new List<Primitive>() : w.Prims.Values.Where(p => p.ParentID == me.LocalID).ToList();
        if (worn.Count == 0) { _say("Nothing worn, so no scripts in what you're wearing."); return; }
        var r = await _ops.ReadAsync("SojournBuild", "scriptInfo", new JsonObject { ["ids"] = new JsonArray(worn.Select(p => (JsonNode)p.ID.ToString()).ToArray()) });
        if (PersonOps.Error(r) is { } e) { _say($"Couldn't count them: {e}"); return; }
        var objs = (r["objects"] as JsonArray ?? new()).OfType<JsonObject>().Where(o => (Json.AsDouble(o["scripts"]) ?? 0) > 0).ToList();
        int scripts = (int)(Json.AsDouble(r["scripts"]) ?? 0), running = (int)(Json.AsDouble(r["running"]) ?? 0);
        if (scripts == 0) { _say($"No scripts in the {worn.Count} things you're wearing."); return; }
        string Where(JsonObject o) => UUID.TryParse(o.Str("id"), out var id) && worn.FirstOrDefault(p => p.ID == id) is { } p
            ? $" on {ObjectViews.AttachPointName((int)p.PrimData.AttachmentPoint)}" : "";
        _say($"{scripts} scripts in what you're wearing, {running} running. "
             + string.Join(" ", objs.Select(o => $"{o.Str("name") ?? "something"}{Where(o)}: {o["scripts"]}{(Json.AsDouble(o["running"]) is { } rn && rn < (Json.AsDouble(o["scripts"]) ?? 0) ? $", {rn:0} running" : "")}.")));
    }

    /// <summary>`//scriptinfo parcel`: the script memory and URLs the objects on the parcel she's on use, of what it has,
    /// and the objects using most (the region's LandResources capability, as Radegast's and the viewers' Script
    /// Information).</summary>
    async Task ParcelScriptsAsync()
    {
        if (_ops.Client is not { } c || c.Network.CurrentSim is not { } sim) { _say("Not in a region yet."); return; }
        using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        UUID parcel;
        try { parcel = await c.Parcels.RequestRemoteParcelIDAsync(c.Self.SimPosition, sim.Handle, sim.ID, wait.Token); }
        catch (Exception e) when (e is OperationCanceledException or TimeoutException) { parcel = UUID.Zero; }
        if (parcel == UUID.Zero) { _say("The region didn't say which parcel this is."); return; }
        var (ok, info) = await c.Parcels.GetParcelResourcesAsync(parcel, true, wait.Token);
        if (!ok || info == null) { _say("This region doesn't say how much script memory the parcel's objects use."); return; }
        var parts = new List<string>();
        long used = Get(info.SummaryUsed, "memory"), have = Get(info.SummaryAvailable, "memory");
        long urls = Get(info.SummaryUsed, "urls"), urlsHave = Get(info.SummaryAvailable, "urls");
        if (used >= 0) parts.Add($"Scripts on this parcel use {used / 1024} KB of memory{(have > 0 ? $" of {have / 1024} KB" : "")}.");
        if (urls >= 0) parts.Add($"{urls} URLs{(urlsHave > 0 ? $" of {urlsHave}" : "")}.");
        var objects = (info.Parcels ?? []).Where(p => p?.Objects != null).SelectMany(p => p.Objects)
            .Select(o => (o.Name, Kb: Get(o.Resources, "memory") / 1024))
            .OrderByDescending(o => o.Kb).ToList();
        if (objects.Count > 0)
            parts.Add($"{objects.Count} scripted {(objects.Count == 1 ? "object" : "objects")}, the most first: "
                      + string.Join(", ", objects.Take(10).Select(o => $"{(string.IsNullOrWhiteSpace(o.Name) ? "unnamed" : o.Name)} {Math.Max(0, o.Kb)} KB"))
                      + (objects.Count > 10 ? $", and {objects.Count - 10} more" : "") + ".");
        _say(parts.Count > 0 ? string.Join(" ", parts) : "The region sent nothing on this parcel's scripts.");
        static long Get(IDictionary<string, int>? d, string k) => d != null && d.TryGetValue(k, out var v) ? v : -1;
    }

    // --- status -------------------------------------------------------------------------------------------------------

    async Task StatusAsync(List<string> a)
    {
        var want = a.Select(w => w.ToLowerInvariant()).ToHashSet();
        bool All(string k) => want.Count == 0 || want.Contains(k);
        var c = _ops.Client;
        if (c == null || _ops.Me() is not { } me) { _say("Not logged in."); return; }
        var parts = new List<string>();
        if (All("doing"))
        {
            string doing = c.Self.SittingOn != 0 ? $"Sitting on {SeatName(c)}" : c.Self.Movement.Fly ? "Flying" : "Standing";
            if (c.Self.Movement.AlwaysRun) doing += ", always running";
            if (_following != null) doing += $", following {_following}";
            parts.Add(doing + ".");
        }
        if (All("region"))
        {
            var sim = c.Network.CurrentSim;
            var maturity = sim == null ? "" : Sojourn.Session.Map.Where.Rating(sim.Access);
            parts.Add($"Region {me.Region}{(maturity is { Length: > 0 } and not "unknown" ? $", {maturity}" : "")}.");
        }
        if (All("parcel"))
        {
            var r = await _ops.ReadAsync("TesselAgent", "parcelInfo");
            if (PersonOps.Error(r) is null)
            {
                var notes = new List<string>();
                if (r["options"] is JsonObject opts)
                    foreach (var (k, v) in opts)
                    {
                        if (v is not JsonValue jv || !jv.TryGetValue<bool>(out var on)) continue;
                        if (k == "damage") { if (on) notes.Add("damage on"); }
                        else if (!on && k is "fly" or "scripts" or "push" or "voice") notes.Add($"no {k}");
                    }
                // (whether she may rez, as the viewer decides: her own rights and her group's tag counted)
                string? rezWords = null;
                if (r["rez"] is JsonObject rez)
                {
                    bool Is(string k) => rez[k] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
                    var group = rez.Str("group") ?? "";
                    if (!Is("may")) notes.Add("no build");
                    else if (rez.Str("who") is not "owner")
                        rezWords = !Is("now") ? $"You can rez here once you wear the {group} tag."
                            : rez.Str("who") == "everyone" ? $"You can rez here{Walk.RezCue.Returned(r.Int("auto_return_minutes", 0))}."
                            : $"You can rez here as a member of {group}.";
                }
                parts.Add($"Parcel {r.Str("name") ?? "unnamed"}{(notes.Count > 0 ? ": " + string.Join(", ", notes) : "")}.");
                if (rezWords != null) parts.Add(rezWords);
            }
        }
        if (All("location"))
            parts.Add(string.Create(CultureInfo.InvariantCulture,
                $"At {Math.Round(me.Pos.X):0}, {Math.Round(me.Pos.Y):0}, {Math.Round(me.Pos.Z):0}, facing {Bearings.Point(me.Heading)}, {Bearings.ToSl(me.Heading)} degrees."));
        // health, as Radegast's status bar: asked for, or in the whole status while it's below full (the region sends it
        // only once something changes it, on land where damage is on)
        int health = (int)MathF.Round(c.Self.Health);
        if (want.Contains("health")) parts.Add(health > 0 ? $"Health {health}%." : "Health: the region hasn't sent it, as it doesn't until something hurts you where damage is on.");
        else if (want.Count == 0 && health is > 0 and < 100) parts.Add($"Health {health}%.");
        if (All("money")) parts.Add(_s.BalanceKnown ? $"L${c.Self.Balance}." : "Balance not known yet.");
        if (All("time"))
        {
            TimeZoneInfo pacific;
            try { pacific = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time"); } catch { pacific = TimeZoneInfo.Utc; }
            parts.Add($"Second Life time {TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, pacific).ToString("h:mm tt", CultureInfo.InvariantCulture)}.");
        }
        // the song playing, asked for (a title read out on every change can be too much: Alt+0 turns those off)
        if (All("music") && Music?.Invoke() is var music && (music != null || want.Contains("music")))
            parts.Add(music ?? "No music on this parcel.");
        _say(parts.Count > 0 ? string.Join(" ", parts) : "//status doing, region, parcel, location, health, money, time or music.");
    }

    string SeatName(GridClient c)
    {
        var w = _s.Region;
        if (w != null && w.Prims.TryGetValue(c.Self.SittingOn, out var seat))
            return _s.Objects.RootOf(w, seat).Properties?.Name is { Length: > 0 } n ? n : "an object";
        return "an object";
    }
}
