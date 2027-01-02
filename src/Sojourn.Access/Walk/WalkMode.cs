using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using LibreMetaverse;
using Sojourn.Core;
using Sojourn.Core.Agents;
using Sojourn.Render.World;
using Sojourn.Session;
using Sojourn.Session.Control;
using Sojourn.Session.Collision;
using LQuaternion = LibreMetaverse.Quaternion;
using LVector3 = LibreMetaverse.Vector3;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

namespace Sojourn.Access.Walk;

/// <summary>
/// Walk mode (docs/access-app.md > Walk mode): the arrows move the avatar through the region's own movement (the
/// agent's control flags, as Radegast's 3D window and every viewer send them), never a local simulation; the local
/// collision model (Session's LocalCollision: no GPU needed) only tells the person what's around: footsteps by surface, a
/// warning before a bump, openings and doors beside them as they pass, a drop or water ahead, a sonar sweep on a key,
/// the heading on a key. A blind tester asked for this, after the audio game Shades of Doom.
/// Every cue is a sound and a line for the screen reader, each switchable and with its own
/// level (AccessSettings.Walk): sound is never the only channel. Seated on something, or with a script holding the
/// movement keys, the same arrows drive it (a vehicle, a horse, a boat) with feedback on speed, heading and what's
/// ahead. Runs on the window's thread (its 50 ms tick and key events); rays run on the thread pool and come back here. Written by Claude Opus 5.5.
/// </summary>
public sealed partial class WalkMode
{
    readonly SessionHost _host;
    readonly PersonOps _ops;
    readonly AccessSettings _set;
    readonly LocalCollision _rays;
    readonly Action<string> _say;
    public readonly CueSounds Sounds;
    AgentSession S => _host.Session;

    /// <summary>The walk pad has the focus: the arrows walk.</summary>
    public bool On { get; private set; }
    /// <summary>Stops whatever the app is walking by itself (a //go, a follow, a route) when the person takes over.</summary>
    public Action? StopOthers { get; set; }
    void OthersStop()
    {
        if (_leg is { } leg) leg.Halt = true;   // (flown to a point, or between two walks)
        StopOthers?.Invoke();
    }

    /// <param name="say">A cue's line or an answer: read out through the screen reader (cutting in) and kept for review.</param>
    public WalkMode(SessionHost host, PersonOps ops, AccessSettings set, LocalCollision rays, Action<string> say)
    {
        _host = host;
        _ops = ops;
        _set = set;
        _rays = rays;
        _say = say;
        Sounds = new CueSounds(host.Audio, () => S.Client?.Self.AgentID ?? UUID.Zero) { Relative = RelativeOf };
        if (host.Audio is { } audio) audio.Roof = RoofOver;   // dry under a roof under the sea (WalkMode.Roof.cs)
        ApplyFootsteps();
        HookChat();
        HookWalkNews();
        Bans = new BanLand(host.Session, Note);
        Rez = new RezLand(host.Session, Note);
    }

    /// <summary>The own footsteps are ours (by surface) unless the steps cue is off or text only.</summary>
    public void ApplyFootsteps()
    {
        if (_host.Audio is { } a) a.OwnFootsteps = !_set.WalkSound("steps");
    }

    // --- where the body is -----------------------------------------------------------------------------------------

    /// <summary>The avatar now: region, middle (dead-reckoned standing; on its seat seated), feet, the way it faces
    /// (radians, region frame, 0 east, counter-clockwise), its velocity (the vehicle's, seated), and the seat's linkset.</summary>
    public readonly record struct Body(ulong Region, string RegionName, Vector3 Pos, float Feet, float Yaw, Vector3 Vel, bool Flying,
        bool Sitting, IReadOnlySet<uint>? Linkset, string? SeatName);

