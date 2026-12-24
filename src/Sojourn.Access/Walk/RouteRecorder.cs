using System.Globalization;
using LibreMetaverse;
using Sojourn.Session.Collision;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

namespace Sojourn.Access.Walk;

/// <summary>
/// Routes recorded by walking them (M3; docs/access-app.md > Walk mode > Recording a route): while it records, the walk
/// becomes a route of Radegast's `//go xyz` lines in the form the blind tester and another person write and share, kept
/// only where they matter, so a route played by `//route` (Commands) or pasted a line at a time into Radegast goes the
/// same way. However the avatar moves (the arrows, `//go`, a follow, a ride, a teleport), the points come from where it
/// goes:
/// - a turn or a change of level: the track kept as straight stretches, a point where the stretch from the last point
///   would stray more than 0.8 m from where she walked (heights counting half again, so the top of a stair is kept);
/// - a doorway or a narrow opening walked through: rays alongside the stretch just walked meeting something on both
///   sides within 1.1 m while the way itself was clear;
/// - a region crossed on foot: the last point before the border and the first after it;
/// - a teleport: `//go tp xyz` within the region, else `//tp` and its SLurl;
/// - sitting (`//sit NAME`, when the seat has a name) and standing; a seat that moved her more than 5 m (a ride) leaves
///   a note and a `//pause` as long as the ride took before `//stand`; one she drove (it had her keys, by her arrows or
///   driving after someone, and runs on no rails or throttle) leaves a `//drive` line instead, the way it went and how
///   fast (DriveTrack), which a played route drives again (for the blind tester's grid drive with jumps),
///   leaving out the stops she made only because the one she drove after had stopped close ahead; so does a ride
///   someone else drives (WalkMode.WhoDrives), for her to drive herself on her own vehicle, or any ride she says to keep
///   so (`//record drive`; `//record ride` the other way), what it's kept as said once it's gone 20 m;
/// - things touched on the way (`//touch NAME` and a `//pause 2` for a door to swing), and notes she adds (plain lines,
///   which `//route` reads out);
/// - waits (`//pause` lines, ten minutes at most a line): one she asks for, or a pause gone on from where it began, as
///   long as it lasted (the blind tester stood listening in a forest at six pauses and expected the route to).
/// Each `//go xyz` is in the coordinates of the region the step before it ended in, as a played route will be in that
/// region when it starts the line (so across a border they run past 256 or below 0); Z is written only where the level
/// changed by more than a metre (otherwise `//go xyz` keeps her height, as her routes do). Runs on the window's thread
/// (walk mode's tick); the doorway rays come back there. Written by Claude Opus 5.5.
/// </summary>
public sealed class RouteRecorder
{
    public enum Kind { Go, Teleport, Sit, Stand, Touch, Note, Wait, Drive }

    /// <summary>One thing in the route. Region and Pos: where she was (the region it happened in, its frame; a drive's
    /// end); Text: the seat, the thing touched or the note; Secs: for a stand after a ride, how long it took (for a drive
    /// someone else drove, how long she sat), for a wait how long it is; Why: what kept a point; Track: a drive's (a ride's
    /// way too, on its stand, so it can be kept as a drive after all); Driver: for a drive someone else drove, who ("" not
    /// known), null for hers; on a ride's stand, who was aboard.</summary>
    public sealed record Step(Kind Kind, ulong Region, string RegionName, Vector3 Pos, string? Text = null, int Secs = 0, string? Why = null,
        DriveTrack? Track = null, string? Driver = null);

    /// <summary>A drive being recorded: the seat's samples since she sat (or went on after a pause), the body at the last,
    /// how far it went and how many of its moves the seat was hers to drive, someone else aboard drove it (and who, and who
    /// else was aboard), or it ran on rails or a throttle; Shift, the pauses gone on from where they began taken out of its
    /// times (its samples' T is the clock less it), so a pause is neither a stop nor a slow stretch.</summary>
    sealed class DriveSamples
    {
        public readonly List<DriveTrack.Sample> Raw = new();
        public WalkMode.Body Last;
        public int Moves, Driven, Ridden, OwnWay;
        public string? Driver, Aboard;
        public double Along, Reach;   // (Reach: the farthest it's been from where it started)
        public long RejectSince, Shift;

        /// <summary>Gone somewhere: over 5 m along and out of a stop's reach of where it began (turning a vehicle she sits
        /// on swings the seat round its root, metres of moves without going anywhere: a //record then made a track of one
        /// point).</summary>
        bool Went => Raw.Count >= 2 && Along >= 5 && Reach > DriveTrack.StillWithin;

        /// <summary>A drive to keep: gone somewhere, the seat hers to drive for most of its moves.</summary>
        public bool IsDrive => Went && Driven * 2 >= Moves;

        /// <summary>A ride kept as a drive: gone somewhere, not hers to drive, and as she said (<paramref name="keepAs"/>),
        /// else someone else aboard drove it for most of its moves, off rails and throttles.</summary>
        public bool IsRidden(bool? keepAs) => Went && Driven * 2 < Moves && (keepAs ?? (Ridden * 2 >= Moves && OwnWay * 4 < Moves));
    }

    const float Tolerance = 0.8f;      // a stretch may stray this far from the walk before a point is kept
    const float HeightWeight = 1.5f;   // heights count half again: stairs and ramps keep their ends
    const float MinGap = 1.0f;         // no two points nearer than this
    const float Sample = 0.3f;         // the track: a sample each 0.3 m
    const float SideReach = 1.1f;      // a doorway: something on both sides within this of the way
    const float Jump = 12f;            // further than this between two ticks: a teleport or a region's change, not a step
    const float Crossed = 15f;         // a region changed and it settled within this of where she was: walked across
    const float SameSpot = 2f;         // went on within this of where she paused: the same spot, and the route waits there
    const float SameSeatSpot = 5f;     // ... on the seat of a drive, within this: the drive carries on as one, the pause left out
    const float TellRide = 20f;        // a ride not hers to drive: what it's kept as said once it's gone this far
    public const int MaxWait = 3600;   // a wait is an hour at most

