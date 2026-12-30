using System.Text.Json.Nodes;
using LibreMetaverse;
using Vector2 = System.Numerics.Vector2;

namespace Sojourn.Access.Walk;

/// <summary>
/// A route's drive along the road's lane (WalkMode.RouteLane.cs) run offline over a ride from her log
/// (`SojournAccess --route-lane SCENE OUT`, made and read by tools/routelane.py): a vehicle driven along the track she rode
/// (her places as the log has them, which she kept to within a few tenths of a metre), at her pace along it, steered toward
/// the drive's aim as the convoy steers (turning toward it, as fast as it turns at most), with the road as the session's model
/// read it each time it logged a reading: the middle it traced ahead and the width where she was (the log's `road: model`
/// lines; what stood on the road isn't in them, so nothing is in the way). The same LaneLay and LaneAim as the session's,
/// so a change to them can be judged over her real roads; with the lane off, the drive aims at the track as before, for a
/// before and after on the same footing. Each second: where the vehicle and she were across the road by the newest reading,
/// how far onto the lane it was and why not. What it can't know: how her horse or bike answers the keys (the vehicle here
/// turns at the rate given and goes at her pace), what the model would read from where the vehicle is rather than where she
/// was (a few metres across), and every second's model (the log has one in three).
/// Claude Opus 5.5.
/// </summary>
public sealed partial class WalkMode
{
    internal const string LaneReplayArg = "--route-lane";