    public Body? Me()
    {
        if (S.Client is not { Network.CurrentSim: { } sim } c) return null;
        var w = S.World.Region(S.GridKey, sim.Handle);   // (not S.Region: CurrentSim read again could be the next region)
        var av = w?.AvatarById(c.Self.AgentID);
        float half = av is { Scale.Z: > 1f and < 3.5f } ? av.Scale.Z / 2 : 0.95f;
        // the seat as the current region has the avatar: Self.SittingOn keeps the old region's local id after a
        // crossing until a full update for the avatar comes, so the seat wasn't found and the listener jumped
        uint seatId = av is { ParentID: not 0 } ? av.ParentID : c.Self.SittingOn;
        if (seatId != 0 && w != null && av != null && w.Prims.TryGetValue(seatId, out var seat))
        {
            var root = S.Objects.RootOf(w, seat);
            var set = SeatLinkset(w, root.LocalID);
            var at = InItsFrame(c, sim, root.LocalID, w.RegionPosition(av));   // (WalkMode.SeatFrame.cs)
            var rot = w.RegionRotation(av);
            var name = root.Properties?.Name is { Length: > 0 } n && n != "Object" ? n : null;
            var rv = V(root.Velocity);
            // a seat moved by its script (llSetPos, keyframes) has no velocity of its own: go by how it moves. One that
            // gives its own (a physical vehicle) is taken at its word, "still" too: the stop's last update moves it the
            // last of the way, which read as a velocity for 0.8 s after it stopped, as it had standing until 2026-11-24
            long now = Environment.TickCount64;
            var seatKey = (sim.Handle, root.LocalID);
            if (new Vector2(rv.X, rv.Y).Length() >= 0.05f) (_ownVelSeat, _ownVelAt) = (seatKey, now);
            else if (now - _rawAt < 800 && !(_ownVelSeat == seatKey && now - _ownVelAt < 3000)) rv = _estVel;
            return new Body(sim.Handle, sim.Name, V(at), at.Z - half, YawOf(rot), rv, false, true, set, name);
        }
        // standing, the region's word on the velocity is taken as it comes, "still" too, never one from how far its last
        // update moved her: that was the way she came to a stop, or a teleport, and carried on by it she ran up to 2.4 m
        // past a stop for 0.8 s (the walk logs of eight test runs: after nearly every stop and short teleport, never on
        // a walk). Where the region leaves a velocity out is a seat its script moves (above).
        var pos = V(S.Motion.Position(c));
        return new Body(sim.Handle, sim.Name, pos, pos.Z - half, YawOf(c.Self.Movement.BodyRotation), V(c.Self.Velocity), c.Self.Movement.Fly, false, null, null);
    }

    sealed record SeatSet(Sojourn.Core.World.RegionWorld World, uint Root, long At, HashSet<uint> Set);
    SeatSet? _seatSet;

    /// <summary>The seat's linkset (its root and children), found again at most once a second: Me() runs several times
    /// a tick, and a scan of a busy region's prims each time (seated on a train for hours) was the app's largest garbage.</summary>
    HashSet<uint> SeatLinkset(Sojourn.Core.World.RegionWorld w, uint root)
    {
        long now = Environment.TickCount64;
        if (_seatSet is { } k && k.World == w && k.Root == root && now - k.At < 1000) return k.Set;
        var set = new HashSet<uint> { root };
        foreach (var (id, p) in w.Prims) if (p.ParentID == root) set.Add(id);
        _seatSet = new SeatSet(w, root, now, set);
        return set;
    }

    LVector3 _raw;
    long _rawAt;
    Vector3 _estVel;
    // the seat that last gave a velocity of its own, and when (Me())
    (ulong Region, uint Root) _ownVelSeat;
    long _ownVelAt;
    static readonly StreamWriter? WalkLog = OpenLog();

    static StreamWriter? OpenLog()
    {
        // SOJOURN_WALK_LOG=path: a line per probe (positions, velocities, what the rays met), for tuning the cues
        if (Environment.GetEnvironmentVariable("SOJOURN_WALK_LOG") is not { Length: > 0 } path) return null;
        try { return new StreamWriter(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true }; }
        catch (Exception) { return null; }
    }