    readonly WalkMode _walk;
    readonly LocalCollision _rays;
    readonly List<Step> _steps = new();
    readonly List<Vector3> _track = new();   // since the last point, in _trackRegion's frame; [0] is the last point
    ulong _trackRegion;
    WalkMode.Body? _prev;
    (WalkMode.Body From, ulong Region, long SettleFrom)? _jump;
    bool _seated;
    long _satAt;
    Vector2 _satFrom;
    string? _seat;
    float _walked;
    Vector3? _doorFrom;
    bool _doorBusy;
    (ulong Region, string RegionName, Vector3 Pos, long At)? _pausedAt;   // where and when the pause began (none: a wait stands for it, or no pause)
    DriveSamples? _drive;   // seated: the seat's moves since she sat or went on, a drive if she drove it
    bool _droveThisSit;     // a drive kept since she sat (so standing up writes no ride's wait)
    bool? _keepAs;          // her word for the seat she's on: kept as a drive (true) or a ride (false); null, by who drives it
    bool _keptSaid;         // what the ride she's on is kept as has been said
    string? _heldBehind;    // the one she drove after, a stop waited behind whom was left out of a drive (the save says)
    // paused on a drive: its samples and the step it was kept as (and whether one was kept before it this sit), so going on
    // from about there on the same seat, nothing kept since, takes the step back and carries the drive on
    (DriveSamples Samples, Step Step, bool DroveBefore)? _heldDrive;

    public RouteRecorder(WalkMode walk, LocalCollision rays)
    {
        _walk = walk;
        _rays = rays;
    }

    /// <summary>Where the avatar is as the region last said (WalkMode.Reported).</summary>
    WalkMode.Body? Here() => _walk.Me() is { } b ? _walk.Reported(b) : null;

    public bool On { get; private set; }
    public bool Paused { get; private set; }
    public IReadOnlyList<Step> Steps => _steps;
    public float Walked => _walked;
    /// <summary>The region it started in (a name for the route).</summary>
    public string? StartRegion => _steps.Count > 0 ? _steps[0].RegionName : null;

    /// <summary>Starts recording where the avatar is; false when it doesn't know where that is yet.</summary>
    public bool Start()
    {
        if (Here() is not { } b) return false;
        _steps.Clear();
        On = true;
        Paused = false;
        _pausedAt = null;
        _walked = 0;
        _jump = null;
        AddStep(new Step(Kind.Go, b.Region, b.RegionName, b.Pos, Why: "the start"));
        _seated = false;
        (_drive, _droveThisSit, _heldDrive, _heldBehind) = (null, false, null, null);
        if (b.Sitting) SatDown(b, Environment.TickCount64);
        Restart(b);
        return true;
    }

    public void Discard()
    {
        On = Paused = false;
        _pausedAt = null;
        _steps.Clear();
        _track.Clear();
        (_drive, _droveThisSit, _heldDrive, _heldBehind) = (null, false, null, null);
    }

    /// <summary>Stops sampling, keeping where she is as a point (seated, the drive so far), and where and when for a wait
    /// if she goes on here. Drive: it paused a drive (going on from about here on the same seat carries it on); Moving: the
    /// vehicle going at the time, so what she rides while paused is left out of the route.</summary>
    public (bool Drive, bool Moving) Pause()
    {
        if (!On || Paused) return (false, false);
        bool drive = false, moving = false;
        if (Here() is { } b)
        {
            if (!b.Sitting) KeepHere(b, "where you paused");
            else
            {
                var (samples, drove) = (_drive, _droveThisSit);
                if (CloseDrive() is { } step && samples != null)
                {
                    _heldDrive = (samples, step, drove);
                    drive = true;
                    moving = new Vector2(b.Vel.X, b.Vel.Y).Length() > 1f;
                }
            }
            _pausedAt = (b.Region, b.RegionName, b.Pos, Environment.TickCount64);
        }
        Paused = true;
        return (drive, moving);
    }

    /// <summary>How long the recording has been paused, in seconds (0 when it isn't, or a wait stands for the pause).</summary>
    public int PausedSecs => Paused && _pausedAt is { } p ? (int)((Environment.TickCount64 - p.At) / 1000) : 0;

    /// <summary>Goes on after a pause. Where it began (within 2 m): a wait there as long as the pause, rounded (Wait, the
    /// seconds; 0 if it was under half a second). From a far place (another region, or over 30 m), by a teleport, since
    /// the route can't know the way; otherwise a walk from the last point to here. Said: the words for a walk or a
    /// teleport.</summary>
    public (int Wait, string Said) Resume()
    {
        if (!On || !Paused) return (0, "");
        if (Here() is { } up) StoodWhilePaused(up);
        Paused = false;
        var paused = _pausedAt;
        var held = _heldDrive;
        (_pausedAt, _heldDrive) = (null, null);
        if (Here() is not { } b) return (0, "");
        long now = Environment.TickCount64;
        // paused on a drive and going on from about there, on the same seat, with nothing kept since: the same drive carries
        // on, the pause taken out of its times (she paused to leave it out: no wait, and no stop where it stood)
        if (held is { } h && paused is { } hp && b.Sitting && _seated && b.SeatName == _seat
            && Vector2.Distance(Global(hp.Region, hp.Pos), Global(b)) <= SameSeatSpot && _steps.Count > 0 && ReferenceEquals(_steps[^1], h.Step))
        {
            _steps.RemoveAt(_steps.Count - 1);
            _droveThisSit = h.DroveBefore;
            h.Samples.Shift += now - hp.At;
            _drive = h.Samples;
            _satAt += now - hp.At;
            Restart(b);
            return (0, " The drive carries on.");
        }
        if (b.Sitting && _seated) _drive ??= new DriveSamples();   // (the drive goes on as one of its own)
        if (paused is { } p && p.Region == b.Region && Vector2.Distance(Flat(p.Pos), Flat(b.Pos)) <= SameSpot)
        {
            int secs = Rounded((now - p.At) / 1000.0);
            if (secs > 0)
            {
                AddStep(new Step(Kind.Wait, p.Region, b.RegionName, p.Pos, Secs: secs));
                if (_seated) _satAt += now - p.At;   // (a ride's length, should the seat carry her after, leaves the wait out)
            }
            Restart(b);
            // the stretch goes on from the last point (a metre or two from here: no point of its own, so the wait is the
            // last thing in the route and the first a take-back takes)
            if (LastPlace() is { } l && l.Region == b.Region) { _track.Clear(); _track.Add(l.Pos); _track.Add(b.Pos); }
            return (secs, "");
        }
        var last = LastPlace();
        string said = "";
        if (b.Sitting) { }
        else if (last is { } l && (l.Region != b.Region || Vector2.Distance(Global(l.Region, l.Pos), Global(b)) > 30))
        {
            AddStep(new Step(Kind.Teleport, b.Region, b.RegionName, b.Pos, Why: $"a teleport to {b.RegionName}"));
            said = paused != null
                ? " You're far from where you paused, so the route doesn't wait there: it goes on from here by a teleport."
                : " The route goes on from here by a teleport, as you're far from its last point.";
        }
        else if (last is { } l2 && Vector2.Distance(Global(l2.Region, l2.Pos), Global(b)) >= MinGap)
        {
            AddStep(new Step(Kind.Go, b.Region, b.RegionName, b.Pos, Why: "where you went on"));
            var far = Bearings.Metres(Vector2.Distance(paused is { } p2 ? Global(p2.Region, p2.Pos) : Global(l2.Region, l2.Pos), Global(b)));
            said = paused != null
                ? $" You're {far} from where you paused, so the route doesn't wait there: it walks on to here."
                : $" The route walks from its last point to here, {far}.";
        }
        Restart(b);
        return (0, said);
    }

