using System.Text.Json.Nodes;
using LibreMetaverse;
using Vector2 = System.Numerics.Vector2;

namespace Sojourn.Access.Walk;

/// <summary>
/// Steering along the road (docs/access-roads.md > Mode 1; docs/access-app.md > Walk mode > Steering along the road):
/// the app steers the vehicle she drives along the road the road model reads (RoadModel), while she sets the pace with
/// Up and Down in steps. Driving after someone's machinery (WalkMode.Convoy.cs: the keys held for her, steered by the way
/// the seat faces with its learned offset, never backward, Down only in measured presses, its crossings, in the air, the
/// window's thread guarded) with a lane along the road where the one ahead would be, as a route's drive has its track.
/// The lane: the road's middle as the model traced it, kept to the right on roads 7 m wide or more (walk_road_keep), and
/// through a junction a curve from her lane onto the way picked. The pace asked: the lowest of hers, a bend's or a
/// junction's turn (the lane's curvature, 2.5 m/s² across), what's in the road (stopping short of it) and what's known of
/// the road ahead (stopping within it). Left and Right pick the way at the next junction, round its ways as at a rail
/// switch, or for the next one before it's known (left, straight on, right); with nothing picked and no way straight on
/// it stops at the junction and waits. The road ending ahead (as far as the model can tell) it stops there and gives her
/// the wheel; off the road by more than 3 m for 1.5 s it stops and lets go. Space stops; Shift+E (or //road off) gives
/// her the wheel. Written by Claude Opus 5.5, for the blind tester's ask to drive along roads on her own.
/// </summary>
public sealed partial class WalkMode
{
    // her pace, in steps (m/s)
    static readonly float[] RoadPaces = { 0, 2, 4, 6, 8, 10, 13, 16, 20 };
    // the lane kept right of the middle on roads this wide or more, a quarter of the width over
    const float RoadKeepFrom = 7f;
    // bends: no faster than this much acceleration across (m/s²), nor slower than RoadCurveFloor where the road goes on
    internal const float RoadLatAcc = 2.5f;
    const float RoadCurveFloor = 2.5f;
    // off the road by more than RoadOffBy for RoadOffFor: stopped and let go, as a route's drive running wide
    const float RoadOffBy = 3f;
    const long RoadOffFor = 1500;
    // the road's end: stopped RoadEndMargin short of the last middle the model traced, let go within RoadEndWithin of that.
    // Stops (there, at a junction, short of what's in the road) are planned at RoadStopBraking, gentler than the convoy's
    // 2.5 m/s²: the test's kart can't be pressed under 6.7 m/s (a press of its Down takes 5.9 off) and coasts at about 2.5,
    // and planned at 2.5 it ran 2.3 m into the T, 0.8 m past the road's end and 1.7 m nearer the box than meant; at 2 it still
    // ran 2.5 m past a stop just after a bend once, coming off the bend at 5 m/s with 3.5 m to go
    const float RoadEndMargin = 2f, RoadEndWithin = 2.5f, RoadStopBraking = 1.5f;
    // a junction: the incoming lane ends half its ways' width and RoadMouth before its middle, and with nothing picked it
    // stops RoadStopShort before that; the same junction read again within RoadJunctionMatch; the turn held from
    // RoadHoldFrom before the mouth till RoadOutBy past it on the way out
    // (3 m: the test's kart, with almost no friction forward and Down too strong to press under 6.7 m/s, crept the last
    // 2 m at 1 m/s from where it was meant to stop)
    const float RoadMouth = 0.5f, RoadStopShort = 3f, RoadJunctionMatch = 10f, RoadHoldFrom = 6f, RoadOutBy = 3f;
    // something in the road: looked for RoadCarHalf either side of the lane, stopped RoadObstacleGap short of it
    const float RoadCarHalf = 0.9f, RoadObstacleGap = 6f;
    // a model with the road known ending more than RoadDoubt sooner than the lane she's on (or no middle at all) is only
    // taken once the next one says so too: at the test road's border one model had the road 0.8 m wide and ending there
    // (its pieces' names gone for a moment), the next was right, and the drive had stopped and handed back the wheel
    const float RoadDoubt = 10f;
    // the model not made for RoadLost (the road log's thread stalled, or nothing it's made for): stopped and let go; no
    // lane for RoadNoLane: let go
    const long RoadStartWait = 6000, RoadUntoldFor = 12_000, RoadLost = 8000, RoadNoLane = 3000, RoadHoldFor = 20_000, RoadToldFor = 60_000;

    /// <summary>The road model (RoadLog's), for steering along the road; null before MainForm hands it over.</summary>
    public RoadModel? Road { get; set; }

    /// <summary>Steering along the road is under way (RoadWarnings leaves its own words to it meanwhile).</summary>
    public bool RoadSteering => _convoy?.Road != null;
    /// <summary>The app has the wheel: a route's drive, the road, following someone or driving to points.</summary>
    public bool AppSteering => _convoy != null;

    long _roadLooking;     // till when the road is being looked for, for an ask to steer along it (SteerRoad)
    float _roadTestLane;   // the scripted test's (//roadtest lane METRES): the lane moved that far right, to run off the road

    // low things in the road, by rays along the lane at bumper height (RoadLowRays): where the nearest was met (global),
    // when, and whether a batch is out
    sealed record RoadLowHit(Vector2 At, long Time, bool Chord);
    volatile RoadLowHit? _roadLow;
    long _roadRaysAt;
    volatile bool _roadRaysBusy;
    const float RoadBumper = 0.3f, RoadRaySide = 0.7f;

    sealed class RoadRun
    {
        public LegRun? Leg;                    // to a leg's waypoints (WalkMode.Leg.cs): they pick the ways and where it stops
        public int Pace;                       // hers, an index into RoadPaces
        public float PaceMs => RoadPaces[Pace];
        public int Wish;                       // the next junction, before it's known: -1 left, 0 straight on, 1 right
        public bool Wished;                    // ... she asked for it (else as it comes)
        public RoadNext? Next;                 // the next junction ahead, its ways, the one picked
        public RoadPath? Path;
        public RoadSnapshot? PathSnap;         // the model the lane is from
        public RoadJunction? PathJunction;     // ... and its junction that's Next, if it had it
        public bool Held;                      // a junction's turn under way: the lane held till she's on the way out
        public long HeldSince, JoiningSince, UntoldSince;
        public (Vector2 J, Vector2 Dir, float Out)? Through;   // the junction last gone through: a model made before she was out of it isn't taken
        public float S, Lateral, Remaining, Target, Driven, Off, ObstacleAt = float.PositiveInfinity;
        public string Limit = "your pace";
        public Vector2? LastMe;
        public long OffSince, NoLaneSince, StartedAt;
        public bool Hinted, StopTold, Fresh;
        public long Doubted;                   // the model held back as saying the road ends much sooner (its At), 0 none
        public bool Stopping => Limit is "the stop" or "the junction" or "something in the road" or "the road's end" or "the open area" or "the ban line";
        public readonly Dictionary<(char, long, long), long> Told = new();
    }

    /// <summary>The next junction ahead (global metres): its middle, its ways left to right, the one picked (-1: none, it
    /// stops there), and whether she picked it (a key, or before it was known) or it's straight on as it comes.</summary>
    sealed class RoadNext
    {
        public Vector2 J;
        public RoadWay[] Ways = [];
        public int Picked = -1;
        public bool ByHer;
    }

    /// <summary>The lane to follow (global metres), every metre: its points, how far along, how far right of the road's
    /// middle, and the fastest a bend lets it be taken at each; why it ends; a junction it goes through (its middle, the
    /// way out, the turn's stretch along it).</summary>
    sealed class RoadPath
    {
        public Vector2[] P = [];
        public float[] S = [], O = [], V = [];
        public float Width;
        public string End = "";
        public bool RealEnd, AtJunction;
        public Vector2? J, WayDir;
        public float Joins;                    // how far along it she's on the road, from a place beside it (0: on it already)
        public float MouthIn, MouthOut, TurnFrom = float.NaN, TurnTo = float.NaN;
        public float Length => S.Length > 0 ? S[^1] : 0;

        int Seg(float s)
        {
            int lo = 0, hi = S.Length - 1;
            if (s <= 0 || S.Length < 2) return 0;
            if (s >= S[^1]) return S.Length - 2;
            while (hi - lo > 1) { int mid = (lo + hi) / 2; if (S[mid] <= s) lo = mid; else hi = mid; }
            return lo;
        }

