using LibreMetaverse;
using Microsoft.Extensions.Logging;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

namespace Sojourn.Access.Walk;

/// <summary>
/// A route's drive (docs/access-app.md > Walk mode > Recording a route > A drive): the vehicle she's on driven along a
/// recorded track (DriveTrack) at the pace it went, by driving after someone's own machinery (WalkMode.Convoy.cs: the
/// keys held for her, steered by the way the seat faces with its learned offset, never backward, Down only in measured
/// presses, the convoy's crossings, her own arrows or Space taking the wheel) with the track in place of the one ahead:
/// it aims along the track a second or so ahead of where she is on it, and holds Up while she's slower than the track
/// went a little further on, coming down in time for its slower stretches, its stops (waited out as long as they were)
/// and its end. Where she is along it is looked for only a little behind and a way ahead of where she was, so a track
/// that laps or crosses itself is never taken for its other pass. A jump: the approach is taken without Down and with Up
/// held through small overshoots, and in the air (as recorded there, or as the seat's height over the floor says now)
/// the wheel stays straight, Up as it was and no Down. Running wide of the track or anything that ends driving after
/// someone ends it, said by the route. Also here: whether the seat is in the air now, for the convoy and the recorder.
/// Written by Claude Opus 5.5, for the blind tester's grid drive with jumps, to ride it on her own.
/// </summary>
public sealed partial class WalkMode
{
    // off the track by more than RouteWide for RouteWideFor, or RouteWideNow at once: ran wide. The end within
    // RouteEndWithin of it; at least RouteFloor asked for where the track goes on (a crawl recorded isn't a stall). A start
    // within RouteStartWithin of the track. In the air as the seat's height says: for at most RouteAirFor (a floor the
    // collision model has only partly isn't a jump that long), and RouteAirAfter after a landing
    const float RouteAtEnd = 40f;
    const float RouteWide = 12f, RouteWideNow = 25f, RouteEndWithin = 2.5f, RouteFloor = 1.5f, RouteStartWithin = 25f, RouteWideRoom = 5f;
    const long RouteWideFor = 2000, RouteAirFor = 1500, RouteAirAfter = 400, RouteEndStopFor = 15_000;
    // Where the track was in the air, its word is taken only for RouteMarkTrust, till the seat's height can say (with no
    // floor known to measure from, as long as it was recorded and RouteMarkTrust more), never once landed since getting
    // there nor slower than RouteMarkPace: taken for the whole stretch, the blind tester's bike came to one
    // with Up let go, rolled to a stop 3 m before its end and stood there for good, no key held, resumed into the same
    const long RouteMarkTrust = 600;
    const float RouteMarkPace = 2f;
    // Off the track's height by more than RouteFallen for RouteFallenFor, not in the air: fallen off it (a raised track).
    // Not where the seat's on something (not in the air, at most RouteOnWithin over the floor) and the track on the ground
    // comes back within RouteFallen of her height within RouteFallenAhead along: beside it on a way of its own, as a horse
    // played backwards up a ramp where the recording had swum in the water beside it, the track 6 m under her and back at her
    // height 15 m on (the blind tester: told it was 6 m below her, she could only skip the 3 km left)
    const float RouteFallen = 5f, RouteFallenAhead = 30f, RouteOnWithin = 3f;
    const long RouteFallenFor = 1500;
    // Not moving with Up held for RouteStuckFor: backed off by Down, held till it's gone RouteBackOff (half as far again
    // the second time) or RouteBackFor is up, then on; twice within RouteStuckAgain of one place, then let go as before.
    // RouteBackFor was 1.5 s until lately: her motorbike reverses at 0.5-0.7 m/s, and hung on a staircase's base on
    // her sky track it backed off 0.6 and 0.4 m, not enough to come free (1.5 m on a resume did)
    const long RouteStuckFor = 2500, RouteBackFor = 3000;
    const float RouteBackOff = 2f, RouteBackPace = 2.5f, RouteStuckAgain = 15f;
    const float RouteBackNothing = 0.5f;   // a back-off slower than this backward, m/s on average, moved nothing of its own (in neutral: 0 to 0.4)
    // Climbing steeper than DriveTrack.SlopeStop by the seat's own moves over RouteClimbOver ms on the ground (at least
    // RouteClimbRun of them): no Down unless RouteClimbOverPace over the pace asked, and while it slows with Up held, Up let
    // go only that far over it (since then: before, always, and a car that gained on a climb ran on to 11-13 m/s where
    // 6-7.7 was asked and jumped off the ramp's crest; WalkMode.Convoy.cs). Letting go of Up there
    // slows it by itself (a 1 in 7 climb takes 1.5 m/s off a second, before any friction), and a vehicle slowed to a crawl
    // on a steep climb can stall and roll back down it: her bike, landing on a ramp at Region 26 at 10 m/s, had a Down press as the pace asked came down for a stop there, stopped, and rolled back down
    const long RouteClimbOver = 500;
    const float RouteClimbRun = 1.5f, RouteClimbOverPace = 4f;
    // ... and that allowance only while it slows on the climb with Up held, by this much over RouteClimbOver (WalkMode.Convoy.cs);
    // in the air, Up let go this far over the pace where the track records no jump
    const float RouteClimbSlowing = 0.2f, RouteAirOverPace = 1f;
    // A stop on the way: waited from up to RouteWaitWithin before its point; while waiting, steered as long as it's still
    // going faster than RouteWaitSteer (a stop come to at speed, past its point)
    const float RouteWaitWithin = 6f, RouteWaitSteer = 2f;
    const long RouteWaitAgain = 1500;   // a wait begun this soon after one ended is the same stop's
    // Not got on along the track by RouteGotOn in RouteGotOnFor (since its start, or a wait's end): slow, that's not moving
    // (WalkMode.Convoy.cs, by the stuck check)
    const float RouteGotOn = 0.5f;
    const long RouteGotOnFor = 2000;

    /// <summary>How a route's drive ended: why (the line, null when it reached its end), how far along the track it got,
    /// and whether it reached the end.</summary>
    /// <param name="HeldOver">The height of the track's end, where something under the vehicle held it up over it.</param>
    public readonly record struct RouteDriveEnd(string? Why, float Along, bool Finished, float? HeldOver = null);

