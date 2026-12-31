using LibreMetaverse;
using Vector2 = System.Numerics.Vector2;

namespace Sojourn.Access.Walk;

/// <summary>
/// A route's drive kept to the road's lane (docs/access-app.md > Walk mode > Recording a route > A drive > Along a road): where
/// the road model reads the road she's on and the recorded track runs along it (on it, or just off its edge, about its way),
/// the drive aims along the lane steering along the road keeps (WalkMode.RoadDrive.cs: the traced middle, moved right a quarter
/// of the width on roads 7 m or wider by walk_road_keep, round what stands at its side) rather than the recorded line, so a
/// recording that weaves from side to side is driven straight. Everything else stays the track's: how far along she is (the
/// pace, the stops, the notes, the end, where a resume starts), and the way at a junction, as the lane is taken only where the
/// track runs along it. Where the track leaves the road (a turn at a junction, a driveway, a car park, water, a jump, the air)
/// or the road isn't known, it drives the track as before; between the two it eases over a few seconds of the pace, so the aim
/// never jumps aside. walk_route_lane turns it off.
/// How: each metre of the track ahead is laid against each new model (LaneLay): where the model's traced middle reaches, the
/// metre either agrees (the lane's place there kept) or says why not; where it doesn't reach, what an older model said stands,
/// as the lane is in the grid's metres. The aim (LaneAim) is the track's a second ahead, moved toward the lane there by how far
/// the drive has eased onto it, which follows a target falling to 0 at the nearest metre ahead that doesn't agree, a metre's
/// worth of easing for each metre driven at most. A model that would end the lane just ahead, where the last had it on, waits
/// for the next to say so too.
/// Written by Claude Opus 5.5, after the blind tester asked whether the weaving of a 23.7 km route a friend
/// recorded on a motorbike could be made smoother without recording it again: her horse had followed the recording to 0.2 m,
/// weave and all, drifting from 3.6 m right of a straight road's middle to 2.9 m left and back over 100 to 150 m.
/// </summary>
public sealed partial class WalkMode
{
    // A metre of the track agrees with the road's lane where the track is on the road (within its half width and LaneMargin
    // more: the weave on her 9b ride ran just off a 10 m road's edge now and then, 6.8 m from its middle), runs within LaneTurn
    // degrees of the road's way, the lane is within LaneShift of it (her weave reached 6.2 m from the lane, swung to the left
    // edge with the lane kept right; further, the model's misreading the road, or the track keeps to the far side of a wide
    // one, and RouteWide's 12 m would let go), nothing of
    // the model's "in the way" is on the lane there (the recording's own line was clear once; the lane never was), and it's not
    // in the air nor a jump's run-up. A road read narrower than LaneNarrow or wider than LaneWide isn't taken: a path, or
    // paving flush beside it read as road (a car park read as a road 29 m wide on her first mainland road)
    const float LaneMargin = 2.5f, LaneTurn = 30f, LaneShift = 8f, LaneNarrow = 3.5f, LaneWide = 24f;
    // Eased between the track and the lane over LaneEase seconds of the pace, LaneEaseMin to LaneEaseMax metres: a horse at a
    // walk over 20 m, a motorbike at 13 m/s over 39 (a shift of 5 m across: at most 20 and 11 degrees off the road's way)
    const float LaneEase = 3f, LaneEaseMin = 20f, LaneEaseMax = 45f;
    // A model is laid against the track from LaneBehind behind her to LaneAhead ahead (the trace reaches 60 m from the car);
    // one that would end the lane within LaneDoubt ahead, where the metres there agreed, waits for the next to say so too
    const float LaneBehind = 4f, LaneAhead = 90f, LaneDoubt = 30f;
    // Where no model has reached yet, the lane's eased off only from LaneUnread before it: the trace reaches further each second,
    // and on her 9b ride it ended 13 to 25 m ahead for minutes at a time (the road known ending where it didn't), which eased
    // over 20 m kept the drive half on the lane. Taken late, a turn off the road seen first at the trace's end is met part of
    // the way back to the track (2.8 m off it at most, a shift of 8 m with 13 m of warning)
    const float LaneUnread = 8f;
    const long LaneFresh = 2500;   // a model older than this isn't laid against the track

