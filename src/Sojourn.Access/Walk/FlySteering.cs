using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

namespace Sojourn.Access.Walk;

/// <summary>
/// How a vehicle turns under its turn keys, learned as it's flown (WalkMode.Flight.cs): how hard a held key spins it up,
/// how fast the spin dies away once let go, and how long after the key either shows. From those, how long it goes on
/// turning at the rate it has once the key's let go (RunsOn), which is what the steering lets go early by. The blind
/// tester's carpet takes over a second to reach its 50 degrees a second and goes on for most of one, 40 degrees past
/// where the key was let go (fitted to her flights of one day): steered as if it stopped at once, it swung
/// from side to side all the way. Written by Claude Opus 5.6.
/// </summary>
public sealed class FlyTurn
{
    const float Window = 0.28f, WindowMost = 0.6f, Every = 0.12f;   // the rates compared: over this long each, one after the other
    const float Fades = 0.985f, Enough = 0.3f;
    const float RunsOnGuess = 0.8f, RunsOnLeast = 0.2f, RunsOnMost = 1.4f;
    static readonly float[] Delays = [0.05f, 0.15f, 0.25f, 0.35f];

    readonly List<(long T, float Yaw)> _yaws = new();
    readonly List<(long T, int Turn)> _keys = new();
    readonly double[,] _sums = new double[Delays.Length, 6];   // for each delay: key², key·turned, turned², key·gained, turned·gained, gained²
    long _fitAt, _yawAt;
    Vector3 _pos;

    /// <summary>How long it goes on turning, as the rate it has times this many seconds.</summary>
    public float RunsOn { get; private set; } = RunsOnGuess;
    /// <summary>What a held key adds to its rate (radians a second, each second), what share of its rate it loses each
    /// second, and how long after a key either shows; 0 till learned.</summary>
    public float Gains { get; private set; }
    public float Loses { get; private set; }
    public float Delay { get; private set; }

    /// <summary>Each tick: where the region has it (a new place or facing is news of it), and the turn key held up to now
    /// (1 left, -1 right).</summary>
    public void Saw(long now, float yaw, Vector3 pos, int turn)
    {
        _keys.Add((now, turn));
        while (now - _keys[0].T > 3000) _keys.RemoveAt(0);
        bool news = _yaws.Count == 0 || yaw != _yaws[^1].Yaw || pos != _pos;
        if (!news && now - _yawAt < 250) return;
        if (_yaws.Count > 0 && now - _yawAt > 700) _yaws.Clear();   // (a crossing, or a held window)
        (_yawAt, _pos) = (now, pos);
        _yaws.Add((now, yaw));
        while (now - _yaws[0].T > 2000) _yaws.RemoveAt(0);
        Fit();
    }

    int Back(int from, float secs)
    {
        int i = from;
        while (i > 0 && _yaws[from].T - _yaws[i].T < secs * 1000) i--;
        return i;
    }

    /// <summary>How fast it's turning, by its last quarter of a second (radians a second, left over 0).</summary>
    public float Rate
    {
        get
        {
            if (_yaws.Count < 2) return 0;
            var (t1, y1) = _yaws[^1];
            var (t0, y0) = _yaws[Back(_yaws.Count - 1, 0.25f)];
            return t1 - t0 < 50 ? 0 : FlySteering.Wrap(y1 - y0) * 1000 / (t1 - t0);
        }
    }

    /// <summary>The rate now against the rate a moment before: what it gained is what the key added less what it lost, for
    /// each delay by least squares, the later flying counting for more; the delay that fits best is taken.</summary>
    void Fit()
    {
        int c = _yaws.Count - 1, b = Back(c, Window), a = Back(b, Window);
        float late = (_yaws[c].T - _yaws[b].T) / 1000f, early = (_yaws[b].T - _yaws[a].T) / 1000f;
        if (late is < 0.2f or > WindowMost || early is < 0.2f or > WindowMost || _yaws[c].T - _fitAt < Every * 1000) return;
        _fitAt = _yaws[c].T;
        float turnedEarly = FlySteering.Wrap(_yaws[b].Yaw - _yaws[a].Yaw), turnedLate = FlySteering.Wrap(_yaws[c].Yaw - _yaws[b].Yaw);
        float before = turnedEarly / early, after = turnedLate / late;
        if (MathF.Abs(before) + MathF.Abs(after) < 0.05f) return;
        double gained = after - before, turned = (turnedEarly + turnedLate) / 2;
        long t0 = (_yaws[a].T + _yaws[b].T) / 2, t1 = (_yaws[b].T + _yaws[c].T) / 2;
        double best = double.MaxValue;
        for (int d = 0; d < Delays.Length; d++)
        {
            double key = Held(t0 - (long)(Delays[d] * 1000), t1 - (long)(Delays[d] * 1000));
            Span<double> add = [key * key, -key * turned, turned * turned, key * gained, -turned * gained, gained * gained];
            for (int i = 0; i < 6; i++) _sums[d, i] = _sums[d, i] * Fades + add[i];
            // (a little weight on a middling vehicle, so a few looks don't make up an odd one)
            double kk = _sums[d, 0] + 1e-4, kt = _sums[d, 1], tt = _sums[d, 2] + 3e-3, kg = _sums[d, 3] + 2e-4, tg = _sums[d, 4] + 5e-3;
            double det = kk * tt - kt * kt;
            if (det <= 0) continue;
            double gains = (kg * tt - tg * kt) / det, loses = (kk * tg - kt * kg) / det;
            double miss = _sums[d, 5] - 2 * (gains * _sums[d, 3] + loses * _sums[d, 4])
                + gains * gains * _sums[d, 0] + 2 * gains * loses * _sums[d, 1] + loses * loses * _sums[d, 2];
            if (miss >= best || _sums[0, 2] < Enough) continue;
            best = miss;
            (Gains, Loses, Delay) = ((float)gains, (float)loses, Delays[d]);
        }
        if (best < double.MaxValue) RunsOn = Math.Clamp(1 / MathF.Max(Loses, 0.8f) + Delay, RunsOnLeast, RunsOnMost);
    }