    internal static int LaneReplay(string[] args)
    {
        if (args.Length < 3) { Console.Error.WriteLine("route lane replay: SojournAccess --route-lane SCENE.json OUT.jsonl"); return 2; }
        var scene = JsonNode.Parse(File.ReadAllText(args[1]))!.AsObject();
        var regions = new Dictionary<string, ulong>();
        foreach (var rg in scene["regions"]!.AsArray())
            regions[rg!["name"]!.GetValue<string>()] = Utils.UIntsToLong((uint)rg["gx"]!.GetValue<int>() * 256, (uint)rg["gy"]!.GetValue<int>() * 256);
        var pts = scene["track"]!.AsArray().Select(p => new DriveTrack.Point(D(p![0]), D(p[1]), F(p[2]))).ToList();
        var her = scene["her"]!.AsArray().Select(p => (T: D(p![0]), P: new Vector2(F(p[1]), F(p[2])))).ToList();
        bool on = scene["lane"]?.GetValue<bool>() ?? true;
        float keepBy = scene["keep"]?.GetValue<string>() switch { "middle" => 0, "left" => -1, _ => 1 };
        float turnMost = scene["turn"] is { } tr ? F(tr) : 1.2f;
        Func<float, float> keep = w => w >= RoadKeepFrom ? keepBy * w / 4 : 0;
        var models = scene["models"]!.AsArray().Select(m => (T: D(m!["t"]), Snap: Snapshot(m.AsObject(), regions))).Where(m => m.Snap != null).ToList();

        var r = new RouteRun(new DriveTrack(pts));
        var lane = r.Lane = new RouteLane();
        // her along the track at each of her places, for the vehicle's pace: it goes as far along in the time as she did
        var herAlong = new List<(double T, float S)>();
        float s0 = 0;
        foreach (var (t, p) in her) { s0 = r.Project(p, s0 - 8, s0 + 40).Along; herAlong.Add((t, s0)); }
        float HerAt(double t)
        {
            int i = herAlong.FindIndex(x => x.T >= t);
            if (i <= 0) return i == 0 ? herAlong[0].S : herAlong[^1].S;
            var (ta, sa) = herAlong[i - 1];
            var (tb, sb) = herAlong[i];
            return tb - ta < 1e-3 ? sb : sa + (float)((t - ta) / (tb - ta)) * (sb - sa);
        }
        Vector2 HerPlace(double t)
        {
            int i = her.FindIndex(x => x.T >= t);
            if (i <= 0) return i == 0 ? her[0].P : her[^1].P;
            var (ta, pa) = her[i - 1];
            var (tb, pb) = her[i];
            return tb - ta < 1e-3 ? pb : Vector2.Lerp(pa, pb, (float)((t - ta) / (tb - ta)));
        }

        using var output = new StreamWriter(args[2]);
        const double dt = 0.1;
        var me = her[0].P;
        var d0 = r.At(3) - r.At(0);
        float yaw = MathF.Atan2(d0.Y, d0.X), along = 0;
        int mi = -1;
        RoadSnapshot? snap = null;
        double lastOut = double.NegativeInfinity;
        for (double t = her[0].T; t <= her[^1].T; t += dt)
        {
            while (mi + 1 < models.Count && models[mi + 1].T <= t) snap = models[++mi].Snap;
            along = r.Project(me, along - 8, along + 30).Along;
            float hs = HerAt(t), pace = MathF.Max(0, (HerAt(t + 1) - HerAt(t - 1)) / 2);
            float v = Math.Clamp(pace + 0.5f * (hs - along), 0, 20);
            if (along >= r.S[^1] - RouteEndWithin) break;
            float reach = MathF.Max(5, v), s = along + reach;
            r.Target = pace;
            string? change = null;
            Vector2 aim;
            if (on)
            {
                if (snap != null && snap.At != lane.SnapAt && t * 1000 - snap.At < LaneFresh)
                {
                    lane.SnapAt = snap.At;
                    if (LaneLay(r, lane, snap, along, keep) is { } note) Write(output, t, "note", note);
                }
                aim = LaneAim(r, lane, along, s, LaneEaseFor(MathF.Max(v, pace)), null, out change);
            }
            else aim = r.At(s);
            if (change != null) Write(output, t, "change", change);
            float err = MathF.Atan2(aim.Y - me.Y, aim.X - me.X) - yaw;
            err = MathF.Atan2(MathF.Sin(err), MathF.Cos(err));
            yaw += Math.Clamp(2f * err, -turnMost, turnMost) * (float)dt;
            me += new Vector2(MathF.Cos(yaw), MathF.Sin(yaw)) * v * (float)dt;
            if (t - lastOut < 1) continue;
            lastOut = t;
            var o = new JsonObject
            {
                ["t"] = Math.Round(t, 1), ["along"] = Math.Round(along, 1), ["x"] = Math.Round(me.X, 2), ["y"] = Math.Round(me.Y, 2),
                ["ease"] = Math.Round(lane.Ease, 3), ["why"] = lane.Why, ["shift"] = Math.Round(lane.Shift.Length(), 2),
                ["off_track"] = Math.Round(r.Project(me, along - 8, along + 8).Off, 2),
            };
            if (snap != null && t * 1000 - snap.At < 3500 && Across(snap, me) is { } mine && Across(snap, HerPlace(t)) is { } hers)
                (o["across"], o["her_across"], o["width"], o["model_t"]) = (Math.Round(mine, 2), Math.Round(hers, 2), Math.Round(snap.Line[0].Left * 2, 1), snap.At / 1000.0);
            output.WriteLine(o.ToJsonString());
        }
        Write(output, her[^1].T, "summary", Inv($"on the road's lane for {lane.OnMetres:0} m of {along:0} driven, taken {lane.Takes} times"));
        return 0;
    }

    static void Write(StreamWriter o, double t, string kind, string text) => o.WriteLine(new JsonObject { ["t"] = Math.Round(t, 1), [kind] = text }.ToJsonString());

    static double D(JsonNode? n) => n!.GetValue<double>();
    static float F(JsonNode? n) => (float)n!.GetValue<double>();