    /// <summary>A route's drive along the road's lane: each metre of the track as the models had it (by metre along the track),
    /// how far the drive has eased onto the lane, and what's been logged.</summary>
    sealed class RouteLane
    {
        public readonly Dictionary<int, LaneCell> Cells = new();
        public long SnapAt, DoubtAt;          // the last model laid against the track; one held back (0: none)
        public float Ease;                    // 0: the track; 1: the lane (eased by Smooth)
        public float LastAlong = float.NaN;
        public Vector2 Shift;                 // the lane's place less the track's at the aim, as last known
        public bool On;                       // eased onto the lane at all (logged as it's taken and given back)
        public float OnFrom, OnMetres;        // where along it was last taken; how far driven on it, in all
        public string? BackWhy;               // why it began easing back to the track, and where (logged once it's back)
        public float BackFrom;
        public int Takes;
        public float Keep;                    // how far right of the road's middle the newest model's lane keeps
        public string Why = "";               // why the aim isn't on the lane (the first metre ahead that doesn't agree)
        public string Ends = "";              // why the newest model's trace stops (RoadSnapshot.Ends)
        public float Across = float.NaN, Width;   // her place across the road by the newest model (right of its middle), its width
    }

    /// <summary>A metre of the track against a model: whether the road's lane is taken there and where it is, the track's place
    /// across the road (right of the middle) and the road's width there, or why not.</summary>
    readonly record struct LaneCell(bool Agree, Vector2 Lane, float Across, float Width, string Why);

    /// <summary>Where a route's drive aims (RouteAim): the track a second ahead of her (<paramref name="s"/> along it), eased
    /// toward the road's lane where the track runs along it. Not for a leg's straight way or a flight.</summary>
    Vector2 RouteLaneAim(RouteRun r, Body b, long now, float along, float s, float ground, bool air)
    {
        if (r.Leg != null || r.Fly != null) return r.At(s);
        var lane = r.Lane ??= new RouteLane();
        bool allowed = _set.WalkRouteLane;
        if (Road?.Current is { } snap && snap.At != lane.SnapAt && now - snap.At < LaneFresh)
        {
            lane.SnapAt = snap.At;
            // (her place across the road for the log either way, so a drive with it off says how the recording went)
            (lane.Across, lane.Width) = snap.Position is { On: true } p ? (p.Offset, p.Width) : (float.NaN, 0);
            if (allowed && LaneLay(r, lane, snap, along, RoadKeep) is { } note) ConvoyLog($"route: {note}");
        }
        float ease = LaneEaseFor(MathF.Max(ground, r.Target));
        var aim = LaneAim(r, lane, along, s, ease, !allowed ? "turned off (walk_route_lane)" : air ? "in the air" : null, out var change);
        if (change != null) ConvoyLog(Inv($"route: {change}, in {b.RegionName} {b.Pos.X:0},{b.Pos.Y:0}"));
        return aim;
    }

    static float LaneEaseFor(float pace) => Math.Clamp(LaneEase * pace, LaneEaseMin, LaneEaseMax);

    /// <summary>0 to 1 eased at both ends (no turn of the wheel all at once as it starts or stops easing over).</summary>
    static float Smooth(float t) => t * t * (3 - 2 * t);

