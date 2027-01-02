using System.Text.Json.Nodes;
using Vector2 = System.Numerics.Vector2;

namespace Sojourn.Access.Walk;

/// <summary>
/// Checks of a route's drive and its pace (WalkMode.RoutePace.cs) and the stop's "Down speeds it up" (WalkMode.Stop.cs) without a
/// grid (`SojournAccess --route-pace-check`; exit code: the number failed): where Up is let go early on made-up hills, a made-up car
/// driven down one by the drive's Up and Down, the off-pace measure on made-up speeds, the gear a line says, and the stop's test on
/// the numbers of the blind tester's route end of one day. `--route-pace-check TRACK.json` (points [x, y, pace, height] or
/// [x, y, pace, height, wait], the grid's metres) drives the made-up car along it forwards and backwards, with and without letting
/// go early, and says its Downs a kilometre by the slope. What they can't show: how a real vehicle gains going down, or coasts.
/// Claude Opus 5.5.
/// </summary>
public sealed partial class WalkMode
{
    internal const string PaceCheckArg = "--route-pace-check";

    internal static int PaceCheck(string[] args)
    {
        if (args.Length > 1) return PaceOf(args[1]);
        int failed = 0;
        void Check(string what, bool ok, string detail)
        {
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}: {detail}");
            if (!ok) failed++;
        }

        // --- going down: a hill 40 m to 60 m over 200 m (10%), at 12 m/s, and the same played backwards --------------------
        var up = Hill(0.10f, 12);
        var down = Backwards(up);
        float EarlyAt(RouteRun r, float s, float v) => RouteEarly(r, TrackFalls(r, s, v), r.TargetAt(s, v));
        float most = Enumerable.Range(0, 390).Max(s => EarlyAt(up, s, 12));
        Check("a climb: Up not let go early", most == 0, Inv($"{most:0.00} m/s at most"));
        float mid = EarlyAt(down, 200, 12), before = EarlyAt(down, 60, 12), crest = EarlyAt(down, 95, 12), after = EarlyAt(down, 340, 12);
        Check("the climb played backwards: let go early going down, by what 10% adds in 1.5 s over 3%", MathF.Abs(mid - 9.8f * 0.07f * 1.5f) < 0.05f,
            Inv($"{mid:0.00} m/s halfway down"));
        Check("... from just before the top, not on the flat before it or after", before == 0 && crest > 0 && after == 0,
            Inv($"{before:0.00} 40 m before the top, {crest:0.00} 5 m before it, {after:0.00} 40 m past the foot"));
        var gentle = Backwards(Hill(0.02f, 12));
        float hair = Enumerable.Range(0, 390).Max(s => EarlyAt(gentle, s, 12));
        Check("a 2% slope, its heights in whole metres: a hair at most", hair < 0.1f, Inv($"{hair:0.00} m/s at most"));
        var flat = new RouteRun(new DriveTrack(Enumerable.Range(0, 41).Select(i => new DriveTrack.Point(256000 + i * 10, 256050, 12)).ToList()));
        Check("a track kept without heights: as the recording", Enumerable.Range(0, 390).All(s => EarlyAt(flat, s, 12) == 0), "");
        var jump = Backwards(Hill(0.10f, 12, jumpAt: 200));
        Check("a jump's arc on the way down: not from the track's heights there", EarlyAt(jump, 190, 12) == 0 && EarlyAt(jump, 150, 12) > 0,
            Inv($"{EarlyAt(jump, 190, 12):0.00} m/s 10 m before it, {EarlyAt(jump, 150, 12):0.00} 50 m before"));
        var steep = Backwards(Hill(0.30f, 9));
        float st = EarlyAt(steep, 200, 9);
        Check("30% down at 9 m/s: a third of the pace at most", MathF.Abs(st - 3) < 0.01f, Inv($"{st:0.00} m/s"));