    sealed class RouteRun
    {
        public readonly DriveTrack Track;
        public readonly Vector2[] P;       // the points in the grid's metres, as the convoy goes
        public float[] S => Track.S;
        public float Along, Off, Target;   // how far along it she is and how far off it; the pace asked for (the log)
        public int Waited = -1;            // the last stop on the way waited out (its point)
        public long WaitOverAt;           // when a stop's wait last ended
        public int StopAt = -1;            // the stop on the way the pace asked is 0 for now (waiting, or there to wait), else -1
        public int RolledAt = -1, Rolled;  // the stop it last went backward at, and how many times there
        public float GotOn = float.NegativeInfinity;   // the furthest along it has got, by RouteGotOn steps, and when
        public long GotOnAt = Environment.TickCount64;
        public long WaitUntil, OffSince, AirUntil, FallenSince;
        public bool Rejoins;               // off its height, not counted as fallen: the track comes back to hers ahead (RouteRejoins; the log)
        public float StartOff;             // how far off it began (a resume beside the track), till it's back within RouteWide
        public readonly Queue<(long T, Vector2 P, float Z)> Rise = new();   // the seat on the ground lately, for how steeply it climbs
        public readonly Queue<(long T, float Fwd)> Fwds = new();             // ... and how fast it went, for whether it's slowing
        public long MarkedSince, MarkedFor;   // on a stretch recorded in the air since (0: not), and how long it was there
        public bool ByMark;                   // in the air by the track's word alone (the log)
        public float StuckAt = float.NegativeInfinity;   // where along it last backed off, how often there, and from where
        public int BackOffs;
        public Vector2 BackFrom;
        public long BackOffSince;             // backing off since (0: not)
        public string? HeldInto;              // just over a border into it, a back-off moved nothing: waited as the crossing (BorderHold)
        public float BackFar;                 // ... this far, in flight from under something (0: as on the ground)
        public Flight? Fly;                   // flown: its heights followed by Page Up and Page Down (WalkMode.Flight.cs)
        readonly float[] _v;                  // each point's pace, a jump's run-up as fast as it was before (below)
        public readonly TaskCompletionSource<RouteDriveEnd> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // straight to a leg's waypoints (WalkMode.Leg.cs): the leg, the points it goes from and to, how far along each is,
        // and slowed or stopped for something standing on the way
        public LegRun? Leg;
        public int LegFrom, LegEnd;
        public float[] LegS = [];
        public float[]? LegHigh;               // over the ground: how high each point is (Track has no heights then, as it's not held to them)
        public float HighAt(float s) { int i = SegmentAt(s); return LegHigh is { } h && i + 1 < h.Length ? h[i] + (h[i + 1] - h[i]) * T(i, s) : 0; }
        public float? HeldOver;                // the track's height at its end, held up over it
        public bool Blocked;

        public long ToldAt;                   // when how far it is was last said
        /// <summary>How long the rest took as recorded, its stops too.</summary>
        public double SecsFrom(float s)
        {
            double secs = 0;
            for (int i = SegmentAt(s); i + 1 < P.Length; i++)
                secs += (S[i + 1] - MathF.Max(s, S[i])) / MathF.Max(0.5f, (Track.Points[i].V + Track.Points[i + 1].V) / 2) + (i + 1 > Waited ? Track.Points[i + 1].Wait : 0);
            return secs;
        }

        public bool Flown;                    // recorded in flight, whether or not this vehicle can fly it (its words)
        public TrackBends Bends => _bends ??= new TrackBends(At, S[^1]);   // its bends' pace (TrackBends.cs)
        TrackBends? _bends;
        public bool NoBends;                  // the recording's pace alone (the offline check's)
        public bool ForBend;                  // the pace asked is a bend's, or a border's by one (the log)
        public RouteLane? Lane;               // along the road's lane where the track runs along it (WalkMode.RouteLane.cs)
        public float Began;                   // how far along it started
        // going down, off the pace and how it coasts (WalkMode.RoutePace.cs): Up let go this much under the pace asked, the
        // track ahead falling so steeply (the log)
        public float Early, Falls;
        public readonly OffPace Pace = new();
        public readonly RouteSlopes Slopes = new();

        public RouteRun(DriveTrack track)
        {
            Track = track;
            P = track.Points.Select(p => new Vector2((float)p.X, (float)p.Y)).ToArray();
            // a takeoff's pace is over half a second each side of it, and its mark comes a moment after the real one, so a hard
            // landing is in it (17 m/s on the tester's track read as 10.7, and the bike slowed for the jump): the run-up's
            // last second is at least as fast as the track went before it
            _v = track.Points.Select(p => p.V).ToArray();
            for (int i = 1; i < P.Length; i++)
            {
                if (!Takeoff(i)) continue;
                float from = S[i] - track.Points[i].V * 0.9f;
                if (from <= 0) continue;
                int b = SegmentAt(from);
                float before = track.Points[b].V + (track.Points[b + 1].V - track.Points[b].V) * T(b, from);
                for (int k = i; k > b; k--) _v[k] = MathF.Max(_v[k], before);
            }
        }

        /// <summary>The segment along it: S[i] at or before s, S[i + 1] after.</summary>
        public int SegmentAt(float s)
        {
            int lo = 0, hi = S.Length - 1;
            if (s <= 0) return 0;
            if (s >= S[^1]) return S.Length - 2;
            while (hi - lo > 1) { int mid = (lo + hi) / 2; if (S[mid] <= s) lo = mid; else hi = mid; }
            return lo;
        }

        float T(int i, float s) => S[i + 1] - S[i] is var len && len > 1e-3f ? Math.Clamp((s - S[i]) / len, 0, 1) : 0;
        public Vector2 At(float s) { int i = SegmentAt(s); return Vector2.Lerp(P[i], P[i + 1], T(i, s)); }
        float V(float s) { int i = SegmentAt(s); return _v[i] + (_v[i + 1] - _v[i]) * T(i, s); }

        /// <summary>The track's height along it (null: a track kept without heights, before 2026-12-06).</summary>
        public float? Z(float s)
        {
            int i = SegmentAt(s);
            return Track.Points[i].Z is { } a && Track.Points[i + 1].Z is { } b ? a + (b - a) * T(i, s) : null;
        }

        /// <summary>The nearest place on the track between lo and hi along it: how far along, and how far off.</summary>
        public (float Along, float Off) Project(Vector2 me, float lo, float hi)
        {
            int i0 = SegmentAt(Math.Max(0, lo)), i1 = SegmentAt(Math.Min(S[^1], hi));
            float best = float.MaxValue, along = 0;
            for (int i = i0; i <= i1; i++)
            {
                var a = P[i];
                var ab = P[i + 1] - a;
                float len2 = ab.LengthSquared();
                float t = len2 < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(me - a, ab) / len2, 0, 1);
                float d = Vector2.Distance(me, a + ab * t);
                if (d < best) { best = d; along = S[i] + t * (S[i + 1] - S[i]); }
            }
            return (along, best);
        }

