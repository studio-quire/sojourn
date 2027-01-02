using LibreMetaverse;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

namespace Sojourn.Access.Walk;

/// <summary>
/// A route's drive that was flown (docs/access-app.md > Walk mode > Recording a route > A drive > Flown), on a vehicle that
/// takes Page Up and Page Down: driven along its track as any other (WalkMode.Replay.cs), with those two held for her to
/// keep it at the track's height. Under it or over it by more than FlyHoldFrom it stands and goes up or down first, by
/// less it goes on more slowly. What a drive on the ground needs of heights isn't used: jumps, slopes, falling off.
/// Whether the keys do raise and lower a vehicle is only known by holding one, so one that changes nothing for
/// FlyNoMoveFor ends it, said. Written by Claude Opus 5.6: the blind tester was flown to a club on a carpet,
/// recorded it, and on the same carpet on the road where it began heard only that the track was 48 metres above her.
/// </summary>
public sealed partial class WalkMode
{
    const float FlyHoldFrom = 5f, FlyHoldTo = 2f;       // off the track's height by this: stands till within that
    // A key is held from this far off its height (whole metres, and an older recording's within 2 m) till letting go would
    // leave it level, FlyLead on at the speed it's rising or sinking. Until either's been seen to work, from further off:
    // a vehicle that drives on the ground may change gear by them. FlyLead's a first guess: how long each goes on once let
    // go of is learned (LiftCoast; her carpet about 0.8 s, 8 m past the height wanted at 10 m/s)
    const float FlyFrom = 1.2f, FlyFromUnseen = 3f, FlyTo = 0.3f, FlyLead = 0.35f, FlyLeadMost = 1.5f;
    // Steered by FlySteering. The way it goes forward against the way the seat faces is learned only on a steady course: not
    // turning by more than FlySteadyRate, and the slide changed by less than FlySteadySlip in FlySteadyFor ms. (As on the
    // ground, it was learned from the slide after each bend, and every aim was off by that.)
    const float FlySteadyRate = 0.08f, FlySteadySlip = 0.04f;
    const long FlySteadyFor = 500;
    const long FlyLookEvery = 500;                      // where it is and what's held, noted this often for the log ...
    const int FlyLooks = 10;                            // ... a line each this many
    // Under something, the track over it: backed out this far, twice at most, and on over it
    const float FlyBackOut = 15f;
    const long FlyBackOutFor = 9000;
    const float FlyAhead = 0.6f;                        // the height wanted is the track's this many seconds on
    const long FlyNoMoveFor = 4000, FlyRest = 5000;     // held this long with no half metre of it: it isn't working
    // Where the track climbs or drops steeply it's flown at the highest it is from FlyBack behind to FlyOn ahead, wherever
    // that's over the height wanted by more than FlySteep: up before it goes along, along before it goes down. A flight
    // begun straight up has its whole climb within a metre or two of track, so a look ahead by its speed wanted 50 m more
    // the moment it drifted off and 50 less as it slowed: her carpet went up, down and up, drifting 17 m off,
    // and was at last brought down onto the road, where it didn't rise or turn again
    const float FlyOn = 8f, FlyBack = 3f, FlySteep = 2f;
    // Wide of the track for a flight (RouteWide, RouteWideNow, RouteStartWithin on the ground): up there is room to come back
    const float FlyWide = 25f, FlyWideNow = 40f, FlyStartWithin = 60f;
    const float FlyTell = 8f;                           // a climb or descent this long is said, once it's under way
    const float FlyNear = 3f;                           // stopped short by something this near its height: near enough
    const float FlownLook = 60f, FlownEvery = 3f;       // an older recording: its track looked under this near her, each this far
    const int FlownLeast = 8, FlownMost = 200;
    const float FlyRoughOver = 1.5f;                    // one not marked as flown has its heights within 2 m only: this much over them
    const long HandLiftFor = 800;                       // Page Up held by hand this long ...
    const float HandLiftBy = 1f;                        // ... with this much height got: it flies