    /// <summary>A new model laid against the track, a metre at a time from LaneBehind behind her to LaneAhead ahead: where the
    /// model's traced middle reaches, the metre agrees (the lane's place there kept) or says why not; elsewhere what older models
    /// said stands. One that would end the lane within LaneDoubt ahead, where it had agreed, is held back till the next says so
    /// too. Returns a line for the log, or null.</summary>
    static string? LaneLay(RouteRun r, RouteLane lane, RoadSnapshot snap, float along, Func<float, float> keep)
    {
        foreach (var k in lane.Cells.Keys.Where(k => k < along - 10).ToList()) lane.Cells.Remove(k);
        lane.Ends = snap.Ends;
        var line = snap.Line;
        if (line.Count < 2) return null;
        Utils.LongToUInts(snap.Region, out var rx, out var ry);
        var corner = new Vector2(rx, ry);
        var widths = line.Select(x => x.Left + x.Right).OrderBy(x => x).ToList();
        float width = widths[widths.Count / 2], o = keep(width);
        lane.Keep = o;
        // the lane as steering along the road has it, past a junction with a way straight on as the trace goes
        var offs = RoadClearOffsets(snap, o);
        var raw = new List<(Vector2 P, float O)>();
        for (int i = 0; i < line.Count; i++) raw.Add((corner + line[i].At + new Vector2(line[i].Dir.Y, -line[i].Dir.X) * offs[i], offs[i]));
        var path = new RoadPath { Width = width };
        Resample(path, raw, -1, -1);
        var laid = new Dictionary<int, LaneCell>();
        int k0 = (int)MathF.Ceiling(along - LaneBehind), k1 = (int)MathF.Floor(MathF.Min(along + LaneAhead, r.S[^1]));
        // (the floor she's on read as the road where nothing else is, a racetrack in the sky: its recorded line is a racing line,
        // the ramps and hairpins taken as they were, so it stays the track's)
        bool track = snap.Basis.Contains("her floor a track", StringComparison.Ordinal);
        for (int k = Math.Max(0, k0); k <= k1; k++)
        {
            if (LaneAt(r, snap, corner, path, k) is not { } cell) continue;
            laid[k] = track && cell.Agree ? cell with { Agree = false, Why = "the floor she's on read as a track, not a road" } : cell;
        }
        if (laid.Count == 0) return null;
        // (one second's misreading: the lane ending just ahead where the metres there agreed)
        var ending = laid.Where(kv => kv.Key >= along && kv.Key <= along + LaneDoubt && !kv.Value.Agree
            && lane.Cells.TryGetValue(kv.Key, out var was) && was.Agree).Select(kv => kv.Key).DefaultIfEmpty(-1).Min();
        string? note = null;
        if (ending >= 0)
        {
            if (lane.DoubtAt == 0 || snap.At - lane.DoubtAt > LaneFresh * 2)
            {
                lane.DoubtAt = snap.At;
                return Inv($"a model has the road's lane ending {ending - along:0} m ahead ({laid[ending].Why}) where the last had it on: held till the next says so too");
            }
            note = "the next model says so too: taken";
        }
        lane.DoubtAt = 0;
        foreach (var (k, cell) in laid) lane.Cells[k] = cell;
        return note;
    }

    /// <summary>The nearest place on a model's traced middle to a point (global metres), within the trace (not off either end of
    /// it): which segment, the place, how far right of the middle the point is (by the way the trace runs) and the road's half
    /// width there; null off its ends.</summary>
    static (int Seg, Vector2 Foot, float Across, float Half)? LaneFoot(IReadOnlyList<RoadPoint> line, Vector2 corner, Vector2 t)
    {
        float best = float.MaxValue, across = 0, half = 0, u0 = 0;
        int seg = -1;
        Vector2 foot = default;
        for (int i = 0; i + 1 < line.Count; i++)
        {
            var a = corner + line[i].At;
            var ab = corner + line[i + 1].At - a;
            float len2 = ab.LengthSquared();
            if (len2 < 1e-4f) continue;
            float u = Vector2.Dot(t - a, ab) / len2, uc = Math.Clamp(u, 0, 1);
            float dist = Vector2.Distance(t, a + ab * uc);
            if (dist >= best) continue;
            (best, seg, u0, foot) = (dist, i, u, a + ab * uc);
            var dir = Vector2.Normalize(ab);
            across = Vector2.Dot(t - foot, new Vector2(dir.Y, -dir.X));
            half = (line[i].Left + line[i].Right + (line[i + 1].Left + line[i + 1].Right - line[i].Left - line[i].Right) * uc) / 2;
        }
        return seg < 0 || seg == 0 && u0 < 0 || seg == line.Count - 2 && u0 > 1 ? null : (seg, foot, across, half);
    }

    static float Degrees(Vector2 a, Vector2 b) => MathF.Acos(Math.Clamp(Vector2.Dot(a, b), -1, 1)) * 180 / MathF.PI;