    public static void Log(string line) { if (WalkLog != null) lock (WalkLog) WalkLog.WriteLine($"{Environment.TickCount64} {line}"); }
    /// <summary>The walk log is on (SOJOURN_WALK_LOG): a line only it would get is worth making.</summary>
    public static bool Logging => WalkLog != null;

    /// <summary>The velocity from the positions the region sends (each tick on the window's thread): seated, a fallback
    /// for a seat whose reported velocity says still while it moves.</summary>
    void Track()
    {
        if (S.Client is not { } c) return;
        var raw = c.Self.SimPosition;
        if (S.Region is { } w && w.AvatarById(c.Self.AgentID) is { } av && (av.ParentID != 0 || c.Self.SittingOn != 0))
            raw = w.RegionPosition(av);
        long now = Environment.TickCount64;
        if (raw == _raw) return;
        float dt = (now - _rawAt) / 1000f;
        var d = V(raw - _raw);
        _estVel = _rawAt != 0 && dt is > 0.03f and < 3f && d.Length() < 20 ? d / dt : Vector3.Zero;
        _raw = raw;
        _rawAt = now;
    }

    LibreMetaverse.GridClient? _watched;

    /// <summary>For the walk log: every update the current region sends of her own avatar, full or terse, and its sit
    /// answers, as they come (a sit from one kart straight onto another left Client.Self standing at the seat's offset
    /// in the scripted test).</summary>
    void WatchSelf()
    {
        if (S.Client is not { } c || ReferenceEquals(c, _watched)) return;
        _watched = c;
        c.Objects.AvatarUpdate += (_, e) =>
        {
            if (e.Avatar.ID == c.Self.AgentID)
                Log($"self full update from {e.Simulator.Name}: parent {e.Avatar.ParentID} at {e.Avatar.Position}; SittingOn {c.Self.SittingOn}");
        };
        c.Objects.TerseObjectUpdate += (_, e) =>
        {
            if (e.Update.Avatar && e.Update.LocalID == c.Self.LocalID && ReferenceEquals(e.Simulator, c.Network.CurrentSim))
                Log($"self terse update from {e.Simulator.Name}: at {e.Update.Position}; SittingOn {c.Self.SittingOn}, RelativePosition {c.Self.RelativePosition}");
        };
        c.Self.AvatarSitResponse += (_, e) => Log($"sit response: object {e.ObjectID}, offset {e.SitPosition}");
    }

    static Vector3 V(LVector3 v) => new(v.X, v.Y, v.Z);
    static float YawOf(LQuaternion q)
    {
        var f = LVector3.UnitX * q;
        return MathF.Atan2(f.Y, f.X);
    }

    static Vector3 Dir(float yaw) => new(MathF.Cos(yaw), MathF.Sin(yaw), 0);

    /// <summary>A compass bearing (0 north, clockwise) for a yaw.</summary>
    static double Compass(float yaw) => Bearings.Norm(90 - yaw * 180 / Math.PI);

    /// <summary>Where a cue about a direction plays: a metre from the head that way (global).</summary>
    Vector3d? Around(Body b, float yaw)
    {
        var head = b.Pos + new Vector3(0, 0, 0.7f) + Dir(yaw);
        Utils.LongToUInts(b.Region, out var gx, out var gy);
        return new Vector3d(gx + head.X, gy + head.Y, head.Z);
    }

    void Cue(string cue, CueSounds.Cue sound, string? text, Body? b = null, float? yaw = null)
    {
        if (_set.WalkSound(cue)) Sounds.Play(sound, _set.WalkLevel(cue), b is { } body && yaw is { } y ? Around(body, y) : null);
        if (text == null || !_set.WalkText(cue)) return;
        if (cue == "switch") History(text);
        // warnings and turns are said at once whatever is being said; the rest that come by themselves let a switch's line finish.
        // Of these only a route's steps go in the history (a switch's is written above): warnings (what's ahead, drops and
        // water, openings and doors passed, what a vehicle nears) and turns repeat as she goes.
        if (cue is "vehicle" or "walls" or "turns") Line(text, history: false);
        else ByItself(text, heardOut: cue == "switch", history: cue == "route");
    }

