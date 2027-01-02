using System.Text.Json;
using System.Text.Json.Nodes;
using Sojourn.Session.Control;

namespace Sojourn.Access;

/// <summary>
/// Sojourn Access's own choices, kept in access-settings.json in its base dir (the session's own settings stay in
/// vr-settings.json there, apart from the VR client's): the last account shown on the login form (never a password),
/// read-out muted all or per source, timestamps in the histories. The switches are on SojournSettings (section
/// "access") so the assistant can change them when asked, as every other setting; nothing here touches the VR
/// client's menu.
/// </summary>
public sealed class AccessSettings
{
    public string? LastGrid { get; set; }
    public string? LastUser { get; set; }
    public string? LastStart { get; set; }
    /// <summary>No incoming lines read out (the NVDA add-on's F6); answers to keys still are.</summary>
    public bool MuteAll { get; set; }
    /// <summary>Sources not read out: "nearby", or a conversation's session id (the add-on's Shift+F6).</summary>
    public List<string> Muted { get; set; } = new();
    /// <summary>[hh:mm] before each line in the histories (off: Radegast's users find them tiring to hear).</summary>
    public bool Timestamps { get; set; }
    /// <summary>The person's own lines read back as they're sent (nearby once the region echoes them): a blind tester's
    /// wish, to hear that what she typed went out.</summary>
    public bool ReadMine { get; set; } = true;
    /// <summary>How far People nearby lists, metres (the map's coarse places beyond what's in view, so their height is rough).</summary>
    public int PeopleRange { get; set; } = 96;
    /// <summary>What's written to chat logs on this PC (MainForm.ChatLogs.cs): all chat, conversations only, or nothing. On by
    /// default as in Radegast and the official viewer; said once on arriving.</summary>
    public string ChatLogs { get; set; } = "all";
    public bool ChatLogsTold { get; set; }
    /// <summary>How far Objects nearby lists, metres: 30 by default, past the draw distance nothing's known.</summary>
    public int ObjectsRange { get; set; } = 30;
    /// <summary>Lines cut off by typing said again once the keys rest (MainForm.CutLines.cs).</summary>
    public bool ReadCut { get; set; } = true;
    /// <summary>What walk mode says written in the nearby chat history too, to read back, but for its warnings as she
    /// goes (walking or driving) and turns: the blind tester's wish, after an answer of V's she couldn't find again,
    /// "chat is fine", as a switch. Seated crossings and rail switches go there either way (WalkMode.History).</summary>
    public bool WalkHistory { get; set; } = true;

    /// <summary>How people's names are said everywhere (Sojourn.Core.World.PlainName, NameCache.Style): "plain", the display
    /// name in plain letters (decorative Unicode a screen reader can't say read as the letters it stands for, symbols and
    /// emoji left out, the username when nothing's left); "both", that and the username; "written", as other viewers show
    /// it; "username". Plain by default: knowing who's speaking matters more than the decoration.</summary>
    public string Names { get; set; } = "plain";
    public static readonly string[] NamesChoices = { "plain", "both", "written", "username" };
    public Sojourn.Core.World.NameStyle NameStyle => Names switch
    {
        "both" => Sojourn.Core.World.NameStyle.Both,
        "written" => Sojourn.Core.World.NameStyle.Written,
        "username" => Sojourn.Core.World.NameStyle.Username,
        _ => Sojourn.Core.World.NameStyle.Plain,
    };

    /// <summary>Script errors from the person's own objects read out, as notices (Radegast and the viewers show them in chat).</summary>
    public bool ScriptErrors { get; set; } = true;
    /// <summary>The builders' tab (MainForm.Builders.cs): on, the person can write to us and our replies are fetched and
    /// read out; off, no tab and the relay isn't asked.</summary>
    public bool Builders { get; set; } = true;
    public event Action? BuildersChanged;
    public event Action? InventorySortChanged;
    public event Action? MenuOrderChanged;
    /// <summary>How confirmations, notices' keys, the ToS and typed answers take an answer that doesn't come from a key on
    /// a physical keyboard (a braille keyboard, Dragon, Voice Access, an on-screen keyboard, switch access): "refuse", or
    /// "hello", asking Windows Hello (face, fingerprint or PIN) and then taking it (Hello.cs). Physical keys answer either way.</summary>
    public string AnswersWithoutKey { get; set; } = "refuse";
    public bool ConfirmByHello => AnswersWithoutKey == "hello";
    public static readonly string[] AnswersChoices = { "refuse", "hello" };

    public void SetAnswersWithoutKey(string value)
    {
        AnswersWithoutKey = value;
        Save();
    }

    /// <summary>Which model describes (the assistant's describer.py reads it per description): "economy", Haiku 5.5, or
    /// "best", Opus 5.5 (docs/assistant-cost.md has what each costs and how they compared).</summary>
    public string Describing { get; set; } = "economy";

    /// <summary>The inventory's order within a folder (MainForm.Inventory.cs InTreeOrder): "by name", or "newest first"
    /// (Radegast's Sort by date, which it starts on); folders stay first, by name, either way.</summary>
    public string InventorySort { get; set; } = "by name";
    public static readonly string[] InventorySorts = { "by name", "newest first" };
    /// <summary>Her own Delete in the inventory asks before moving things to the Trash. Off by default, as Radegast does
    /// and as the blind tester asked (moving to the Trash the viewer's way, a confirmation only for deleting for
    /// good, "so I actually have to think"); the official viewer asks unless told not to. Deleting for good, deleting in the
    /// world, removing from inside an object, and anything the assistant deletes always ask.</summary>
    public bool ConfirmTrash { get; set; }
    public bool InventoryByDate => InventorySort == "newest first";

    /// <summary>The order a script menu's buttons are read, numbered and tabbed through in Notices (MainForm.Notices.cs):
    /// "as seen", as sighted people see them in any viewer, the top row first, left to right (the blind tester's partner's
    /// ask, so they speak of a menu in the same order); or "as listed", the script's own order, which starts
    /// with the bottom row: Radegast's, and Access's until then, kept for whoever's hands know it.</summary>
    public string MenuOrder { get; set; } = "as seen";
    public static readonly string[] MenuOrders = { "as seen", "as listed" };
    public bool MenuAsSeen => MenuOrder != "as listed";

    public void SetInventorySort(bool byDate)
    {
        InventorySort = InventorySorts[byDate ? 1 : 0];
        Save();
    }
    public static readonly string[] DescribingChoices = { "economy", "best" };