    /// <summary>A metre of the track (k along it) against a model's lane: null where the model's traced middle doesn't reach it,
    /// or reads a way the track doesn't go while the track goes on as it was (the trace turned into a side road, or ran back the
    /// way she came): an older model's word stands there. Else whether the lane's taken there, and why not.</summary>
    static LaneCell? LaneAt(RouteRun r, RoadSnapshot snap, Vector2 corner, RoadPath path, int k)
    {
        var line = snap.Line;
        var t = r.At(k);
        if (LaneFoot(line, corner, t) is not { } here) return null;
        var (seg, _, across, half) = here;
        // the track's way over 10 m (a recording is kept as straight runs, its corners sharp), and the road's in the same
        // direction: from where the track 5 m either side meets the middle, so the trace's own way along it doesn't count
        Vector2 Dir(Vector2 v) => v.LengthSquared() > 0.25f ? Vector2.Normalize(v) : Vector2.Zero;
        var d = Dir(r.At(MathF.Min(r.S[^1], k + 5)) - r.At(MathF.Max(0, k - 5)));
        var before = Dir(r.At(MathF.Max(0, k - 5)) - r.At(MathF.Max(0, k - 15)));
        var traced = Dir(line[seg + 1].At - line[seg].At);
        if (d == Vector2.Zero || traced == Vector2.Zero) return null;
        var road = LaneFoot(line, corner, r.At(MathF.Max(0, k - 5))) is { } fa && LaneFoot(line, corner, r.At(MathF.Min(r.S[^1], k + 5))) is { } fb
            && Dir(fb.Foot - fa.Foot) is var rd && rd != Vector2.Zero ? rd : traced;
        // (a trace against her way: its right is her left)
        if (Vector2.Dot(traced, d) < 0) return null;
        float width = half * 2;
        LaneCell No(string why) => new(false, default, across, width, why);
        if (r.AirAt(k)) return No("the track in the air");
        if (r.TakeoffWithin(k, 15)) return No("a jump ahead on the track");
        float turn = Degrees(d, road), turned = before == Vector2.Zero ? 0 : Degrees(d, before);
        // (the road read turning away from a track that goes on as it was: the trace's, most likely into a side road)
        bool goesOn = turned < LaneTurn / 2;
        if (turn > LaneTurn) return goesOn ? null : No(Inv($"the track turns off the road's way, {turn:0} degrees from it"));
        if (width < LaneNarrow || width > LaneWide) return No(Inv($"the road read {width:0.0} m wide"));
        if (MathF.Abs(across) > half + LaneMargin)
            return goesOn && turn > LaneTurn / 2 ? null
                : No(Inv($"the track off the road, {MathF.Abs(across):0.0} m {(across > 0 ? "right" : "left")} of its middle ({width:0.0} m wide)"));
        var (ls, _) = path.Project(t, 0, path.Length);
        if (ls < 0.5f || ls > path.Length - 0.5f) return null;
        var at = path.At(ls);
        float shift = Vector2.Distance(at, t);
        if (shift > LaneShift) return No(Inv($"the lane {shift:0.0} m from the track"));
        var ld = path.Dir(ls);
        var right = new Vector2(ld.Y, -ld.X);
        for (float x = -RoadCarHalf; x <= RoadCarHalf + 0.01f; x += RoadCarHalf / 2)
        {
            int cell = snap.CellAt(at + right * x - corner);
            if (cell < 0) continue;
            if (snap.Labels[cell] == RoadModel.InTheWay) return No("something in the road on the lane");
            if (snap.Labels[cell] == RoadModel.Shut) return No("land she may not enter on the lane");
        }
        return new LaneCell(true, at, across, width, "");
    }