    /// <summary>What flying a route's track keeps.</summary>
    sealed class Flight
    {
        public readonly long Began = Environment.TickCount64;
        public bool Hold, Told;                         // standing while it goes up or down; that said
        public float HoldZ;                             // how high it was as that began
        public long PushAt;                             // the key held since, or since it last got half a metre on (0: none)
        public float PushZ, PushV;                      // ... its height as that began, and how fast it was going along
        public int PushDir;
        public long NoUpUntil;                          // something over it, nearly at the track's height: Page Up left alone
        public float? DownStopped;                      // something under it here along the track: Page Down left alone
        public bool End;                                // at the track's end
        public bool Rough;                              // the track's heights are rough: flown a little over them
        public bool Rose;                               // Page Up has raised it on this drive
        public (long At, float Z, float V)? LetGo;      // a key let go at speed: how far it goes on, for LiftCoast
        public int BackedOut;                           // times backed out from under something
        public FlyCourse? Course;                       // the track as it's steered along ...
        public RouteRun? CourseOf;                      // ... this one's
        public (long At, float Slip) Slid;              // how far the way it goes was off the way it's driven, for FlySteady
        public long LookAt;                             // for the log's flight: lines, and the ticks each key was held since the last
        public int Ticks, Ups, Lefts, Rights;
        public readonly List<string> Looks = new();
        public string ToldTurn = "";
        public string State = "";                       // for the log
    }

    /// <summary>The seat's script keeps Page Up and Page Down.</summary>
    bool TakesUpDown => (S.ControlsKept & (ScriptControlChange.Up | ScriptControlChange.Down)) == (ScriptControlChange.Up | ScriptControlChange.Down);

    (long At, float Z)? _handLift;

    /// <summary>Page Up held by hand, standing or coasting, and the seat rising with it: it's learned as something Page Up
    /// raises, so a drive recorded before recordings said they were flown is flown on it (WasFlown).</summary>
    void HandLiftTick(Body b, long now)
    {
        if (!b.Sitting || _convoy != null || !_k[(int)K.Up] || _k[(int)K.Fwd] || !TakesUpDown) { _handLift = null; return; }
        if (_seatLearned is { Rises: true } known && known.Seat == b.SeatName) return;
        if (_handLift is not { } from) { _handLift = (now, b.Pos.Z); return; }
        if (now - from.At < HandLiftFor || b.Pos.Z - from.Z < HandLiftBy) return;
        if (_seatLearned?.Seat != b.SeatName) _seatLearned = new SeatLearned(b.SeatName);
        _seatLearned!.Rises = true;
        ConvoyLog($"Page Up held by hand raises {b.SeatName}: {b.Pos.Z - from.Z:0.0} m in {now - from.At} ms");
    }

    readonly HashSet<(int Points, float Length)> _flownTracks = new();