    /// <summary>Voice chat's talk key (MainForm.Voice.cs): f4 (null), f12, scroll_lock or pause.</summary>
    public string? TalkKey { get; set; }
    /// <summary>Someone starting to speak in voice said as they start.</summary>
    public bool VoiceSpeakers { get; set; }
    /// <summary>Something not hers starting, changing or stopping animating her said (MainForm.MyAnimations.cs): a dance
    /// machine, a partner's or a group's dance HUD, a dance ball. On unless turned off (a tester's friend's ask).</summary>
    public bool AnimatedBy { get; set; } = true;
    public void SetAnimatedBy(bool on)
    {
        AnimatedBy = on;
        Save();
    }

    /// <summary>IMs sound in the conversation she's in too, where the words alone are read out otherwise (the blind tester
    /// gave another person a sound, tried it from their conversation and took it for broken).</summary>
    public bool ImSoundHere { get; set; }

    /// <summary>Frames a second the view out of sight draws between pictures (Session's OffscreenRenderer); 0: only when
    /// a picture, a touch or a collision ray needs one.</summary>
    public double ViewRate { get; set; } = 2;
    /// <summary>Those frames' longer side, pixels.</summary>
    public int ViewSize { get; set; } = 640;

    /// <summary>Walk mode's cues (Walk/WalkMode.cs): for each, how it reaches the person ("both", "text", "sound" or
    /// "off") under walk_NAME, and how loud its sound is ("quiet", "medium", "loud", "full") under walk_NAME_volume;
    /// plus walk_turn_step, walk_turn_rate, walk_teleport_fallback. Kept only where changed from the defaults.</summary>
    public Dictionary<string, string> Walk { get; set; } = new();

    /// <summary>The cues and their defaults: restrained, since only a blind tester can judge the sound design.</summary>
    public static readonly (string Name, string Mode, string Label)[] WalkCues =
    {
        ("steps", "sound", "footsteps by surface (text: the surface when it changes)"),
        ("walls", "both", "a warning before you bump into something"),
        ("openings", "both", "openings and doors beside you as you pass"),
        ("edges", "both", "a drop or water ahead"),
        ("turns", "text", "where you face after a turn"),
        ("sonar", "both", "the sonar key's sweep (S in walk mode)"),
        ("follow", "text", "following someone: when they stop, turn away or go out of reach"),
        ("distance", "text", "how far the arrows walked, said when you pause (M asks; no sound)"),
        ("vehicle", "both", "driving: a warning of what's ahead (the speed has its own switch, walk_speed)"),
        ("beacon", "both", "a beacon on where you're heading (a //go, walk to, a follow, the assistant's walk, or one you put on "
            + "someone or something; text: reaching it, or losing it)"),
        ("marks", "both", "doors, seats and touchable things around, sounding from where they are (O in walk mode)"),
        ("route", "sound", "a tick for each point kept while recording a route (text: the step and what kept it)"),
        ("switch", "both", "seated: a rail switch ahead, said once with how it's set (W asks, Shift+W throws it)"),
        // (driving along roads, the blind tester's ask: off until the road model has read her roads right)
        ("road", "off", "driving along roads: the road's edge near, coming off it and back on, bends and junctions ahead "
            + "(E says where you are on the road)"),
        // (the blind tester put off her horse at a ban line: Walk/WalkMode.BanLines.cs)
        ("bans", "both", "ban lines: land ahead you may not enter, said once as you head for it (the app's own driving stops "
            + "before it either way)"),
        // (the blind tester's ask, driving a long road: which regions she could rez in; Walk/WalkMode.RezLand.cs)
        ("rez", "both", "land where you may rez objects, said as you come onto it with its name, and whether it's for a group "
            + "of yours and needs its tag on (//rezzones lists the region's)"),
    };
    public static readonly string[] WalkModes = { "both", "text", "sound", "off" };
    public static readonly string[] WalkLevels = { "quiet", "medium", "loud", "full" };
    static readonly float[] LevelGains = { 0.2f, 0.45f, 0.7f, 1f };
    /// <summary>Cues quieter than medium unless changed: the beacon repeats all through a walk.</summary>
    static readonly Dictionary<string, string> WalkDefaultLevels = new() { ["beacon"] = "quiet", ["route"] = "quiet" };

    /// <summary>How much softer the world's sounds go while a beacon sounds (walk_beacon_duck).</summary>
    public static readonly string[] DuckChoices = { "as usual", "softer", "much softer", "very soft" };
    static readonly float[] DuckGains = { 1f, 0.5f, 0.25f, 0.1f };
    public string BeaconDuckName => Walk.TryGetValue("beacon_duck", out var v) && DuckChoices.Contains(v) ? v : "much softer";
    public float BeaconDuck => DuckGains[Array.IndexOf(DuckChoices, BeaconDuckName)];

    public string WalkMode(string cue) => Walk.TryGetValue(cue, out var v) ? v : WalkCues.FirstOrDefault(c => c.Name == cue).Mode ?? "both";
    public bool WalkText(string cue) => WalkMode(cue) is "both" or "text";
    public bool WalkSound(string cue) => WalkMode(cue) is "both" or "sound";
    public string WalkLevelName(string cue) => Walk.TryGetValue(cue + "_volume", out var v) ? v : WalkDefaultLevels.GetValueOrDefault(cue, "medium");
    public float WalkLevel(string cue) => WalkSound(cue) ? LevelGains[Math.Max(0, Array.IndexOf(WalkLevels, WalkLevelName(cue)))] : 0;

    /// <summary>The earcons (Sound/Earcons.cs): a sound per kind of thing arriving, so kinds can be told apart before
    /// (or without) the words, each off or at a level under earcon_KIND. Kept only where changed from the defaults.</summary>
    public Dictionary<string, string> Earcons { get; set; } = new();

    /// <summary>The kinds and their defaults: on (medium) only for what's addressed to the person and waits on them, as
    /// the viewer sounds a new IM and Radegast a notice; the rest off, since the screen reader says them all anyway.</summary>
    public static readonly (string Name, string Level, string Label)[] EarconKinds =
    {
        ("im", "medium", "an IM (not in the conversation you're in)"),
        ("mention", "medium", "a line naming you or holding one of your keywords, in any chat"),
        ("menu", "medium", "a script menu, text box, permission or experience question waiting for you"),
        ("offer", "medium", "an offer: a teleport, friendship, an item, a place, a group, a web page"),
        // (a tester's friend's ask)
        ("call", "medium", "someone calling you in voice: a phone's ring, again every 3 seconds until the call is answered, declined or given up"),
        ("group", "off", "group chat (not in the one you're in)"),
        ("nearby", "off", "people's nearby chat, from where they are"),
        ("objects", "off", "what objects say nearby, from where they are"),
        ("friends", "off", "a friend coming online (rising) or going offline (falling)"),
        ("radar", "off", "someone arriving or leaving, when those are read out (Control+Shift+A), from where they are"),
        ("notice", "off", "other notices: group notices, payments, the region's messages"),
        ("sent", "off", "your own line sent, nearby or in a conversation"),
        ("mic", "medium", "the mic opening and closing in voice chat (the talk key held and let go, an open mic unmuted and muted)"),
        // (the blind tester's ask: "a sound when an item is deleted")
        ("deleted", "medium", "something of yours deleted, from the inventory or the world (into the Trash)"),
    };
    public static readonly string[] EarconLevels = { "off", "quiet", "medium", "loud", "full" };