    /// <summary>The target for how far onto the lane the aim at s is: 1 where the track agrees with it for ease metres ahead of
    /// the aim, falling to 0 as the aim reaches the nearest metre ahead of her that a model said doesn't agree, and 0 while that
    /// metre is still ahead of her (past it, it eases back from there); a metre no model has reached (or past the track's end)
    /// only once it's within LaneUnread of the aim, as the newest trace reaches further each second; with the first such metre
    /// for the log.</summary>
    static float LaneTarget(RouteRun r, RouteLane lane, float along, float s, float ease, out int stop)
    {
        float target = 1;
        stop = -1;
        // (from just ahead of her: behind her is past, and the newest trace begins at her own cross-section)
        int from = (int)MathF.Ceiling(along + 2), to = (int)MathF.Ceiling(s + ease);
        for (int k = from; k <= to; k++)
        {
            LaneCell c = default;
            bool known = k <= r.S[^1] && lane.Cells.TryGetValue(k, out c);
            if (known && c.Agree) continue;
            if (stop < 0) stop = k;
            // (a metre the aim has passed and she hasn't keeps it on the track: eased back as the aim went past, the drive
            // turned back toward a lane with something on it, or land she may not enter, before reaching it. Neon's audit)
            target = MathF.Min(target, known ? MathF.Max(0, k - s) / ease : MathF.Max(0, k - s) / LaneUnread);
            if (k > s && !known) break;
        }
        return MathF.Min(1, target);
    }

    /// <summary>The aim at s along the track, eased toward the lane: the easing moves toward LaneTarget by at most a metre's worth
    /// for each metre on along the track (1 over <paramref name="ease"/> metres); <paramref name="notNow"/> why it isn't to be
    /// taken now (null: it may be); <paramref name="change"/> says when it's taken or given back, and why.</summary>
    static Vector2 LaneAim(RouteRun r, RouteLane lane, float along, float s, float ease, string? notNow, out string? change)
    {
        change = null;
        int stop = -1;
        float target = notNow == null ? LaneTarget(r, lane, along, s, ease, out stop) : 0;
        float moved = float.IsNaN(lane.LastAlong) ? 0 : Math.Clamp(along - lane.LastAlong, 0, 15);
        lane.LastAlong = along;
        float was = lane.Ease;
        lane.Ease = Math.Clamp(target, was - moved / ease, was + moved / ease);
        if (lane.Ease < 1e-3f) lane.Ease = 0;
        if (was >= 0.5f) lane.OnMetres += moved;
        lane.Why = notNow ?? (stop < 0 ? ""
            : lane.Cells.TryGetValue(stop, out var sc) && !sc.Agree ? Inv($"{sc.Why}, {stop - along:0} m ahead")
            : stop > r.S[^1] ? "the drive's end" : Inv($"the road not known past {stop - along:0} m ({lane.Ends})"));
        // the lane's place less the track's at s (between the two metres either side), or the last agreeing metre's just before it
        int k = (int)MathF.Floor(s);
        if (lane.Cells.TryGetValue(k, out var a) && a.Agree && lane.Cells.TryGetValue(k + 1, out var c) && c.Agree)
        {
            float f = s - k;
            lane.Shift = Vector2.Lerp(a.Lane - r.At(k), c.Lane - r.At(k + 1), f);
        }
        else
            for (int j = k; j >= k - 3; j--)
                if (lane.Cells.TryGetValue(j, out var e) && e.Agree) { lane.Shift = e.Lane - r.At(j); break; }
        // (taken once it's a quarter of the way over, given back once it's all the way back: a dip that doesn't reach the track
        // isn't a giving back, nor a little easing toward a lane that isn't held a taking)
        // (why it set off back to the track, and from where: kept till it's all the way back on the lane)
        if (lane.Ease >= 0.999f) lane.BackWhy = null;
        else if (lane.On && lane.Ease < was && lane.BackWhy == null) (lane.BackWhy, lane.BackFrom) = (lane.Why.Length > 0 ? lane.Why : "the lane not taken", along);
        if (!lane.On && lane.Ease >= 0.25f)
        {
            (lane.On, lane.OnFrom) = (true, along - lane.Ease * ease);
            lane.Takes++;
            var here = lane.Cells.TryGetValue((int)MathF.Round(along), out var h) ? h : default;
            float runs = 0;
            for (int j = (int)MathF.Ceiling(along); lane.Cells.TryGetValue(j, out var g) && g.Agree; j++) runs = j - along;
            change = Inv($"onto the road's lane from {lane.OnFrom:0} m along, easing over {ease:0} m: the track runs along the road here")
                + (here.Width > 0 ? Inv($" ({here.Width:0.0} m wide, the track {MathF.Abs(here.Across):0.0} m {(here.Across >= 0 ? "right" : "left")} of its middle)") : "")
                + Inv($", {runs:0} m of it known on, the lane {lane.Shift.Length():0.0} m from the track");
        }
        else if (lane.On && lane.Ease == 0)
        {
            lane.On = false;
            change = Inv($"back on the track at {along:0} m along, after {along - lane.OnFrom:0} m on the road's lane: eased back from {lane.BackFrom:0} m, as {lane.BackWhy}");
            lane.BackWhy = null;
        }
        return r.At(s) + lane.Shift * Smooth(lane.Ease);
    }