    /// <summary>How far right of a reading's traced middle a place is (global metres), where it's beside the trace; else null.</summary>
    static float? Across(RoadSnapshot snap, Vector2 at)
    {
        Utils.LongToUInts(snap.Region, out var rx, out var ry);
        var p = at - new Vector2(rx, ry);
        float best = float.MaxValue, across = 0;
        var line = snap.Line;
        for (int i = 0; i + 1 < line.Count; i++)
        {
            var a = line[i].At;
            var ab = line[i + 1].At - a;
            float len2 = ab.LengthSquared();
            if (len2 < 1e-4f) continue;
            float u = Vector2.Dot(p - a, ab) / len2;
            if (i == 0 && u < -0.5f || i == line.Count - 2 && u > 1) continue;
            var foot = a + ab * Math.Clamp(u, 0, 1);
            float d = Vector2.Distance(p, foot);
            if (d >= best) continue;
            var dir = Vector2.Normalize(ab);
            (best, across) = (d, Vector2.Dot(p - foot, new Vector2(dir.Y, -dir.X)));
        }
        return best < 15 ? across : null;
    }

    /// <summary>A reading as her log wrote it, as a model: its middle traced ahead (every 4 m, in her region's frame), the width
    /// where she was for all of it, her place on it; nothing in the way, no junctions (the trace goes on through those with a way
    /// straight on, and stops at the others, as its line says).</summary>
    static RoadSnapshot? Snapshot(JsonObject m, Dictionary<string, ulong> regions)
    {
        if (!regions.TryGetValue(m["region"]!.GetValue<string>(), out var handle)) return null;
        var mid = m["middle"]!.AsArray().Select(p => new Vector2(F(p![0]), F(p[1]))).ToList();
        if (mid.Count < 2) return null;
        float width = m["width"] is { } w ? F(w) : 8f;
        var line = new List<RoadPoint>();
        for (int i = 0; i < mid.Count; i++)
        {
            var d = i + 1 < mid.Count ? mid[i + 1] - mid[i] : mid[i] - mid[i - 1];
            line.Add(new RoadPoint(mid[i], d.LengthSquared() > 1e-6f ? Vector2.Normalize(d) : Vector2.UnitX, width / 2, width / 2, 4 * i));
        }
        var car = new Vector2(F(m["x"]), F(m["y"]));
        float yaw = (90 - F(m["heading"])) * MathF.PI / 180;
        var heading = new Vector2(MathF.Cos(yaw), MathF.Sin(yaw));
        bool onRoad = m["on"]!.GetValue<bool>();
        var pos = onRoad ? new RoadPosition(true, m["off"] is { } of ? F(of) : 0, width, width / 2, width / 2, 0, null, null) : null;
        return new RoadSnapshot(handle, m["region"]!.GetValue<string>(), car + heading * RoadModel.Ahead - new Vector2(RoadModel.Side / 2),
            new byte[RoadModel.N * RoadModel.N], new byte[RoadModel.N * RoadModel.N], (long)(D(m["t"]) * 1000), car, heading, 0, F(m["speed"]),
            pos, line, [], [], 4 * (mid.Count - 1), m["ends"]?.GetValue<string>() ?? "", m["basis"]?.GetValue<string>() ?? "", 0, 0);
    }
}

/// <summary>
/// Checks of a route's drive along the road's lane on made-up roads (`SojournAccess --route-lane-check`; exit code: the number
/// failed): a vehicle driven along a track by the session's own LaneLay and LaneAim (WalkMode.RouteLane.cs), with a model each
/// second traced from where it is along the road it's on, as RoadModel traces (60 m ahead, every 2 m, the way nearer its
/// heading). A recording weaving 3 m either side of a 10 m road's middle at a horse's walk and at a motorbike's 13 m/s; a turn
/// at a junction the trace goes straight on through; a driveway off the road; a jump; a reading whose trace veers into a side
/// road. What they can't show: anything of a real vehicle or a real road. Claude Opus 5.5, 2026-12-29.
/// </summary>
public sealed partial class WalkMode
{
    internal const string LaneCheckArg = "--route-lane-check";

