using System.Globalization;
using Sojourn.Access.Walk;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

/// <summary>
/// A flying carpet to steer offline: pushed the way it faces, sliding on, turning up slowly and going on turning, its
/// news and its keys late, now and then a tick or several missed; flown by the app's own FlySteering. The models are
/// fitted to the blind tester's two flights (each two seconds between her logs' route: lines flown from what the log
/// says, by the steering that build had; one day), and some unlike hers. Written by Claude Opus 5.6.
/// </summary>
public sealed record Carpet(string Name, float Top, float Push, float Drag, float Down, float SlideUp, float SlideFree, float Turn, float SpinUp, float SpinDown, float Late)
{
    // Top the speed Up takes it to (m/s), Push, Drag, SlideUp, SlideFree, SpinUp, SpinDown time constants (s): gaining speed,
    // losing it with no key, losing its slide with Up and without, its turn's coming and going; Down m/s²; Turn radians a second
    public static readonly Carpet[] Hers =
    [
        new("hers 1", 14.8f, 1.63f, 0.49f, 17.5f, 1.93f, 0.45f, 0.87f, 1.40f, 0.76f, 0.10f),
        new("hers 2", 15.2f, 1.81f, 0.42f, 11.6f, 1.56f, 1.09f, 0.87f, 1.50f, 0.65f, 0.05f),
        new("hers 3", 18.8f, 2.57f, 0.64f, 11.1f, 1.61f, 1.18f, 0.86f, 1.36f, 0.54f, 0.11f),
        new("hers 4", 14.9f, 1.69f, 0.51f, 6.6f, 1.76f, 0.49f, 0.85f, 1.29f, 0.92f, 0.07f),
        new("hers 5", 14.3f, 1.58f, 0.51f, 6.0f, 2.24f, 0.51f, 0.87f, 1.25f, 0.74f, 0.05f),
    ];
    public static readonly Carpet[] Others =
    [
        new("late news", 15, 1.7f, 0.5f, 8, 2, 0.6f, 0.85f, 1.3f, 0.8f, 0.35f),
        new("a slow turner", 15, 1.7f, 0.5f, 8, 1.5f, 0.8f, 0.5f, 1.0f, 0.6f, 0.15f),
        new("nimble", 15, 1.5f, 1, 10, 1.5f, 1, 2, 0.15f, 0.15f, 0.2f),
        new("hardly slides", 10, 0.4f, 2, 12, 0.5f, 0.5f, 1.5f, 0.2f, 0.3f, 0.15f),
        new("ice", 15, 2, 2, 8, 5, 5, 1, 1, 0.7f, 0.15f),
    ];

    public readonly record struct Flown(float Median, float Most9, float Most, float Secs, bool Done, FlyTurn Turned, List<(float T, Vector2 P)> Path);