    /// <summary>A line for the screen reader (and the pad's own text, for anyone looking); in the nearby chat history
    /// too with Alt+0's "Walk mode's answers in the chat history" (WalkHistory), unless <paramref name="history"/> is false.</summary>
    void Line(string text, bool history = true)
    {
        if (history && _set.WalkHistory) History(Sojourn.Core.Access.LineSources.Plain(text));
        // (someone's words in it, marked for the log: a waypoint card's)
        var marked = text;
        text = Sojourn.Core.Access.LineSources.Plain(text);
        Kept(text);
        // an answer to her key while a switch's line is being heard: what comes by itself waits for that answer too
        lock (_after) if (Environment.TickCount64 < _quietUntil) _quietUntil = Math.Max(_quietUntil, Environment.TickCount64 + Hearing(text));
        (marked == text ? _say : Quote ?? _say)(marked);
        Lines?.Invoke(text);
    }

    /// <summary>A line holding someone's marked words said (as _say, the log leaving out just those).</summary>
    public Action<string>? Quote { get; set; }

    /// <summary>A line written in the nearby chat history (MainForm's ForHistory), once: a seated crossing's and a switch's
    /// are written whatever WalkHistory says, and then said through Line too, so the same words within 10 s aren't
    /// written again (a key pressed twice for the same answer, too).</summary>
    void History(string text)
    {
        long now = Environment.TickCount64;
        lock (_written)
        {
            if (_written.TryGetValue(text, out var at) && now - at < 10_000) return;
            if (_written.Count > 50) foreach (var old in _written.Where(kv => now - kv.Value >= 10_000).Select(kv => kv.Key).ToList()) _written.Remove(old);
            _written[text] = now;
        }
        ForHistory?.Invoke(text);
    }

    readonly Dictionary<string, long> _written = new();

    // A switch's line is heard out before the next line walk mode says by itself (the seated crossing, the speed, the
    // next switch): each is an answer to the reader, and an answer cuts off what's being said. On 0.1.0.835 both switch
    // lines before the blind tester's wrong turn were cut within a second, by "Guide, 15 metres." and "Now in Region 31,
    // still on Zephyr." (her log of one day, 21:37). Her own keys' answers, warnings and "Track ends" still cut in.
    long _quietUntil;
    bool _quietForSwitch;   // what's being heard out is a switch's line (else a waiting line's: a switch's may cut in)
    readonly Queue<(string Text, bool Switch, bool History, long At)> _after = new();

    /// <summary>A line that comes by itself: said now, or once the switch line before it has been heard out (and any
    /// waiting before it, each in turn). heardOut: a switch's line, which nothing by itself cuts off, and which cuts in on
    /// any other waiting line's turn.</summary>
    void ByItself(string text, bool heardOut = false, bool history = true)
    {
        long now = Environment.TickCount64;
        lock (_after)
        {
            bool wait = heardOut ? now < _quietUntil && _quietForSwitch : now < _quietUntil || _after.Count > 0;
            if (wait)
            {
                if (_after.Count < 6) _after.Enqueue((text, heardOut, history, now));
                return;
            }
            if (heardOut) { _quietUntil = now + Hearing(text); _quietForSwitch = true; }
        }
        Line(text, history);
    }

    /// <summary>Each tick: the next waiting line, once the one before has been heard out (each heard out in turn).</summary>
    void AfterTick(long now)
    {
        string text;
        bool history;
        lock (_after)
        {
            // (one waiting past 8 s is old news: a teleport, or the walk pad gone meanwhile)
            while (_after.Count > 0 && now - _after.Peek().At > 8000) _after.Dequeue();
            if (_after.Count == 0 || now < _quietUntil) return;
            (text, _quietForSwitch, history, _) = _after.Dequeue();
            _quietUntil = now + Hearing(text);
        }
        Line(text, history);
    }