    /// <summary>Whether a drive was flown: as its recording says, else (one from before it did) by the floor
    /// under the track near her, as DriveTrack.WasFlown tells it: most of it well over any floor. Once seen, a track
    /// counts as flown for the session, as a resume can be where it runs low.</summary>
    public async Task<bool> WasFlown(DriveTrack track)
    {
        var key = (track.Points.Count, track.Length);
        if (track.Flown || _flownTracks.Contains(key)) return true;
        if (track.Points[0].Z == null || Me() is not { Sitting: true } b) return false;
        // (something seen to rise by Page Up has to be kept at the track's heights however it was recorded)
        if (_seatLearned is { Rises: true } l && l.Seat == b.SeatName && TakesUpDown) { ConvoyLog("route: a drive not marked as flown, on something Page Up raises: flown"); return true; }
        if (!_rays.Ready) return false;
        var run = new RouteRun(track);
        var me = Global(b);
        Utils.LongToUInts(b.Region, out var gx, out var gy);
        var rays = new List<(Vector3 From, Vector3 Dir, float Max)>();
        var floors = new List<float>();   // the ground, or the water over it
        for (float s = 0; s <= track.Length && rays.Count < FlownMost; s += FlownEvery)
        {
            var p = run.At(s);
            if (Vector2.Distance(p, me) > FlownLook || run.Z(s) is not { } z || RegionAt(p) is not { } w) continue;
            Utils.LongToUInts(w.Handle, out var wx, out var wy);
            if (w.TerrainHeight(p.X - wx, p.Y - wy) is not { } ground) continue;
            rays.Add((new Vector3(p.X - gx, p.Y - gy, z), -Vector3.UnitZ, DriveTrack.FloorWithin));
            floors.Add(MathF.Max(ground, w.Simulator is { } sim && sim.WaterHeight < z ? sim.WaterHeight : ground));
        }
        if (rays.Count < FlownLeast) return false;
        try
        {
            if (await _rays.CollideManyAsync(rays, b.Linkset) is not { } batch || batch.Region != b.Region) return false;
            var clear = rays.Select((r, i) => r.From.Z - MathF.Max(floors[i], batch.Hits[i] is { Avatar: false } h ? r.From.Z - h.Distance : float.NegativeInfinity)).ToList();
            // (a seat about 2 m over what it's on)
            bool Over(int i) => clear[i] > 2 + DriveTrack.FlownOver;
            int over = Enumerable.Range(0, clear.Count).Count(Over), unseen = 0;
            // (not where a sculpt or mesh right by it has no shape yet: a raised track's own piece, most likely)
            if (over * 10 >= clear.Count * 6)
                over -= unseen = await Task.Run(() => Enumerable.Range(0, clear.Count).Count(i => Over(i) && _rays.Missing(rays[i].From - Vector3.UnitZ, 3f).Count > 0));
            bool flown = over * 10 >= clear.Count * 6;
            ConvoyLog($"route: the drive's track near here is {clear.Min():0.0} to {clear.Max():0.0} m over the floor, well over it at {over} of {clear.Count} places{(unseen > 0 ? $" ({unseen} more by something with no shape yet)" : "")}: {(flown ? "flown" : "on the ground")}");
            if (flown) _flownTracks.Add(key);
            return flown;
        }
        catch (Exception) { return false; }   // (a region left meanwhile)
    }

    /// <summary>The height wanted along a flown track: the track's a moment on, or by a steep climb or drop its top.</summary>
    static float? FlyHeight(RouteRun r, float ground)
    {
        if (r.Z(r.Along + ground * FlyAhead) is not { } on) return null;
        float lo = r.Along - FlyBack, hi = r.Along + FlyOn, top = MathF.Max(r.Z(lo) ?? on, r.Z(hi) ?? on);
        for (int i = r.SegmentAt(lo) + 1; i < r.S.Length && r.S[i] < hi; i++) top = MathF.Max(top, r.Track.Points[i].Z ?? on);
        return top - on > FlySteep ? top : on;
    }

    /// <summary>How long it goes on rising or sinking once the key's let go, as metres gone on over the speed it had, learned
    /// a third at a time.</summary>
    static void Coasted(SeatLearned l, Flight f, Body b, long now)
    {
        if (f.LetGo is not { } go) return;
        bool done = b.Vel.Z * go.V <= 0 || MathF.Abs(b.Vel.Z) < 0.4f;
        if (!done && now - go.At < 2500) return;
        f.LetGo = null;
        if (!done || now - go.At < 150) return;
        float coast = Math.Clamp((b.Pos.Z - go.Z) / go.V, 0.1f, FlyLeadMost);
        l.LiftCoast = l.LiftCoast is { } was ? was + (coast - was) / 3 : coast;
    }

    /// <summary>What to hold on a flight, each decision (FlySteering): from its velocity by the region's word, unless its moves
    /// over a quarter second say quite another.</summary>
    static FlySteering.Keys FlySteer(Convoy c, RouteRun r, Flight f, Vector2 me, Vector2 said, Vector2? quick, float faces, float target, long now)
    {
        if (f.CourseOf != r) (f.CourseOf, f.Course) = (r, new FlyCourse(r.P, r.S, r.Track.Points.Select(p => p.V).ToArray(), bends: r.Leg == null));
        var going = quick is { } q && Vector2.Distance(q, said) > MathF.Max(4, q.Length() * 0.6f) ? q : said;
        return FlySteering.Steer(f.Course!, c.Learned.Turn, me, going, faces, r.Along, target, c.Left ? 1 : c.Right ? -1 : 0, now);
    }