    /// <summary>Flown along the track from <paramref name="aside"/> metres off its start: how far off it, once within 3 m of
    /// it.</summary>
    public Flown Fly(DriveTrack drive, float aside = 0, int seed = 1, float news = 0.15f)
    {
        var rng = new Random(seed);
        var track = drive.AsFlown();
        var p = track.Points.Select(x => new Vector2((float)(x.X - track.Points[0].X), (float)(x.Y - track.Points[0].Y))).ToArray();
        var course = new FlyCourse(p, track.S, track.Points.Select(x => x.V).ToArray(), bends: true);
        var turn = new FlyTurn();
        const float H = 0.02f;
        var at = p[0] + new Vector2(aside, 0);
        var v = Vector2.Zero;
        float yaw = 0, rate = 0, along = 0, end = track.Length;
        int late = (int)MathF.Round(Late / H);
        var keys = new Queue<(int Turn, bool Up, bool Down)>(Enumerable.Repeat((0, false, false), late));
        var seen = (At: at, V: v, Yaw: yaw);
        long nextNews = 0, decide = 0, held = 0, pressUntil = 0, pressAt = -1000;
        int turning = 0;
        bool up = false, there = false;
        var offs = new List<float>();
        var path = new List<(float, Vector2)>();
        long t = 0;
        for (; t < 1_200_000 && along < end - 3; t += 20)
        {
            if (t >= nextNews) (seen, nextNews) = ((at, v, yaw), t + (long)(news * 1000 * (0.6 + 0.8 * rng.NextDouble())));
            if (t >= held && rng.NextDouble() < H / 25) held = t + 200 + rng.Next(500);   // (the window's thread held up)
            if (t >= held)
            {
                if (t % 60 == 0) turn.Saw(t, seen.Yaw, new Vector3(seen.At, 0), turning);
                if (t >= decide)
                {
                    decide = t + 100;
                    (along, _) = course.Near(seen.At, along - 8, along + 30);
                    var k = FlySteering.Steer(course, turn, seen.At, seen.V, seen.Yaw, along, 99, turning, t);
                    (turning, up) = (k.Turn, k.Up);
                    float ahead = Vector2.Dot(seen.V, new Vector2(MathF.Cos(seen.Yaw), MathF.Sin(seen.Yaw)));
                    if (k.Down && ahead > 2 && t - pressAt > 450) (pressAt, pressUntil) = (t, t + 100);
                    float off = course.Near(at, along - 10, along + 15).Off;
                    there |= off < 3;
                    if (there) offs.Add(off);
                    path.Add((t / 1000f, at));
                }
            }
            else if (held - t < 200) (turning, up) = (0, false);
            keys.Enqueue((turning, up, t < pressUntil));
            var (kt, ku, kd) = keys.Dequeue();
            var f = new Vector2(MathF.Cos(yaw), MathF.Sin(yaw));
            var side = new Vector2(-f.Y, f.X);
            float fwd = Vector2.Dot(v, f), slide = Vector2.Dot(v, side);
            fwd += (kd ? -Down : ku ? (Top - fwd) / Push : -fwd / Drag) * H;
            slide -= slide / (ku && !kd ? SlideUp : SlideFree) * H;
            rate += (kt != 0 ? (kt * Turn - rate) / SpinUp : -rate / SpinDown) * H;
            v = f * fwd + side * slide;
            yaw = FlySteering.Wrap(yaw + rate * H);
            at += v * H;
        }
        offs.Sort();
        if (offs.Count == 0) offs.Add(999);
        return new Flown(offs[offs.Count / 2], offs[(int)(offs.Count * 0.9)], offs[^1], t / 1000f, along >= end - 3, turn, path);
    }

    public static string Said(Flown f) => string.Create(CultureInfo.InvariantCulture, $"a median {f.Median:0.0} m off, nine in ten within {f.Most9:0.0}, {f.Most:0.0} at most, {f.Secs:0} s{(f.Done ? "" : ", NOT to its end")}; {f.Turned}");

    /// <summary>A flight's track with bends of 10 to 40 m radius either way and straights between, at 6 to 14 m/s.</summary>
    public static DriveTrack Winding()
    {
        var pts = new List<DriveTrack.Point>();
        double x = 1000, y = 1000, way = 0;
        void Add(double turn, double metres, float v)
        {
            for (double d = 0; d < metres; d += 2.5) { way += turn * 2.5; x += 2.5 * Math.Cos(way); y += 2.5 * Math.Sin(way); pts.Add(new(x, y, v)); }
        }
        foreach (var (radius, degrees, v) in new[] { (15, 90, 9f), (0, 20, 11), (10, -110, 8), (20, 120, 10), (0, 40, 14), (12, -90, 8), (12, 90, 8), (30, -100, 13), (0, 60, 14), (10, 160, 7), (40, -120, 14), (15, 60, 10), (15, -60, 10), (0, 50, 13) })
            if (radius == 0) Add(0, degrees, v); else Add(Math.Sign(degrees) / (double)radius, radius * Math.Abs(degrees) * Math.PI / 180, v);
        return new DriveTrack(pts);
    }
}