    internal static int LaneCheck()
    {
        int failed = 0;
        void Check(string what, bool ok, string detail)
        {
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}: {detail}");
            if (!ok) failed++;
        }
        Func<float, float> keep = w => w >= RoadKeepFrom ? w / 4 : 0;
        // the roads: a straight 10 m road east along y 0, and one south from it at x 150
        var main = new[] { new Vector2(-50, 0), new Vector2(450, 0) };
        var side = new[] { new Vector2(150, 0), new Vector2(150, -300) };
        static List<DriveTrack.Point> Track(IEnumerable<Vector2> pts, float v, Func<int, bool>? air = null)
        {
            var list = pts.Select((p, i) => new DriveTrack.Point(p.X, p.Y, v, air?.Invoke(i) ?? false)).ToList();
            list[0] = list[0] with { V = 0 };
            list[^1] = list[^1] with { V = 0 };
            return list;
        }
        IEnumerable<Vector2> Weave(float from, float to, float amp, float wave) =>
            Enumerable.Range(0, (int)((to - from) / 2) + 1).Select(i => new Vector2(from + 2 * i, -amp * MathF.Sin(2 * MathF.PI * 2 * i / wave)));

        // a weave along the straight road, at a walk and at 13 m/s
        foreach (var v in new[] { 1.5f, 13f })
        {
            var run = LaneDrive(Track(Weave(0, 400, 3, 120), v), [main], v, keep, null);
            var held = run.Where(x => x.Along > LaneEaseFor(v) + 2 * v && x.Along < 380).Select(x => MathF.Abs(-x.P.Y - 2.5f)).OrderBy(x => x).ToList();
            float turnMost = run.Zip(run.Skip(1)).Where(x => x.First.Along > 5).Max(x => MathF.Abs(Wrap(x.Second.Yaw - x.First.Yaw)) / 0.1f) * 180 / MathF.PI;
            Check($"a weave 3 m either side, at {v} m/s: kept to the lane, 2.5 m right of the middle", held.Count > 10 && held[(int)(held.Count * 0.9)] < 0.6,
                Inv($"off the lane a median {held[held.Count / 2]:0.00} m, nine in ten within {held[(int)(held.Count * 0.9)]:0.00}; turning {turnMost:0} degrees a second at most; on the lane {run[^1].OnMetres:0} m of 400, taken {run[^1].Takes} times"));
        }
        // a turn at a junction: the track turns south down the side road; the trace goes straight on
        foreach (var v in new[] { 1.5f, 13f })
        {
            var turn = Weave(0, 140, 2, 100).Concat(Enumerable.Range(1, 8).Select(i => new Vector2(140 + 10 * MathF.Sin(i * MathF.PI / 16), -10 + 10 * MathF.Cos(i * MathF.PI / 16))))
                .Concat(Enumerable.Range(1, 60).Select(i => new Vector2(150 + 1.5f * MathF.Sin(2 * MathF.PI * i / 30), -10 - 2 * i)));
            var run = LaneDrive(Track(turn, v), [main, side], v, keep, null);
            var without = LaneDrive(Track(turn, v), [main, side], v, keep, null, lane: false);
            float plain = without.Where(x => x.P.X > 139.5f && x.P.Y > -10).Select(x => x.Off).DefaultIfEmpty(99).Max();
            // (through the turn, a quarter circle from 140,0 to 150,-10: on the track; after it, easing onto the side road's lane)
            var arc = run.Where(x => x.P.X > 139.5f && x.P.Y > -10).ToList();
            float atTurn = arc.Select(x => x.Ease).DefaultIfEmpty(1).Max(), turnOff = arc.Select(x => x.Off).DefaultIfEmpty(99).Max();
            float after = run.Where(x => x.P.Y < -70).Select(x => x.Ease).DefaultIfEmpty(0).Max();
            float off = run.Max(x => x.Off);
            Check($"a turn at a junction at {v} m/s: back on the track for it, the lane again after", turnOff < plain + 0.3f && atTurn < 0.4f && after > 0.9f && off < 8,
                Inv($"through the turn {turnOff:0.0} m off the track at most ({plain:0.0} without the lane), onto the lane {atTurn:0.00} at most; {after:0.00} down the side road; {off:0.0} m off the track at most; taken {run[^1].Takes} times"));
        }
        // a driveway: off the road at 30 degrees from x 150, 30 m on
        {
            var way = Weave(0, 150, 2, 100).Concat(Enumerable.Range(1, 15).Select(i => new Vector2(150 + 2 * i * MathF.Cos(MathF.PI / 6), -2 * i * MathF.Sin(MathF.PI / 6) * 1.5f - 0.5f)));
            var pts = way.ToList();
            var run = LaneDrive(Track(pts, 4), [main], 4, keep, null);
            float atLeave = run.Where(x => x.P.X > 149 && x.P.X < 152).Select(x => x.Ease).DefaultIfEmpty(1).Max();
            float down = run.Where(x => x.P.X > 158).Select(x => x.Off).DefaultIfEmpty(99).Max();
            float end = Vector2.Distance(run[^1].P, pts[^1]);
            Check("a driveway off the road: back on the track where it leaves, down the driveway on it, to its end", atLeave < 0.1f && down < 1 && end < 4,
                Inv($"onto the lane {atLeave:0.00} where it leaves; {down:0.0} m off the track down the driveway at most; stopped {end:0.0} m from its end"));
        }
        // a jump at x 150 (in the air for 12 m): the track for its run-up and the jump
        {
            var pts = Weave(0, 300, 2, 100).ToList();
            var run = LaneDrive(Track(pts, 10, i => pts[i].X > 150 && pts[i].X <= 162), [main], 10, keep, null);
            float near = run.Where(x => x.P.X > 140 && x.P.X < 164).Select(x => x.Ease).DefaultIfEmpty(1).Max();
            float later = run.Where(x => x.P.X > 230 && x.P.X < 280).Select(x => x.Ease).DefaultIfEmpty(0).Min();
            Check("a jump: the track from 10 m before it to its landing, the lane again after", near < 0.05f && later > 0.95f, Inv($"onto the lane at most {near:0.00} there; {later:0.00} after"));
        }
        // one reading whose trace veers 40 degrees into a side road, 30 m ahead, where the track goes on straight
        {
            var run = LaneDrive(Track(Weave(0, 300, 2, 100), 4), [main], 4, keep, (along, line) =>
                along is > 100 and < 102 ? line.Select(p => p.At.X > p.At.X - 0 && p.Along > 30 ? p with { At = p.At + new Vector2(0, (p.Along - 30) * 0.84f) } : p).ToList() : line);
            float dip = run.Where(x => x.Along is > 100 and < 160).Select(x => x.Ease).DefaultIfEmpty(0).Min();
            Check("a reading whose trace veers off into a side road: the lane held", dip > 0.9f, Inv($"onto the lane at least {dip:0.00} after it"));
        }
        Console.WriteLine(failed == 0 ? "all passed" : $"{failed} failed");
        return failed;
    }

    sealed record LaneStep(double T, Vector2 P, float Yaw, float Along, float Ease, float Off, float OnMetres, int Takes);

    /// <summary>A made-up drive: a vehicle along the track at a pace, steered toward the drive's aim (turning at most 1.2 rad/s),
    /// a model a second traced from where it is along the nearest road running within 60 degrees of its heading (10 m wide);
    /// <paramref name="bend"/> changes a model's trace (made 'along' metres along), to give it a misreading.</summary>
    static List<LaneStep> LaneDrive(List<DriveTrack.Point> pts, Vector2[][] roads, float pace, Func<float, float> keep,
        Func<float, List<RoadPoint>, List<RoadPoint>>? bend, bool lane = true)
    {
        var r = new RouteRun(new DriveTrack(pts));
        var laid = r.Lane = new RouteLane();
        ulong handle = Utils.UIntsToLong(256 * 1000, 256 * 1000);
        var corner = new Vector2(256 * 1000);
        var me = r.P[0];
        var d0 = r.At(3) - r.At(0);
        float yaw = MathF.Atan2(d0.Y, d0.X), along = 0;
        var steps = new List<LaneStep>();
        r.Target = pace;
        for (double t = 0; t < r.S[^1] / pace + 60; t += 0.1)
        {
            along = r.Project(me, along - 8, along + 30).Along;
            if (along >= r.S[^1] - RouteEndWithin) break;
            if (Math.Abs(t % 1) < 0.05 || Math.Abs(t % 1) > 0.95)
            {
                var heading = new Vector2(MathF.Cos(yaw), MathF.Sin(yaw));
                var line = LaneTrace(roads, me, heading);
                if (line != null && bend != null) line = bend(along, line);
                if (line != null)
                {
                    var snap = new RoadSnapshot(handle, "", me - corner + heading * RoadModel.Ahead - new Vector2(RoadModel.Side / 2), new byte[RoadModel.N * RoadModel.N],
                        new byte[RoadModel.N * RoadModel.N], (long)(t * 1000), me - corner, heading, 0, pace, new RoadPosition(true, 0, 10, 5, 5, 0, null, null),
                        line.Select(p => p with { At = p.At - corner }).ToList(), [], [], 60, "the trace's reach", "", 0, 0);
                    laid.SnapAt = snap.At;
                    if (lane) LaneLay(r, laid, snap, along, keep);
                }
            }
            var aim = LaneAim(r, laid, along, along + MathF.Max(5, pace), LaneEaseFor(pace), !lane ? "off" : r.AirAt(along) ? "in the air" : null, out _);
            float err = Wrap(MathF.Atan2(aim.Y - me.Y, aim.X - me.X) - yaw);
            yaw += Math.Clamp(2f * err, -1.2f, 1.2f) * 0.1f;
            me += new Vector2(MathF.Cos(yaw), MathF.Sin(yaw)) * pace * 0.1f;
            steps.Add(new LaneStep(t, me, yaw, along, laid.Ease, r.Project(me, along - 8, along + 8).Off, laid.OnMetres, laid.Takes));
        }
        return steps;
    }

    /// <summary>The road's middle as a model would trace it from a place: along the nearest road whose way is within 60 degrees of the
    /// heading, from the place nearest her on it, 60 m on, every 2 m (global metres), 10 m wide; null with none within 10 m.</summary>
    static List<RoadPoint>? LaneTrace(Vector2[][] roads, Vector2 me, Vector2 heading)
    {
        (float D, Vector2[] Road, int Seg, float U, bool Back)? best = null;
        foreach (var road in roads)
            for (int i = 0; i + 1 < road.Length; i++)
            {
                var ab = road[i + 1] - road[i];
                float u = Math.Clamp(Vector2.Dot(me - road[i], ab) / ab.LengthSquared(), 0, 1);
                float d = Vector2.Distance(me, road[i] + ab * u);
                float dot = Vector2.Dot(Vector2.Normalize(ab), heading);
                if (d > 10 || MathF.Abs(dot) < 0.5f || best is { } b && b.D <= d) continue;
                best = (d, road, i, u, dot < 0);
            }
        if (best is not { } got) return null;
        var pts = got.Back ? got.Road.Reverse().ToArray() : got.Road;
        int seg = got.Back ? pts.Length - 2 - got.Seg : got.Seg;
        float u0 = got.Back ? 1 - got.U : got.U;
        var line = new List<RoadPoint>();
        var at = pts[seg] + (pts[seg + 1] - pts[seg]) * u0;
        for (float along = 0; along <= 60 && seg + 1 < pts.Length; along += 2)
        {
            var dir = Vector2.Normalize(pts[seg + 1] - pts[seg]);
            line.Add(new RoadPoint(at, dir, 5, 5, along));
            float left = 2;
            while (left > 0 && seg + 1 < pts.Length)
            {
                float to = Vector2.Distance(at, pts[seg + 1]);
                if (to > left) { at += Vector2.Normalize(pts[seg + 1] - at) * left; left = 0; }
                else { at = pts[seg + 1]; left -= to; seg++; }
            }
        }
        return line.Count >= 2 ? line : null;
    }
}