    /// <summary>About how long the reader takes to say a line at a quick voice (30 ms a character, as the lines cut by
    /// typing are judged: MainForm.CutLines.cs), at least a second.</summary>
    static long Hearing(string text) => Math.Clamp(text.Length * 30L, 1000, 6000);

    /// <summary>The last line walk mode said (the status and sweep ops).</summary>
    public string? LastLine => Shown(_last);
    /// <summary>The last twenty lines walk mode said (the status op).</summary>
    public string[] RecentLines { get { lock (_recent) return _recent.Select(Shown).OfType<string>().ToArray(); } }
    volatile SaidIn? _last;   // (a reference, whole: the agent API reads it off the walk's thread)
    readonly Queue<SaidIn> _recent = new();

    /// <summary>A line said, with the incognito spell it was said in (0: none).</summary>
    sealed record SaidIn(string Line, int Spell);

    /// <summary>A line said, for the agent API as it's given: one from an incognito spell only while that spell lasts and
    /// lets the assistant see, as IM lines from one are (PrivateMode.ShownSpell). Until Neon's audit, 2027-01-01, the
    /// status op's last_line and lines kept a spell's (names of things, people and places said) after it.</summary>
    string? Shown(SaidIn? said) => said is { } s && S.Private.ShownSpell(s.Spell) ? s.Line : null;

    /// <summary>A line said kept as the last (and among the recent twenty, unless <paramref name="recent"/> is false).</summary>
    void Kept(string text, bool recent = true)
    {
        var said = new SaidIn(text, S.Private.Spell);
        _last = said;
        if (recent) lock (_recent) { _recent.Enqueue(said); while (_recent.Count > 20) _recent.Dequeue(); }
    }

    /// <summary>The surface underfoot as last probed (ground, water, wood, stone ...), or null.</summary>
    public string? Surface => _surface;
    public event Action<string>? Lines;

    // --- the tick --------------------------------------------------------------------------------------------------

    long _lastTick;

    /// <summary>The window's 50 ms tick: the listener, held keys to the region, footsteps, the cues' rays.</summary>
    public void Tick()
    {
        long now = Environment.TickCount64;
        double dt = _lastTick == 0 ? 0.05 : Math.Clamp((now - _lastTick) / 1000.0, 0, 0.25);
        _lastTick = now;
        if (Logging) WatchSelf();
        Track();
        if (Me() is not { } b) { _seatSeen = null; return; }
        SeatFrameTick(b, now);
        _seatSeen = b.Sitting ? new SeatSeen(b, now, _railTrack != null || Throttle != null, KeysKept) : null;
        Listen(b);
        _rays.Riding = b.Sitting && Speed(b) > 3f ? b.Vel : null;
        StopTick(b, now);
        AirTick(b, now);
        BanTick(b, now);
        RezTick(b, now);
        ConvoyTick(b, now);
        HandLiftTick(b, now);
        RouteEndTick(now);
        LegTick(b, now);
        SeatTurnTick(b, now);
        Drive(b, dt, now);
        Steps(b, dt);
        Distance(b, now);
        Probe(b, now);
        Crossing(b, now);
        OffTick(b, now);
        SeatKeysTick(b, now);
        BeaconTick(b, now);
        SwitchTick(b, now);
        PutTick(b, now);
        AfterTick(now);
        Recorder?.Tick(Reported(b), now);
        Ride?.Tick(b, now);
    }

    /// <summary>A ride being recorded, or the last one (RideRecorder), fed each tick.</summary>
    public RideRecorder? Ride { get; set; }
    /// <summary>The ride keys (C, Shift+C) as `//ride`'s words, for the window.</summary>
    public Action<string>? RideKey { get; set; }

    /// <summary>The body where the region last said it is and at the velocity it last said, standing (not carried on
    /// between its updates: a route keeps only where she's been, and one recorded from an estimate run on past a stop
    /// kept turns that were never walked); seated, as it is.</summary>
    public Body Reported(Body b)
    {
        if (b.Sitting || S.Client is not { } c) return b;
        var r = V(c.Self.SimPosition);
        return b with { Pos = r, Feet = b.Feet + (r.Z - b.Pos.Z), Vel = V(c.Self.Velocity) };
    }