    /// <summary>Paused seated and standing now: she stood up while it was paused, which no tick saw. The route stands up
    /// where she paused, before anything is kept for where she is now. (Left to the next tick, the way on from the seat came
    /// before standing up from it, and standing up over 5 m from the seat read as a ride: a played route sat down, walked on
    /// and then stood waiting as long as she'd been away.)</summary>
    void StoodWhilePaused(WalkMode.Body b)
    {
        if (!Paused || !_seated || b.Sitting || _steps.Count == 0 || _walk.SeatInDoubt(b)) return;
        // (no pause of hers to go by, a save called off or a wait asked for since: where the drive was last, else the last
        // thing kept)
        long now = Environment.TickCount64;
        var last = _steps[^1];
        var (region, name, pos, at) = _pausedAt
            ?? (_drive is { Raw.Count: > 0 } d ? (d.Last.Region, d.Last.RegionName, d.Last.Pos, now) : (last.Region, last.RegionName, last.Pos, now));
        StoodUp(b with { Region = region, RegionName = name, Pos = pos }, at);
    }

    /// <summary>A wait in the route where she is (`//pause` lines), the place kept as a point first: the seconds it
    /// waits (whole, an hour at most), or 0 when it can't be. Asked for while paused, it stands for the pause's own wait.</summary>
    public int Wait(double secs)
    {
        if (!On || Here() is not { } b) return 0;
        StoodWhilePaused(b);
        int s = (int)Math.Clamp(Math.Round(secs), 1, MaxWait);
        if (!b.Sitting) KeepHere(b, "where the route waits");
        AddStep(new Step(Kind.Wait, b.Region, b.RegionName, b.Pos, Secs: s));
        _pausedAt = null;
        return s;
    }

    /// <summary>The waits in the route: how many, and their seconds in all.</summary>
    public (int Count, int Secs) Waits() => (_steps.Count(s => s.Kind == Kind.Wait), _steps.Where(s => s.Kind == Kind.Wait).Sum(s => s.Secs));

    /// <summary>A pause's length as a wait: whole seconds under a minute, else to 5 s; an hour at most.</summary>
    static int Rounded(double secs) => Math.Min(MaxWait, secs < 60 ? (int)Math.Round(secs) : (int)Math.Round(secs / 5) * 5);

    /// <summary>The last thing in the route taken back (never the start): the words for what it was, or null.</summary>
    public string? Undo()
    {
        if (_steps.Count <= 1) return null;
        var s = _steps[^1];
        _steps.RemoveAt(_steps.Count - 1);
        if (Here() is { } b)
        {
            Restart(b);
            // the stretch goes on from the last point that's left, when it's in this region
            if (LastPlace() is { } l && l.Region == b.Region) { _track.Clear(); _track.Add(l.Pos); _track.Add(b.Pos); _trackRegion = b.Region; }
        }
        return Words(s);
    }

    /// <summary>A note at the place she's at: the place kept as a point first, so a played route reads it on arriving.</summary>
    public void Note(string text)
    {
        if (!On || Here() is not { } b) return;
        StoodWhilePaused(b);
        if (!b.Sitting) KeepHere(b, "a note");
        var t = text.Replace("\r", " ").Replace("\n", " ").Trim().TrimStart('/').Trim();
        if (t.Length > 0) AddStep(new Step(Kind.Note, b.Region, b.RegionName, b.Pos, t));
    }

    /// <summary>Just a point where she is (a note left empty): false when there's one here already.</summary>
    public bool PointHere()
    {
        if (!On || Here() is not { } b || b.Sitting) return false;
        StoodWhilePaused(b);
        int before = _steps.Count;
        KeepHere(b, "a point you kept");
        return _steps.Count > before;
    }

    /// <summary>Something touched while recording, by the name `//touch` finds it by.</summary>
    public void Touched(string name)
    {
        if (!On || Paused || Here() is not { } b) return;
        if (!b.Sitting) KeepHere(b, "a touch");
        AddStep(new Step(Kind.Touch, b.Region, b.RegionName, b.Pos, name.Trim()));
        _walk.PointCue($"Step {CountSteps()}: touching {name.Trim()}.");
    }

    /// <summary>Ends the route where she is (before naming and saving).</summary>
    public void Finish()
    {
        if (!On) return;
        if (!Paused && Here() is { } b && !b.Sitting) KeepHere(b, "the end");
        Paused = true;
    }