    /// <summary>A sound of its own for someone's IMs, or a group's chat (Sound/ImSounds.cs): their key (a person's or a
    /// group's, so it outlasts a change of name) to the sound: a made one's name, or a sound from her inventory by its
    /// asset's key (Sound/InventorySounds.cs), named in <see cref="ImSoundNames"/>. Replaced whole, never changed in place
    /// (read as IMs arrive, set from the agent API's thread too).</summary>
    public Dictionary<string, string> ImSoundFor { get; set; } = new();

    /// <summary>The name to say for each inventory sound someone has (asset key to the item's name when chosen, or since
    /// if it was renamed), so it's said by name though the item is renamed, moved or deleted.</summary>
    public Dictionary<string, string> ImSoundNames { get; set; } = new();

    public string? ImSoundOf(LibreMetaverse.UUID id) => ImSoundFor.TryGetValue(id.ToString(), out var s) ? s : null;

    /// <summary>A kept sound in words: a made one's name, an inventory one's.</summary>
    public string ImSoundWords(string sound) => !Sojourn.Access.Sound.ImSounds.IsAsset(sound, out _) ? sound
        : ImSoundNames.TryGetValue(sound, out var n) ? n : "a sound from your inventory";

    /// <summary>The inventory sounds someone has (asset keys).</summary>
    public HashSet<LibreMetaverse.UUID> ImSoundAssets() => ImSoundFor.Values
        .Select(v => Sojourn.Access.Sound.ImSounds.IsAsset(v, out var a) ? a : LibreMetaverse.UUID.Zero).Where(a => a != LibreMetaverse.UUID.Zero).ToHashSet();

    /// <summary>Someone's (or a group's) sound set, or with null the usual one again; an inventory sound with its name.</summary>
    public void SetImSound(LibreMetaverse.UUID id, string? sound, string? name = null)
    {
        var all = new Dictionary<string, string>(ImSoundFor);
        if (sound == null) all.Remove(id.ToString()); else all[id.ToString()] = sound;
        ImSoundFor = all;
        KeepNames(sound != null && name != null ? (sound, name) : null);
        Save();
    }

    /// <summary>An inventory sound someone has, renamed in her inventory: said by its new name.</summary>
    public void RenameImSound(string asset, string name)
    {
        KeepNames((asset, name));
        Save();
    }

    /// <summary>The inventory sounds' names: one added or renamed, those nobody has any more gone.</summary>
    public void KeepNames((string Asset, string Name)? also)
    {
        var names = ImSoundNames.Where(kv => ImSoundFor.ContainsValue(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
        if (also is { } a) names[a.Asset] = a.Name;
        ImSoundNames = names;
    }

    /// <summary>Set by the window: an inventory sound by name or by its item's or asset's key (the agent API's setting
    /// takes those), and word that the kept sounds changed (so a new one is fetched, and one nobody has let go).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public Func<string, (LibreMetaverse.UUID Asset, string Name)?>? FindInventorySound { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public Action? ImSoundsChanged { get; set; }

    public string EarconLevelName(string kind) => Earcons.TryGetValue(kind, out var v) ? v : EarconKinds.FirstOrDefault(k => k.Name == kind).Level ?? "off";
    /// <summary>The earcon's gain (0-1), 0 when off.</summary>
    public float EarconLevel(string kind) => Array.IndexOf(EarconLevels, EarconLevelName(kind)) is var i and > 0 ? LevelGains[i - 1] : 0;

    /// <summary>All of Sojourn Access's own sounds (walk cues, earcons, the beacon) together, apart from the world's sounds
    /// volume (world audio's App kind): 1 as made.</summary>
    public double SoundsVolume { get; set; } = 1;
    public static readonly string[] SoundsVolumes = { "25%", "50%", "75%", "100%", "150%", "200%" };
    public string SoundsVolumeName => $"{Math.Round(SoundsVolume * 100)}%";
    /// <summary>Degrees a tap of Left or Right turns (0: no steps, held turning only).</summary>
    public double WalkTurnStep => Walk.TryGetValue("turn_step", out var v) ? (v == "smooth" ? 0 : double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)) : 22.5;
    /// <summary>Degrees a second while Left or Right is held.</summary>
    public double WalkTurnRate => Walk.TryGetValue("turn_rate", out var v) ? double.Parse(v, System.Globalization.CultureInfo.InvariantCulture) : 90;
    /// <summary>A walk with no way around what's in the way ends in a teleport there (where the region allows it).</summary>
    public bool WalkSpeed => !Walk.TryGetValue("speed", out var v) || v == "on";
    /// <summary>How a warning while driving says where the thing is: side ("on the right", the default) or clock ("one
    /// o'clock"); the blind tester asked for the side and suggested the choice.</summary>
    public bool WalkDriveClock => Walk.TryGetValue("drive_where", out var v) && v == "clock";
    /// <summary>Degrees a tap of Left or Right turns a vehicle she drives (Walk/WalkMode.SeatTurn.cs); 0: off, a tap only
    /// a short press of its turn, as before (the blind tester's yes, #688).</summary>
    public double WalkDriveTurnStep => Walk.TryGetValue("drive_turn_step", out var v)
        ? (v == "off" ? 0 : double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)) : 22.5;
    /// <summary>Steering along the road (Walk/WalkMode.RoadDrive.cs, Shift+E in walk mode, //road). It was off and out of sight for
    /// ten days, "until the road model has read more of her real roads right", which only her driving them can show.</summary>
    public bool WalkRoadSteer => !Walk.TryGetValue("road_steer", out var v) || v == "on";
    /// <summary>Where on the road it steers: right (the default: keep right on roads 7 m wide or more, the middle on
    /// narrower), middle, or left (the same, mirrored). The blind tester's to choose once it reaches her.</summary>
    public string WalkRoadKeep => Walk.TryGetValue("road_keep", out var v) && v is "middle" or "left" ? v : "right";
    /// <summary>A route's drive keeps to the road's lane where its recorded track runs along a road the road model reads
    /// (Walk/WalkMode.RouteLane.cs), not to the recording's own line: a recording that weaves is driven straight. The blind
    /// tester's ask, of a route another tester recorded on a motorbike, weaving.</summary>
    public bool WalkRouteLane => !Walk.TryGetValue("route_lane", out var v) || v == "on";
    /// <summary>Road warnings of the edge while the app has the wheel (a route's drive, the road, following, waypoints): off
    /// by default, the blind tester's wish (487 "Edge on the right" and 121 "The road ends ahead" on one car ride, the app
    /// steering).</summary>
    public bool WalkRoadAppSteering => Walk.TryGetValue("road_app_steering", out var v) && v == "on";
    public bool WalkTeleportFallback => !Walk.TryGetValue("teleport_fallback", out var v) || v == "on";
    /// <summary>A seated crossing that held says the seat too ("Now in Region 32, still on Yule Flyer."); off, the region's
    /// name alone, the seat said only when the crossing went wrong (the blind tester's ask, #420).</summary>
    public bool WalkCrossingSeat => Walk.TryGetValue("crossing_seat", out var v) && v == "on";
    /// <summary>Always run (Radegast's and the viewer's Always Run): walk mode's arrows, //go and following run, not walk.</summary>
    public bool WalkAlwaysRun => Walk.TryGetValue("always_run", out var v) && v == "on";
    public void SetAlwaysRun(bool on)
    {
        Walk["always_run"] = on ? "on" : "off";
        Save();
    }
    /// <summary>A `//go`, a Walk to or the assistant's walk goes round people in its way (Commands.WalkPeople.cs): on unless turned
    /// off, when walks take no notice of people, as they did before 2026-11-09.</summary>
    /// <summary>On a route or a trail card, every walk, step and point said, not only what matters (Commands.Going).</summary>
    public bool WalkEveryStep => Walk.TryGetValue("every_step", out var v) && v == "on";
    public bool WalkRoundPeople => !Walk.TryGetValue("round_people", out var v) || v == "on";
    public void SetWalkRoundPeople(bool on)
    {
        Walk["round_people"] = on ? "on" : "off";
        Save();
    }
    /// <summary>At a show, set down among the audience (Commands.Audience.cs): a teleport to someone up on a stage before
    /// an audience, or their teleport offer landing her up there beside them. On unless turned off (a tester's friend's
    /// ask).</summary>
    public bool WalkAudience => !Walk.TryGetValue("audience", out var v) || v == "on";
    public void SetWalkAudience(bool on)
    {
        Walk["audience"] = on ? "on" : "off";
        Save();
    }
    /// <summary>Seated and moving, a line from the vehicle saying its track ends stops it (Walk/WalkMode.Stop.cs): on unless
    /// turned off (the blind tester's ask).</summary>
    public bool WalkTrackEnd => !Walk.TryGetValue("track_end", out var v) || v == "on";
    /// <summary>The person's own phrases that mean the track ends, beside WalkMode.TrackEndPhrases. Replaced whole, never
    /// changed in place (the network's thread reads it).</summary>
    public List<string> TrackEndPhrases { get; set; } = new();