        /// <summary>The nearest place between lo and hi along it on the ground (not a jump's arc: a drive starts on the
        /// ground) and, given her height <paramref name="z"/>, level with her (within RouteFallen, where the track has
        /// heights): how far along, and how far off; null where there's none.</summary>
        public (float Along, float Off)? ProjectOn(Vector2 me, float? z, float lo, float hi)
        {
            int i0 = SegmentAt(Math.Max(0, lo)), i1 = SegmentAt(Math.Min(S[^1], hi));
            (float Along, float Off)? best = null;
            for (int i = i0; i <= i1; i++)
            {
                if (Track.Points[i].Air || Track.Points[i + 1].Air) continue;
                var a = P[i];
                var ab = P[i + 1] - a;
                float len2 = ab.LengthSquared();
                float t = len2 < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(me - a, ab) / len2, 0, 1);
                float d = Vector2.Distance(me, a + ab * t), along = S[i] + t * (S[i + 1] - S[i]);
                if (z is { } h && !Level(along, h)) continue;
                if (best is not { } b || d < b.Off) best = (along, d);
            }
            return best;
        }

        /// <summary>Where the track passes within <paramref name="within"/> of her on the ground and level with her (not a
        /// pass over or under hers, as a track over itself has, nor a jump's arc overhead), and within 8 m of as near as
        /// that comes (not the far side of a circuit), the pass nearest along it to <paramref name="near"/> (a track that
        /// laps passes a place once a lap: a start takes the first, a resume the one it got to), and the nearest such
        /// place on that pass; null when it passes nowhere so near. (Until lately that last place could be any, a
        /// jump's arc too: at the foot of a ramp the jump had landed on, three resumes said "The drive's track is 17
        /// metres above you here", the arc overhead.)</summary>
        public (float Along, float Off)? PassNear(Vector2 me, float? z, float near, float within)
        {
            if (ProjectOn(me, z, 0, S[^1]) is not { } nearest) return null;
            float reach = MathF.Min(within, nearest.Off + 8);
            float? pass = null;
            for (int i = 0; i + 1 < P.Length; i++)
            {
                if (Track.Points[i].Air || Track.Points[i + 1].Air) continue;
                var a = P[i];
                var ab = P[i + 1] - a;
                float len2 = ab.LengthSquared();
                float t = len2 < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(me - a, ab) / len2, 0, 1);
                if (Vector2.Distance(me, a + ab * t) > reach) continue;
                float along = S[i] + t * (S[i + 1] - S[i]);
                if (z is { } h && !Level(along, h)) continue;
                if (pass is not { } p || MathF.Abs(along - near) < MathF.Abs(p - near)) pass = along;
            }
            return pass is { } s ? ProjectOn(me, z, s - 30, s + 30) : null;
        }

        public bool Level(float s, float z) => Z(s) is not { } at || MathF.Abs(at - z) <= RouteFallen;

        public bool AirAt(float s) { int i = SegmentAt(s); return Track.Points[i].Air || Track.Points[i + 1].Air; }
        bool Takeoff(int i) => i + 1 < P.Length && !Track.Points[i].Air && Track.Points[i + 1].Air;

        /// <summary>How long the stretch in the air she's on took as recorded, from here to its landing.</summary>
        public long AirFrom(float s)
        {
            double secs = 0;
            for (int i = SegmentAt(s); i + 1 < P.Length && (Track.Points[i].Air || Track.Points[i + 1].Air); i++)
                secs += (S[i + 1] - MathF.Max(s, S[i])) / MathF.Max(1f, (Track.Points[i].V + Track.Points[i + 1].V) / 2);
            return (long)(secs * 1000);
        }

        /// <summary>A jump's takeoff within d ahead.</summary>
        public bool TakeoffWithin(float s, float d)
        {
            for (int i = SegmentAt(s) + 1; i < P.Length && S[i] <= s + d; i++) if (Takeoff(i)) return true;
            return false;
        }

        /// <summary>A stop on the way not yet waited out, its point within d ahead or behind her: its index, else -1.</summary>
        public int PendingWait(float s, float d)
        {
            for (int i = Waited + 1; i < P.Length && S[i] <= s + d; i++) if (Track.Points[i].Wait > 0) return i;
            return -1;
        }

        /// <summary>The stop it's at counted as waited out, with any more that would be waited where she is (a stop crept
        /// on from is kept as two, a few metres apart); its point along the track.</summary>
        public float EndWait()
        {
            float at = StopAt >= 0 ? S[StopAt] : Along;
            while (Waited + 1 < P.Length && S[Waited + 1] <= MathF.Max(Along, at) + RouteWaitWithin) Waited++;
            (WaitUntil, StopAt) = (0, -1);
            WaitOverAt = GotOnAt = Environment.TickCount64;
            return at;
        }

        /// <summary>The pace it was recorded at round here, by the time it took over 100 m: a horse's steps are recorded as anything
        /// from its walk to twice that, and TargetAt takes the most of what's ahead (2.4 asked of one recorded at 1.6).</summary>
        public float Recorded(float s)
        {
            float took = 0, went = 0;
            for (int i = Math.Max(1, SegmentAt(MathF.Max(0, s - 40))); i < P.Length && S[i] < s + 60; i++)
            {
                float d = S[i] - S[i - 1];
                (went, took) = (went + d, took + d / MathF.Max(RouteFloor, _v[i]));
            }
            return took > 0 ? went / took : TargetAt(s, 0);
        }

        /// <summary>The pace asked for here, going at <paramref name="speed"/>: the fastest recorded over the next 3 m and
        /// a second (so a start from standing asks for the pace it set off to), at least RouteFloor, and no faster than what's
        /// ahead allows, braking at ConvoyBraking after 0.3 s: each point's speed (RouteFloor at least), a stop not yet
        /// waited out and the end 0, looking no further than a jump's takeoff (a jump is taken at the speed it was, whatever
        /// came after it); and no faster than its bends are taken at (BendPace).</summary>
        public float TargetAt(float s, float speed) => MathF.Min(AsRecorded(s, speed), BendPace(s, speed));

        /// <summary>The pace for the track's bends ahead and a border by one (TrackBends): on the ground, not to a card's waypoints
        /// (its pace is hers), nor coming to a jump or in the air, and looking no further than a jump's run-up.</summary>
        public float BendPace(float s, float speed)
        {
            float run = MathF.Max(12f, speed * 2);
            if (Fly != null || Leg != null || NoBends || AirAt(s) || TakeoffWithin(s, run)) return float.MaxValue;
            float to = s + 80;
            for (int i = SegmentAt(s) + 1; i < P.Length && S[i] <= to + run; i++) if (Takeoff(i)) { to = S[i] - run; break; }
            return Bends.Pace(s, to, speed * 0.3f);
        }

        float AsRecorded(float s, float speed)
        {
            var pts = Track.Points;
            float reach = 3 + speed, v = MathF.Max(V(s), V(s + reach));
            int i = SegmentAt(s) + 1;
            for (int k = i; k < P.Length && S[k] < s + reach; k++) v = MathF.Max(v, _v[k]);
            v = MathF.Max(v, RouteFloor);
            float react = speed * 0.3f;
            for (; i < P.Length && S[i] - s < 80; i++)
            {
                bool stop = i == P.Length - 1 || pts[i].Wait > 0 && i > Waited;
                float vi = stop ? 0 : MathF.Max(RouteFloor, _v[i]);
                v = MathF.Min(v, MathF.Sqrt(vi * vi + 2 * ConvoyBraking * MathF.Max(0, S[i] - s - react)));
                if (Takeoff(i)) break;
            }
            return v;
        }
    }

    (RouteRun Run, long At)? _routeEnding;

    /// <summary>A route's //drive: the vehicle she's on driven along the track from the nearest place on it (to
    /// <paramref name="from"/> along it when resuming, else within its first 60 m, else where it passes her nearest along
    /// to that or its start), within 25 m. <paramref name="flown"/> (WasFlown), on a vehicle that takes Page Up and Page
    /// Down: at whatever height, and flown to the track's. Null, with why, when it can't; else a task ending once it's done.</summary>
    /// <param name="fresh">The route's first step, played from the top: one found at its far end is left to the route to
    /// say (<paramref name="atEnd"/>, how far along it she is), not driven.</param>
    public Task<RouteDriveEnd>? DriveRoute(DriveTrack track, float? from, bool flown, bool fresh, out string? why, out float? atEnd)
    {
        why = null;
        atEnd = null;
        if (Me() is not { Sitting: true } b) { why = "You're not seated: the drive needs you on the vehicle. Sit on it, then //route resume."; return null; }
        string seat = b.SeatName ?? "your seat";
        string? cant = !KeysKept ? $"{seat} hasn't taken your keys" : _railTrack != null ? $"{seat} runs on rails"
            : Throttle != null ? $"{seat} runs on a throttle" : null;
        if (cant != null) { why = $"I can't drive the route: {cant}."; return null; }
        // (as it's played: where it went back the way it came left out, stops on a slope not made; DriveTrack.Played)
        // Flown by a vehicle that can be raised: as it went, from any height
        bool fly = flown && TakesUpDown;
        var changes = new List<string>();
        var played = fly ? track.AsFlown() : track.Played(out changes);
        var run = new RouteRun(played) { Fly = fly ? new Flight { Rough = !track.Flown } : null, Flown = flown };
        var me = Global(b);
        float? z = fly ? null : b.Pos.Z;
        float within = fly ? FlyStartWithin : RouteStartWithin;
        // from the ground at her level: within its first 60 m (resumed, 40 m either side of where it got to), else where
        // it passes her (not simply the nearest anywhere: on a track that laps, that was any lap's pass by here, the last
        // as likely as the first)
        var at = from is { } f ? run.ProjectOn(me, z, f - 40, f + 40) : run.ProjectOn(me, z, 0, 60);
        if (at == null || at.Value.Off > within) at = run.PassNear(me, z, from ?? 0, within) ?? at;
        if (at is not { } start || start.Off > within)
        {
            // none: the track on the ground nearest her, where that's within reach but over or under her, else how far
            var ground = run.ProjectOn(me, null, 0, played.Length) ?? run.Project(me, 0, played.Length);
            if (ground.Off <= RouteStartWithin && run.Z(ground.Along) is { } level)
            {
                // ("6 metres above you, 14 metres, twelve o'clock.")
                float up = level - b.Pos.Z;
                var to = run.At(ground.Along) - me;
                string where = to.Length() < 1 ? " here" : ", " + Bearings.Relative(to.X, to.Y, 0, Compass(b.Yaw));
                string off = $"{Bearings.Metres(MathF.Abs(up))} {(up > 0 ? "above" : "below")} you{where}";
                why = flown ? $"This drive was flown: its track is {off}, and {seat} doesn't take Page Up and Page Down, so I can't take it there. It needs something they raise and lower."
                    : $"The drive's track is {off}. On it, //route resume drives it."
                      + (!TakesUpDown ? "" : up > 0 ? $" If {seat} flies, hold Page Up in walk mode till it rises, then //route resume."
                        : $" If {seat} is flying, hold Page Down in walk mode till it's down, then //route resume.");
                return null;
            }
            var first = run.P[0] - me;
            why = $"You're {Bearings.Metres(ground.Off)} from the drive's track; it starts {Bearings.Relative(first.X, first.Y, 0, Compass(b.Yaw))}. "
                + $"Within {Bearings.Metres(within)} of it, //route resume drives it.";
            return null;
        }
        // played from the top where it finishes, its start well away (the card for the other way, or this one the wrong way
        // round: her "Rte 1.4 Didugua to Region 25 Jctn backwards" played in Didugua said "Route finished" at once, twice). A loop's start is its end, and is found first
        if (fresh && start.Along >= played.Length - RouteAtEnd && Vector2.Distance(run.P[0], run.P[^1]) > 2 * RouteAtEnd)
        {
            atEnd = start.Along;
            return null;
        }
        if (start.Along >= played.Length - RouteEndWithin) return Task.FromResult(new RouteDriveEnd(null, played.Length, true));
        run.Along = run.Began = start.Along;
        // (stops behind her are past; resumed, so is one she's stopped at, as a wait is waited from up to 6 m before its
        // point: she most likely took the wheel to cut it short, and going on waited it all again)
        float past = from != null ? start.Along + RouteWaitWithin : start.Along - 2;
        while (run.Waited + 1 < run.P.Length && run.S[run.Waited + 1] < past) run.Waited++;
        if (_convoy is { } was) EndConvoy($"No longer {was.Doing}: driving the route instead.");
        // (a stop begun as the last drive ran wide held Down beside this one's Up, and ran out its 10 s as "Couldn't stop
        // it: it's still moving at 7 metres a second" while the resumed drive went on fine, 2026-12-18)
        CancelStop(quiet: true);
        if (_seatLearned?.Seat != b.SeatName) _seatLearned = new SeatLearned(b.SeatName);
        run.StartOff = start.Off;
        var c = _convoy = new Convoy("the route", UUID.Zero, ConvoyGap, _seatLearned!) { Route = run };
        ConvoyLog($"driving the route: {run.P.Length} points, {played.Length:0} m, {track.Secs:0} s as recorded, from {start.Along:0} m along ({start.Off:0.0} m off it), in {b.RegionName}");
        if (flown) ConvoyLog(fly ? $"flown: by Page Up and Page Down, from {b.Pos.Z:0} m up, the track {run.Z(start.Along):0} there" : "flown, but the seat doesn't take Page Up and Page Down: driven as on the ground");
        if (changes.Count > 0) ConvoyLog($"the track as played: {string.Join("; ", changes)}");
        ConvoyLog($"the seat driven: {seat}");
        new Thread(() => ConvoyPresses(c)) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "convoy presses" }.Start();
        return run.Done.Task;
    }

    /// <summary>Off the track's height but not fallen from it (RouteFallenAhead): the seat on something, and where along the track,
    /// within RouteFallenAhead ahead, it's on the ground within RouteFallen of her height <paramref name="z"/>; null where it isn't.
    /// Something fallen into a hole beside the way, or off a raised one, has the way still over it ahead, and stops as before. On
    /// something: not in the air nor known to be over RouteOnWithin above the floor (not known at all on a busy PC, where the
    /// collision model's slow to answer), nor going down fast. It holds only while the track ahead comes back to her height, which
    /// her going on along it soon settles one way or the other; one held up beside it is the stuck rule's (RouteStuckFor).</summary>
    float? RouteRejoins(RouteRun r, float along, Body b)
    {
        if (_airSince != 0 || SeatClear > RouteOnWithin || b.Vel.Z < -2f) return null;
        float z = b.Pos.Z;
        for (float s = along, end = MathF.Min(along + RouteFallenAhead, r.S[^1]); s <= end; s += 1f)
            if (!r.AirAt(s) && r.Level(s, z)) return s;
        return null;
    }

    /// <summary>The route playing it stopped (//route stop, //route skip, //kill; her keys and Space have ended the drive
    /// already): a drive under way ends, the vehicle stopped by its controls if it's moving, as Space would.</summary>
    public void EndRouteDrive()
    {
        if (_convoy?.Route is { Leg: null })
        {
            EndConvoy("The route stopped.");
            if (Me() is { Sitting: true } b && Moving(b) && _vstop == null) Line(StartVehicleStop(b, "the route stopped", heldUp: true) ?? "Stopping.");
        }
        if (_routeEnding is { Run.Leg: null } e) { _routeEnding = null; e.Run.Done.TrySetResult(new RouteDriveEnd(null, e.Run.Along, true)); }
    }

    /// <summary>A route's drive, each tick: where she is along the track, what ends it (running wide, its end), where to
    /// aim, the pace asked for, and whether it's coming up to a jump, in the air or waiting out a stop. False when it
    /// ended this tick.</summary>
    bool RouteAim(Convoy c, RouteRun r, Body b, long now, Vector2 me, float ground, float reach,
        out Vector2 aim, out float target, out bool approach, out bool air, out bool waiting)
    {
        aim = default;
        target = 0;
        approach = air = waiting = false;
        bool recordedAir = r.AirAt(r.Along);
        // (in the air the seat's place can come seldom, and a crossing's seat late: further ahead to look for her then)
        float ahead = MathF.Max(30f, ground * 3 + 15) + (recordedAir || r.Fly == null && _airSince != 0 || now - c.CrossedAt < 5000 ? 40 : 0);
        var (along, off) = r.Project(me, r.Along - 8, r.Along + ahead);
        (r.Along, r.Off) = (along, off);
        if (along > r.GotOn + RouteGotOn) (r.GotOn, r.GotOnAt) = (along, now);
        // begun further off than running wide is (a resume where the last ran wide, up to RouteStartWithin): wide from
        // there and RouteWideRoom more, till it's back within RouteWide (her two resumes 16 and 17 m off at a deck's end
        // each let go 2 s on, the second already turning onto the track)
        if (off <= RouteWide) r.StartOff = 0;
        float wide = MathF.Max(r.Fly != null ? FlyWide : RouteWide, r.StartOff + RouteWideRoom),
            wideNow = MathF.Max(r.Fly != null ? FlyWideNow : RouteWideNow, r.StartOff + RouteWideRoom);
        if (r.Leg != null) { }   // (its way's laid again from where she is instead: LegKeep)
        else if (off > wide) { if (r.OffSince == 0) r.OffSince = now; }
        else r.OffSince = 0;
        if (r.Leg == null && (off > wideNow || r.OffSince != 0 && now - r.OffSince > RouteWideFor))
        {
            ConvoyLog($"route: {off:0.0} m off the track at {along:0} m along, in {b.RegionName} {b.Pos.X:0},{b.Pos.Y:0}: letting go");
            bool moving = Moving(b);
            string? not = moving ? StartVehicleStop(b, "ran wide", heldUp: true) : null;
            EndConvoy($"You ran wide of the route, {Bearings.Metres(off)} off it, so I've let go of the keys"
                + (!moving ? "." : not == null ? " and I'm stopping." : $". {not}"));
            return false;
        }
        bool flying = r.Fly == null && _airSince != 0 && now - _airSince < RouteAirFor;
        bool offLevel = r.Fly == null && r.Z(along) is { } lz && !flying && !r.AirAt(along) && now - c.CrossedAt > 2000 && MathF.Abs(lz - b.Pos.Z) > RouteFallen;
        if (offLevel && RouteRejoins(r, along, b) is { } back)
        {
            if (!r.Rejoins)
            {
                float by = b.Pos.Z - r.Z(along)!.Value;
                ConvoyLog(Inv($"route: {MathF.Abs(by):0.0} m {(by > 0 ? "over" : "under")} the track's height at {along:0} m along, in {b.RegionName} {b.Pos.X:0},{b.Pos.Y:0},{b.Pos.Z:0}, ")
                    + Inv($"on something, and the track's at that height {back - along:0} m on: driving on"));
            }
            (r.Rejoins, offLevel) = (true, false);
        }
        else r.Rejoins = false;
        if (offLevel && r.Z(along) is { } level)
        {
            if (r.FallenSince == 0) r.FallenSince = now;
            else if (now - r.FallenSince > RouteFallenFor)
            {
                float up = level - b.Pos.Z;
                ConvoyLog($"route: {up:0.0} m under the track's height at {along:0} m along, in {b.RegionName} {b.Pos.X:0},{b.Pos.Y:0},{b.Pos.Z:0}: letting go");
                bool moving = Moving(b);
                string? not = moving ? StartVehicleStop(b, "off the track", heldUp: true) : null;
                string far = $"{Bearings.Metres(MathF.Abs(up))} {(up > 0 ? "above" : "below")} you";
                EndConvoy((r.Flown ? $"This drive was flown: from here its track is {far}, and {b.SeatName ?? "your seat"} doesn't take Page Up and Page Down, so I've let go of the keys"
                        : $"You've come off the track, it's {far}, so I've let go of the keys")
                    + (!moving ? "." : not == null ? " and I'm stopping." : $". {not}"));
                return false;
            }
        }
        else r.FallenSince = 0;
        bool atEnd = along >= r.S[^1] - RouteEndWithin;
        if (atEnd && r.Fly == null) { RouteFinish(r, b, now); return false; }
        if (!r.AirAt(along)) r.MarkedSince = 0;
        else if (r.MarkedSince == 0) (r.MarkedSince, r.MarkedFor) = (now, now - _airKnownAt < 500 ? RouteMarkTrust : r.AirFrom(along) + RouteMarkTrust);
        bool marked = r.MarkedSince != 0 && now - r.MarkedSince < r.MarkedFor && _airEndedAt < r.MarkedSince && ground > RouteMarkPace;
        if (flying || marked) r.AirUntil = now + RouteAirAfter;
        air = now < r.AirUntil;
        r.ByMark = air && !flying && marked;
        approach = !air && r.TakeoffWithin(along, MathF.Max(12f, ground * 2));
        target = r.TargetAt(along, ground);
        int w = r.PendingWait(along, RouteWaitWithin);
        r.StopAt = -1;
        if (w >= 0)
        {
            // at a stop on the way (the pace asked for comes down to it): stopped there, then waiting as long as it was recorded
            int secs = r.Track.Points[w].Wait;
            if (along >= r.S[w] - 1.5f || r.WaitUntil != 0) (target, r.StopAt) = (0, w);
            if (r.WaitUntil == 0 && (ground < 0.5f || along > r.S[w] + 8))
            {
                r.WaitUntil = now + secs * 1000L;
                ConvoyLog($"route: waiting {secs} s at {r.S[w]:0} m along, as recorded");
                // (every one: said only from 5 s until lately, the blind tester's 4 s at a border went silent, and on her
                // pickup she took it for a stall and pressed Down, which took the wheel. A stop crept on from, kept as two a few
                // metres apart, is said once as their total, as a run of //pause lines is)
                if (now - r.WaitOverAt > RouteWaitAgain && WaitsFrom(r, w) is var all)
                    Line($"Waiting {RouteRecorder.WaitWords(all)}, as recorded.{(all >= 30 ? " //route skip drives on." : "")}");
            }
            else if (r.WaitUntil != 0 && now >= r.WaitUntil)
            {
                (r.Waited, r.WaitUntil, r.StopAt, r.GotOnAt, r.WaitOverAt) = (w, 0, -1, now, now);
                // another stop where she is (one crept on from is kept as two, a few metres apart): waited from the next
                // tick, Up not held between (TargetAt looks only ahead: at a deck's end her bike was given Up for a tick
                // between two such, went to 3.5 m/s and coasted on past where the track turned round)
                if (r.PendingWait(along, RouteWaitWithin) is >= 0 and var next) (target, r.StopAt) = (0, next);
                else target = r.TargetAt(along, ground);
                ConvoyLog("route: waited; going on");
            }
            waiting = r.WaitUntil != 0;
        }
        if (r.Leg != null)
        {
            if (!LegPace(c, r, b, now, me, ground, reach, ref target, ref waiting, out bool standing)) return false;
            if (standing) { r.Target = target; aim = r.At(along + reach); return true; }
        }
        else RouteProgress(r, b, now);
        if (r.Fly is { } fly && !FlyTick(c, r, fly, b, now, ground, atEnd, ref target, ref waiting)) return false;
        r.Target = target;
        r.ForBend = target > 0 && target >= r.BendPace(along, ground) - 0.01f;
        // (along the road's lane where the track runs along it: WalkMode.RouteLane.cs)
        aim = RouteLaneAim(r, b, now, along, along + reach, ground, air);
        return true;
    }

    /// <summary>A stop on the way left out where it's waited: by //route skip while there (the person's word, in the
    /// route's), or going backward there (a slope after all, where a vehicle let go rolls back: going on beats rolling
    /// down it). Logged; nothing said here.</summary>
    void RouteWaitEnded(RouteRun r, string why)
    {
        float at = r.EndWait();
        ConvoyLog($"route: the stop at {at:0} m along left out ({why}), {r.Along:0} m along; going on");
    }

    /// <summary>//route skip while a route's drive waits at one of its stops (or is there to wait): that stop left out,
    /// with any others that would be waited where she is, and the drive goes on. False when it isn't at one.</summary>
    public bool SkipRouteWait()
    {
        if (_convoy?.Route is not { StopAt: >= 0 } r) return false;
        RouteWaitEnded(r, "//route skip");
        return true;
    }

    /// <summary>A route's drive went on from one of its stops by itself just now: a //route skip typed for the wait comes too late,
    /// and would take the rest of the drive (on the test's kart, rolled back on a stop, 2026-12-28).</summary>
    public bool RouteWaitJustOver => _convoy?.Route is { WaitOverAt: > 0 and var on } && Environment.TickCount64 - on < 5000;

    // How far a route's drive is, said by itself this often: on a horse at a walk, the blind tester heard nothing for minutes
    // at a time and thought it stuck, stopping and starting it five times
    const long RouteTellEvery = 180_000;

    void RouteProgress(RouteRun r, Body b, long now)
    {
        if (r.ToldAt == 0) r.ToldAt = now;
        if (now - r.ToldAt < RouteTellEvery || r.S[^1] - r.Along < 50) return;
        r.ToldAt = now;
        string far = $"{DriveTrack.LengthWords(r.Along)} of {DriveTrack.LengthWords(r.S[^1])}, {(r.WaitUntil != 0 ? "waiting as recorded" : SpeedWords(Going(b)))}.";
        if (InTurn is { } turn) { Kept(far, recent: false); turn(far); } else ByItself(far);
    }

    /// <summary>How a route's drive under way is going, for //route and E: "Driving at 1.5 metres a second, 340 metres of 4.5
    /// kilometres, about 41 minutes to go." Null with none.</summary>
    public string? RouteLine()
    {
        if (_convoy?.Route is not { Leg: null } r || Me() is not { } b) return null;
        r.ToldAt = Environment.TickCount64;
        float speed = Going(b);
        double secs = r.SecsFrom(r.Along);
        string how = r.WaitUntil != 0 ? "Waiting, as recorded" : SeatInDoubt(b) ? "Crossing a border" : speed < 0.2f ? "Not moving just now" : $"Driving at {SpeedWords(speed)}";
        if (how.StartsWith("Driving at", StringComparison.Ordinal) && LaneWords(r) is { } keeping) how += $", {keeping}";
        return $"{how}, {DriveTrack.LengthWords(r.Along)} of {DriveTrack.LengthWords(r.S[^1])}, about {RouteRecorder.WaitWords(Math.Max(1, (int)Math.Round(secs)))} to go.";
    }

    /// <summary>How fast she's going over the ground, for telling: seated, by where the region put the seat over the last two
    /// seconds, as one moved by its script in steps reads as 0 between them (a horse at 1.5 m/s did at half the looks, and the assistant told the blind tester four times that she'd stopped); else the region's word.</summary>
    public float Going(Body b) => b.Sitting && SeatSpeed(2000) is { } s ? s : Speed(b);

    /// <summary>How far she is from the nearest of a drive's way (m).</summary>
    public float OffTrack(DriveTrack track)
    {
        if (Me() is not { } b) return float.PositiveInfinity;
        var run = new RouteRun(track.Played(out _));
        return run.ProjectOn(Global(b), b.Pos.Z, 0, run.S[^1])?.Off ?? float.PositiveInfinity;
    }

    /// <summary>What's left of a route's drive under way (m), else null.</summary>
    public float? RouteLeft => _convoy?.Route is { Leg: null } r ? r.S[^1] - r.Along : null;

    /// <summary>A route's drive is at one of its stops, waiting or there to wait.</summary>
    public bool AtRouteStop => _convoy?.Route is { StopAt: >= 0 };

    /// <summary>How steeply the seat climbs by its own moves over the last RouteClimbOver ms on the ground (rise over run;
    /// below 0 going down); null in the air or just after a crossing, or with under RouteClimbRun of moves.</summary>
    static float? RouteClimb(Convoy c, RouteRun r, long now, Vector2 me, float z, bool air)
    {
        var q = r.Rise;
        if (air || now - c.CrossedAt < 2000) { q.Clear(); return null; }
        q.Enqueue((now, me, z));
        while (now - q.Peek().T > RouteClimbOver) q.Dequeue();
        var (_, p0, z0) = q.Peek();
        float run = Vector2.Distance(p0, me);
        return run >= RouteClimbRun ? (z - z0) / run : null;
    }

    /// <summary>Slowing by the drive's speed forward over the last RouteClimbOver ms on the ground (at least 300 ms of it): for
    /// the climb's allowance over the pace, which is only for a vehicle the climb is slowing. Kept while RouteClimb's is.</summary>
    static bool RouteSlowing(RouteRun r, long now, float fwd)
    {
        var q = r.Fwds;
        if (r.Rise.Count == 0) { q.Clear(); return false; }
        q.Enqueue((now, fwd));
        while (now - q.Peek().T > RouteClimbOver) q.Dequeue();
        return now - q.Peek().T >= 300 && fwd < q.Peek().Fwd - RouteClimbSlowing;
    }

    /// <summary>The seat not sent over a crossing for longer than a moment (WalkMode.Convoy.cs > ConvoyByMap for driving
    /// after someone): where she'd be by now, carried on the way she was going at her pace, along the track; Up let go
    /// there if the track turns or slows ahead. Nothing pressed: the wheel straight and no Down till the seat comes.</summary>
    void RouteByReckoning(Convoy c, RouteRun r, long now)
    {
        if (c.LastMe is not { } last || !c.Fwd) return;
        var me = last + c.Heading * MathF.Max(0, c.LastPace) * MathF.Min(3f, (now - c.LastMeAt) / 1000f);
        var (along, _) = r.Project(me, r.Along - 5, r.Along + 60);
        float target = r.TargetAt(along, MathF.Max(0, c.LastPace));
        var on = r.At(along + 10) - r.At(along);
        float bend = on.LengthSquared() > 1 ? MathF.Abs(Wrap(MathF.Atan2(on.Y, on.X) - MathF.Atan2(c.Heading.Y, c.Heading.X))) : 0;
        if (c.LastPace <= target + 1 && bend <= 0.45f) return;
        c.Fwd = false;
        ConvoyLog($"route: the seat not sent for {(now - c.DoubtSince) / 1000.0:0.0} s: by where I'd be, {along:0} m along, the track "
            + (bend > 0.45f ? $"turns {bend * 180 / MathF.PI:0} degrees ahead" : $"slower ahead ({target:0.0} m/s)") + ": Up let go");
    }

    /// <summary>The track's end reached: the keys let go and the vehicle stopped by its controls (Stopping a vehicle),
    /// and the drive done once it has (RouteEndTick), so the route's next step (standing up) finds it still.</summary>
    void RouteFinish(RouteRun r, Body b, long now)
    {
        _convoy = null;
        _convoyEndedAt = now;
        ConvoyLog($"route: the drive's end reached, {r.Along:0} m along of {r.S[^1]:0}, {r.Off:0.0} m off it, in {b.RegionName} {b.Pos.X:0},{b.Pos.Y:0}");
        RouteLaneSummary(r, r.Along - r.Began);
        RoutePaceSummary(r);
        string? not = Moving(b) ? StartVehicleStop(b, "the drive's end", heldUp: true) : null;
        if (not != null) ConvoyLog($"route: at its end the stop didn't press: {not}");
        _routeEnding = (r, now);
    }

    void RouteEndTick(long now)
    {
        if (_routeEnding is not { } e || _vstop != null && now - e.At < RouteEndStopFor) return;
        _routeEnding = null;
        if (e.Run.Leg is { } leg) { LegArrived(leg, e.Run.LegEnd); return; }
        e.Run.Done.TrySetResult(new RouteDriveEnd(null, e.Run.Along, true, e.Run.HeldOver));
    }

    /// <summary>For the log: a route drive's state.</summary>
    static string RouteState(RouteRun r, bool approach, bool air, bool waiting) =>
        $"route: {r.Along:0} m along of {r.S[^1]:0}, {r.Off:0.0} m off it, the pace asked {r.Target:0.0} m/s" + (r.ForBend ? " for a bend" : "")
        + (r.Early > 0 ? $", Up let go {r.Early:0.0} under it, the track going down {r.Falls * 100:0}%" : "")
        + (r.Fly?.State ?? "")
        + (r.Fly is { Hold: true } ? "" : waiting ? ", waiting" : r.BackOffSince != 0 ? ", backing off" : air ? r.ByMark ? ", in the air as recorded" : ", in the air" : approach ? ", coming to a jump" : "")
        + (r.Lane is { } lane ? LaneState(lane) : "");

    /// <summary>A route's drive not moving with Up held: a little way back by Down, then on, aimed at the track again,
    /// twice about one place (against a wall, the Up that held it there never would). True while backing off, the keys
    /// its own.</summary>
    bool RouteBackOffTick(Convoy c, RouteRun r, Body b, long now, Vector2 me, float fwdSaid, float? fwdMoved)
    {
        if (r.BackOffSince == 0)
        {
            // (only a vehicle that has gone forward for the drive before: one that never moved wants its engine started, not a
            // wall. Seen a few times is enough: waiting for the 10 that teach its forward way, the test's kart, driven 45 m
            // just before, was let go of against a rise it backs off from as often as not, 2026-12-17)
            // (nor on a region's edge it's going out over, nor just over one where a back-off has moved nothing: the crossing is
            // as likely what holds it, and it's waited, BorderHold)
            if (c.StuckSince == 0 || now - c.StuckSince < RouteStuckFor || c.Learned.OffsetSeen < 3 || r.HeldInto != null
                || BorderHold(c, b, now) is { Out: true }) return false;
            if (MathF.Abs(r.Along - r.StuckAt) > RouteStuckAgain) r.BackOffs = 0;
            if (r.BackOffs == 2) return false;
            r.BackOffs++;
            (r.StuckAt, r.BackFrom, r.BackOffSince, c.StuckSince) = (r.Along, me, now, 0);
            ConvoyLog($"route: not moving with Up held for {RouteStuckFor / 1000.0:0.0} s at {r.Along:0} m along: backing off ({r.BackOffs} of 2)");
            // (a drive that hasn't got on along its track yet: said only if the back-off shows it's not the gear, below)
            if (r.BackOffs == 1 && r.Along - r.Began >= 1) Line("Stuck: backing off a little.");
        }
        float gone = Vector2.Distance(me, r.BackFrom), far = r.BackFar > 0 ? r.BackFar : RouteBackOff * (r.BackOffs == 2 ? 1.5f : 1);
        float back = -MathF.Min(fwdSaid, fwdMoved ?? fwdSaid);
        c.Fwd = c.Left = c.Right = false;
        if (gone >= far || now - r.BackOffSince > (r.BackFar > 0 ? FlyBackOutFor : RouteBackFor))
        {
            long began = r.BackOffSince;
            // (how fast it went backward, on average: in neutral on the test's strip, which rises the way it drives, the kart
            // rolled back down it 1.4 m in 3 s, 0.4 m/s, while Down did nothing; reversing, the kart goes 2 m in a second, her
            // motorbike 0.5-0.7 m/s)
            float backward = -Vector2.Dot(me - r.BackFrom, c.Heading) / MathF.Max(0.5f, (now - began) / 1000f);
            bool never = r.StuckAt - r.Began < 1;
            ConvoyLog($"route: backed off {gone:0.0} m in {now - began} ms, at {MathF.Max(0, back):0.0} m/s: on again");
            (r.BackOffSince, r.BackFar) = (0, 0);
            if (backward < RouteBackNothing && BorderHold(c, b, now) is { Out: false } over)
            {
                // just over a border and the back-off moved nothing: the crossing holding it, as likely as not (BorderHold)
                r.HeldInto = over.Into;
                ConvoyLog($"route: the back-off moved nothing just into {b.RegionName}: waited as the crossing");
            }
            else if (backward < RouteBackNothing && never && _pageKeyAt < began - RouteStuckFor)
            {
                // nor anything in this drive: in neutral, or not started, as likely as against something. Till one day the
                // back-off's "Stuck" was all she heard of it at first, twice more after it; backed off, as a route played
                // backwards from where its drive ended may need (it starts facing the way it came), and given the gear hint
                // only when that moves nothing too (her Page Up meanwhile, a gear she's putting in, lets it go on)
                ConvoyLog(Inv($"route: the back-off moved it nothing backward of its own ({backward:0.0} m/s), and it hasn't got on along the track in this drive: let go, with the gear hint"));
                EndConvoy(NotMoving(c, b, never: true));
                return true;
            }
            else if (r.BackOffs == 1 && never && backward >= RouteBackNothing) Line("Stuck: backed off a little.");
            return false;
        }
        // (in presses, each let go by its own thread: a vehicle's Down can be a strong reverse)
        if (back < RouteBackPace && !c.PressDown) ConvoyPress(c, up: false, now);
        return true;
    }

    // --- in the air ------------------------------------------------------------------------------------------------
    // The seat's height over the floor under it (a ray down past the vehicle, the higher of what it meets and the ground),
    // ten times a second while driving after someone, a route's drive or a route recording: over the usual (the lowest
    // quarter of the last 5 s) by more than a metre two looks running, with the seat moving up or down, is in the air;
    // under 0.6 m over two running is down. Over 30 m isn't taken (a floor the collision model doesn't have), nor a
    // crossing's first 2 s.

    /// <summary>The seat is in the air as its height over the floor says (a jump), for the recorder.</summary>
    public bool Airborne => _airSince != 0;
    /// <summary>The seat she's on has her keys and isn't on rails or a throttle: she drives it (the recorder keeps a drive).</summary>
    public bool SeatDriven => KeysKept && _railTrack == null && Throttle == null;
    /// <summary>Seated on something she drives: a route's drive can start.</summary>
    public bool ReadyToDrive => Me() is { Sitting: true } && SeatDriven;

    readonly Queue<(long T, float Clear)> _clears = new();
    readonly Queue<(long T, float Z)> _airZ = new();
    (long At, float Metres)? _clearLast;
    /// <summary>How far the seat is over the floor (or the water), for the recorder; null when not known just now.</summary>
    public float? SeatClear => _clearLast is { } c && Environment.TickCount64 - c.At < 600 ? c.Metres : null;
    long _airSince, _airEndedAt = long.MinValue / 2, _airAskedAt, _airCrossedAt, _airKnownAt = long.MinValue / 2;
    ulong _airRegion;
    int _airVotes;
    bool _airBusy;

    /// <summary>In the air now, for at most RouteAirFor, or landed within RouteAirAfter.</summary>
    bool AirLately(long now) => _airSince != 0 && now - _airSince < RouteAirFor || now - _airEndedAt < RouteAirAfter;

    void AirTick(Body b, long now)
    {
        // (a route's flight has no use for it: off the floor all the way, it read one in the air again and again)
        if (!b.Sitting || _convoy is null or { Route.Fly: not null } && Recorder is not { On: true, Paused: false })
        {
            if (_clears.Count > 0 || _airSince != 0) { _clears.Clear(); _airZ.Clear(); _airSince = 0; _airVotes = 0; }
            _airRegion = 0;
            return;
        }
        // (a crossing's first 2 s while watching: the seat's place and the region's frame can disagree, and one did, "in the
        // air" for 375 ms at the test's border; and the floor's usual starts again over there)
        if (b.Region != _airRegion)
        {
            if (_airRegion != 0) { _airCrossedAt = now; _clears.Clear(); _airZ.Clear(); _airSince = 0; _airVotes = 0; }
            _airRegion = b.Region;
        }
        if (now - _airCrossedAt < 2000) return;
        if (_airBusy || !_rays.Ready || now - _airAskedAt < 100 || S.Region is not { } w || w.Handle != b.Region) return;
        (_airAskedAt, _airBusy) = (now, true);
        var at = b.Pos;
        float ground = w.TerrainHeight(at.X, at.Y) ?? float.NegativeInfinity;
        // the seat moving up or down: by the region's word, or its height over the last half second
        _airZ.Enqueue((now, at.Z));
        while (_airZ.Count > 0 && now - _airZ.Peek().T > 500) _airZ.Dequeue();
        bool climbing = MathF.Abs(b.Vel.Z) > 1f || _airZ.Count > 1 && MathF.Abs(at.Z - _airZ.Peek().Z) > 0.3f;
        _ = Run(b.Region, b.Linkset);

        async Task Run(ulong region, IReadOnlySet<uint>? set)
        {
            try
            {
                var got = await _rays.CollideManyAsync([(at, -Vector3.UnitZ, 60f)], set);
                if (got is not { } batch || batch.Region != region) return;
                float prim = batch.Hits[0] is { Avatar: false } h ? at.Z - h.Distance : float.NegativeInfinity;
                float floor = MathF.Max(ground, prim);
                // the water's top is a floor for a seat above it: over the sea the ray went to the seabed, and her hoverboard
                // read "in the air" 107 times behind another person, each holding the wheel straight
                if (w.Simulator is { } sim && sim.WaterHeight < at.Z) floor = MathF.Max(floor, sim.WaterHeight);
                if (float.IsFinite(floor))
                {
                    _clearLast = (Environment.TickCount64, at.Z - floor);
                    AirSample(at.Z - floor, climbing, Environment.TickCount64);
                }
            }
            catch (Exception) { /* a region left meanwhile: the next look asks again */ }
            finally { _airBusy = false; }
        }
    }

    /// <param name="climbing">The seat moving up or down: a jump moves it, where a floor the collision model hasn't got
    /// yet (a track piece's shape still coming) would only seem to drop away under it.</param>
    void AirSample(float clear, bool climbing, long now)
    {
        _clears.Enqueue((now, clear));
        while (_clears.Count > 0 && now - _clears.Peek().T > 5000) _clears.Dequeue();
        if (_clears.Count < 10) return;
        var sorted = _clears.Select(x => x.Clear).OrderBy(x => x).ToArray();
        float usual = sorted[sorted.Length / 4], over = clear - usual;
        if (over < 30f) _airKnownAt = now;
        bool up = over > 1f && over < 30f && (climbing || _airSince != 0), down = over < 0.6f;
        _airVotes = up ? Math.Max(1, _airVotes + 1) : down ? Math.Min(-1, _airVotes - 1) : 0;
        if (_airSince == 0 && _airVotes >= 2)
        {
            _airSince = now;
            S.Log.LogInformation("air: the seat {Over:0.0} m higher over the floor than its usual {Usual:0.0}: in the air", over, usual);
        }
        else if (_airSince != 0 && _airVotes <= -2)
        {
            S.Log.LogInformation("air: down again after {Ms} ms", now - _airSince);
            (_airEndedAt, _airSince) = (now, 0);
        }
    }
}