    /// <summary>The `//` lines a played route counts as steps.</summary>
    public int CountSteps() => Lines().Count(Commands.IsCommand);

    /// <summary>The last place in the route (a point, a teleport's landing, a seat, where she stood up).</summary>
    public Step? LastPlace() => _steps.LastOrDefault(s => s.Kind is Kind.Go or Kind.Teleport or Kind.Sit or Kind.Stand or Kind.Drive);

    /// <summary>A drive being recorded now: how far it's gone, and for a ride kept as one, who drives it ("" not known;
    /// null: she does). Null when there's none, or it isn't one yet.</summary>
    public (float Metres, string? Driver)? DriveSoFar => _drive is { } d && (d.IsDrive || d.IsRidden(_keepAs))
        ? ((float)d.Along, d.IsDrive ? null : d.Driver ?? d.Aboard ?? "") : null;

    /// <summary>The words someone else driving goes by: their name, or "someone else".</summary>
    static string Who(string? driver) => driver is { Length: > 0 } n ? n : "someone else";

    // --- the tick ------------------------------------------------------------------------------------------------------

    /// <summary>Walk mode's tick (50 ms), with the body as it is.</summary>
    public void Tick(WalkMode.Body b, long now)
    {
        if (!On || Paused) { _prev = null; return; }
        if (_seated) DriveSample(b, now);   // (before the crossing's settling below: a drive goes on over it)
        if (_prev is not { } p) { _prev = b; return; }
        // a region changed or a jump: wait for the position to settle (a crossing's first updates can carry the old
        // region's coordinates), then tell a crossing from a teleport by how far it really went
        if (_jump is { } j)
        {
            if (b.Region != j.Region) _jump = j with { Region = b.Region, SettleFrom = now };
            else if (now - j.SettleFrom >= 1200)
            {
                _jump = null;
                Landed(j.From, b, now);
                _prev = b;
            }
            return;
        }
        if (b.Region != p.Region || Vector2.Distance(Global(p), Global(b)) > Jump)
        {
            _jump = (p, b.Region, now);
            return;
        }
        // (a seated crossing's moment before the region has sent her seat isn't standing up: a drive cut there was a stand
        // and a sit mid-road in the played route)
        if (b.Sitting != _seated && !(_seated && _walk.SeatInDoubt(b)))
        {
            if (b.Sitting) { KeepHere(p, "before sitting"); SatDown(b, now); }
            else StoodUp(b, now);
            _prev = b;
            return;
        }
        _prev = b;
        if (b.Sitting || _seated) return;
        if (_trackRegion != b.Region || _track.Count == 0) Restart(b);
        if (Vector2.Distance(Flat(_track[^1]), Flat(b.Pos)) < Sample) return;
        _walked += Vector2.Distance(Flat(_track[^1]), Flat(b.Pos));
        _track.Add(b.Pos);
        Straighten(b);
        Doorway(b);
    }

    void Landed(WalkMode.Body from, WalkMode.Body to, long now)
    {
        float far = Vector2.Distance(Global(from), Global(to));
        if (from.Sitting || to.Sitting || _seated)
        {
            // sitting down onto a seat a way off, a ride across a border, a teleport that stood her up: the seat's business
            if (!_seated && to.Sitting) { KeepHere(from, "before sitting"); SatDown(to, now); }
            else if (_seated && !to.Sitting && !_walk.SeatInDoubt(to)) StoodUp(to, now);
            Restart(to);
            return;
        }
        if (far > Crossed || from.Region == to.Region)
        {
            KeepHere(from, "before the teleport");
            AddStep(new Step(Kind.Teleport, to.Region, to.RegionName, to.Pos, Why: $"a teleport to {to.RegionName}"));
            _walk.PointCue($"Step {CountSteps()}: a teleport to {to.RegionName}.");
        }
        else if (from.Region != to.Region)
        {
            // walked across a border: the last point on this side and the first on the other, so the stretch across is short
            KeepHere(from, $"the edge of {from.RegionName}");
            Keep(to.Region, to.RegionName, to.Pos, $"into {to.RegionName}");
        }
        Restart(to);
    }

    void SatDown(WalkMode.Body b, long now)
    {
        _seated = true;
        _satAt = now;
        _satFrom = Global(b);
        _seat = b.SeatName;
        (_drive, _droveThisSit, _keepAs, _keptSaid) = (new DriveSamples(), false, null, false);
        if (_seat is { Length: > 0 } name)
        {
            AddStep(new Step(Kind.Sit, b.Region, b.RegionName, b.Pos, name));
            _walk.PointCue($"Step {CountSteps()}: sitting on {name}.");
        }
        else _walk.LeftOut("Sitting on something with no name: the route can't sit there by name, and goes on from where you stand up.");
    }

    void StoodUp(WalkMode.Body b, long now)
    {
        var samples = _drive;
        int kept = _steps.Count;
        CloseDrive();
        _seated = false;
        // her sit on this seat taken back while she sat on it (Backspace), nothing kept since: standing up from it isn't a
        // step either, as the route never sits there (the blind tester's ride behind another person, began with
        // the walk to the seat's place and a //stand, which stood her up off her own bike when she played it)
        if (_seat is { Length: > 0 } && _steps.Count == kept && _steps.FindLastIndex(s => s.Kind is Kind.Sit or Kind.Stand) is var k
            && (k < 0 || _steps[k].Kind == Kind.Stand))
        {
            _droveThisSit = false;
            Restart(b);
            return;
        }
        int secs = Math.Max(1, (int)((now - _satAt) / 1000));
        bool ride = !_droveThisSit && Vector2.Distance(_satFrom, Global(b)) > 5;
        // (how long she sat, should a drive someone else drove be kept as a ride after all)
        if (_droveThisSit && _steps[^1] is { Kind: Kind.Drive, Driver: not null } ridden) _steps[^1] = ridden with { Secs = secs };
        _droveThisSit = false;
        // a ride keeps its way too, so //record drive can keep it as a drive after all (not on rails or a throttle)
        var way = ride && samples is { Raw.Count: >= 2, Along: >= 5 } s && s.OwnWay * 4 < s.Moves ? DriveTrack.FromSamples(s.Raw) : null;
        AddStep(new Step(Kind.Stand, b.Region, b.RegionName, b.Pos, _seat, ride ? secs : 0, Track: way, Driver: way != null ? samples!.Driver ?? samples.Aboard : null));
        _walk.PointCue($"Step {CountSteps()}: standing up.");
        Restart(b);
    }