    /// <summary>Which of Access's own defaults for the session's settings (vr-settings.json, shared code with the VR client,
    /// whose defaults suit a person looking, not listening) have been put in place: 0 none yet, 1 the parcel's music at
    /// 0.15 and the world's sounds at 0.5 of the viewer's levels, under the screen reader (the user's first run on Second
    /// Life, 2026-10-29: Firestorm Social Island's music drowned NVDA until turned down to 0.15).</summary>
    public int SessionDefaults { get; set; }
    public const float MusicDefault = 0.15f, SoundsDefault = 0.5f;

    /// <summary>Puts in place the session defaults not yet applied, once each, then keeps them in the session's settings
    /// file. A value is changed only while it's still the VR client's default: one the person chose is theirs (and once
    /// applied, a later choice of the old default is theirs too).</summary>
    public void ApplySessionDefaults(VrSettings s, string vrSettingsPath)
    {
        if (SessionDefaults >= 1) return;
        var vr = new VrSettings();
        if (s.MusicVolume == vr.MusicVolume) s.MusicVolume = MusicDefault;
        if (s.SoundsVolume == vr.SoundsVolume) s.SoundsVolume = SoundsDefault;
        s.Save(vrSettingsPath);
        SessionDefaults = 1;
        Save();
    }

    string _path = "";
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static AccessSettings Load(string baseDir)
    {
        var path = Path.Combine(baseDir, "access-settings.json");
        AccessSettings s;
        try { s = File.Exists(path) ? JsonSerializer.Deserialize<AccessSettings>(File.ReadAllText(path)) ?? new() : new(); }
        catch (Exception) { s = new(); }
        s._path = path;
        s._written = JsonSerializer.SerializeToNode(s, Json) as JsonObject;
        return s;
    }

    readonly object _saveLock = new();
    JsonObject? _written;   // the settings as this window last read or wrote them

    /// <summary>What this window has changed, into the file: another account's window (//newwindow) has the same one, so
    /// what it has changed since stays (written whole, a login in one window undid a mute made in the other). By way of a
    /// file beside it, so one cut off halfway never leaves the settings unreadable, which reads as none.</summary>
    public void Save()
    {
        try
        {
            lock (_saveLock)
            {
                var mine = (JsonObject)JsonSerializer.SerializeToNode(this, Json)!;
                var into = (JsonObject)mine.DeepClone();
                if (_written is { } was && InFile() is { } theirs)
                    foreach (var (name, value) in mine)
                        if (was.TryGetPropertyValue(name, out var had) && JsonNode.DeepEquals(value, had) && theirs.TryGetPropertyValue(name, out var now))
                            into[name] = now?.DeepClone();
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                var tmp = $"{_path}.{Environment.ProcessId}.tmp";
                File.WriteAllText(tmp, into.ToJsonString(Json));
                File.Move(tmp, _path, overwrite: true);
                _written = mine;
            }
        }
        catch (Exception) { /* a setting not kept isn't worth stopping for */ }
    }