    /// <summary>The seconds of turn key held between two times (left over 0).</summary>
    double Held(long from, long to)
    {
        double sum = 0;
        for (int i = 0; i < _keys.Count; i++)
        {
            // (each entry's key was the one held up to it)
            long t0 = Math.Max(from, i == 0 ? _keys[0].T : _keys[i - 1].T), t1 = Math.Min(to, _keys[i].T);
            if (t1 > t0) sum += _keys[i].Turn * (t1 - t0) / 1000.0;
        }
        return sum;
    }

    /// <summary>For the log.</summary>
    public override string ToString() => Gains == 0 ? "not known yet"
        : $"a key adds {Gains * 180 / MathF.PI:0} degrees a second each second, shown {Delay:0.00} s on, and it loses {Loses:0.0} of its rate a second: to {Gains / MathF.Max(Loses, 0.1f) * 180 / MathF.PI:0} at most, and on for {RunsOn:0.00} s let go";
}

/// <summary>A flown track as the steering goes along it: its line, and the pace it went, held down where it bends.</summary>
public sealed class FlyCourse
{
    // A bend's turn taken over BendHalf each side of a point; no faster round it than sideways pull BendPull (m/s²) and turning
    // BendTurn (radians a second) allow, BendLeast at least. Braked for at Braking from Reacts before
    const float BendHalf = 4f, BendPull = 2f, BendTurn = 0.35f, BendLeast = 2.5f, Braking = 2f, Reacts = 0.5f, Ahead = 3f, Look = 80f, Least = 1.5f;

    readonly Vector2[] _p;
    readonly float[] _s, _v;

    /// <param name="bends">Slower for its bends (not where the track's own paces have them already: a card's points).</param>
    public FlyCourse(Vector2[] p, float[] s, float[] v, bool bends)
    {
        (_p, _s, _v) = (p, s, (float[])v.Clone());
        if (!bends) return;
        for (int i = 0; i < p.Length; i++)
        {
            Vector2 into = p[i] - At(s[i] - BendHalf), on = At(s[i] + BendHalf) - p[i];
            if (into.Length() < 0.3f || on.Length() < 0.3f) continue;
            float bend = MathF.Abs(FlySteering.Wrap(MathF.Atan2(on.Y, on.X) - MathF.Atan2(into.Y, into.X))) / BendHalf;
            if (bend > 1e-3f) _v[i] = MathF.Min(_v[i], MathF.Max(BendLeast, MathF.Min(MathF.Sqrt(BendPull / bend), BendTurn / bend)));
        }
    }

    int Segment(float s)
    {
        int i = Array.BinarySearch(_s, s);
        return Math.Clamp(i >= 0 ? i : ~i - 1, 0, _s.Length - 2);
    }

    float Into(int i, float s) => _s[i + 1] - _s[i] is var len && len > 1e-3f ? Math.Clamp((s - _s[i]) / len, 0, 1) : 0;
    public Vector2 At(float s) { int i = Segment(s); return Vector2.Lerp(_p[i], _p[i + 1], Into(i, s)); }
    float V(float s) { int i = Segment(s); return _v[i] + (_v[i + 1] - _v[i]) * Into(i, s); }

    /// <summary>The nearest place on it between lo and hi along: how far along, and how far off.</summary>
    public (float Along, float Off) Near(Vector2 at, float lo, float hi)
    {
        float best = float.MaxValue, along = 0;
        for (int i = Segment(lo), last = Segment(hi); i <= last; i++)
        {
            var ab = _p[i + 1] - _p[i];
            float t = ab.LengthSquared() is var l2 && l2 < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(at - _p[i], ab) / l2, 0, 1);
            float d = Vector2.Distance(at, _p[i] + ab * t);
            if (d < best) (best, along) = (d, _s[i] + t * (_s[i + 1] - _s[i]));
        }
        return (along, best);
    }

    /// <summary>The pace for here, coming down in time for what's slower ahead and for the end.</summary>
    public float Pace(float s, float speed)
    {
        float v = MathF.Max(Least, MathF.Max(V(s), V(s + Ahead)));
        for (int i = Segment(s) + 1; i < _s.Length && _s[i] - s < Look; i++)
        {
            float there = i == _s.Length - 1 ? 0 : MathF.Max(Least, _v[i]);
            v = MathF.Min(v, MathF.Sqrt(there * there + 2 * Braking * MathF.Max(0, _s[i] - s - speed * Reacts)));
        }
        return v;
    }
}