        public Vector2 At(float s)
        {
            if (P.Length == 1) return P[0];
            if (s > Length) return P[^1] + Dir(Length) * (s - Length);
            int i = Seg(s);
            float len = S[i + 1] - S[i];
            return Vector2.Lerp(P[i], P[i + 1], len > 1e-3f ? Math.Clamp((s - S[i]) / len, 0, 1) : 0);
        }

        public Vector2 Dir(float s)
        {
            if (P.Length < 2) return Vector2.UnitX;
            int i = Seg(s);
            var d = P[i + 1] - P[i];
            return d.LengthSquared() > 1e-6f ? Vector2.Normalize(d) : Vector2.UnitX;
        }

        public float OffsetAt(float s) { int i = Seg(s); return O[Math.Min(i, O.Length - 1)]; }

        /// <summary>The nearest place on it between lo and hi along: how far along, and how far right of it (left negative).</summary>
        public (float S, float Lateral) Project(Vector2 me, float lo, float hi)
        {
            if (P.Length < 2) return (0, 0);
            int i0 = Seg(Math.Max(0, lo)), i1 = Seg(Math.Min(Length, hi));
            float best = float.MaxValue, along = 0, side = 0;
            for (int i = i0; i <= i1; i++)
            {
                var a = P[i];
                var ab = P[i + 1] - a;
                float len2 = ab.LengthSquared();
                float t = len2 < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(me - a, ab) / len2, 0, 1);
                var v = me - (a + ab * t);
                float d = v.Length();
                if (d < best) { best = d; along = S[i] + t * (S[i + 1] - S[i]); side = ab.X * v.Y - ab.Y * v.X > 0 ? -d : d; }
            }
            return (along, side);
        }
    }

    // --- starting and ending -----------------------------------------------------------------------------------------

    /// <summary>Shift+E in walk mode, //road: starts steering along the road, or gives her the wheel if it's under way.</summary>
    public void SteerRoad(bool fromWalk) => SteerRoad(fromWalk, 0);

    /// <summary>until: when it gives up waiting for the road to be known (0: only just asked). Asked as she sat down, the
    /// model isn't made yet, or was before the land and the names round her came: on Route 6 "The road isn't known here
    /// yet" at 3 s and the whole road at 7. So it's looked at again for a few seconds before saying why not.</summary>
    void SteerRoad(bool fromWalk, long until)
    {
        void NotYet(string why)
        {
            long at = Environment.TickCount64;
            if (until == 0) { Line("Looking for the road.", history: false); until = at + RoadStartWait; }
            if (at >= until) { Line(why, history: false); return; }
            _roadLooking = until;
            _ = Later();
            async Task Later()
            {
                await Task.Delay(500);
                // (she asked again, sat down elsewhere or something else has the wheel meanwhile: that stands)
                if (_roadLooking == until && _convoy == null && Me() is { Sitting: true }) SteerRoad(fromWalk, until);
            }
        }

        if (_convoy is { Road: not null }) { EndConvoy("The wheel's yours: no longer steering along the road.", "she took the wheel"); return; }
        if (!_set.WalkRoadSteer) { Line("Steering along roads is turned off, in Alt+0 under Driving and trains.", history: false); return; }
        if (Me() is not { Sitting: true } b) { Line("You're not seated: steering along the road needs you at the wheel.", history: false); return; }
        string seat = b.SeatName ?? "your seat";
        string? why = !KeysKept ? $"{seat} hasn't taken your keys, so you're riding it, not driving it"
            : _railTrack != null ? $"{seat} runs on rails" : Throttle != null ? $"{seat} runs on a throttle" : null;
        if (why != null) { Line($"I can't steer along the road: {why}.", history: false); return; }
        long now = Environment.TickCount64;
        var snap = Road?.Current;
        if (snap == null || now - snap.At > 3000) { NotYet("The road isn't known here yet. Try again in a moment."); return; }
        if (snap.Position is { On: false } off)
        {
            if (off.OffBy is not { } by) { NotYet("There's no road within 10 metres."); return; }
            if (by > RoadOffBy) { NotYet($"You're not on a road: the nearest is {Bearings.Metres(by)} to your {off.OffSide}."); return; }
        }
        if (snap.Line.Count == 0) { NotYet("I can't tell which way the road goes here."); return; }
        _roadLooking = 0;
        if (_convoy is { } was) EndConvoy($"No longer {was.Doing}: steering along the road instead.");
        var run = RoadStart(b, snap, null);
        string keys = $"{(fromWalk ? "" : "In walk mode, ")}{(run.Pace == 0 ? "Up sets off: " : "")}Up and Down set the pace, Left and Right pick the way at a junction, "
            + "Shift+E gives you the wheel, Space stops.";
        // which way: she can't see it, and from beside a road it could be either
        // (by the first stretch it goes along, 10 m of it: one point's own direction leans a little, and further on is the next bend)
        var from = snap.Line.First(x => x.Along >= snap.Joins - 0.1f || x == snap.Line[^1]);
        var to = snap.Line.Last(x => x.Along <= from.Along + 10);
        var on = to.Along > from.Along ? to.At - from.At : from.Dir;
        double going = Bearings.Compass(0, 0, on.X, on.Y);
        string which = $", going {Bearings.Point(going)}";
        string beside = "";
        if (snap.Joins > 0)
        {
            var there = from.At - snap.Car;
            bool right = MathF.Cos(b.Yaw) * there.Y - MathF.Sin(b.Yaw) * there.X < 0;
            beside = $" You're beside it: it's to your {(right ? "right" : "left")}, and I'll take you onto it. To go the other way, Shift+E and //face back first.";
            ConvoyLog(Inv($"road: from beside it, onto it in {snap.Joins:0} m, going {going:0}"));
        }
        Line(run.Pace == 0 ? $"Steering along the road{which}.{beside} {keys}" : $"Steering along the road{which}, at {SpeedWords(run.PaceMs)}.{beside} {keys}");
    }

    /// <summary>The steering begun, on the road she's on as the model has it: at the pace step nearest how fast she's going;
    /// to a leg's waypoints, at the leg's.</summary>
    RoadRun RoadStart(Body b, RoadSnapshot snap, LegRun? leg)
    {
        string seat = b.SeatName ?? "your seat";
        CancelStop(quiet: true);
        ReleaseAll();
        if (_seatLearned?.Seat != b.SeatName) _seatLearned = new SeatLearned(b.SeatName);
        float speed = SeatSpeed(1000) ?? Speed(b);
        var run = new RoadRun { StartedAt = Environment.TickCount64, Leg = leg, Pace = leg?.Pace ?? 0 };
        if (leg == null && speed > 1f) run.Pace = Array.IndexOf(RoadPaces, RoadPaces.Skip(1).MinBy(p => MathF.Abs(p - speed)));
        var c = _convoy = new Convoy("the road", UUID.Zero, ConvoyGap, _seatLearned!) { Road = run };
        string where = snap.Position is { On: true } p
            ? Inv($"on the road, {MathF.Abs(p.Offset):0.0} m {(p.Offset >= 0 ? "right" : "left")} of its middle, {p.Width:0.0} m wide")
            : Inv($"{snap.Position?.OffBy ?? 0:0.0} m off the road");
        if (leg != null) ConvoyLog($"driving to the waypoints along the road, from point {leg.Next + 1} to {leg.End + 1} of {leg.Points.Count}");
        ConvoyLog(Inv($"steering along the road from {b.RegionName} {b.Pos.X:0},{b.Pos.Y:0} heading {Compass(b.Yaw):0}: {where}; her pace {run.PaceMs:0} m/s; ")
            + $"keeping {_set.WalkRoadKeep}{(_set.WalkRoadKeep == "middle" ? "" : $" on roads {RoadKeepFrom:0} m wide or more")}");
        ConvoyLog($"the seat driven: {seat}");
        new Thread(() => ConvoyPresses(c)) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "convoy presses" }.Start();
        return run;
    }

    /// <summary>//road: with nothing after it, starts steering, or says how it's going; off or stop gives her the wheel.</summary>
    public void RoadCommand(string arg)
    {
        if (arg is "off" or "stop" or "end")
        {
            if (_convoy is { Road: not null }) SteerRoad(fromWalk: false);
            else Line("Not steering along the road.", history: false);
            return;
        }
        if (_convoy is { Road: { } r } c && Me() is { } b) Line(RoadDriveWords(c, r, b), history: false);
        else SteerRoad(fromWalk: false);
    }

    /// <summary>The scripted test's (//roadtest lane METRES, with SOJOURN_TEST_CONVOY_BLIND=1): the lane that far further
    /// right (left negative), so a drive can be made to run off the road.</summary>
    public void RoadTestLane(float metres)
    {
        _roadTestLane = metres;
        if (_convoy is { Road: { PathSnap: { } snap } r }) r.Path = BuildRoadPath(snap, r, r.PathJunction);
        ConvoyLog(Inv($"road: (the test's) the lane moved {metres:0.0} m right"));
    }

    // --- her keys ------------------------------------------------------------------------------------------------------

    /// <summary>Up and Down: her pace a step up or down; Left and Right: the way at the next junction.</summary>
    void RoadKey(Convoy c, RoadRun r, K key)
    {
        if (key is K.Fwd or K.Back)
        {
            int was = r.Pace;
            r.Pace = Math.Clamp(r.Pace + (key == K.Fwd ? 1 : -1), 0, RoadPaces.Length - 1);
            if (r.Leg != null) r.Leg.Pace = r.Pace;
            ConvoyLog(Inv($"road: her pace {r.PaceMs:0} m/s ({(key == K.Fwd ? "Up" : "Down")})"));
            Line(r.Pace == 0 ? (was == 0 ? "Standing. Up sets off." : "Stopping. Up sets off again.")
                : r.Pace == was ? $"{SpeedWords(r.PaceMs)}, the most."
                : $"{SpeedWords(r.PaceMs)}.", history: false);
            return;
        }
        RoadPick(c, r, key == K.TurnL ? -1 : 1);
    }

    /// <summary>Left (-1) or Right (1): the next way round at the junction ahead (from none, the nearest that side); once
    /// she's into its turn, or with none known yet, left, straight on or right at the next one.</summary>
    void RoadPick(Convoy c, RoadRun r, int dir)
    {
        // (once she's into the junction's turn, too late for this one)
        if (r.Next is { } nx && !(r.Held && r.Path is { } hp && !float.IsNaN(hp.TurnFrom) && r.S > hp.TurnFrom + 1.5f))
        {
            int n = nx.Ways.Length, k = nx.Picked;
            if (k < 0)
            {
                k = dir < 0 ? Array.FindLastIndex(nx.Ways, w => w.Turn < 0) : Array.FindIndex(nx.Ways, w => w.Turn > 0);
                if (k < 0) k = dir < 0 ? n - 1 : 0;
            }
            else k = ((k + dir) % n + n) % n;
            (nx.Picked, nx.ByHer) = (k, true);
            if (r.PathSnap is { } snap) r.Path = BuildRoadPath(snap, r, r.PathJunction);
            ConvoyLog(Inv($"road: {(dir < 0 ? "Left" : "Right")}: {RoadModel.WayWord(nx.Ways[k].Turn)} at the junction ({Vector2.Distance(nx.J, c.LastMe ?? nx.J):0} m off), of {RoadWays(nx.Ways)}"));
            Line($"{Cap(RoadModel.WayWord(nx.Ways[k].Turn))} at the junction.", history: false);
            return;
        }
        // (round: left, straight on, right, and on round)
        r.Wish = r.Wish + dir > 1 ? -1 : r.Wish + dir < -1 ? 1 : r.Wish + dir;
        r.Wished = true;
        string words = r.Wish < 0 ? "Left" : r.Wish > 0 ? "Right" : "Straight on";
        ConvoyLog($"road: {(dir < 0 ? "Left" : "Right")}: {words.ToLowerInvariant()} at the next junction (none known ahead{(r.Next != null ? " but the one she's turning at" : "")})");
        Line($"{words} at the next junction.", history: false);
    }

    // --- each tick ---------------------------------------------------------------------------------------------------

    /// <summary>Steering along the road, each tick (from ConvoyTick): the lane from the newest model (held through a
    /// junction's turn), where she is on it, the junction ahead and what's picked there, what ends it (the road known
    /// ending, off the road, the model lost), where to aim and the pace asked. False when it ended this tick.</summary>
    bool RoadAim(Convoy c, RoadRun r, Body b, long now, Vector2 me, float ground, float reach, out Vector2 aim, out float target, out bool waiting)
    {
        aim = me + new Vector2(MathF.Cos(b.Yaw), MathF.Sin(b.Yaw)) * reach;
        target = 0;
        waiting = false;
        var snap = Road?.Current;
        if (r.LastMe is { } lm && Vector2.Distance(lm, me) < 10) r.Driven += Vector2.Distance(lm, me);
        r.LastMe = me;
        if (snap == null || now - snap.At > RoadLost)
        {
            ConvoyLog($"road: the model not made for {(snap == null ? "a while (none now)" : Inv($"{(now - snap.At) / 1000.0:0.0} s"))}: letting go");
            return RoadEnd(b, "I've lost track of the road, so I've let go of the keys", "the model lost");
        }

        // the lane: from the newest model, unless a junction's turn holds the one she's on, or the newest was made before
        // she was out of the junction just gone through (its trace from inside a junction can go any way)
        // (held from the last model that had the junction ahead, once she's within reach of it, stopped there waiting for a
        // pick too: from its mouth the test road's T was read as a bend, and the lane went with it)
        if (!r.Held && r.Next is { } near && r.PathJunction != null && r.Path is { } hp0 && Vector2.Distance(me, near.J) < hp0.MouthIn + RoadHoldFrom)
        {
            (r.Held, r.HeldSince) = (true, now);
            ConvoyLog(Inv($"road: at the junction ({near.J.X % 256:0},{near.J.Y % 256:0}, {Vector2.Distance(me, near.J):0} m off): ")
                + (near.Picked >= 0 ? RoadModel.WayWord(near.Ways[near.Picked].Turn) : "nothing picked") + ", the lane held till she's out");
        }
        // (a turn under way 20 s without getting out: the model taken again; waiting at the junction for her pick, no limit)
        if (r.Held && r.Path?.WayDir != null && ground > 0.5f && now - r.HeldSince > RoadHoldFor) { r.Held = false; ConvoyLog("road: held through the junction 20 s: taking the model again"); }
        if (r.Held && ground <= 0.5f) r.HeldSince = now;
        // (off a place beside the road, the lane onto it kept till she's there: a model made partway across has the two as
        // one wide place, its middle anywhere)
        bool joining = r.Path is { Joins: > 0 } onto && r.S > 1.5f && r.S < onto.Joins + 1;
        if (!joining || ground <= 0.5f) r.JoiningSince = now;
        if (joining && now - r.JoiningSince > RoadHoldFor) { joining = false; ConvoyLog("road: 20 s getting onto the road: taking the model again"); }
        // a model going the other way along the road she's on: made as she bounced back off something (left out), or she's been
        // turned round. Spun by what it hit on Route 6, the car was steered all the way back where it came from without a word
        bool backward = false;
        if (!r.Held && !joining && snap.At != r.PathSnap?.At && r.Path is { P.Length: > 1 } was && snap.Line.Count > 0 && MathF.Abs(r.Lateral) < 8
            && was.Dir(r.S) is var lane && Vector2.Dot(lane, snap.Line[0].Dir) < -0.2f)
        {
            backward = true;
            if (MathF.Cos(b.Yaw) * lane.X + MathF.Sin(b.Yaw) * lane.Y < -0.2f)
            {
                double goes = Bearings.Compass(0, 0, lane.X, lane.Y);
                ConvoyLog(Inv($"road: turned round, heading {Compass(b.Yaw):0} where the lane goes {goes:0}, {r.Driven:0} m driven: letting go"));
                return RoadEnd(b, $"{b.SeatName ?? "Your seat"} has been turned round, to face the way you came, so I've let go of the keys", "turned round",
                    then: $" The road goes on to the {Bearings.Point(goes)}. Once it's still, //face {Bearings.Point(goes)} turns it, if it's yours; then Shift+E.");
            }
        }
        if (!r.Held && !joining && !backward && snap.At != r.PathSnap?.At && !MadeInJunction(r, snap)) RoadRebuild(r, snap, me, new Vector2(MathF.Cos(b.Yaw), MathF.Sin(b.Yaw)), now);
        if (r.Path is not { } p || p.P.Length < 2)
        {
            if (r.NoLaneSince == 0) r.NoLaneSince = now;
            else if (now - r.NoLaneSince > RoadNoLane)
            {
                ConvoyLog("road: no lane for 3 s (the model traced no middle): letting go");
                return RoadEnd(b, "I can't tell which way the road goes here, so I've let go of the keys", "no lane");
            }
            waiting = true;
            return true;
        }
        r.NoLaneSince = 0;
        // (a lane just made starts where she was when its model was: looked for along all of it)
        var (s, lateral) = r.Fresh ? p.Project(me, 0, p.Length) : p.Project(me, r.S - 5, r.S + MathF.Max(30, ground * 3 + 15));
        (r.S, r.Lateral, r.Fresh) = (s, lateral, false);

        // a junction's turn: till she's out on the way picked
        if (p.J is { } J && p.WayDir is { } wd)
        {
            if (Vector2.Dot(me - J, wd) > p.MouthOut + RoadOutBy)
            {
                ConvoyLog(Inv($"road: out of the junction, {Vector2.Dot(me - J, wd):0} m past its middle, {MathF.Abs(lateral):0.0} m {(lateral >= 0 ? "right" : "left")} of the lane"));
                r.Through = (J, wd, p.MouthOut);
                r.Held = false;
                r.Next = null;
                (r.Wish, r.Wished) = (0, false);
                p.J = p.WayDir = null;
            }
        }

        // off the road, by the newest model's labels where she is
        r.Off = RoadOffAt(snap, b);
        if (r.Off > RoadOffBy)
        {
            if (r.OffSince == 0) r.OffSince = now;
            else if (now - r.OffSince > RoadOffFor)
            {
                ConvoyLog(Inv($"road: {r.Off:0.0} m off the road for {RoadOffFor / 1000.0:0.0} s, in {b.RegionName} {b.Pos.X:0},{b.Pos.Y:0}, {lateral:0.0} m right of the lane: letting go"));
                return RoadEnd(b, $"You've come off the road, {Bearings.Metres(r.Off)} from it, so I've let go of the keys", "off the road");
            }
        }
        else r.OffSince = 0;

        // what's in the road (the model's, and what the rays along the lane met lately), the pace asked, and the road's end
        r.ObstacleAt = RoadObstacle(p, snap, s);
        RoadLowRays(r, p, b, snap, ground, me, p.At(s + reach), now);
        if (_roadLow is { } low && now - low.Time < 600)
        {
            // (on the lane ahead, or on her way to where she aims)
            if (p.Project(low.At, s, p.Length) is var (lowS, lowOff) && MathF.Abs(lowOff) < RoadCarHalf + 0.5f && lowS > s)
                r.ObstacleAt = MathF.Min(r.ObstacleAt, lowS - s);
            else if (low.Chord) r.ObstacleAt = MathF.Min(r.ObstacleAt, Vector2.Distance(me, low.At));
        }
        r.Remaining = p.Length - s;
        target = RoadTarget(r, p, s, ground, out r.Limit);
        if (r.Leg is { } leg && LegRoadStop(leg, p, s, me) is { } on)
        {
            if (on < 4 && ground < 0.5f)
            {
                int at = leg.Stop >= 0 ? leg.Stop : leg.Next >= leg.Points.Count ? leg.Points.Count - 1 : leg.End;
                EndConvoy(null, "at the point it was to stop at");
                LegArrived(leg, at);
                return false;
            }
            if (MathF.Sqrt(2 * RoadStopBraking * MathF.Max(0, on - 1 - ground * 0.3f)) is var stopping && stopping < target) (target, r.Limit) = (stopping, "the stop");
        }
        // (and the turn it's making toward where it aims: the radius that reaches it from here, so a car turned from its lane
        // swings back onto it slowly, never hard at speed: the test's kart spun when the lane jumped 14 m aside at 8 m/s)
        var toAim = p.At(s + reach) - me;
        float off = MathF.Abs(Wrap(MathF.Atan2(toAim.Y, toAim.X) - b.Yaw - c.Learned.Offset));
        if (toAim.LengthSquared() > 1 && MathF.Sin(MathF.Min(off, MathF.PI / 2)) is var sin && sin > 0.01f
            && MathF.Max(RoadCurveFloor, MathF.Sqrt(RoadLatAcc * toAim.Length() / (2 * sin))) is var turning && turning < target)
            (target, r.Limit) = (turning, "the turn it's making");
        r.Target = target;
        // (on the road: off it, that's said by its own rule; the lane's end came first running off the test road's east arm)
        if (p.RealEnd && r.Off < 1 && r.Remaining - RoadEndMargin <= RoadEndWithin)
        {
            // (only just begun, not moved: what's round her can still be coming, its names among it, and a road that short
            // is no road's end she drove to)
            if (r.Driven < 2 && ground < 0.5f)
            {
                if (now - r.StartedAt < RoadStartWait) { waiting = true; aim = p.At(s + reach); return true; }
                ConvoyLog(Inv($"road: only {p.Length:0} m of it known from where she began ({p.End}), in {b.RegionName} {b.Pos.X:0},{b.Pos.Y:0}"));
                return RoadEnd(b, "I can't make out a road that goes on from here. Drive onto it a little way, then start again with Shift+E", "no road from where she began");
            }
            ConvoyLog(Inv($"road: the road's end reached ({p.End}), {r.Driven:0} m driven, in {b.RegionName} {b.Pos.X:0},{b.Pos.Y:0}"));
            string end = p.End == "an open area" ? "An open area starts here" : "The road ends here, as far as I can tell";
            return RoadEnd(b, end, "the road's end", wheel: true);
        }
        // (stopped for a junction, what's in the road or her pace 0: the wheel left straight; still rolling, it steers on)
        waiting = target < 0.3f && ground < 0.5f;
        // (stopped where what's ahead hasn't told its name: a few seconds for it, then it's as good as the end)
        if (!waiting || p.End != RoadModel.NotToldYet || r.Limit != "what's known of the road" || r.Pace == 0) r.UntoldSince = 0;
        else if (r.UntoldSince == 0) r.UntoldSince = now;
        else if (now - r.UntoldSince > RoadUntoldFor)
        {
            ConvoyLog(Inv($"road: what's ahead not named in {RoadUntoldFor / 1000} s, {r.Driven:0} m driven, in {b.RegionName} {b.Pos.X:0},{b.Pos.Y:0}"));
            return RoadEnd(b, "I can't tell whether the road goes on ahead", "what's ahead not named", wheel: true);
        }
        RoadSay(r, p, b, ground, now);
        aim = p.At(s + reach);
        return true;
    }

    /// <summary>Whether the model was made before she was out of the junction just gone through (its trace from inside a
    /// junction can set off any way): the lane held on till one from past it comes.</summary>
    static bool MadeInJunction(RoadRun r, RoadSnapshot snap)
    {
        if (r.Through is not var (J, dir, outBy)) return false;
        Utils.LongToUInts(snap.Region, out var rx, out var ry);
        if (Vector2.Dot(new Vector2(rx, ry) + snap.Car - J, dir) >= outBy) { r.Through = null; return false; }
        return true;
    }

    /// <summary>The newest model read: its first junction matched to the one ahead (the way picked kept by its direction)
    /// or taken as new (picked by her wish, else straight on, else nothing) and said; the lane built from it.</summary>
    void RoadRebuild(RoadRun r, RoadSnapshot snap, Vector2 me, Vector2 ahead, long now)
    {
        Utils.LongToUInts(snap.Region, out var rx, out var ry);
        var corner = new Vector2(rx, ry);
        if (r.Path != null && r.PathSnap is { } lastSnap && snap.At - lastSnap.At < 3000)
        {
            float left = snap.Known - Vector2.Distance(me, corner + snap.Car);
            // (a turn picked at its junction: the lane goes on along the way out, where the model's known stops at it)
            if (snap.Junctions.FirstOrDefault() is { Open: false } j0 && r.Next is { Picked: >= 0 } n0
                && Vector2.Distance(n0.J, corner + j0.At) <= RoadJunctionMatch && MathF.Abs(n0.Ways[n0.Picked].Turn) >= 30)
                left += MathF.Min(n0.Ways[n0.Picked].Length, 50);
            if (snap.Line.Count < 2 || left < r.Remaining - RoadDoubt)
            {
                if (r.Doubted == snap.At) return;
                if (r.Doubted == 0)
                {
                    r.Doubted = snap.At;
                    ConvoyLog(Inv($"road: a model has the road known for {MathF.Max(0, left):0} m ({snap.Ends}{(snap.Line.Count < 2 ? ", no middle traced" : "")}) where the lane has {r.Remaining:0}: held till the next says so too"));
                    return;
                }
                ConvoyLog("road: the next model says so too: taken");
            }
        }
        r.Doubted = 0;
        var jn = snap.Junctions.FirstOrDefault();
        RoadJunction? matched = null;
        // (a junction behind her, gone through without the model seeing her out of it, is gone)
        if (r.Next is { } old && Vector2.Dot(old.J - me, ahead) < -10)
        {
            ConvoyLog("road: the junction ahead is behind her now: forgotten");
            r.Next = null;
        }
        if (jn is { Open: false } && jn.Ways.Count > 0)
        {
            var J = corner + jn.At;
            var ways = jn.Ways.OrderBy(w => w.Turn).ToArray();
            matched = jn;
            if (r.Next is { } nx && Vector2.Distance(nx.J, J) <= RoadJunctionMatch)
            {
                // the same junction read again: the way picked kept by its direction (within 40 degrees)
                int k = -1;
                if (nx.Picked >= 0)
                {
                    var was = nx.Ways[nx.Picked];
                    float best = MathF.Cos(40 * MathF.PI / 180);
                    for (int i = 0; i < ways.Length; i++) if (Vector2.Dot(ways[i].Dir, was.Dir) is var dot && dot > best) (k, best) = (i, dot);
                    if (k < 0)
                    {
                        k = RoadResolve(ways, MathF.Sign(was.Turn) * (MathF.Abs(was.Turn) < 30 ? 0 : 1));
                        ConvoyLog($"road: the way picked ({RoadModel.WayWord(was.Turn)}) not read again; now {(k >= 0 ? RoadModel.WayWord(ways[k].Turn) : "none")} of {RoadWays(ways)}");
                    }
                }
                (nx.J, nx.Ways, nx.Picked) = (J, ways, k);
            }
            else
            {
                var next = r.Next = new RoadNext { J = J, Ways = ways };
                string toward = "";
                bool byPoints = r.Leg != null && !r.Wished;
                int k = byPoints ? LegPick(r.Leg!, ways, J, me, out toward) : RoadResolve(ways, r.Wish);
                bool missing = r.Wished && r.Wish != 0 && k < 0;
                if (k < 0 && r.Wish != 0) k = RoadResolve(ways, 0);
                (next.Picked, next.ByHer) = (k, r.Wished && !missing);
                float d = Vector2.Distance(J, me);
                ConvoyLog(Inv($"road: junction {d:0} m ahead at {jn.At.X:0},{jn.At.Y:0} ({snap.RegionName}): {RoadWays(ways)}; ")
                    + (k >= 0 ? $"{RoadModel.WayWord(ways[k].Turn)}, {(next.ByHer ? "as she picked" : byPoints ? "toward the points" : "as it comes")}" : byPoints ? "none plainly toward the points: stopping before it" : "nothing picked, no way straight on: stopping before it")
                    + (missing ? $" (she'd asked for {(r.Wish < 0 ? "left" : "right")}, which it hasn't)" : ""));
                if (RoadTold('j', J, now))
                {
                    string head = $"Junction in {RoadWarnings.Metres(d, true)}: {RoadWays(ways)}.";
                    string side = r.Wish < 0 ? "left" : "right";
                    string tail = byPoints && k >= 0 ? $" {RoadGoing(ways[k].Turn)}, toward {Theirs(toward)}."
                        : byPoints ? $" I can't tell which goes to the next point{(r.Leg!.Point is { } p && Me() is { } b ? $", {Theirs(p.Region)}, {LegWhere(p, b)}" : "")}. Left or Right picks the way, or I'll stop there."
                        : k >= 0
                        ? next.ByHer ? $" {RoadGoing(ways[k].Turn)}, as you picked." : $" {RoadGoing(ways[k].Turn)}{(r.Hinted ? "." : "; Left or Right picks another way.")}"
                        : (missing ? $" There's no way {side}." : "") + (r.Hinted ? " Nothing picked: I'll stop there." : " Left or Right picks the way, or I'll stop there.");
                    r.Hinted = true;
                    ByItself(head + tail, history: false);
                }
            }
        }
        r.PathSnap = snap;
        r.PathJunction = matched;
        r.Path = BuildRoadPath(snap, r, matched);
    }

    /// <summary>The way that fits a wish (-1 left: the way left nearest a right angle; 1 right; 0 straight on: within 30
    /// degrees of it), or -1.</summary>
    static int RoadResolve(RoadWay[] ways, int wish)
    {
        int best = -1;
        float bestD = float.MaxValue;
        for (int i = 0; i < ways.Length; i++)
        {
            float t = ways[i].Turn;
            bool fits = wish < 0 ? t <= -30 : wish > 0 ? t >= 30 : MathF.Abs(t) < 30;
            float d = MathF.Abs(t - wish * 90);
            if (fits && d < bestD) (best, bestD) = (i, d);
        }
        return best;
    }

    /// <summary>The lane from a model: the traced middle moved right by the keep setting (and the test's), cut short of
    /// its first junction unless it goes straight on through it, then a curve from her lane onto the way picked and on
    /// along that way, or (nothing picked) ending short of the junction; every metre, smoothed, with each point's
    /// fastest pace for a bend. Null when the model traced no middle.</summary>
    RoadPath? BuildRoadPath(RoadSnapshot snap, RoadRun r, RoadJunction? jn)
    {
        var line = snap.Line;
        if (line.Count == 0) return null;
        Utils.LongToUInts(snap.Region, out var rx, out var ry);
        var corner = new Vector2(rx, ry);
        var widths = line.Select(x => x.Left + x.Right).OrderBy(x => x).ToList();
        float width = widths[widths.Count / 2], o = RoadKeep(width);
        var path = new RoadPath { Width = width };
        var first = snap.Junctions.FirstOrDefault();
        RoadWay? way = jn != null && r.Next is { Picked: >= 0 } nx ? nx.Ways[nx.Picked] : null;
        // (how far the junction's middle is ahead of a traced point along the road's way there: its Along is where the
        // cross-section first widened, before its middle was moved to where its ways meet, metres short of it on the test
        // road's T)
        float Ahead(RoadPoint x) => Vector2.Dot(jn!.At - x.At, x.Dir);
        bool through = jn != null && way is { } w0 && MathF.Abs(w0.Turn) < 30 && line.Any(x => Ahead(x) < 0);
        float mouthIn = jn != null ? jn.Ways.Max(x => x.Width) / 2 + RoadMouth : 0;
        float keep = jn == null || through ? float.MinValue : mouthIn + (way == null ? RoadStopShort : 0);
        var raw = new List<(Vector2 P, float O)>();
        var offs = RoadClearOffsets(snap, o);
        int lastIn = 0;
        for (int i = 0; i < line.Count; i++)
        {
            if (jn != null && Ahead(line[i]) < keep && raw.Count > 0) break;
            var right = new Vector2(line[i].Dir.Y, -line[i].Dir.X);
            raw.Add((corner + line[i].At + right * offs[i], offs[i]));
            lastIn = i;
        }
        // (on to just where the lane stops or turns: the traced points are 2 m apart)
        if (jn != null && !through && Ahead(line[lastIn]) - keep is var more && more > 0.3f)
            raw.Add((raw[^1].P + line[lastIn].Dir * MathF.Min(more, 8f), o));
        int turnFrom = -1, turnTo = -1;
        if (jn != null && !through && way is { } w)
        {
            // the turn: from the incoming lane's end to the way out's lane, a curve through where the two lanes meet
            var J = corner + jn.At;
            float ow = RoadKeep(w.Width), mouthOut = width / 2 + RoadMouth;
            var rightW = new Vector2(w.Dir.Y, -w.Dir.X);
            var pin = raw[^1].P;
            var pout = J + w.Dir * mouthOut + rightW * ow;
            var ctrl = Meet(pin, line[lastIn].Dir, pout, w.Dir) ?? (pin + pout) / 2;
            turnFrom = raw.Count - 1;
            for (int k = 1; k < 6; k++)
            {
                float t = k / 6f;
                raw.Add(((1 - t) * (1 - t) * pin + 2 * (1 - t) * t * ctrl + t * t * pout, o + (ow - o) * t));
            }
            raw.Add((pout, ow));
            turnTo = raw.Count - 1;
            for (float k = mouthOut + 2; k <= MathF.Min(w.Length, 50); k += 2) raw.Add((J + w.Dir * k + rightW * ow, ow));
            (path.J, path.WayDir, path.MouthIn, path.MouthOut) = (J, w.Dir, mouthIn, mouthOut);
            path.End = "the way out known so far";
        }
        else if (jn != null && !through)
            (path.AtJunction, path.End, path.MouthIn) = (true, "the junction", mouthIn);
        else if (first is { Open: true } && jn == null)
            (path.RealEnd, path.End) = (true, "an open area");
        else
        {
            if (through) (path.J, path.WayDir, path.MouthIn, path.MouthOut) = (corner + jn!.At, way!.Value.Dir, mouthIn, width / 2 + RoadMouth);
            // (the trace stopped at a junction further on: that one's handled once this one's passed; till then she
            // stops within what's known, as at the trace's reach)
            path.End = snap.Ends;
            path.RealEnd = snap.Ends.StartsWith("the road known ends", StringComparison.Ordinal);
        }
        // (stopped at a junction's mouth the trace has one middle before it: a lane half a metre long, on its way)
        if (raw.Count == 1) raw.Add((raw[0].P + line[0].Dir * 0.5f, o));
        path.Joins = snap.Joins;
        Resample(path, raw, turnFrom, turnTo);
        if (through && path.J is { } jt)
        {
            float at = path.Project(jt, 0, path.Length).S;
            (path.TurnFrom, path.TurnTo) = (at - path.MouthIn, at + path.MouthOut);
        }
        r.Fresh = true;
        return path;
    }

    /// <summary>How far right of the middle the lane is at each traced point: where it keeps to (keep), or as far toward the
    /// middle and past it as clears what stands at the road's side (plants beside a mainland road had our test car stop at them,
    /// then hit them, 2026-12-26), eased over a few metres. Where nothing clears it, it's left, and stopped short of.</summary>
    static float[] RoadClearOffsets(RoadSnapshot snap, float keep)
    {
        var line = snap.Line;
        var offs = new float[line.Count];
        const float half = RoadCarHalf + 0.6f, ease = 0.3f;
        bool Clear(int i, float at)
        {
            var right = new Vector2(line[i].Dir.Y, -line[i].Dir.X);
            for (float along = -1; along <= 1.01f; along += 0.5f)
                for (float k = -half; k <= half + 0.01f; k += 0.5f)
                    if (snap.CellAt(line[i].At + line[i].Dir * along + right * (at + k)) is var cell and >= 0 && snap.Labels[cell] == RoadModel.InTheWay) return false;
            return true;
        }
        for (int i = 0; i < line.Count; i++)
        {
            offs[i] = keep;
            if (Clear(i, keep)) continue;
            // (nearest to where it keeps first, either way, never nearer an edge than the car's half)
            float most = MathF.Max(0, MathF.Min(line[i].Left, line[i].Right) - RoadCarHalf - 0.3f);
            for (float by = 0.5f; by <= 2 * most; by += 0.5f)
            {
                float toward = keep >= 0 ? keep - by : keep + by, away = keep >= 0 ? keep + by : keep - by;
                if (MathF.Abs(toward) <= most && Clear(i, toward)) { offs[i] = toward; break; }
                if (MathF.Abs(away) <= most && Clear(i, away)) { offs[i] = away; break; }
            }
        }
        // eased: what's been moved pulls its neighbours along, so the lane slants round it
        for (int pass = 0; pass < 2; pass++)
            for (int n = 1; n < offs.Length; n++)
            {
                int i = pass == 0 ? n : offs.Length - 1 - n, near = pass == 0 ? i - 1 : i + 1;
                float room = ease * MathF.Max(0.1f, Vector2.Distance(line[i].At, line[near].At));
                if (MathF.Abs(offs[near] - keep) > MathF.Abs(offs[i] - keep)) offs[i] = Math.Clamp(offs[i], offs[near] - room, offs[near] + room);
            }
        return offs;
    }

    /// <summary>The lane every metre from its raw points, smoothed across (2 m each way: the traced middle wanders a
    /// quarter metre from one point to the next), and each point's fastest pace for the bend there: the turn between the
    /// 4 m before it and the 4 m after (a circle's radius is 4 m over that turn in radians), at RoadLatAcc across.</summary>
    static void Resample(RoadPath path, List<(Vector2 P, float O)> raw, int turnFrom, int turnTo)
    {
        var rawS = new float[raw.Count];
        for (int i = 1; i < raw.Count; i++) rawS[i] = rawS[i - 1] + Vector2.Distance(raw[i - 1].P, raw[i].P);
        float total = rawS[^1];
        int n = Math.Max(2, (int)MathF.Ceiling(total) + 1);
        var pts = new Vector2[n];
        var offs = new float[n];
        int j = 0;
        for (int i = 0; i < n; i++)
        {
            float s = MathF.Min(i, total);
            while (j < raw.Count - 2 && rawS[j + 1] < s) j++;
            float len = raw.Count > 1 ? rawS[j + 1] - rawS[j] : 0;
            float t = len > 1e-3f ? Math.Clamp((s - rawS[j]) / len, 0, 1) : 0;
            pts[i] = raw.Count > 1 ? Vector2.Lerp(raw[j].P, raw[j + 1].P, t) : raw[0].P;
            offs[i] = raw.Count > 1 ? raw[j].O + (raw[j + 1].O - raw[j].O) * t : raw[0].O;
        }
        var smooth = (Vector2[])pts.Clone();
        for (int i = 2; i < n - 2; i++) smooth[i] = (pts[i - 2] + pts[i - 1] + pts[i] + pts[i + 1] + pts[i + 2]) / 5;
        var S = new float[n];
        for (int i = 1; i < n; i++) S[i] = S[i - 1] + Vector2.Distance(smooth[i - 1], smooth[i]);
        var V = new float[n];
        for (int i = 0; i < n; i++)
        {
            // (2 m each way at least near the lane's ends: a bend starting at the car had no pace of its own, 2026-12-15)
            V[i] = float.MaxValue;
            int i0 = Math.Max(0, i - 4), i1 = Math.Min(n - 1, i + 4);
            if (i - i0 < 2 || i1 - i < 2) continue;
            var a = smooth[i] - smooth[i0];
            var b = smooth[i1] - smooth[i];
            if (a.LengthSquared() < 1 || b.LengthSquared() < 1) continue;
            float turn = MathF.Abs(MathF.Atan2(a.X * b.Y - a.Y * b.X, Vector2.Dot(a, b)));
            if (turn > 0.01f) V[i] = MathF.Max(RoadCurveFloor, MathF.Sqrt(RoadLatAcc * (a.Length() + b.Length()) / 2 / turn));
        }
        (path.P, path.S, path.O, path.V) = (smooth, S, offs, V);
        if (turnFrom >= 0) (path.TurnFrom, path.TurnTo) = (rawS[turnFrom] * S[^1] / MathF.Max(total, 1e-3f), rawS[turnTo] * S[^1] / MathF.Max(total, 1e-3f));
    }

    /// <summary>Where two lines meet ahead of the first's point and behind the second's (the corner two lanes make), or null
    /// (about parallel, or meeting the wrong way).</summary>
    static Vector2? Meet(Vector2 a, Vector2 da, Vector2 b, Vector2 db)
    {
        float det = da.X * db.Y - da.Y * db.X;
        if (MathF.Abs(det) < 0.15f) return null;
        var ab = b - a;
        float t = (ab.X * db.Y - ab.Y * db.X) / det, u = (ab.X * da.Y - ab.Y * da.X) / det;
        return t > 0 && u > 0 ? a + da * t : null;
    }

    /// <summary>How far right of the road's middle the lane keeps on a road this wide (left negative).</summary>
    float RoadKeep(float width) => _roadTestLane + (_set.WalkRoadKeep switch
    {
        "middle" => 0,
        "left" => width >= RoadKeepFrom ? -width / 4 : 0,
        _ => width >= RoadKeepFrom ? width / 4 : 0,
    });

    /// <summary>How far off the road she is by a model's labels (0 on it, or on what stands on it; 10 for none within 10 m),
    /// or 0 where the model doesn't reach.</summary>
    static float RoadOffAt(RoadSnapshot snap, Body b)
    {
        var p = snap.FromRegion(b.Region, new Vector2(b.Pos.X, b.Pos.Y));
        int k = snap.CellAt(p);
        if (k < 0 || snap.Labels[k] is RoadModel.Road or RoadModel.InTheWay) return 0;
        return snap.NearestRoad(p, 10f) is { } q ? Vector2.Distance(p, q) : 10f;
    }

    /// <summary>The nearest thing in the road on her lane ahead (the newest model's "in the way" within RoadCarHalf either
    /// side of it), how far along; infinity for none.</summary>
    static float RoadObstacle(RoadPath p, RoadSnapshot snap, float s)
    {
        Utils.LongToUInts(snap.Region, out var rx, out var ry);
        var corner = new Vector2(rx, ry);
        for (float d = 1; s + d < p.Length && d < 60; d += 0.5f)
        {
            var at = p.At(s + d) - corner;
            var dir = p.Dir(s + d);
            var right = new Vector2(dir.Y, -dir.X);
            for (float k = -RoadCarHalf; k <= RoadCarHalf + 0.01f; k += RoadCarHalf / 2)
                if (snap.CellAt(at + right * k) is var cell and >= 0 && snap.Labels[cell] == RoadModel.InTheWay) return d;
        }
        return float.PositiveInfinity;
    }

    /// <summary>Rays along the lane at bumper height (RoadBumper over the car's floor), the middle and RoadRaySide either
    /// side, from just ahead of the car a stretch at a time (3 m), as far as it takes to stop and 6 m more (30 at most), five
    /// times a second: what the model counts as floor because its top is a step up from the road (a kart 0.45 m tall left on
    /// the test road, 2026-12-15: nothing of it stands the 0.5 m over its floor that the model's "in the way" needs), or
    /// anything else low in the road. A face turned up to drive onto doesn't count; a person does.</summary>
    void RoadLowRays(RoadRun r, RoadPath p, Body b, RoadSnapshot snap, float speed, Vector2 me, Vector2 aim, long now)
    {
        if (_roadRaysBusy || now - _roadRaysAt < 200 || !_rays.Ready || S.Region is not { } w || w.Handle != b.Region) return;
        (_roadRaysAt, _roadRaysBusy) = (now, true);
        Utils.LongToUInts(b.Region, out var gx, out var gy);
        var corner = new Vector2(gx, gy);
        float reach = MathF.Min(30, speed * speed / (2 * ConvoyBraking) + speed * 0.3f + 6), z = snap.Floor + RoadBumper;
        var rays = new List<(System.Numerics.Vector3, System.Numerics.Vector3, float)>();
        var starts = new List<(Vector2 At, Vector2 Dir)>();
        for (float k = 1; k < reach && r.S + k < p.Length; k += 3)
        {
            var a = p.At(r.S + k);
            var d = p.At(MathF.Min(p.Length, r.S + k + 3)) - a;
            float len = d.Length();
            if (len < 0.5f) break;
            d /= len;
            var right = new Vector2(d.Y, -d.X);
            foreach (var side in (ReadOnlySpan<float>)[-RoadRaySide, 0, RoadRaySide])
            {
                var from = a + right * side - corner;
                rays.Add((new System.Numerics.Vector3(from.X, from.Y, z), new System.Numerics.Vector3(d.X, d.Y, 0), len));
                starts.Add((a + right * side, d));
            }
        }
        // and from just ahead of the car to where it aims: rejoining the lane from off it (a start, a junction's way out, a
        // lane moved), the lane isn't where it'll drive. On the lane that's about the lane again; the test's kart, turned
        // as it crept to rest at a box, cut through the box rejoining a lane moved aside
        int lane = rays.Count;
        var chord = aim - me;
        if (chord.Length() > 2)
        {
            var d = Vector2.Normalize(chord);
            var right = new Vector2(d.Y, -d.X);
            foreach (var side in (ReadOnlySpan<float>)[-RoadRaySide, 0, RoadRaySide])
            {
                var from = me + d + right * side;
                rays.Add((new System.Numerics.Vector3(from.X - corner.X, from.Y - corner.Y, z), new System.Numerics.Vector3(d.X, d.Y, 0), chord.Length() - 1));
                starts.Add((from, d));
            }
        }
        if (rays.Count == 0) { _roadRaysBusy = false; return; }
        _ = Run(b.Region, b.Linkset);

        async Task Run(ulong region, IReadOnlySet<uint>? set)
        {
            try
            {
                var got = await _rays.CollideManyAsync(rays, set);
                if (got is not { } batch || batch.Region != region) return;
                Vector2? nearest = null;
                float best = float.MaxValue;
                bool byChord = false;
                for (int i = 0; i < batch.Hits.Length; i++)
                    if (InTheWay(batch.Hits[i]) is { } h && (i < lane ? i / 3 * 3 : 0) + h.Distance is var along && along < best)
                        (best, nearest, byChord) = (along, starts[i].At + starts[i].Dir * h.Distance, i >= lane);
                long t = Environment.TickCount64;
                if (nearest is { } n && (_roadLow is not { } was || Vector2.Distance(was.At, n) > 3 || t - was.Time > 2000))
                    ConvoyLog(Inv($"road: something low in the road {best + 1:0.0} m ahead {(byChord ? "on her way to the lane" : "on the lane")} (by rays {RoadBumper:0.0} m up)"));
                if (nearest is { } at) _roadLow = new RoadLowHit(at, t, byChord);
            }
            catch (Exception) { /* a region left meanwhile: the next look asks again */ }
            finally { _roadRaysBusy = false; }
        }
    }

    /// <summary>The pace asked at s along the lane, going at this speed: the lowest of hers, each bend's ahead (braking to
    /// it at ConvoyBraking after 0.3 s, as a route's drive does to its points), stopping within what's known of the road,
    /// at the road's end or short of a junction with nothing picked, and short of what's in the road; and what set it.</summary>
    static float RoadTarget(RoadRun r, RoadPath p, float s, float speed, out string limit)
    {
        float react = speed * 0.3f, v = r.PaceMs;
        limit = "your pace";
        float Stop(float d) => MathF.Sqrt(2 * RoadStopBraking * MathF.Max(0, d - react));
        float Known(float d) => MathF.Sqrt(2 * ConvoyBraking * MathF.Max(0, d - react));
        for (int i = 0; i < p.P.Length; i++)
        {
            float d = p.S[i] - s;
            if (d < 0) continue;
            if (d > 80) break;
            if (p.V[i] >= v) continue;
            float a = MathF.Sqrt(p.V[i] * p.V[i] + 2 * ConvoyBraking * MathF.Max(0, d - react));
            if (a < v) (v, limit) = (a, p.S[i] >= p.TurnFrom - 2 && p.S[i] <= p.TurnTo + 2 ? "the turn at the junction" : "the bend ahead");
        }
        float end = p.RealEnd || p.AtJunction ? Stop(p.Length - s - (p.RealEnd ? RoadEndMargin : 0)) : Known(p.Length - s);
        if (end < v) (v, limit) = (end, p.AtJunction ? "the junction" : p.RealEnd ? p.End == "an open area" ? "the open area" : "the road's end" : "what's known of the road");
        if (float.IsFinite(r.ObstacleAt) && Stop(r.ObstacleAt - RoadObstacleGap) is var ob && ob < v) (v, limit) = (ob, "something in the road");
        return v;
    }

    /// <summary>What's said by itself as it goes: the road's end ahead, something in the road, each once where it is
    /// while it sets the pace; stopped at a junction with nothing picked, or for what's in the road, once each stop.</summary>
    void RoadSay(RoadRun r, RoadPath p, Body b, float ground, long now)
    {
        bool slowing = r.Target < r.PaceMs - 0.5f;
        if (slowing && r.Limit is "the road's end" or "the open area" && RoadTold('e', p.P[^1], now))
        {
            ConvoyLog(Inv($"road: {p.End} {r.Remaining:0} m ahead, slowing to stop there"));
            ByItself(r.Limit == "the open area"
                ? $"An open area in {RoadWarnings.Metres(r.Remaining, true)}: I'll stop before it and give you the wheel."
                : $"The road ends in {RoadWarnings.Metres(r.Remaining, true)}, as far as I can tell: I'll stop there and give you the wheel.", history: false);
        }
        if (slowing && r.Limit == "something in the road" && RoadTold('o', p.At(r.S + r.ObstacleAt), now))
        {
            ConvoyLog(Inv($"road: something in the road {r.ObstacleAt:0.0} m ahead on the lane: stopping short of it"));
            ByItself($"Something in the road, {RoadWarnings.Metres(r.ObstacleAt, true)} ahead: I'll stop short of it.", history: false);
        }
        bool stopped = ground < 0.3f && r.Target < 0.3f && r.Pace > 0;
        if (!stopped) { if (ground > 1f) r.StopTold = false; return; }
        if (r.StopTold) return;
        r.StopTold = true;
        if (r.Limit == "the junction" && r.Next is { } nx)
        {
            ConvoyLog(Inv($"road: stopped at the junction, {Vector2.Distance(nx.J, r.LastMe ?? nx.J):0.0} m from its middle, nothing picked"));
            Line($"Stopped at the junction: {RoadWays(nx.Ways)}. Left or Right picks the way.");
        }
        else if (r.Limit == "something in the road")
        {
            ConvoyLog(Inv($"road: stopped, something in the road {r.ObstacleAt:0.0} m ahead"));
            Line("Stopped: something's in the road ahead. It goes on once it's clear; Shift+E gives you the wheel to go round it.");
        }
    }

    /// <summary>True the first time something (kind) at a place (within 8 m) is said in a minute.</summary>
    bool RoadTold(char kind, Vector2 at, long now)
    {
        var told = _convoy?.Road?.Told;
        if (told == null) return false;
        long kx = (long)Math.Floor(at.X / 8), ky = (long)Math.Floor(at.Y / 8);
        foreach (var old in told.Where(kv => now - kv.Value > RoadToldFor).Select(kv => kv.Key).ToList()) told.Remove(old);
        for (long dx = -1; dx <= 1; dx++)
            for (long dy = -1; dy <= 1; dy++)
                if (told.ContainsKey((kind, kx + dx, ky + dy))) return false;
        told[(kind, kx, ky)] = now;
        return true;
    }

    /// <summary>Ends steering along the road: the vehicle stopped by its controls where it's moving, the line said.</summary>
    bool RoadEnd(Body b, string line, string why, bool wheel = false, string then = "")
    {
        bool moving = Moving(b);
        string? not = moving ? StartVehicleStop(b, why, heldUp: true) : null;
        string tail = wheel
            ? !moving ? ", so I've stopped. The wheel's yours." : not == null ? ": stopping, and the wheel's yours." : $". The wheel's yours. {not}"
            : !moving ? "." : not == null ? " and I'm stopping." : $". {not}";
        EndConvoy(line + tail + then, why);
        return false;
    }

    /// <summary>The seat not sent over a crossing for longer than a moment (as RouteByReckoning for a route's drive): where
    /// she'd be by now, carried on the way she was going at her pace, along the lane; Up let go there if it turns or the
    /// pace asked is slower ahead. Nothing pressed: the wheel straight and no Down till the seat comes.</summary>
    void RoadByReckoning(Convoy c, RoadRun r, long now)
    {
        if (c.LastMe is not { } last || !c.Fwd || r.Path is not { } p || p.P.Length < 2) return;
        var me = last + c.Heading * MathF.Max(0, c.LastPace) * MathF.Min(3f, (now - c.LastMeAt) / 1000f);
        var (s, _) = p.Project(me, r.S - 5, r.S + 60);
        float target = RoadTarget(r, p, s, MathF.Max(0, c.LastPace), out var limit);
        var on = p.At(s + 10) - p.At(s);
        float bend = on.LengthSquared() > 1 ? MathF.Abs(Wrap(MathF.Atan2(on.Y, on.X) - MathF.Atan2(c.Heading.Y, c.Heading.X))) : 0;
        if (c.LastPace <= target + 1 && bend <= 0.45f) return;
        c.Fwd = false;
        ConvoyLog(Inv($"road: the seat not sent for {(now - c.DoubtSince) / 1000.0:0.0} s: by where I'd be, {s:0} m along the lane, ")
            + (bend > 0.45f ? Inv($"it turns {bend * 180 / MathF.PI:0} degrees ahead") : Inv($"slower ahead ({target:0.0} m/s, {limit})")) + ": Up let go");
    }

    // --- words -------------------------------------------------------------------------------------------------------

    static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>A junction's ways, left to right: "left and right", "left, straight on and right".</summary>
    static string RoadWays(IReadOnlyList<RoadWay> ways) => RoadWarnings.Ways(ways);

    /// <summary>What it does at a junction by the way's turn: "Going straight on", "Bearing left", "Turning sharp right".</summary>
    static string RoadGoing(float turn)
    {
        float a = MathF.Abs(turn);
        return a < 30 ? "Going straight on" : a < 60 ? $"Bearing {(turn > 0 ? "right" : "left")}" : $"Turning {RoadModel.WayWord(turn)}";
    }

    /// <summary>E (and //road) while it steers: how fast, her pace and what holds it lower, where she is on the road, the
    /// junction ahead and what's picked there (or her pick for the next one), the road's end ahead.</summary>
    string RoadDriveWords(Convoy c, RoadRun r, Body b)
    {
        var parts = new List<string>();
        float speed = SeatSpeed(1000) ?? Speed(b);
        string pace = r.Pace == 0 ? "your pace 0" : $"your pace {Bearings.Metres(r.PaceMs)} a second";
        parts.Add($"Steering along the road at {SpeedWords(speed)}, {pace}" + (r.Pace > 0 && r.Target < r.PaceMs - 0.5f ? $", slower for {r.Limit}" : ""));
        var snap = Road?.Current;
        if (snap?.Position is { On: true } pos)
            parts.Add($"on the road, {(MathF.Abs(pos.Offset) < 0.5f ? "in its middle" : $"{Bearings.Metres(MathF.Abs(pos.Offset))} {(pos.Offset > 0 ? "right" : "left")} of its middle")}, {Bearings.Metres(pos.Width)} wide");
        else if (r.Off > 0) parts.Add($"off the road by {Bearings.Metres(r.Off)}");
        if (r.Next is { } nx && r.LastMe is { } me)
        {
            float d = Vector2.Distance(nx.J, me);
            parts.Add($"junction in {RoadWarnings.Metres(d, true)}: {RoadWays(nx.Ways)}; "
                + (nx.Picked >= 0 ? RoadGoing(nx.Ways[nx.Picked].Turn).ToLowerInvariant() : "nothing picked, so I'll stop there"));
        }
        else if (r.Wished) parts.Add(r.Wish < 0 ? "left at the next junction" : r.Wish > 0 ? "right at the next junction" : "straight on at the next junction");
        if (r.Path is { RealEnd: true } p) parts.Add(p.End == "an open area" ? $"an open area in {RoadWarnings.Metres(r.Remaining, true)}"
            : $"the road ends in {RoadWarnings.Metres(r.Remaining, true)}, as far as I can tell");
        return string.Join(". ", parts.Select(Cap)) + ".";
    }

    /// <summary>For the log (every 2 s, from ConvoyTick): how far driven, where she is against the lane and the road's
    /// middle, the pace asked and what set it, how much of the road is known and why no further, how old the model is.</summary>
    string RoadState(RoadRun r)
    {
        var p = r.Path;
        float mid = r.Lateral + (p?.OffsetAt(r.S) ?? 0);
        string junction = r.Next is { } nx ? $", the junction ahead: {(nx.Picked >= 0 ? RoadModel.WayWord(nx.Ways[nx.Picked].Turn) : "nothing picked")}" : "";
        long age = r.PathSnap is { } s ? Environment.TickCount64 - s.At : -1;
        return Inv($"road: {r.Driven:0} m driven, {MathF.Abs(r.Lateral):0.0} m {(r.Lateral >= 0 ? "right" : "left")} of the lane ")
            + Inv($"({MathF.Abs(mid):0.0} m {(mid >= 0 ? "right" : "left")} of the middle, {p?.Width ?? 0:0.0} m wide), the pace asked {r.Target:0.0} m/s (hers {r.PaceMs:0}")
            + (r.Limit != "your pace" ? $"; {r.Limit}" : "") + Inv($"), known {r.Remaining:0} m then {p?.End ?? "nothing"}{junction}")
            + (r.Held ? ", held through the junction" : "") + (r.Off > 0 ? Inv($", {r.Off:0.0} m off the road") : "") + (age > 1500 ? Inv($", the model {age / 1000.0:0.0} s old") : "");
    }

    /// <summary>For the agent API (SojournWalk status): steering along the road's state, or null.</summary>
    public JsonObject? RoadDriveStatus()
    {
        if (_convoy?.Road is not { } r) return null;
        return new JsonObject
        {
            ["pace"] = r.PaceMs, ["target"] = Math.Round(r.Target, 2), ["limit"] = r.Limit, ["lateral"] = Math.Round(r.Lateral, 2),
            ["off"] = Math.Round(r.Off, 2), ["remaining"] = Math.Round(r.Remaining, 1), ["end"] = r.Path?.End, ["real_end"] = r.Path?.RealEnd,
            ["held"] = r.Held, ["driven"] = Math.Round(r.Driven, 1), ["wish"] = r.Wished ? JsonValue.Create(r.Wish) : null,
            ["junction"] = r.Next is { } nx ? new JsonObject
            {
                ["ways"] = RoadWays(nx.Ways), ["picked"] = nx.Picked >= 0 ? RoadModel.WayWord(nx.Ways[nx.Picked].Turn) : null, ["by_her"] = nx.ByHer,
            } : null,
        };
    }
}