    /// <summary>Going straight on, its slide over: the way it goes is the way it's pushed.</summary>
    static bool FlySteady(Convoy c, Flight f, Vector2 going, float faces, long now)
    {
        float slip = Wrap(MathF.Atan2(going.Y, going.X) - faces);
        if (now - f.Slid.At < FlySteadyFor) return false;
        bool steady = now - f.Slid.At < FlySteadyFor * 2 && MathF.Abs(Wrap(slip - f.Slid.Slip)) < FlySteadySlip && MathF.Abs(c.Learned.Turn.Rate) < FlySteadyRate;
        f.Slid = (now, slip);
        return steady;
    }

    /// <summary>For the log: a flight's place, facing and velocity each half second with the keys held since, ten to a line,
    /// enough to fit a model of the vehicle to (the two seconds between route: lines were hardly); and how it turns, as
    /// learned.</summary>
    void FlyLook(Convoy c, Flight f, Body b, long now)
    {
        f.Ticks++;
        if (c.Fwd) f.Ups++;
        if (c.Left) f.Lefts++;
        if (c.Right) f.Rights++;
        if (now - f.LookAt < FlyLookEvery) return;
        string Share(string key, int n) => n == 0 ? "" : Inv($"{key}{(n * 10 + f.Ticks / 2) / f.Ticks}");
        string keys = Share("u", f.Ups) + Share("l", f.Lefts) + Share("r", f.Rights) + (c.BackAt > f.LookAt ? "d" : "") + (c.Lift > 0 ? "+" : c.Lift < 0 ? "-" : "");
        f.Looks.Add(Inv($"{b.Pos.X:0.0},{b.Pos.Y:0.0},{b.Pos.Z:0.0} {b.Yaw * 180 / MathF.PI:0} {b.Vel.X:0.0},{b.Vel.Y:0.0} {(keys.Length > 0 ? keys : "-")}"));
        (f.LookAt, f.Ticks, f.Ups, f.Lefts, f.Rights) = (now, 0, 0, 0, 0);
        if (f.Looks.Count < FlyLooks) return;
        FlyLooked(f);
        if (c.Learned.Turn.ToString() is var turn && turn != f.ToldTurn && (f.ToldTurn = turn) != "") ConvoyLog($"flight: how it turns: {turn}");
    }

    void FlyLooked(Flight f)
    {
        if (f.Looks.Count == 0) return;
        ConvoyLog($"flight: each half second, at, facing, going, keys (tenths of it held): {string.Join(" | ", f.Looks)}");
        f.Looks.Clear();
    }

    /// <summary>A route's drive being flown: the road under it isn't what she's on (RoadWarnings).</summary>
    public bool RouteFlying => _convoy?.Route?.Fly != null;