    /// <summary>For the log (RouteState, every 2 s): whether the aim's on the road's lane, easing, or the track and why, and her
    /// place across the road by the newest model.</summary>
    static string LaneState(RouteLane lane)
    {
        string at = float.IsNaN(lane.Across) ? "" : Inv($"; on the road, {MathF.Abs(lane.Across):0.0} m {(lane.Across >= 0 ? "right" : "left")} of its middle, {lane.Width:0.0} m wide");
        return (lane.Ease >= 0.999f ? Inv($", on the road's lane, {lane.Shift.Length():0.0} m from the track")
            : lane.Ease > 0 ? Inv($", {lane.Ease:0.00} of the way onto the road's lane{(lane.Why.Length > 0 ? $" ({lane.Why})" : "")}")
            : lane.Why.Length > 0 ? $", the track ({lane.Why})" : ", the track") + at;
    }

    /// <summary>For the log, as a route's drive ends: how much of it was on the road's lane.</summary>
    void RouteLaneSummary(RouteRun r, float driven)
    {
        if (r.Lane is not { } lane) return;
        ConvoyLog(Inv($"route: on the road's lane for {lane.OnMetres:0} m of {driven:0} driven along the track ({(driven > 0 ? 100 * lane.OnMetres / driven : 0):0}%), taken {lane.Takes} times"));
    }

    /// <summary>Where a route's drive will go from her on (the ban lines' look ahead, WalkMode.BanLines.cs), a few metres at a
    /// time as far as the lane is laid, then the track's own points: eased toward the lane as LaneAim would; at the track's
    /// heights where it was recorded with them (else null: her height over the ground).</summary>
    void RouteLaneWay(RouteRun r, Body b, Vector2 me, List<(Vector2 P, float? Z)> way)
    {
        var lane = r.Lane!;
        float along = r.Along, ease = LaneEaseFor(r.Target), last = along;
        way.Add((me, r.Z(along) != null ? b.Pos.Z : null));
        for (float s = along + 2; s <= MathF.Min(r.S[^1], along + LaneAhead); s += 2)
        {
            float w = MathF.Min(lane.Ease, LaneTarget(r, lane, along, s, ease, out _));
            var shift = lane.Cells.TryGetValue((int)MathF.Floor(s), out var c) && c.Agree ? c.Lane - r.At(MathF.Floor(s)) : lane.Shift;
            way.Add((r.At(s) + shift * Smooth(w), r.Z(s)));
            last = s;
        }
        for (int k = r.SegmentAt(last) + 1; k < r.P.Length; k++)
        {
            if (r.S[k] - along > BanMost + BanAskBeyond) break;
            way.Add((r.P[k], r.Track.Points[k].Z));
        }
    }

    /// <summary>For the agent API (SojournWalk status): a route's drive along the road's lane, or null.</summary>
    public System.Text.Json.Nodes.JsonObject? RouteLaneStatus() => _convoy?.Route is { Lane: { } l } ? new()
    {
        ["ease"] = Math.Round(l.Ease, 3), ["why"] = l.Why, ["takes"] = l.Takes, ["on_metres"] = Math.Round(l.OnMetres, 1),
        ["shift"] = Math.Round(l.Shift.Length(), 2), ["across"] = float.IsNaN(l.Across) ? null : Math.Round(l.Across, 2), ["width"] = Math.Round(l.Width, 1),
    } : null;

    /// <summary>"keeping to the right of the road", for E while a route's drive is on the lane; null where it isn't.</summary>
    static string? LaneWords(RouteRun r) => r.Lane is { Ease: >= 0.5f } l
        ? $"keeping to the {(MathF.Abs(l.Keep) < 0.3f ? "middle" : l.Keep > 0 ? "right" : "left")} of the road" : null;
}
