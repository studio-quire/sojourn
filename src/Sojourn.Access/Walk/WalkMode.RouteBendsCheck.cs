using System.Text.Json.Nodes;
using LibreMetaverse;
using Vector2 = System.Numerics.Vector2;

namespace Sojourn.Access.Walk;

/// <summary>
/// Checks of a route's drive round its track's bends and over borders (TrackBends.cs, WalkMode.SeatFrame.cs) without a grid
/// (`SojournAccess --route-bends-check`; exit code: the number failed): the pace the session's own RouteRun asks on made-up tracks
/// kept as the recorder keeps them, a made-up vehicle driven by it (Up under the pace asked, a Down press over it by 1.5 m/s, the
/// keys as they were for 1.5 s over a border), and the places a border's crossing said wrong. `--route-bends-check TRACK.json` (points
/// [x, y, pace], the grid's metres) says instead where a track's bends hold it under its recording, and what that costs in time.
/// What they can't show: how a real vehicle turns. Claude Opus 5.6, 2026-12-30.
/// </summary>
public sealed partial class WalkMode
{
    internal const string BendsCheckArg = "--route-bends-check";

    internal static int BendsCheck(string[] args)
    {
        if (args.Length > 1) return BendsOf(args[1]);
        int failed = 0;
        void Check(string what, bool ok, string detail)
        {
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}: {detail}");
            if (!ok) failed++;
        }
        var home = new Vector2(256 * 1000, 256 * 1000);

        // curves kept as the recorder keeps them: straight lines, half a metre from the curve at most
        foreach (var (radius, pace) in new[] { (100f, 13f), (60f, 11f), (12f, 4f) })
        {
            float step = 2 * MathF.Sqrt(2 * radius * 0.5f) / radius;
            var pts = new List<Vector2> { new(20, 60) };
            for (float a = 0; a <= MathF.PI / 2; a += step) pts.Add(new Vector2(60 + radius * MathF.Sin(a), 60 + radius * (1 - MathF.Cos(a))));
            pts.Add(new Vector2(60 + radius, 160 + radius));
            var r = BendRun(pts.Select(p => p + home), pace);
            float least = Enumerable.Range(10, (int)r.S[^1] - 60).Min(s => r.TargetAt(s, pace));
            Check($"a curve of {radius} m taken at {pace} m/s: not slowed", least > pace - 0.1f, Inv($"{least:0.0} m/s at the least"));
        }
        // a corner of 90 degrees recorded at 9 m/s, and at 2
        var corner = new[] { new Vector2(20, 100), new Vector2(120, 100), new Vector2(120, 200) }.Select(p => p + home).ToList();
        {
            var r = BendRun(corner, 9);
            float at = r.TargetAt(98, 4), before = r.TargetAt(40, 9), after = r.TargetAt(125, 4);
            Check("a corner of 90 degrees recorded at 9 m/s: slowed for, and only near it", at is > 2.5f and < 4.5f && before > 8.9f && after > 8.9f,
                Inv($"{before:0.0} m/s 60 m before, {at:0.0} at it, {after:0.0} 25 m past"));
            var slow = BendRun(corner, 2);
            Check("... recorded at 2 m/s: as recorded", MathF.Abs(slow.TargetAt(98, 2) - 2) < 0.05f, Inv($"{slow.TargetAt(98, 2):0.0} m/s"));
            var (off, _) = BendDrive(BendRun(corner, 9), 9);
            var (plain, _) = BendDrive(BendRun(corner, 9, bends: false), 9);
            Check("... driven", off < 2.5f && off < plain - 1, Inv($"{off:0.0} m off the track at most, {plain:0.0} at the recording's pace"));
        }
        // a border straight over, and with the track turning 45 degrees 2 m past it
        {
            var straight = BendRun(new[] { new Vector2(150, 100), new Vector2(380, 104) }.Select(p => p + home), 13);
            float least = Enumerable.Range(5, 150).Min(s => straight.TargetAt(s, 13));
            Check("a border straight over at 13 m/s: not slowed", least > 12.9f, Inv($"{least:0.0} m/s at the least"));
            var turn = new[] { new Vector2(150, 100), new Vector2(258, 100), new Vector2(338, 180) }.Select(p => p + home).ToList();
            var r = BendRun(turn, 9);
            float at = r.TargetAt(105, 5);
            var (off, over) = BendDrive(r, 9);
            var (plain, fast) = BendDrive(BendRun(turn, 9, bends: false), 9);
            Check("a turn of 45 degrees 2 m past a border: slower than the bend's own pace", at < r.Bends.Bend(108) && off < 4 && off < plain - 3,
                Inv($"{at:0.0} m/s asked at the border, {r.Bends.Bend(108):0.0} for the bend; over it at {over:0.0} m/s, {off:0.0} m off the track at most; at the recording's pace {fast:0.0} m/s and {plain:0.0} m"));
        }
        // a jump straight after a corner keeps its run-up
        {
            var pts = new[] { new Vector2(20, 100), new Vector2(120, 100), new Vector2(120, 118), new Vector2(120, 130), new Vector2(120, 200) }
                .Select((p, i) => new DriveTrack.Point(p.X + home.X, p.Y + home.Y, 9, i == 3)).ToList();
            var r = new RouteRun(new DriveTrack(pts));
            Check("a jump's run-up: as fast as recorded", r.TargetAt(102, 9) > 8.9f, Inv($"{r.TargetAt(102, 9):0.0} m/s 16 m before it"));
        }