        // --- a made-up car down the hill, by the drive's Up and Down -------------------------------------------------------
        foreach (var (name, car) in new[] { ("rolls freely", Car.Rolling), ("rolls half as freely", Car.Rolling with { Roll = 0.5f }) })
        {
            var plain = Drive(Backwards(Hill(0.10f, 12, length: 800)), car, early: false);
            var early = Drive(Backwards(Hill(0.10f, 12, length: 800)), car, early: true);
            var climb = Drive(Hill(0.10f, 12, length: 800), car, early: false);
            var climbEarly = Drive(Hill(0.10f, 12, length: 800), car, early: true);
            Check($"a car that {name}, down 10% for 600 m: fewer Downs, about as fast",
                early.Downs[0] < plain.Downs[0] && early.Secs < plain.Secs * 1.05f,
                Inv($"{early.PerKm(0):0} Downs a km going down, {plain.PerKm(0):0} as before; {early.Secs:0} s against {plain.Secs:0}; up it {climb.PerKm(2):0}"));
            Check($"... up it: as before", climbEarly.Downs.SequenceEqual(climb.Downs) && climbEarly.Secs == climb.Secs, Inv($"{climbEarly.Secs:0} s, {climb.Secs:0}"));
        }

        // --- off the pace ----------------------------------------------------------------------------------------------------
        int? Verdict(Func<int, (float Fwd, float Target, bool Up)> at, int secs, out int when, int downEvery = 0)
        {
            var p = new OffPace();
            for (int i = 0; i <= secs * 10; i++)
            {
                var (f, t, u) = at(i);
                if (downEvery > 0 && i % downEvery == 0) p.Down(1000 + i * 100L);
                p.Add(1000 + i * 100L, f, t, u);
                if (p.Verdict() is { Sign: not 0 } v) { when = i / 10; return v.Sign; }
            }
            when = secs;
            return null;
        }
        var bus = Verdict(_ => (6.4f, 10.9f, true), 60, out int busAt);
        Check("the bus in second, 6.4 m/s where 10.9 is asked: under, said 20 s on", bus == -1 && busAt == 20, $"{bus} at {busAt} s");
        var fourth = Verdict(i => (13.8f + 4 * MathF.Sin(i * 0.7f), 7.8f, i % 5 == 0), 60, out int fourthAt, downEvery: 10);
        Check("her car in fourth, 13.8 m/s where 7.8 is asked, braking: over, 20 s on", fourth == 1 && fourthAt == 20, $"{fourth} at {fourthAt} s");
        // (her cars in second: speeds swinging 4 to 14 m/s round the pace, a Down every few seconds, 0.86 to 0.95 of it)
        var matched = Verdict(i => (9.2f + 4.5f * MathF.Sin(i * 0.3f), 10.6f, MathF.Sin(i * 0.3f) < 0.2f), 120, out _);
        Check("her car in second, swinging round the pace: nothing", matched == null, $"{matched}");
        var spell = Verdict(i => i < 150 ? (6f, 11f, true) : (10.5f, 11f, i % 2 == 0), 120, out _);
        Check("15 s slow, then at the pace: nothing", spell == null, $"{spell}");
        var held = Verdict(i => (6f, 11f, i % 2 == 0), 60, out _);
        Check("slow with Up let go half the time (held back by something): nothing", held == null, $"{held}");
        // (her car in second at 363-578 m of her third drive: 7 m/s where 11.4 was asked, Up held, a Down of 9-13 m/s every 2 s)
        var braked = Verdict(i => (7f, 11.4f, i % 20 != 0), 60, out _, downEvery: 20);
        Check("slow from the drive's own hard Downs, Up held between: nothing", braked == null, $"{braked}");