    // --- a drive ----------------------------------------------------------------------------------------------------

    /// <summary>Seated, each tick: the seat's place, the grid's metres, when it changed and every 250 ms while it didn't;
    /// one further than it could have gone (a crossing's moment in the frame of the region left, most likely) only once
    /// it's lasted 3 s, the gap going straight.</summary>
    void DriveSample(WalkMode.Body b, long clock)
    {
        if (_drive is not { } d || !b.Sitting) return;
        long now = clock - d.Shift;
        Utils.LongToUInts(b.Region, out var gx, out var gy);
        double x = gx + (double)b.Pos.X, y = gy + (double)b.Pos.Y;
        if (d.Raw.Count > 0)
        {
            var last = d.Raw[^1];
            double moved = Math.Sqrt((x - last.X) * (x - last.X) + (y - last.Y) * (y - last.Y));
            if (moved < 0.05 && now - last.T < 250) return;
            if (moved > 20 + 25 * (now - last.T) / 1000.0)
            {
                if (d.RejectSince == 0) d.RejectSince = now;
                if (now - d.RejectSince < 3000) return;
            }
            else if (moved >= 0.05)
            {
                d.Moves++;
                if (_walk.SeatDriven) d.Driven++;
                else
                {
                    if (_walk.SeatRunsItsOwnWay) d.OwnWay++;
                    var (driver, aboard) = _walk.WhoDrives(b);
                    if (driver != null) { d.Ridden++; d.Driver = driver; }
                    d.Aboard = aboard ?? d.Aboard;
                }
                d.Along += moved;
            }
            d.RejectSince = 0;
        }
        var behind = _walk.HeldBehind;
        if (behind != null) _heldBehind = behind;
        d.Raw.Add(new DriveTrack.Sample(now, x, y, _walk.Airborne, b.Pos.Z, behind != null, _walk.SeatClear));
        d.Reach = Math.Max(d.Reach, Math.Sqrt((x - d.Raw[0].X) * (x - d.Raw[0].X) + (y - d.Raw[0].Y) * (y - d.Raw[0].Y)));
        d.Last = b;
        // a ride not hers to drive: what it's kept as, said once it's gone a way (unless she's said already, or it runs on
        // rails or a throttle, where a ride is all it can be, as before)
        if (!_keptSaid && d.Along >= TellRide && d.Driven * 2 < d.Moves)
        {
            _keptSaid = true;
            if (_keepAs == null && d.OwnWay * 4 < d.Moves) _walk.LeftOut(KeptWords(d.IsRidden(null), d.Driver, d.Aboard));
        }
    }

    /// <summary>What the ride she's on is kept as, said as it goes (with how to have it the other way).</summary>
    string KeptWords(bool drive, string? driver, string? aboard)
    {
        var seat = _seat ?? "it";
        if (drive)
            return $"{(driver != null ? $"{driver} is driving, so this" : "This")} ride is recorded as a drive, for you to drive yourself on your own vehicle. "
                + "//record ride keeps it as a ride instead.";
        var played = _seat != null ? $"played, the route sits on {seat} and waits as long as the ride" : "played, the route waits as long as the ride";
        return aboard != null
            ? $"This ride is recorded as a ride: {played}. If {aboard} is driving it, //record drive keeps it as a drive instead, for you to drive yourself."
            : $"This ride is recorded as a ride: {played}. //record drive keeps it as a drive instead, for you to drive yourself.";
    }

    /// <summary>The ride she's on (standing, the last) is recorded as a drive: what World's menu item turns over.</summary>
    public bool RecordedAsDrive
    {
        get
        {
            if (_seated) return _keepAs ?? (_drive is { } d && (d.IsDrive || d.IsRidden(null)));
            int stand = _steps.FindLastIndex(s => s.Kind == Kind.Stand);
            return stand > 0 && _steps[stand - 1].Kind == Kind.Drive;
        }
    }

    /// <summary>`//record drive` (or `ride`): the ride she's on kept as a drive she can drive herself on her own vehicle,
    /// or as a ride; standing, the last ride in the route, or the last drive someone else drove, as long as she hasn't sat
    /// on anything since. The words to say.</summary>
    public string KeepAs(bool drive)
    {
        if (!On) return "Not recording a route.";
        if (_seated)
        {
            if (_drive is { IsDrive: true } || _drive == null && _heldDrive is { Samples.IsDrive: true })
                return drive ? "You're driving it, so it's recorded as a drive already." : "You're driving it, so it's recorded as a drive: a ride is for what someone else or its own script drives.";
            if (drive && _walk.SeatRunsItsOwnWay)
                return $"{_seat ?? "It"} runs on rails or a throttle, so it's recorded as a ride: a route's drive can't drive it.";
            (_keepAs, _keptSaid) = (drive, true);
            return drive
                ? "This ride is recorded as a drive now, for you to drive yourself on your own vehicle. //record ride keeps it as a ride again."
                : $"This ride is recorded as a ride now: {(_seat != null ? $"played, the route sits on {_seat} and waits as long as the ride" : "played, the route waits as long as the ride")}. //record drive keeps it as a drive again.";
        }
        // standing: the last seated stretch, when it's the last in the route
        int sit = _steps.FindLastIndex(s => s.Kind == Kind.Sit);
        int stand = _steps.FindLastIndex(s => s.Kind == Kind.Stand);
        if (stand < 0 || sit > stand) return drive ? "There's no ride in the route to record as a drive." : "There's no drive in the route someone else drove.";
        var st = _steps[stand];
        if (drive)
        {
            if (st.Secs == 0 && stand > 0 && _steps[stand - 1] is { Kind: Kind.Drive } dv)
                return dv.Driver != null ? "The last ride is recorded as a drive already." : "You drove the last one, so it's recorded as a drive already.";
            if (st.Secs == 0 || st.Track == null)
                return st.Secs == 0 ? "There's no ride in the route to record as a drive." : "The last ride ran on rails or a throttle, or went nowhere, so it can only be a ride.";
            _steps[stand] = st with { Secs = 0, Track = null, Driver = null };
            _steps.Insert(stand, new Step(Kind.Drive, st.Region, st.RegionName, st.Pos, st.Text, st.Secs, Track: st.Track, Driver: st.Driver ?? ""));
            return $"The last ride, on {st.Text ?? "its seat"}, is recorded as a drive now, {DriveTrack.LengthWords(st.Track.Length)}, for you to drive yourself on your own vehicle. //record ride keeps it as a ride again.";
        }
        if (stand == 0 || _steps[stand - 1] is not { Kind: Kind.Drive } d)
            return st.Secs > 0 ? "The last ride is recorded as a ride already." : "There's no drive in the route someone else drove.";
        if (d.Driver == null) return "You drove the last one yourself, so it's recorded as a drive: a ride is for what someone else or its own script drives.";
        _steps.RemoveAt(stand - 1);
        _steps[stand - 1] = st with { Secs = Math.Max(1, d.Secs > 0 ? d.Secs : (int)Math.Round(d.Track!.Secs)), Track = d.Track, Driver = d.Driver };
        return $"The last drive, on {st.Text ?? "its seat"}, is recorded as a ride now: played, the route waits as long as the ride. //record drive keeps it as a drive again.";
    }