/// <summary>
/// Steering something that's pushed the way it faces and slides on the way it was going: a carpet, a hoverboard, a
/// spaceship. The velocity wanted is along the track at the pace for there; it's faced along that and past it by the
/// difference from the velocity it has, so the push takes the slide off too, and a turn key is let go of as early as the
/// vehicle runs on (FlyTurn). Up while more push that way helps, Down where it's well over. Pure, so it can be flown on a
/// model offline (tools/routecheck). The numbers were chosen on sixteen models that fit the blind tester's carpet about
/// equally well and six unlike it. Written by Claude Opus 5.6.
/// </summary>
public static class FlySteering
{
    const float Foresees = 0.55f;                     // steered from where it'll be this many seconds on ...
    const float Reach = 1.7f, ReachLeast = 6f;         // ... at the track this many seconds ahead, metres at least
    const float Corrects = 1.2f, AsideMost = 1f, PaceKept = 0.85f;   // the difference in velocity faced into, this many times; radians aside at most
    const float Dead = 0.07f, Full = 0.35f;           // no key under this far off (radians), held all the time from this
    const long Cycle = 300;
    const float Behind = 2.6f;                        // about straight behind: the side it's turning to is kept
    const float AskewFrom = 0.4f, AskewOver = 2f, FacingCounts = 0.7f, WideFrom = 3f, WideOver = 30f, Creep = 1.2f;
    const float UpWithin = 0.3f, DownOver = 1.5f;     // pushed on till this little over the pace; Down from this far over

    public static float Wrap(float a) => MathF.Atan2(MathF.Sin(a), MathF.Cos(a));

    /// <summary>What to hold: the turn (1 left, -1 right, 0 neither), Up, and whether it's far enough over for a Down; and
    /// for the log what it aims at, the pace, the way it's to face, and how far off that it'll come to rest.</summary>
    public readonly record struct Keys(int Turn, bool Up, bool Down, Vector2 Aim, float Pace, float Face, float Off);

    /// <param name="at">Where it is, on the course's axes.</param>
    /// <param name="going">Its velocity.</param>
    /// <param name="faces">The way a push takes it (radians).</param>
    /// <param name="along">How far along the course it is.</param>
    /// <param name="pace">The most it may go for other reasons (0: to stand).</param>
    /// <param name="was">The turn held now.</param>
    public static Keys Steer(FlyCourse course, FlyTurn turn, Vector2 at, Vector2 going, float faces, float along, float pace, int was, long now)
    {
        float speed = going.Length();
        var soon = at + going * Foresees;
        var (on, off) = course.Near(soon, along - 8, along + 15 + speed);
        var aim = course.At(on + MathF.Max(ReachLeast, speed * Reach));
        var to = aim - soon;
        float way = to.LengthSquared() > 0.01f ? MathF.Atan2(to.Y, to.X) : faces;
        float round = Wrap(way - faces);

        // slower while it goes, or faces, another way, and off the track
        float most = MathF.Min(pace, course.Pace(on, speed));
        float askew = speed > 1.5f ? MathF.Max(MathF.Abs(Wrap(way - MathF.Atan2(going.Y, going.X))), MathF.Abs(round) * FacingCounts) : 0;
        float share = speed > 1.5f ? 1 - Math.Clamp((askew - AskewFrom) / AskewOver, 0, 0.75f) : MathF.Abs(round) < 0.9f ? 1 : 0.3f;
        float v = MathF.Max(most * share * Math.Clamp(1 - (off - WideFrom) / WideOver, 0.4f, 1), MathF.Min(most, Creep));

        // (slowing down isn't done by turning round: the velocity it's turned for is near enough as fast as it goes)
        var along1 = new Vector2(MathF.Cos(way), MathF.Sin(way));
        var wanted = along1 * MathF.Max(v, PaceKept * speed);
        var push = wanted + (wanted - going) * Corrects;
        float aside = push.LengthSquared() > 0.01f ? Math.Clamp(Wrap(MathF.Atan2(push.Y, push.X) - way), -AsideMost, AsideMost) : 0;
        float face = way + aside, left = Wrap(face - faces);
        float rest = left - turn.Rate * turn.RunsOn;
        if (MathF.Abs(left) > Behind && was != 0) rest = MathF.Abs(rest) * was;
        bool key = MathF.Abs(rest) > Dead && now % Cycle < Cycle * Math.Clamp(MathF.Abs(rest) / Full, 0.34f, 1f);

        float more = Vector2.Dot(along1 * v - going, new Vector2(MathF.Cos(faces), MathF.Sin(faces)));
        // (standing, it's pushed whichever way it faces: most turn only while they move)
        return new Keys(key ? MathF.Sign(rest) : 0, most > 0 && (more > -UpWithin || speed < 1), more < -DownOver, aim, v, Wrap(face), rest);
    }
}