        // the seat's place at a border said in the next region's metres: the blind tester's car of one day first
        ulong zeds = Utils.UIntsToLong(1012 * 256, 901 * 256), park = Utils.UIntsToLong(1013 * 256, 901 * 256), north = Utils.UIntsToLong(1012 * 256, 902 * 256);
        ulong[] near = [zeds, park, north];
        var last = Corner(zeds) + new Vector2(237, 158);
        void Frame(string what, Vector2 at, IEnumerable<ulong> with, Vector2? want)
        {
            var got = OtherFrame(last, at, zeds, with);
            Check(what, got == want, got is { } g ? Inv($"{at.X:0.0},{at.Y:0.0} read as {at.X + g.X:0.0},{at.Y + g.Y:0.0}") : Inv($"{at.X:0.0},{at.Y:0.0} as said"));
        }
        Frame("a place said in the next region's metres", new(1.0f, 149.6f), near, new Vector2(256, 0));
        Frame("a place 12 m on", new(249, 156), near, null);
        Frame("a place over the edge in its own region's metres", new(257, 150), near, null);
        Frame("a place across the region where no neighbour's metres put it near", new(100, 20), near, null);
        Frame("... and with no neighbour there", new(1.0f, 149.6f), [zeds, north], null);
        Console.WriteLine(failed == 0 ? "all passed" : $"{failed} failed");
        return failed;
    }

    static RouteRun BendRun(IEnumerable<Vector2> pts, float pace, bool bends = true) =>
        new(new DriveTrack(pts.Select(p => new DriveTrack.Point(p.X, p.Y, pace)).ToList())) { NoBends = !bends };

    /// <summary>A made-up vehicle driven along a track at the pace asked: how far off it at most, and how fast over the border (0:
    /// none). It gains 3 m/s² with Up held, loses 0.5 without and 4 to a Down press (one each half second), turns at 1.2 rad/s and
    /// 5 m/s² across at most.</summary>
    static (float Off, float Over) BendDrive(RouteRun r, float speed)
    {
        const float dt = 0.05f;
        var me = r.At(0);
        var d0 = r.At(3) - me;
        float yaw = MathF.Atan2(d0.Y, d0.X), along = 0, most = 0, over = 0, v = speed, held = 0, pressed = 1;
        bool up = true;
        for (float t = 0; t < 200 && along < r.S[^1] - 25; t += dt)
        {
            bool bends = !r.NoBends && r.Bends.BendsOver(along);
            if (held <= 0)
            {
                (along, float off) = r.Project(me, along - 8, along + 30);
                most = MathF.Max(most, off);
                float target = r.TargetAt(along, v);
                up = v < target + 0.3f;
                if ((pressed += dt) > 0.5f && v > target + 1.5f) (v, pressed) = (MathF.Max(1, v - 4), 0);
                var aim = r.At(along + MathF.Max(5, v)) - me;
                yaw += Math.Clamp(2 * Wrap(MathF.Atan2(aim.Y, aim.X) - yaw), -MathF.Min(1.2f, 5 / v), MathF.Min(1.2f, 5 / v)) * dt;
            }
            else { held -= dt; up &= !bends; }
            v = MathF.Max(0.5f, v + (up ? 3 : -0.5f) * dt);
            v = MathF.Min(v, speed + 1);
            var was = me;
            me += new Vector2(MathF.Cos(yaw), MathF.Sin(yaw)) * v * dt;
            if (over == 0 && MathF.Floor(was.X / 256) != MathF.Floor(me.X / 256)) (over, held) = (v, 1.5f);
        }
        return (most, over);
    }

    static int BendsOf(string path)
    {
        var pts = JsonNode.Parse(File.ReadAllText(path))!.AsArray().Select(p => new DriveTrack.Point(D(p![0]), D(p[1]), F(p[2]))).ToList();
        var r = new RouteRun(new DriveTrack(pts));
        var plain = new RouteRun(new DriveTrack(pts)) { NoBends = true };
        double lost = 0, whole = 0;
        int slowed = 0, from = -1;
        float least = 0, asked = 0;
        for (int s = 0; s < (int)r.S[^1]; s++)
        {
            float a = plain.TargetAt(s, plain.TargetAt(s, 8)), b = r.TargetAt(s, plain.TargetAt(s, 8));
            whole += 1 / a;
            bool under = b < a - 0.3f;
            if (under)
            {
                slowed++;
                lost += 1 / b - 1 / a;
                if (from < 0) (from, least, asked) = (s, b, a);
                if (b < least) (least, asked) = (b, a);
            }
            else if (from >= 0) { Console.WriteLine(Inv($"{from}-{s} m: down to {least:0.0} m/s where {asked:0.0} was asked{(Enumerable.Range(from, s - from + 12).Any(k => r.Bends.Border(k) < 20) ? ", a border by it" : "")}")); from = -1; }
        }
        Console.WriteLine(Inv($"slowed on {slowed} m of {r.S[^1]:0}, {lost:0} s more on {whole:0}"));
        return 0;
    }
}