    /// <summary>The drive so far as a step, when it was one: over 5 m, the seat hers to drive for most of its moves, or a
    /// ride kept as a drive (DriveSamples.IsRidden), with who drove it.</summary>
    Step? DriveStep() => _drive is { } d && DriveOf(d) is ({ } raw, var driver)
        ? DriveTrack.FromSamples(raw) is { } track ? new Step(Kind.Drive, d.Last.Region, d.Last.RegionName, d.Last.Pos, _seat, Track: track, Driver: driver) : null
        : null;

    /// <summary>The samples of what she's on, when they're kept as a drive, and who drove it (null: she did).</summary>
    (IReadOnlyList<DriveTrack.Sample> Raw, string? Driver)? DriveOf(DriveSamples d) =>
        d.IsDrive ? (d.Raw, null) : d.IsRidden(_keepAs) ? (d.Raw, d.Driver ?? d.Aboard ?? "") : null;

    /// <summary>The route's lines as a save would write them, worked out later on any thread from what's kept now: the
    /// drive so far is simplified there (an hour of samples took 40-90 ms on a quick PC, too long for the window's thread
    /// each minute).</summary>
    public Func<List<string>> LinesLater()
    {
        var steps = _steps.ToList();
        if (_drive is not { } d || DriveOf(d) is not ({ } samples, var driver)) return () => LinesOf(steps);
        var (raw, last, seat) = (samples.ToArray(), d.Last, _seat);
        return () => LinesOf(DriveTrack.FromSamples(raw) is { } track
            ? [.. steps, new Step(Kind.Drive, last.Region, last.RegionName, last.Pos, seat, Track: track, Driver: driver)] : steps);
    }

    /// <summary>The drive being recorded ends here (standing up, a pause): kept as a step when it was one (returned).</summary>
    Step? CloseDrive()
    {
        var step = DriveStep();
        _drive = null;
        if (step == null) return null;
        AddStep(step);
        _droveThisSit = true;
        _walk.PointCue($"Step {CountSteps()}: {Words(step)}.");
        return step;
    }

    /// <summary>Stops left out of the route's drives as they were recorded (waited behind the one she drove after), and
    /// whom behind (the last).</summary>
    public (int Stops, string? Behind) StopsLeftOut(IReadOnlyList<Step> steps) =>
        (steps.Where(s => s.Kind == Kind.Drive).Sum(s => s.Track!.StopsLeftOut), _heldBehind);

    /// <summary>The track since the last point starts again here.</summary>
    void Restart(WalkMode.Body b)
    {
        _track.Clear();
        _track.Add(b.Pos);
        _trackRegion = b.Region;
        _doorFrom = b.Pos;
        _prev = b;
    }

    /// <summary>Where the stretch from the last point would stray too far from the walk, the farthest sample is kept.</summary>
    void Straighten(WalkMode.Body b)
    {
        var a = Scaled(_track[0]);
        var c = Scaled(_track[^1]);
        int worst = -1;
        float most = Tolerance;
        for (int i = 1; i < _track.Count - 1; i++)
        {
            float d = FromSegment(Scaled(_track[i]), a, c);
            if (d > most) { most = d; worst = i; }
        }
        if (worst < 0) return;
        var at = _track[worst];
        bool level = Math.Abs(at.Z - _track[0].Z) > 1 && FromSegment(Flat3(at), Flat3(_track[0]), Flat3(_track[^1])) < Tolerance;
        if (Keep(b.Region, b.RegionName, at, level ? "a change of level" : "a turn")) _track.RemoveRange(0, worst);
        else _track.RemoveRange(1, worst);   // (a wiggle within a metre of the last point: the stretch goes on from that point)
    }