        // --- at a border (DriveTrack.Played) --------------------------------------------------------------------------------
        // along x at 10 m/s from 256100 over the border at 256256 (Cryphia into Region 27's, mirrored): stops of 8 s 0.5 m before
        // it and 3 s 2 m past it, as the crossing held the recording's car; one of 5 s 40 m before it, the driver's own
        {
            var pts = new List<DriveTrack.Point>();
            for (float x = 256100; x <= 256400; x += 10)
            {
                float v = x is 256210 ? 0 : x is 256200 or 256220 ? 5 : 10;
                pts.Add(new DriveTrack.Point(x, 256050, v, false, x is 256210 ? 5 : 0));
                if (x == 256250) { pts.Add(new DriveTrack.Point(256254, 256050, 3)); pts.Add(new DriveTrack.Point(256255.5, 256050, 0, false, 8)); pts.Add(new DriveTrack.Point(256258, 256050, 0, false, 3)); }
            }
            var played = new DriveTrack(pts).Played(out var changes);
            var at = played.Points.Where(p => p.X is > 256240 and < 256275).ToList();
            var own = played.Points.Single(p => p.X == 256210);
            Check("stops at a border: not made, their dip lifted; the driver's own 40 m before it kept",
                at.All(p => p.Wait == 0 && p.V >= 9.5f) && own.Wait == 5 && own.V == 0,
                Inv($"{string.Join(" ", at.Select(p => $"{p.X - 256000:0.#}:{p.V:0.#}{(p.Wait > 0 ? $"w{p.Wait}" : "")}"))}; {string.Join("; ", changes)}"));
            // the pace dipping from 11 to 4.5 just past a border and back to 12 (Pak into Gangwon, 2027-01-01), and a dip in the
            // middle of a region left as it is
            var dips = new List<DriveTrack.Point>();
            for (float x = 256180; x <= 256400; x += 6)
                dips.Add(new DriveTrack.Point(x, 256050, x is > 256255 and < 256266 ? 4.5f : x is > 256330 and < 256345 ? 4f : x < 256256 ? 11 : 12));
            var dipped = new DriveTrack(dips).Played(out var dipChanges);
            float past = dipped.Points.Where(p => p.X is > 256255 and < 256266).Min(p => p.V), inside = dipped.Points.Where(p => p.X is > 256330 and < 256345).Min(p => p.V);
            Check("the pace's dip just past a border: lifted to the slower side's; one inside a region: as recorded", past == 11 && inside == 4,
                Inv($"{past:0.#} m/s past the border, {inside:0.#} inside; {string.Join("; ", dipChanges)}"));
        }

        // --- the gear a line says --------------------------------------------------------------------------------------------
        var gears = new (string Line, int? Gear)[] { ("Gear 2", 2), ("Gear -1", -1), ("GEAR: 3", 3), ("Shifted to gear 4", 4), ("Gears grind", null), ("Engine on", null), ("Throttle 40%", null) };
        Check("the gear a line says", gears.All(g => GearIn(g.Line) == g.Gear), string.Join(", ", gears.Select(g => $"{g.Line}: {GearIn(g.Line)?.ToString() ?? "none"}")));

        // --- the stop's "Down speeds it up" ----------------------------------------------------------------------------------
        // her car at a route's end: the drive's Down a second before took the word from 11.3 to 3.9 and the moves
        // lagged it (8.1 over half a second); the stop's press then at 3.0 by the word, its moves 6.0; half a second on the word
        // 4.0, the moves 4.5, still slowing; stopped a second later
        Check("a route's end just after the drive's own Down: not sped up", !SpeedsItUp(3.0f, 6.0f, -8f, 0.5f, 4.0f, 4.5f)
            && SpeedsItUp(3.0f, null, -8f, 0.5f, 4.0f, 4.5f), "each against its own at the press; against the word there, as it was");
        Check("backing, Down reverse thrust, faster by both: sped up", SpeedsItUp(2.0f, 1.8f, 0f, 0.5f, 3.5f, 3.0f), "");
        Check("a train opened, gaining on after a tap as it was before: not", !SpeedsItUp(5.0f, 5.0f, 1.5f, 0.6f, 5.8f, 5.9f), "");

        Console.WriteLine(failed == 0 ? "all passed" : $"{failed} failed");
        return failed;
    }

    /// <summary>Flat 100 m at 40 m up, a climb of <paramref name="grade"/> for 200 m, then flat to <paramref name="length"/>, at
    /// <paramref name="pace"/>, points every 10 m along x; a jump's arc of 10 m at <paramref name="jumpAt"/>, if given.</summary>
    static RouteRun Hill(float grade, float pace, float length = 400, float? jumpAt = null)
    {
        var pts = new List<DriveTrack.Point>();
        for (float s = 0; s <= length; s += 10)
        {
            float z = 40 + grade * Math.Clamp(s - 100, 0, 200);
            bool air = jumpAt is { } j && s > length - j - 5 && s < length - j + 5;   // (where it is once played backwards)
            pts.Add(new DriveTrack.Point(256000 + s, 256050, pace, air, 0, MathF.Round(z)));
        }
        return new RouteRun(new DriveTrack(pts)) { NoBends = true };
    }

    /// <summary>A run's track played backwards as RouteReverse plays a drive: its points the other way, each with its own pace and wait.</summary>
    static RouteRun Backwards(RouteRun r) => new(new DriveTrack(r.Track.Points.Reverse().ToList())) { NoBends = r.NoBends };

    /// <summary>A made-up car (her second-gear cars as her log shows them): its motor toward Top with a Timescale, going on
    /// MotorAfter once Up's let go, the slope's pull Roll of gravity's, a little friction, and a Down press taking Kick off over
    /// 0.3 s from 0.1 s after it.</summary>
    readonly record struct Car(float Top, float Timescale, float MotorAfter, float Roll, float Friction, float Kick)
    {
        public static readonly Car Rolling = new(16, 2.8f, 0.3f, 1f, 0.03f, 7f);
    }

    /// <summary>A made-up drive's Downs by the slope where they were pressed (going down 3% or more, on the flat, climbing 3% or
    /// more), the metres of each, its time, and how far it got (an hour at most).</summary>
    sealed record Driven(int[] Downs, float[] Metres, float Secs, float Along)
    {
        public float PerKm(int i) => Metres[i] < 1 ? 0 : Downs[i] * 1000 / Metres[i];
    }

    /// <summary>The made-up car driven along a run's track, one dimension (no steering, no borders), by the drive's Up and Down
    /// as WalkMode.Convoy.cs has them: its speed seen 0.15 s late, as its moves over half a second and the region's word; Up
    /// while under the pace asked by 0.3 (by RouteEarly less, with <paramref name="early"/>); Down over it by 1.5, a quarter
    /// second apart, once the last one's effect is in, and only while what one takes off leaves 0.8 m/s; its stops waited.</summary>
    static Driven Drive(RouteRun r, Car car, bool early)
    {
        const float dt = 0.01f, lag = 0.15f;
        var seen = new Queue<(float T, float S, float V)>();
        var downs = new int[3];
        var metres = new float[3];
        float t = 0, s = 0, v = 0, upUntil = -1, pressAt = -9, kickAt = -9, waitUntil = 0;
        float next = 0;
        bool up = false;
        var kicks = new List<float>();
        (float T, float S, float V) last = (0, 0, 0), older = (0, 0, 0);
        int Slope(float at) => r.Z(MathF.Max(0, at - 10)) is { } a && r.Z(MathF.Min(r.S[^1], at + 10)) is { } b && (b - a) / 20 is var g
            ? g < -RouteDownFrom ? 0 : g > RouteDownFrom ? 2 : 1 : 1;
        while (s < r.S[^1] - RouteEndWithin && t < 3600)
        {
            seen.Enqueue((t, s, v));
            while (seen.Count > 1 && seen.Peek().T < t - lag - 0.5f) older = seen.Dequeue();
            foreach (var x in seen) { if (x.T > t - lag) break; last = x; }
            if (t >= next)
            {
                next = t + 0.1f;
                float said = last.V, fwd = last.T - older.T > 0.3f ? (last.S - older.S) / (last.T - older.T) : said, low = MathF.Min(fwd, said);
                int w = r.PendingWait(s, RouteWaitWithin);
                if (w >= 0 && waitUntil == 0 && (fwd < 0.5f || s > r.S[w] + 8)) waitUntil = t + r.Track.Points[w].Wait;
                if (w >= 0 && waitUntil > 0 && t >= waitUntil) (r.Waited, waitUntil) = (w, 0);
                bool waiting = waitUntil > 0 || w >= 0 && s >= r.S[w] - 1.5f;
                float target = waiting ? 0 : r.TargetAt(s, fwd);
                float lead = early && !waiting ? RouteEarly(r, TrackFalls(r, s, fwd), target) : 0;
                up = !waiting && fwd < target + 0.3f - lead;
                if (t - kickAt >= 0.45f) kickAt = -9;
                if (low > ConvoyBrakeFloor && fwd > target + 1.5f && t - pressAt >= (MathF.Abs(low) > 6 ? 0.25f : 0.35f) && kickAt < 0 && low - car.Kick >= Margin)
                {
                    (pressAt, kickAt) = (t, t);
                    kicks.Add(t + 0.1f);
                    downs[Slope(s)]++;
                }
            }
            if (up) upUntil = t + 0.1f + car.MotorAfter;
            float motor = t < upUntil ? (car.Top - v) / car.Timescale : 0;
            float grade = r.Z(MathF.Min(r.S[^1], s + 1)) is { } za && r.Z(s) is { } zb ? za - zb : 0;
            float a = motor - Gravity * grade * car.Roll - car.Friction * v;
            foreach (var k in kicks) if (t >= k && t < k + 0.3f) a -= car.Kick / 0.3f;
            v = MathF.Max(0, v + a * dt);
            float was = s;
            s += v * dt;
            metres[Slope(s)] += s - was;
            t += dt;
        }
        return new Driven(downs, metres, t, s);
    }

    static int PaceOf(string path)
    {
        var pts = JsonNode.Parse(File.ReadAllText(path))!.AsArray().Select(p => new DriveTrack.Point(D(p![0]), D(p[1]), F(p[2]), false,
            p.AsArray().Count > 4 ? (int)F(p[4]) : 0, F(p[3]))).ToList();
        var fwd = new RouteRun(new DriveTrack(pts)) { NoBends = true };
        foreach (var (way, run) in new[] { ("forwards", fwd), ("backwards", Backwards(fwd)) })
        {
            var lets = Enumerable.Range(0, (int)run.S[^1]).Select(s => RouteEarly(run, TrackFalls(run, s, run.TargetAt(s, 10)), run.TargetAt(s, 10))).ToList();
            Console.WriteLine(Inv($"{way}: Up let go early on {lets.Count(x => x > 0)} m of {run.S[^1]:0}, by {(lets.Any(x => x > 0) ? lets.Where(x => x > 0).Average() : 0):0.0} m/s on average, {lets.Max():0.0} at most"));
            foreach (var (name, car) in new[] { ("a car that rolls freely", Car.Rolling), ("one that rolls half as freely", Car.Rolling with { Roll = 0.5f }) })
            {
                string Said(Driven d) => Inv($"{d.Secs:0} s{(d.Along < run.S[^1] - RouteEndWithin ? $" (stuck at {d.Along:0} m)" : "")}, Downs a km going down {d.PerKm(0):0} ({d.Metres[0]:0} m), on the flat {d.PerKm(1):0}, climbing {d.PerKm(2):0} ({d.Metres[2]:0} m)");
                Console.WriteLine($"  {name}: as before {Said(Drive(Fresh(run), car, early: false))}");
                Console.WriteLine($"  {name}: let go early {Said(Drive(Fresh(run), car, early: true))}");
            }
        }
        return 0;

        static RouteRun Fresh(RouteRun r) => new(r.Track) { NoBends = r.NoBends };
    }
}