    /// <summary>A flown route's height, each decision: Page Up or Page Down held or let go, and the pace asked for, 0 (and
    /// waiting) while it goes up or down first and at the end till it's level. False when it ended.</summary>
    bool FlyTick(Convoy c, RouteRun r, Flight f, Body b, long now, float ground, bool atEnd, ref float target, ref bool waiting)
    {
        var l = c.Learned;
        float z = b.Pos.Z;
        float track = (atEnd ? r.Track.Points[^1].Z : FlyHeight(r, ground)) ?? z;
        if (f.Rough && !atEnd) track += FlyRoughOver;
        float off = track - z;   // over 0: the track is above
        // (stuck here just before: over whatever it met)
        float gap = off + (r.BackOffs > 0 && MathF.Abs(r.Along - r.StuckAt) <= RouteStuckAgain ? RouteBackOff * r.BackOffs : 0);
        if (f.DownStopped is { } at && (gap > -FlyFrom || MathF.Abs(r.Along - at) > 10)) f.DownStopped = null;
        if (atEnd && !f.End) (f.End, f.DownStopped) = (true, null);   // (its last chance to come down)
        bool noUp = now < f.NoUpUntil, noDown = f.DownStopped != null;
        if (r.BackFar > 0)
        {
            // (backing out from under something: neither key, then up from there)
            (c.Lift, f.PushAt, f.Hold, target, waiting) = (0, 0, true, 0, true);
            f.State = $", flown, {z:0.0} m up, backing out from under something";
            return true;
        }
        Coasted(l, f, b, now);

        // the keys: hers alone while she holds one of the two
        float left = gap - b.Vel.Z * (l.LiftCoast ?? FlyLead), from = l.Rises || l.Sinks ? FlyFrom : FlyFromUnseen;
        int lift = _k[(int)K.Up] || _k[(int)K.Down] ? 0
            : c.Lift > 0 && left > FlyTo || gap > from && left > FlyTo ? 1
            : c.Lift < 0 && left < -FlyTo || gap < -from && left < -FlyTo ? -1 : 0;
        if (lift > 0 && noUp || lift < 0 && noDown) lift = 0;
        if (lift == 0 && c.Lift != 0 && MathF.Abs(b.Vel.Z) >= 2 && b.Vel.Z * c.Lift > 0 && now - c.CrossedAt > 2000) f.LetGo = (now, z, b.Vel.Z);
        c.Lift = lift;
        if (lift == 0) f.PushAt = 0;
        else if (f.PushAt == 0 || f.PushDir != lift || now - c.CrossedAt < 2000) (f.PushAt, f.PushZ, f.PushDir) = (now, z, lift);
        else if ((z - f.PushZ) * lift >= 0.5f)
        {
            f.Rose |= lift > 0;
            if (!(lift > 0 ? l.Rises : l.Sinks))
            {
                ConvoyLog($"route: {(lift > 0 ? "Page Up raises" : "Page Down lowers")} it: {MathF.Abs(z - f.PushZ):0.0} m in {now - f.PushAt} ms");
                if (lift > 0) l.Rises = true; else l.Sinks = true;
            }
            (f.PushAt, f.PushZ) = (now, z);
        }
        else if (now - f.PushAt > FlyNoMoveFor)
        {
            string seat = b.SeatName ?? "The vehicle", its = r.Leg != null ? "way" : "track", far = Bearings.Metres(MathF.Abs(off));
            ConvoyLog($"route: {(lift > 0 ? "Page Up" : "Page Down")} held {(now - f.PushAt) / 1000.0:0.0} s with its height as it was, {z:0.0} m up, the track {track:0}, {r.Along:0} m along");
            c.Lift = 0;
            f.PushAt = 0;
            if (lift > 0 && off > FlyNear && l.Rises && f.BackedOut < 2 && r.Along > 3)
            {
                f.BackedOut++;
                (r.BackFar, r.BackFrom, r.BackOffSince, r.StuckAt, r.BackOffs) = (FlyBackOut, Global(b), now, r.Along, 1);
                Line("Something's over us here: backing out, to come over it.");
                (target, waiting) = (0, true);
                return true;
            }
            if (lift > 0 && off > FlyNear)
                return f.Rose ? FlyEnds(b, $"{seat} isn't going up any further, and the {its} is still {far} above you. Something may be over it. I've let go of the keys")
                    : l.Rises ? FlyEnds(b, $"Page Up raised {seat} before, but it isn't now, and the {its} is {far} above you, so I've let go of the keys", " It may be caught on something: if your own Page Up doesn't lift it either, stand up and rez it again.")
                    : FlyEnds(b, $"Page Up isn't raising {seat}, and the {its} is {far} above you, so I've let go of the keys", " It may need starting first, or something may be over it.");
            // at the very end with something under it: arrived, the route's next steps going down from there (the blind tester's carpet, one
            // metre from its club route's end one day, on top of a balloon drop hung over the dance floor: paused there)
            if (lift < 0 && off < -FlyNear && atEnd && r.Leg == null)
            {
                Line($"The end of the drive, but {far} above it: something's under {seat}.");
                r.HeldOver = track;
                FlyLooked(f);
                RouteFinish(r, b, now);
                return false;
            }
            if (lift < 0 && off < -FlyNear && (!l.Sinks || atEnd))
                return FlyEnds(b, l.Sinks
                    ? $"This is the {(r.Leg != null ? "point" : "end of the drive")}, but {far} above it, and {seat} isn't going down any further. Something may be under it. I've let go of the keys"
                    : $"Page Down isn't lowering {seat}, and the {its} is {far} below you, so I've let go of the keys");
            if (lift > 0) (f.NoUpUntil, noUp) = (now + FlyRest, true); else (f.DownStopped, noDown) = (r.Along, true);
        }

        bool cant = gap > 0 ? noUp : noDown;   // (as near as it gets here)
        float d = MathF.Abs(gap);
        if (f.Hold ? d < FlyHoldTo || cant : d > FlyHoldFrom && !cant)
        {
            f.Hold = !f.Hold;
            r.GotOnAt = now;
            ConvoyLog($"route: {(f.Hold ? $"the track {off:+0;-0} m from here: {(off > 0 ? "up" : "down")} to it first" : "about level with the track: going on")}, {z:0.0} m up, {r.Along:0} m along");
            if (f.Hold) (f.HoldZ, f.Told) = (z, false);
            else if (f.Told && !atEnd) Line(r.Leg != null ? "At the point's height; going on." : "At the track's height; going on.");
        }
        // (at its start after the route's own words on the step are heard out: this would cut them off)
        if (f.Hold && !f.Told && d >= FlyTell && MathF.Abs(z - f.HoldZ) >= 1 && now - f.Began > 3500)
        {
            f.Told = true;
            Line(r.Leg != null ? $"Going {(gap > 0 ? "up" : "down")} first, {Bearings.Metres(d)}, to the point's height."
                : $"Going {(gap > 0 ? "up" : "down")} to the track first, {Bearings.Metres(d)} {(gap > 0 ? "above" : "below")} you.");
        }
        if (f.Hold || atEnd) (target, waiting) = (0, true);
        if (!f.Hold && !atEnd && d > FlyHoldTo && !cant) target = MathF.Max(MathF.Min(target, RouteFloor), target * (1 - (d - FlyHoldTo) / (FlyHoldFrom - FlyHoldTo + 1)));
        f.State = $", flown, {z:0.0} m up, the track {track:0}{(f.Hold ? off > 0 ? ", up to it first" : ", down to it first" : "")}{(c.Lift > 0 ? ", Page Up" : c.Lift < 0 ? ", Page Down" : "")}, rising {b.Vel.Z:0.0}, coast {(l.LiftCoast is { } k ? $"{k:0.00} s" : "not known")}, facing {Bearings.ToSl(Compass(b.Yaw)):0}, going {Bearings.ToSl(Compass(MathF.Atan2(b.Vel.Y, b.Vel.X))):0}, turning {l.Turn.Rate * 180 / MathF.PI:0} a second";
        if (atEnd && (cant || d < from && c.Lift == 0) && MathF.Abs(b.Vel.Z) < 1) { FlyLooked(f); RouteFinish(r, b, now); return false; }
        return true;
    }