    /// <summary>A route being recorded (RouteRecorder), fed each tick.</summary>
    public RouteRecorder? Recorder { get; set; }
    /// <summary>Recording keys (R, Shift+R, P, N, Backspace) as `//record`'s words, for the window (it asks names and notes).</summary>
    public Action<string>? RecordKey { get; set; }
    /// <summary>Something touched by T, by its name (a route being recorded keeps it).</summary>
    public event Action<string>? Touched;

    /// <summary>A route's point kept: its tick, and its line where the route cue's text is on.</summary>
    public void PointCue(string text) => Cue("route", CueSounds.Cue.RoutePoint, text);
    /// <summary>Something a route being recorded leaves out: said whatever the route cue is set to, with no tick (a tick
    /// says a point was kept).</summary>
    public void LeftOut(string text) => ByItself(text);

    /// <summary>World audio and voice hear from the avatar's head, facing where it faces (Access has no camera of its
    /// own; without this nothing placed in the world played at all).</summary>
    void Listen(Body b)
    {
        var pose = new CameraPose(b.Region, b.Pos + new Vector3(0, 0, 0.7f), Dir(b.Yaw), false);
        _host.Audio?.Listen(pose);
        _host.Voice?.Voice.SetListener(pose.Region, pose.Position, pose.Forward, Vector3.UnitZ);
    }

    static float Speed(Body b) => new Vector2(b.Vel.X, b.Vel.Y).Length();

    // --- footsteps ---------------------------------------------------------------------------------------------------

    double _phase;
    string? _surface, _toldSurface;
    long _surfaceAt;

    void Steps(Body b, double dt)
    {
        float speed = Speed(b);
        if (b.Flying || b.Sitting || speed < 0.4f || Environment.TickCount64 - _surfaceAt > 1500 || _surface == null) { _phase = 0.5; return; }
        bool running = speed > 4.2f;
        // a footfall every half stride, as the viewer times them: ~0.5 s walking at 3.2 m/s, ~0.33 s running at 5.1
        double period = running ? 0.33 * Math.Clamp(5.1 / speed, 0.7, 1.5) : 0.5 * Math.Clamp(3.2 / speed, 0.7, 1.8);
        _phase += dt / period;
        if (_phase < 1) return;
        _phase -= Math.Floor(_phase);
        var sound = _surface switch
        {
            "wood" => CueSounds.Cue.StepWood, "stone" => CueSounds.Cue.StepStone, "metal" => CueSounds.Cue.StepMetal,
            "glass" => CueSounds.Cue.StepGlass, "water" => CueSounds.Cue.StepWater, "ground" => CueSounds.Cue.StepGround,
            _ => CueSounds.Cue.StepSoft,
        };
        // at the feet, a little ahead: placed, so they sit under the person rather than inside the head
        if (_set.WalkSound("steps"))
        {
            Utils.LongToUInts(b.Region, out var gx, out var gy);
            var feet = b.Pos + Dir(b.Yaw) * 0.3f;
            Sounds.Play(sound, _set.WalkLevel("steps"), new Vector3d(gx + feet.X, gy + feet.Y, b.Feet));
        }
        if (_surface != _toldSurface)
        {
            if (_toldSurface != null && _set.WalkText("steps")) Line($"On {_surface}.");
            _toldSurface = _surface;
        }
    }

    static string Material(Primitive p) => p.PrimData.Material switch
    {
        LibreMetaverse.Material.Stone => "stone", LibreMetaverse.Material.Metal => "metal", LibreMetaverse.Material.Glass => "glass",
        LibreMetaverse.Material.Wood => "wood", LibreMetaverse.Material.Flesh => "flesh", LibreMetaverse.Material.Plastic => "plastic",
        LibreMetaverse.Material.Rubber => "rubber", _ => "wood",
    };
}