    /// <summary>A doorway or narrow opening walked through: each metre, rays along the stretch just walked, one each side
    /// 1.1 m out and two down its middle; something on both sides and nothing in the middle is a gap she went through.</summary>
    void Doorway(WalkMode.Body b)
    {
        if (_doorBusy || !_rays.Ready || _doorFrom is not { } from) return;
        var to = b.Pos;
        var way = Flat(to) - Flat(from);
        float len = way.Length();
        if (len < 1) return;
        _doorFrom = to;
        var dir = new Vector3(way / len, 0);
        var side = new Vector3(-dir.Y, dir.X, 0);
        float feet = b.Feet;
        Vector3 At(Vector3 p, float up) => new(p.X, p.Y, feet + up);
        var rays = new List<(Vector3, Vector3, float)>
        {
            (At(from, 0.5f), dir, len), (At(from, 1.3f), dir, len),
            (At(from + side * SideReach, 1.0f), dir, len), (At(from - side * SideReach, 1.0f), dir, len),
        };
        ulong region = b.Region;
        var anchor = _track[0];
        _doorBusy = true;
        _ = Run();

        async Task Run()
        {
            try
            {
                var got = await _rays.CollideManyAsync(rays, null);
                if (got is not { } batch || batch.Region != region || !On || Paused || _trackRegion != region) return;
                var h = batch.Hits;
                if (h[0] != null || h[1] != null || h[2] is not { Avatar: false } l || h[3] is not { Avatar: false } r) return;
                // the gap itself (the region's positions can come a few metres apart), kept where no point has been
                // kept since the rays went out: the stretch then goes on from it, with the samples from the ray's end on
                int after = _track.IndexOf(to);
                if (_track[0] != anchor || after < 1) return;
                var gap = from + dir * ((l.Distance + r.Distance) / 2);
                gap.Z = from.Z + (to.Z - from.Z) * Math.Clamp(Vector2.Distance(Flat(gap), Flat(from)) / len, 0, 1);
                if (!Keep(region, b.RegionName, gap, "a doorway")) return;
                _track.RemoveRange(0, after);
                _track.Insert(0, gap);
            }
            catch (Exception) { /* a region left meanwhile: the next metre asks again */ }
            finally { _doorBusy = false; }
        }
    }

    /// <summary>The place she's at kept as a point (unless one is within a metre).</summary>
    void KeepHere(WalkMode.Body b, string why) => Keep(b.Region, b.RegionName, b.Pos, why);

    bool Keep(ulong region, string regionName, Vector3 pos, string why)
    {
        // a point inside its own region: just after a crossing on foot the avatar is still in the region left for a
        // moment, past its edge, and a point kept there was played as the next region's, the step after it read in the
        // wrong one (her route of one day, step 11 sent 258 m off)
        pos = new Vector3(Math.Clamp(pos.X, 0.5f, 255.5f), Math.Clamp(pos.Y, 0.5f, 255.5f), pos.Z);
        if (LastPlace() is { } l && Vector2.Distance(Global(l.Region, l.Pos), Global(region, pos)) < MinGap) return false;
        AddStep(new Step(Kind.Go, region, regionName, pos, Why: why));
        _walk.PointCue($"Step {CountSteps()}: {why}.");
        return true;
    }

    // --- the notecard ------------------------------------------------------------------------------------------------

    /// <summary>The route as a notecard's lines: a first line saying where it starts, then the steps (a drive still being
    /// recorded last, as it is so far: saved seated, the route ends with it).</summary>
    public List<string> Lines() => LinesOf(StepsToSave());

    /// <summary>The steps as a save keeps them: a drive still being recorded last, as it is so far.</summary>
    public List<Step> StepsToSave() => DriveStep() is { } open ? [.. _steps, open] : _steps.ToList();

    public static List<string> LinesOf(IReadOnlyList<Step> steps)
    {
        var lines = new List<string>();
        if (steps.Count == 0) return lines;
        var s0 = steps[0];
        lines.Add(Inv($"Starts in {s0.RegionName}, at {Math.Round(s0.Pos.X):0}, {Math.Round(s0.Pos.Y):0}, {Math.Round(s0.Pos.Z):0}."));
        ulong frame = s0.Region;
        float z = s0.Pos.Z;
        bool first = true;
        for (int i = 0; i < steps.Count; i++)
        {
            var s = steps[i];
            switch (s.Kind)
            {
                // begun seated: the start is the seat's own place, which nobody standing beside it can walk onto, so the
                // route starts with sitting on it
                case Kind.Go when first && i + 1 < steps.Count && steps[i + 1].Kind == Kind.Sit && steps[i + 1].Region == s.Region
                                  && Vector3.Distance(steps[i + 1].Pos, s.Pos) < 2:
                    break;
                case Kind.Go:
                    var p = s.Pos + Offset(s.Region, frame);
                    lines.Add(!first && Math.Abs(s.Pos.Z - z) > 1
                        ? $"//go xyz {N(p.X)},{N(p.Y)},{N(p.Z)}"
                        : $"//go xyz {N(p.X)},{N(p.Y)}");
                    break;
                case Kind.Teleport:
                    lines.Add(s.Region == frame
                        ? Inv($"//go tp xyz {Math.Round(s.Pos.X):0},{Math.Round(s.Pos.Y):0},{Math.Round(s.Pos.Z):0}")
                        : $"//tp {Slurl(s.RegionName, s.Pos)}");
                    break;
                case Kind.Sit:
                    // a ride someone else drove, kept as a drive: said before it, for her to be on her own vehicle (the
                    // //sit stays, so a route played seated goes straight to the drive, and played backwards sits again)
                    if (DriveAfterSit(steps, i) is { Driver: not null } ridden) lines.Add(RiddenNote(s.Text, ridden.Driver));
                    lines.Add($"//sit {s.Text}");
                    break;
                case Kind.Stand:
                    if (s.Secs > 0)
                    {
                        lines.Add($"Riding {s.Text ?? "a seat"} for about {Duration(s.Secs)}; the route waits as long, then stands up.");
                        Pauses(lines, s.Secs);
                    }
                    lines.Add("//stand");
                    break;
                case Kind.Wait:
                    Pauses(lines, s.Secs);
                    break;
                case Kind.Touch:
                    lines.Add($"//touch {s.Text}");
                    lines.Add("//pause 2");   // (a door swinging open)
                    break;
                case Kind.Note:
                    lines.Add(s.Text!);
                    break;
                case Kind.Drive:
                    // (a ride kept as a drive on a seat with no name has no //sit to say it before)
                    if (s.Driver != null && !SatBefore(steps, i)) lines.Add(RiddenNote(s.Text, s.Driver));
                    lines.Add(s.Track!.Line(frame));   // (in the frame of the step before; the step after in the one it ended in)
                    break;
            }
            first = false;
            if (s.Kind is Kind.Go or Kind.Teleport or Kind.Sit or Kind.Stand or Kind.Drive) { frame = s.Region; z = s.Pos.Z; }
        }
        return lines;
    }