    /// <summary>Ends a flown route where its height can't be had, stopped by its controls if it's moving. Always false.</summary>
    bool FlyEnds(Body b, string words, string then = "")
    {
        bool moving = Moving(b);
        string? not = moving ? StartVehicleStop(b, "the track's height not had", heldUp: true) : null;
        EndConvoy(words + (!moving ? "." : not == null ? " and I'm stopping." : $". {not}") + then + FlyingStill(b));
        return false;
    }

    /// <summary>Let go of by a flight up in the air, a seat whose own words say Page Up flies it: that it may be flying still, and how
    /// to land it where its words said. The blind tester's Teegle horse, flown up under a cave's floor and let go there, stayed 32 m
    /// up for two minutes under 70 Page Downs; its words were "press PgUp and PgDn at once to stop flying".</summary>
    string FlyingStill(Body b)
    {
        if (!SaysPageUpFlies(b) || S.Region is not { } w || w.Handle != b.Region) return "";
        float under = MathF.Max(w.TerrainHeight(b.Pos.X, b.Pos.Y) ?? float.NegativeInfinity, w.Simulator?.WaterHeight ?? float.NegativeInfinity);
        if (!(b.Pos.Z - under > LegAloft)) return "";
        string seat = b.SeatName ?? "It";
        return SaysBothLand(b) ? $" {seat} may still be flying: its own words say Page Up and Page Down together stop that, so in walk mode hold Page Up, then press Page Down."
            : $" {seat} may still be flying.";
    }
}