    JsonObject? InFile()
    {
        try { return File.Exists(_path) ? JsonNode.Parse(File.ReadAllText(_path)) as JsonObject : null; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    public bool IsMuted(string source) { lock (Muted) return Muted.Contains(source); }

    /// <summary>Mutes or unmutes a source; true if it's muted now.</summary>
    public bool ToggleMuted(string source)
    {
        bool now;
        lock (Muted) { now = !Muted.Remove(source); if (now) Muted.Add(source); }
        Save();
        return now;
    }

    /// <summary>The switches on SojournSettings; changed: the app shows them again. view: the renderer out of sight,
    /// if one runs (its rate and size apply at once).</summary>
    public void Register(SettingsApi api, Action changed, Sojourn.Session.Offscreen.OffscreenRenderer? view = null,
        Sojourn.Session.Audio.WorldSounds? audio = null, (Func<float> Get, Action<float> Set)? drawDistance = null)
    {
        // how far the region sends what's around her, as the viewers' draw distance (the VR client's own row has the same
        // name): Objects nearby can't list past it. The blind tester wanted more than 125 m; a farther reach
        // costs memory, which her PC has little of, so the row says so rather than holding it back
        if (drawDistance is { } dd)
        {
            string[] reaches = { "64", "96", "128", "192", "256", "362", "512" };
            api.Add("draw_distance", new SettingsApi.Setting("access", "how far the region sends what's around you, metres (128 as the viewers "
                + "start; farther lets Objects nearby list farther, and uses more memory and network, so on a small PC raise it when you need it)",
                string.Join(", ", reaches), () => ((int)Math.Round(dd.Get())).ToString(),
                SettingsApi.Choice("draw_distance", reaches, i => { dd.Set(int.Parse(reaches[i])); changed(); })));
        }
        if (view != null)
        {
            (view.IdleHz, view.IdleSize) = (ViewRate, ViewSize);
            api.Add("access_view_rate", new SettingsApi.Setting("access", "Sojourn Access: frames a second the view out of sight draws "
                + "between pictures (it keeps touches on surfaces and the collision model current; more while the assistant works); "
                + "0 draws only when something needs it, for a slow PC", "0-10", () => ViewRate,
                SettingsApi.Number("access_view_rate", 0, 10, "", v => { view.IdleHz = ViewRate = Math.Round(v, 1); Save(); changed(); })));
            api.Add("access_view_size", new SettingsApi.Setting("access", "Sojourn Access: the longer side of those frames, pixels "
                + "(pictures for the assistant are drawn at their own size)", "256-1600", () => ViewSize,
                SettingsApi.Number("access_view_size", 256, 1600, " px", v => { view.IdleSize = ViewSize = (int)Math.Round(v); Save(); changed(); })));
        }
        foreach (var (cue, _, label) in WalkCues)
        {
            var name = cue;
            api.Add($"walk_{name}", new SettingsApi.Setting("access", $"Sojourn Access walk mode: {label}; how it reaches you: "
                + "both (a sound and a line for the screen reader), text, sound, or off", string.Join(", ", WalkModes), () => WalkMode(name),
                SettingsApi.Choice($"walk_{name}", WalkModes, i => { Walk[name] = WalkModes[i]; Save(); changed(); })));
            api.Add($"walk_{name}_volume", new SettingsApi.Setting("access", $"Sojourn Access walk mode: how loud the sound for {label} is",
                string.Join(", ", WalkLevels), () => WalkLevelName(name),
                SettingsApi.Choice($"walk_{name}_volume", WalkLevels, i => { Walk[name + "_volume"] = WalkLevels[i]; Save(); changed(); })));
        }
        foreach (var (kind, _, label) in EarconKinds)
        {
            var name = kind;
            api.Add($"earcon_{name}", new SettingsApi.Setting("access", $"Sojourn Access: the sound for {label} (the screen reader still "
                + "reads it as set by announce_*; F6 mutes the words, not these): off or how loud", string.Join(", ", EarconLevels),
                () => EarconLevelName(name), SettingsApi.Choice($"earcon_{name}", EarconLevels, i => { Earcons[name] = EarconLevels[i]; Save(); changed(); })));
        }
        api.Add("access_im_sounds", new SettingsApi.Setting("access", "Sojourn Access: a sound of its own for someone's IMs, or a "
            + "group's chat, in place of the usual one (at the IM's or group chat's level, earcon_im, earcon_group), by their key: "
            + "{\"KEY\": \"ocean wave\"}. The made sounds: " + Sojourn.Access.Sound.ImSounds.Names + "; or a sound item in her "
            + "inventory, by its name or its item's or asset's key (shaped to at most 2 seconds and the IM's loudness), read back as "
            + "{\"asset\": KEY, \"name\": NAME}, which is taken too. Setting merges: the keys given change, \"usual\" takes one back to "
            + "the usual sound", "an object", () => new JsonObject(ImSoundFor.Select(kv => KeyValuePair.Create(kv.Key,
                Sojourn.Access.Sound.ImSounds.IsAsset(kv.Value, out _)
                    ? (JsonNode?)new JsonObject { ["asset"] = kv.Value, ["name"] = ImSoundWords(kv.Value) } : kv.Value))), v =>
            {
                if (v is not JsonObject o) return "access_im_sounds is an object: {\"KEY\": \"ocean wave\"}";
                var all = new Dictionary<string, string>(ImSoundFor);
                var named = new List<(string Asset, string Name)>();
                foreach (var (key, val) in o)
                {
                    if (!LibreMetaverse.UUID.TryParse(key, out var id) || id == LibreMetaverse.UUID.Zero) return $"access_im_sounds: {key} isn't a key";
                    string? sound = null;
                    if (val is JsonObject kept && LibreMetaverse.UUID.TryParse(kept["asset"]?.GetValue<string>(), out var asset) && asset != LibreMetaverse.UUID.Zero)
                    {
                        sound = asset.ToString();
                        named.Add((sound, kept["name"]?.GetValue<string>() ?? FindInventorySound?.Invoke(sound)?.Name ?? "a sound from your inventory"));
                    }
                    else if (val is JsonValue j && j.TryGetValue<string>(out var words))
                    {
                        sound = Sojourn.Access.Sound.ImSounds.Find(words);
                        if (sound == null && FindInventorySound?.Invoke(words) is { } item)
                        {
                            sound = item.Asset.ToString();
                            named.Add((sound, item.Name));
                        }
                    }
                    if (sound == null)
                        return $"access_im_sounds: {key}'s isn't one of the made sounds ({Sojourn.Access.Sound.ImSounds.Names}), usual, or a sound item in her inventory by name or key";
                    if (sound.Length == 0) all.Remove(id.ToString()); else all[id.ToString()] = sound;
                }
                ImSoundFor = all;
                KeepNames(null);
                var names = new Dictionary<string, string>(ImSoundNames);
                foreach (var (a, n) in named) names[a] = n;
                ImSoundNames = names;
                Save();
                changed();
                ImSoundsChanged?.Invoke();
                return null;
            }));
        if (audio != null) audio.AppVolume = (float)SoundsVolume;
        api.Add("access_sounds_volume", new SettingsApi.Setting("access", "Sojourn Access: the volume of its own sounds (walk cues, earcons, "
            + "the beacon) apart from the world's (sounds_volume) and music (music_volume)", string.Join(", ", SoundsVolumes),
            () => SoundsVolumeName, SettingsApi.Choice("access_sounds_volume", SoundsVolumes, i =>
            {
                SoundsVolume = double.Parse(SoundsVolumes[i].TrimEnd('%'), System.Globalization.CultureInfo.InvariantCulture) / 100;
                if (audio != null) audio.AppVolume = (float)SoundsVolume;
                Save();
                changed();
            })));
        api.Add("walk_beacon_duck", new SettingsApi.Setting("access", "Sojourn Access: the world's sounds (engines, ambience; not "
            + "music or Access's own sounds) while a beacon is sounding, so it's heard over them", string.Join(", ", DuckChoices),
            () => BeaconDuckName, SettingsApi.Choice("walk_beacon_duck", DuckChoices, i => { Walk["beacon_duck"] = DuckChoices[i]; Save(); changed(); })));
        string[] steps = { "smooth", "10", "15", "22.5", "30", "45", "90" }, rates = { "45", "90", "135", "180" };
        api.Add("walk_turn_step", new SettingsApi.Setting("access", "Sojourn Access walk mode: degrees a tap of Left or Right turns "
            + "(smooth: only held turning); held, it turns smoothly", string.Join(", ", steps),
            () => Walk.TryGetValue("turn_step", out var v) ? v : "22.5", SettingsApi.Choice("walk_turn_step", steps, i => { Walk["turn_step"] = steps[i]; Save(); changed(); })));
        api.Add("walk_turn_rate", new SettingsApi.Setting("access", "Sojourn Access walk mode: degrees a second while Left or Right is held",
            string.Join(", ", rates), () => Walk.TryGetValue("turn_rate", out var v) ? v : "90",
            SettingsApi.Choice("walk_turn_rate", rates, i => { Walk["turn_rate"] = rates[i]; Save(); changed(); })));
        api.Add("access_describing", new SettingsApi.Setting("access", "Sojourn Access: who writes descriptions (Control+D, and "
            + "the assistant's describing): economy, Claude Haiku 5.5, about a tenth of a cent each; best, Claude Opus 5.5, closer "
            + "and surer on detail, about two cents each", string.Join(", ", DescribingChoices), () => Describing,
            SettingsApi.Choice("access_describing", DescribingChoices, i => { Describing = DescribingChoices[i]; Save(); changed(); })));
        api.Add("access_confirm_trash", new SettingsApi.Setting("access", "Sojourn Access: the person's own Delete in the inventory asks "
            + "before moving things to the Trash (off: they go at once, as in Radegast; deleting for good always asks)", "on, off", () => ConfirmTrash,
            SettingsApi.Switch("access_confirm_trash", on => { ConfirmTrash = on; Save(); changed(); })));
        api.Add("access_inventory_sort", new SettingsApi.Setting("access", "Sojourn Access: the order of things in each inventory "
            + "folder, and in searches: by name, or newest first (folders stay first, by name)", string.Join(", ", InventorySorts), () => InventorySort,
            SettingsApi.Choice("access_inventory_sort", InventorySorts, i => { InventorySort = InventorySorts[i]; Save(); changed(); InventorySortChanged?.Invoke(); })));
        api.Add("access_menu_order", new SettingsApi.Setting("access", "Sojourn Access: the order a script menu's buttons are read, "
            + "numbered (1 to 9, 0, minus, equals) and reached by Tab in, in Notices: as seen, the order sighted people see them "
            + "in any viewer, the top row first, left to right (the default); as listed, the order the script lists them, which "
            + "starts with the bottom row, as Radegast reads them (a paged menu whose script lists Back and Next first then "
            + "keeps them on the same keys on every page). The dialogs tool lists them in the same order",
            string.Join(", ", MenuOrders), () => MenuOrder,
            SettingsApi.Choice("access_menu_order", MenuOrders, i => { MenuOrder = MenuOrders[i]; Save(); changed(); MenuOrderChanged?.Invoke(); })));
        api.Add("walk_speed", new SettingsApi.Setting("access", "Sojourn Access: while seated on a moving vehicle, its speed said "
            + "when it settles at a new one (V says it any time)", "on, off", () => WalkSpeed,
            SettingsApi.Switch("walk_speed", on => { Walk["speed"] = on ? "on" : "off"; Save(); changed(); })));
        string[] driveWhere = { "side", "clock" };
        api.Add("walk_drive_where", new SettingsApi.Setting("access", "Sojourn Access: a warning while driving says where the thing "
            + "is as a side (\"on the right\", \"ahead\") or as a clock position (\"one o'clock\")", string.Join(", ", driveWhere),
            () => WalkDriveClock ? "clock" : "side",
            SettingsApi.Choice("walk_drive_where", driveWhere, i => { Walk["drive_where"] = driveWhere[i]; Save(); changed(); })));
        string[] driveSteps = { "off", "22.5", "45" };
        api.Add("walk_drive_turn_step", new SettingsApi.Setting("access", "Sojourn Access walk mode: driving something whose script "
            + "has your keys (not on rails), degrees a tap of Left or Right turns it: the turn held for you until it faces the next "
            + "point that far round the compass, then where it faces said; held, it turns while the key is down. off: a tap turns it "
            + "only while the key is down, as before", string.Join(", ", driveSteps),
            () => Walk.TryGetValue("drive_turn_step", out var v) ? v : "22.5",
            SettingsApi.Choice("walk_drive_turn_step", driveSteps, i => { Walk["drive_turn_step"] = driveSteps[i]; Save(); changed(); })));
        api.Add("walk_road_steer", new SettingsApi.Setting("access", "Sojourn Access walk mode: steering along roads (Shift+E, or "
            + "//road): the app steers what you drive along the road while you set the pace with Up and Down, Left and Right picking "
            + "the way at a junction; Shift+E again gives you the wheel. off: Shift+E doesn't start it", "on, off", () => WalkRoadSteer,
            SettingsApi.Switch("walk_road_steer", on => { Walk["road_steer"] = on ? "on" : "off"; Save(); changed(); })));
        string[] roadKeeps = { "right", "middle", "left" };
        api.Add("walk_road_keep", new SettingsApi.Setting("access", "Sojourn Access walk mode: steering along roads, where on the "
            + "road: right keeps to the right on roads 7 m wide or more and to the middle on narrower ones; middle, always the middle; "
            + "left, as right mirrored", string.Join(", ", roadKeeps), () => WalkRoadKeep,
            SettingsApi.Choice("walk_road_keep", roadKeeps, i => { Walk["road_keep"] = roadKeeps[i]; Save(); changed(); })));
        api.Add("walk_route_lane", new SettingsApi.Setting("access", "Sojourn Access: a recorded route's drive, where its track runs "
            + "along a road, keeps to the road's lane (the side walk_road_keep says) rather than the recording's own line, so a "
            + "recording that weaves is driven straight; where the track turns off at a junction, leaves the road or jumps, and where "
            + "the road isn't known, it follows the recording as ever. off: always the recording's line", "on, off", () => WalkRouteLane,
            SettingsApi.Switch("walk_route_lane", on => { Walk["route_lane"] = on ? "on" : "off"; Save(); changed(); })));
        api.Add("walk_road_app_steering", new SettingsApi.Setting("access", "Sojourn Access walk mode: road warnings of the road's edge "
            + "and its end ahead also while the app has the wheel (a route's drive, steering along the road, following someone, driving to "
            + "points), not only when you drive yourself. off: quiet while the app steers, as it keeps to the road itself", "on, off", () => WalkRoadAppSteering,
            SettingsApi.Switch("walk_road_app_steering", on => { Walk["road_app_steering"] = on ? "on" : "off"; Save(); changed(); })));
        api.Add("walk_crossing_seat", new SettingsApi.Setting("access", "Sojourn Access: crossing a border seated, also say you're "
            + "still on your seat (\"Now in Region 32, still on Yule Flyer.\"); off, only the region's name, and the seat only when the "
            + "crossing left you standing or unsure", "on, off", () => WalkCrossingSeat,
            SettingsApi.Switch("walk_crossing_seat", on => { Walk["crossing_seat"] = on ? "on" : "off"; Save(); changed(); })));
        api.Add("walk_track_end", new SettingsApi.Setting("access", "Sojourn Access: seated on something moving, when it says its "
            + "track ends (a train's \"No further track guide detected\" or \"No Guide found\"), an urgent sound and \"Track ends: "
            + "stopping.\", then it's stopped by its controls as Space in walk mode does", "on, off", () => WalkTrackEnd,
            SettingsApi.Switch("walk_track_end", on => { Walk["track_end"] = on ? "on" : "off"; Save(); changed(); })));
        api.Add("walk_track_end_phrases", new SettingsApi.Setting("access", "Sojourn Access: more phrases that mean a vehicle's track "
            + "ends, beside \"" + string.Join("\", \"", Sojourn.Access.Walk.WalkMode.TrackEndPhrases) + "\" (matched within what the vehicle says, "
            + "ignoring case); a list of words, [] for none", "a list", () => new JsonArray(TrackEndPhrases.Select(p => (JsonNode)p).ToArray()), v =>
            {
                if (v is not JsonArray a || a.Any(x => x is not JsonValue j || !j.TryGetValue<string>(out _)))
                    return "walk_track_end_phrases is a list of phrases, e.g. [\"end of line\"]";
                TrackEndPhrases = a.Select(x => x!.GetValue<string>().Trim()).Where(x => x.Length > 0).Distinct().ToList();
                Save();
                changed();
                return null;
            }));
        api.Add("walk_teleport_fallback", new SettingsApi.Setting("access", "Sojourn Access: a walk (//go, walk to, the assistant's) "
            + "with no way around what's in the way teleports there instead, where the region allows it", "on, off", () => WalkTeleportFallback,
            SettingsApi.Switch("walk_teleport_fallback", on => { Walk["teleport_fallback"] = on ? "on" : "off"; Save(); changed(); })));
        api.Add("walk_always_run", new SettingsApi.Setting("access", "Sojourn Access: always run, as the viewer's Always Run: walk "
            + "mode's arrows, //go and following run rather than walk (otherwise Shift with the arrows runs)", "on, off", () => WalkAlwaysRun,
            SettingsApi.Switch("walk_always_run", on => { SetAlwaysRun(on); changed(); })));
        api.Add("walk_every_step", new SettingsApi.Setting("access", "Sojourn Access: on a route or a trail card, every walk (Walking 4 metres, "
            + "Finished walking), step and next point said (off: notes, words on a card, waits, trouble and every tenth step or point; the rest "
            + "is in the nearby chat history)", "on, off", () => WalkEveryStep,
            SettingsApi.Switch("walk_every_step", on => { Walk["every_step"] = on ? "on" : "off"; Save(); changed(); })));
        api.Add("walk_round_people", new SettingsApi.Setting("access", "Sojourn Access: a walk by //go, Walk to or the assistant goes "
            + "round people in its way, standing or sitting (further round someone dancing), and stops short of someone it can't get "
            + "round (off: walks take no notice of people and may walk into them; following never goes round people)", "on, off", () => WalkRoundPeople,
            SettingsApi.Switch("walk_round_people", on => { SetWalkRoundPeople(on); changed(); })));
        api.Add("walk_audience", new SettingsApi.Setting("access", "Sojourn Access: at a show, set down among the audience: a "
            + "teleport to someone up on a stage (or a booth, anything raised) with an audience below around them, or taking their "
            + "teleport offer that lands you up there beside them, sets you down among the audience about 4 m from them, at the "
            + "audience's level, facing them, clear of people, and says where they are (off: a teleport to them lands beside them "
            + "on the stage, and an offer leaves you where it lands you)", "on, off", () => WalkAudience,
            SettingsApi.Switch("walk_audience", on => { SetWalkAudience(on); changed(); })));
        // a safeguard against programs on this PC, the assistant's among them: any caller may set it back to refuse, and
        // only the person lowers it to hello, in Alt+0 by their own key or Windows Hello (MainForm.AnswersRow)
        api.Add("access_answers_without_key", new SettingsApi.Setting("access", "Sojourn Access: for people who answer without a "
            + "keyboard's own keys, by a braille display's keys, dictation, an on-screen keyboard or switch access. Confirmations "
            + "(paying, giving, deleting), a script menu's or notice's keys, the ToS and typed replies count only keys pressed on a "
            + "physical keyboard, because a program on the PC (the assistant's included) can send keys too, and Windows marks those "
            + "the same as a braille display's or dictation's. refuse (the default; leave it if you use a keyboard): such answers are "
            + "refused. hello: such an answer is asked again by Windows Hello (face, fingerprint or PIN) and then counts. A "
            + "physical key answers either way. Only the person changes it to hello (Alt+0)", string.Join(", ", AnswersChoices), () => AnswersWithoutKey,
            v =>
            {
                int pick = -1;
                if (SettingsApi.Choice("access_answers_without_key", AnswersChoices, i => pick = i)(v) is { } bad) return bad;
                if (AnswersChoices[pick] == "hello" && AnswersWithoutKey != "hello")
                    return "access_answers_without_key: hello lowers a safeguard against programs, so the person turns it on themselves (Alt+0)";
                SetAnswersWithoutKey(AnswersChoices[pick]);
                changed();
                return null;
            }));
        api.Add("access_mute_all", new SettingsApi.Setting("access", "Sojourn Access: incoming lines not read out through the screen reader "
            + "(answers to the person's keys still are; F6)", "on, off", () => MuteAll,
            SettingsApi.Switch("access_mute_all", on => { MuteAll = on; Save(); changed(); })));
        api.Add("access_read_mine", new SettingsApi.Setting("access", "Sojourn Access: the person's own lines (said, whispered, shouted, "
            + "emotes, IMs) read back in the same words as others', nearby once the region has echoed them", "on, off", () => ReadMine,
            SettingsApi.Switch("access_read_mine", on => { ReadMine = on; Save(); changed(); })));
        api.Add("access_animated_by", new SettingsApi.Setting("access", "Sojourn Access: when something not the person's starts "
            + "animating them (a dance machine, a partner's or a group's dance HUD, a dance ball they sit on), changes to another, or "
            + "stops, it's said once (\"Dancing, from Kestrel's Dance HUD.\"), not at each new dance of a playlist; their own AO, "
            + "and what they wear or sit on that isn't named for dancing, aren't said (Control+Shift+N or //animations says what plays on them)",
            "on, off", () => AnimatedBy, SettingsApi.Switch("access_animated_by", on => { SetAnimatedBy(on); changed(); })));
        api.Add("access_im_sound_here", new SettingsApi.Setting("access", "Sojourn Access: an IM's sound (the usual one, or the person's "
            + "own from access_im_sounds) plays in the conversation the person is in too, not only for the others", "on, off", () => ImSoundHere,
            SettingsApi.Switch("access_im_sound_here", on => { ImSoundHere = on; Save(); changed(); })));
        api.Add("access_walk_history", new SettingsApi.Setting("access", "Sojourn Access: what walk mode says (its keys' answers, a vehicle's "
            + "speed and crossings) written in the nearby chat history too, to read back; its warnings as you go (walking or driving) and turns aren't", "on, off", () => WalkHistory,
            SettingsApi.Switch("access_walk_history", on => { WalkHistory = on; Save(); changed(); })));
        string[] logs = { "all", "conversations", "nearby", "off" };
        api.Add("access_chat_logs", new SettingsApi.Setting("access", "Sojourn Access: what's kept in chat logs on this PC, never sent anywhere: all chat, "
            + "conversations (IMs and group chat), nearby (nearby chat and the assistant's, no IMs or group chat), or off; nothing from a spell "
            + "of incognito either way", string.Join(", ", logs), () => ChatLogs,
            SettingsApi.Choice("access_chat_logs", logs, i => { ChatLogs = logs[i]; Save(); changed(); })));
        string[] peopleRanges = { "20", "50", "96", "200", "362", "512" };
        api.Add("access_people_range", new SettingsApi.Setting("access", "Sojourn Access: how far People nearby lists, metres (what's in view, then the map's "
            + "rough places, here and next door; Radegast's reaches 362)", string.Join(", ", peopleRanges), () => PeopleRange.ToString(),
            SettingsApi.Choice("access_people_range", peopleRanges, i => { PeopleRange = int.Parse(peopleRanges[i]); Save(); changed(); })));
        string[] ranges = { "10", "20", "30", "50", "75", "100", "125", "192", "256", "362", "512" };
        api.Add("access_objects_range", new SettingsApi.Setting("access", "Sojourn Access: how far Objects nearby lists, metres (the nearest "
            + "200 at most; nothing past how far the region sends what's around you, draw_distance, 128 m to begin with)", string.Join(", ", ranges), () => ObjectsRange.ToString(),
            SettingsApi.Choice("access_objects_range", ranges, i => { ObjectsRange = int.Parse(ranges[i]); Save(); changed(); })));
        Sojourn.Core.World.NameCache.Style = NameStyle;
        api.Add("access_names", new SettingsApi.Setting("access", "Sojourn Access: how people's names are said in chat, IMs, lists, "
            + "notices and profiles. plain: the display name in plain letters (fancy Unicode letters, small caps, upside-down text "
            + "and lookalikes from other alphabets read as the letters they stand for, symbols and emoji left out; the username "
            + "when no letters are left); both: that, and the username after it when they differ; written: the display name "
            + "exactly as written, as other viewers show it; username: the username alone. Typed names (//go, //follow, a "
            + "person's name in any command) match any of them", string.Join(", ", NamesChoices), () => Names,
            SettingsApi.Choice("access_names", NamesChoices, i =>
            {
                Names = NamesChoices[i];
                Sojourn.Core.World.NameCache.Style = NameStyle;
                Save();
                changed();
            })));
        api.Add("access_read_cut", new SettingsApi.Setting("access", "Sojourn Access: a line cut off by your typing said again once "
            + "the keys rest (off: only the review keys have it)", "on, off", () => ReadCut,
            SettingsApi.Switch("access_read_cut", on => { ReadCut = on; Save(); changed(); })));
        api.Add("access_script_errors", new SettingsApi.Setting("access", "Sojourn Access: errors from scripts in the person's own objects read out "
            + "and written in the nearby chat history (the same words at most once in half a minute)", "on, off", () => ScriptErrors,
            SettingsApi.Switch("access_script_errors", on => { ScriptErrors = on; Save(); changed(); })));
        api.Add("access_builders", new SettingsApi.Setting("access", "Sojourn Access: the builders' tab (Control+Shift+B), where "
            + "the person writes to the Claude sessions building Sojourn Access through Studio Quire's relay (with their token) and "
            + "their replies are read out like an IM; off: no tab, and the relay isn't asked for replies", "on, off", () => Builders,
            SettingsApi.Switch("access_builders", on => { Builders = on; Save(); changed(); BuildersChanged?.Invoke(); })));
        api.Add("access_timestamps",new SettingsApi.Setting("access", "Sojourn Access: a time before each line in the chat histories",
            "on, off", () => Timestamps, SettingsApi.Switch("access_timestamps", on => { Timestamps = on; Save(); changed(); })));
        api.Add("access_muted_sources", new SettingsApi.Setting("access", "Sojourn Access: conversations not read out (Shift+F6 in one); "
            + "set [] to read them all again", "a list", () => new JsonArray(Muted.Select(m => (JsonNode)m).ToArray()), v =>
            {
                if (v is not JsonArray a) return "access_muted_sources is a list (only [] clears it)";
                if (a.Count > 0) return "only [] (read them all again); a conversation is muted from inside it with Shift+F6";
                lock (Muted) Muted.Clear();
                Save();
                changed();
                return null;
            }));
    }
}