    /// <summary>The first drive after the sit at <paramref name="i"/>, before she stands or sits again; null if none.</summary>
    static Step? DriveAfterSit(IReadOnlyList<Step> steps, int i)
    {
        for (int j = i + 1; j < steps.Count; j++)
        {
            if (steps[j].Kind == Kind.Drive) return steps[j];
            if (steps[j].Kind is Kind.Sit or Kind.Stand) return null;
        }
        return null;
    }

    /// <summary>Whether the seated stretch the step at <paramref name="i"/> is in began with a sit the route has.</summary>
    static bool SatBefore(IReadOnlyList<Step> steps, int i)
    {
        for (int j = i - 1; j >= 0; j--)
        {
            if (steps[j].Kind == Kind.Sit) return true;
            if (steps[j].Kind == Kind.Stand) return false;
        }
        return false;
    }

    /// <summary>The note before a ride someone else drove, kept as a drive: read when the route is played (Commands reads
    /// a line that isn't a command as a note), and to anyone reading the notecard.</summary>
    static string RiddenNote(string? seat, string? driver) =>
        $"Recorded riding on {seat ?? "a vehicle"}{(driver is { Length: > 0 } d ? $", {d} driving" : "")}: sit on your own vehicle, and the route drives it.";

    /// <summary>What a step was, for taking it back.</summary>
    /// <summary>A step kept, and a line in the session log for it, so a log says what a recording made of the way she
    /// went: her grid drive of one day (car, bike, boats, a van, a train, a hoverboard, walks and teleports, 390 steps)
    /// was never saved, and its log had nothing of what was kept.</summary>
    void AddStep(Step s)
    {
        _steps.Add(s);
        var extra = (s.Kind is Kind.Stand && s.Secs > 0 ? $", a ride of {Duration(s.Secs)}" : "")
            + (s.Kind is Kind.Drive && s.Track!.Flown ? ", flown" : "")
            + (s.Kind is not Kind.Drive && s.Track is { } way ? $", its way {DriveTrack.LengthWords(way.Length)}" : "")
            + (s.Kind is not Kind.Drive && s.Driver != null ? $", {Who(s.Driver)} aboard" : "");
        _walk.Note(FormattableString.Invariant($"record: kept {Words(s)}{extra}, in {s.RegionName} at {s.Pos.X:0.0},{s.Pos.Y:0.0},{s.Pos.Z:0.0} ({_steps.Count} kept)"));
    }

    public static string Words(Step s) => s.Kind switch
    {
        Kind.Go => $"the point at {s.Why ?? "a turn"}",
        Kind.Teleport => $"the teleport to {s.RegionName}",
        Kind.Sit => $"sitting on {s.Text}",
        Kind.Stand => "standing up",
        Kind.Touch => $"touching {s.Text}",
        Kind.Wait => $"the wait of {WaitWords(s.Secs)}",
        Kind.Drive when s.Driver != null => $"the drive {Who(s.Driver)} drove, {DriveTrack.LengthWords(s.Track!.Length)}",
        Kind.Drive => $"the drive, {DriveTrack.LengthWords(s.Track!.Length)}",
        _ => $"the note: {s.Text}",
    };

    /// <summary>`//pause` lines as long as a wait: ten minutes at most a line, as `//pause` takes.</summary>
    static void Pauses(List<string> lines, int secs)
    {
        for (int left = secs; left > 0; left -= 600) lines.Add($"//pause {Math.Min(left, 600)}");
    }

    static string Duration(int secs) => secs < 90 ? $"{secs} seconds" : $"{Math.Round(secs / 60.0):0} minutes";

    /// <summary>A wait's length as said: "25 seconds", "1 minute 15 seconds", "1 hour".</summary>
    public static string WaitWords(int secs)
    {
        if (secs >= 3600 && secs % 3600 == 0) return secs == 3600 ? "1 hour" : $"{secs / 3600} hours";
        if (secs < 60) return secs == 1 ? "1 second" : $"{secs} seconds";
        int m = secs / 60, s = secs % 60;
        return (m == 1 ? "1 minute" : $"{m} minutes") + (s == 0 ? "" : s == 1 ? " 1 second" : $" {s} seconds");
    }

    /// <summary>An SLurl (maps.secondlife.com, as SLurls are shared), which `//tp` takes and Radegast's Control+G does.</summary>
    static string Slurl(string region, Vector3 p) =>
        Inv($"http://maps.secondlife.com/secondlife/{Uri.EscapeDataString(region)}/{Math.Round(p.X):0}/{Math.Round(p.Y):0}/{Math.Round(p.Z):0}");

    static string N(float v) => Math.Round(v, 1).ToString("0.#", CultureInfo.InvariantCulture);
    static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

    // --- geometry ----------------------------------------------------------------------------------------------------

    static Vector2 Flat(Vector3 v) => new(v.X, v.Y);
    static Vector3 Flat3(Vector3 v) => new(v.X, v.Y, 0);
    static Vector3 Scaled(Vector3 v) => new(v.X, v.Y, v.Z * HeightWeight);

    static float FromSegment(Vector3 p, Vector3 a, Vector3 b)
    {
        var ab = b - a;
        float len2 = ab.LengthSquared();
        float t = len2 < 1e-6f ? 0 : Math.Clamp(Vector3.Dot(p - a, ab) / len2, 0, 1);
        return Vector3.Distance(p, a + ab * t);
    }

    static Vector2 Global(WalkMode.Body b) => Global(b.Region, b.Pos);

    static Vector2 Global(ulong region, Vector3 p)
    {
        Utils.LongToUInts(region, out var gx, out var gy);
        return new Vector2(gx + p.X, gy + p.Y);
    }

    /// <summary>What to add to a position in one region to have it in another's frame.</summary>
    static Vector3 Offset(ulong from, ulong to)
    {
        if (from == to) return Vector3.Zero;
        Utils.LongToUInts(from, out var fx, out var fy);
        Utils.LongToUInts(to, out var tx, out var ty);
        return new Vector3((float)((double)fx - tx), (float)((double)fy - ty), 0);
    }
}
