using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LibreMetaverse;

namespace Sojourn.Access.Walk;

/// <summary>
/// A drive's track (docs/access-app.md > Walk mode > Recording a route > A drive): where a vehicle she drove went and how
/// fast, kept from the seat's moves while a route recorded (RouteRecorder), written as one `//drive` line and driven
/// again by walk mode (WalkMode.Replay.cs). The line, after a few words a person can hear and move past ("//drive 1.2
/// kilometres, about 2 minutes 30 seconds:"), is the points, each `X,Y,SPEED` in the metres of the region the step
/// before it ended in (as a route's `//go xyz` are, so past a border they run over 256 or below 0) and its speed there in
/// metres a second, with `,a` where it was in the air (a jump), `,wN` where it stood still N seconds on the way and `,zN`
/// where its height became N metres (since 2026-12-06, for a track that runs over itself; builds before pass over it). Points
/// are kept where they matter, not every couple of metres: the track's line strays no more than half a metre from where
/// it went and its speed no more than about 0.8 m/s from how fast, with a point at least every 30 m; the replay lays its
/// own every 2.5 m between them. Written by Claude Opus 5.5, 2026-12-04, for the blind tester's grid drive with jumps.
/// </summary>
public sealed class DriveTrack
{
    /// <summary>A point: where (the grid's metres), how fast it went there (m/s), whether it was in the air, how long
    /// it stood still there (seconds; 0: it didn't), and how high (null: a track kept without heights).</summary>
    public readonly record struct Point(double X, double Y, float V, bool Air = false, int Wait = 0, float? Z = null);

    /// <summary>The seat as the region placed it while recording: when, where (the grid's metres), in the air, how high.</summary>
    public readonly record struct Sample(long T, double X, double Y, bool Air, float Z);

    public readonly IReadOnlyList<Point> Points;
    /// <summary>How far along the track each point is, metres.</summary>
    public readonly float[] S;
    public float Length => S[^1];
    /// <summary>About how long the drive took as recorded, stops included, seconds.</summary>
    public readonly double Secs;

    const float Tolerance = 0.5f;       // the line strays no more than this from where it went, metres
    const float SpeedWeight = 0.6f;     // a metre a second counts as this many metres: about 0.8 m/s of speed within the tolerance
    const float HeightWeight = 0.25f;   // a metre of height counts as this many: heights within 2 m between points
    const float MostApart = 30f;        // a point at least this often
    public const double StillWithin = 1.5;   // a stop: within this of one place ...
    const long StillFor = 2000;         // ... for at least this long
    const int MostPoints = 3000;        // past that the speed counts for less, then the tolerance doubles (a notecard holds 64 KB)
    const float MostTolerance = 8f;     // ... up to this

    public DriveTrack(IReadOnlyList<Point> points)
    {
        Points = points;
        S = new float[points.Count];
        double secs = 0;
        for (int i = 1; i < points.Count; i++)
        {
            float d = (float)Dist(points[i - 1].X, points[i - 1].Y, points[i].X, points[i].Y);
            S[i] = S[i - 1] + d;
            secs += d / Math.Max(0.5, (points[i - 1].V + points[i].V) / 2.0) + points[i].Wait;
        }
        Secs = secs;
    }

    // --- the line ----------------------------------------------------------------------------------------------------

    /// <summary>The `//drive` line, its points in <paramref name="frame"/>'s metres.</summary>
    public string Line(ulong frame)
    {
        Utils.LongToUInts(frame, out var fx, out var fy);
        var sb = new StringBuilder("//drive ");
        sb.Append(LengthWords(Length)).Append(", about ").Append(RouteRecorder.WaitWords(Math.Max(1, (int)Math.Round(Secs)))).Append(':');
        int? z = null;
        foreach (var p in Points)
        {
            sb.Append(' ').Append(N(p.X - fx)).Append(',').Append(N(p.Y - fy)).Append(',').Append(N(p.V));
            if (p.Air) sb.Append(",a");
            if (p.Wait > 0) sb.Append(",w").Append(p.Wait.ToString(CultureInfo.InvariantCulture));
            if (p.Z is { } h && Math.Max(0, (int)MathF.Round(h)) is var whole && whole != z) sb.Append(",z").Append((z = whole).Value.ToString(CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    static readonly Regex PointWord = new(@"^(-?\d+(?:\.\d+)?),(-?\d+(?:\.\d+)?),(\d+(?:\.\d+)?)((?:,[a-z]\d*)*)$", RegexOptions.CultureInvariant);

    /// <summary>A `//drive` line's words after the command (the words before the points are for a person and passed over),
    /// in <paramref name="frame"/>'s metres; null with fewer than two points.</summary>
    public static DriveTrack? Parse(IEnumerable<string> words, ulong frame)
    {
        Utils.LongToUInts(frame, out var fx, out var fy);
        var points = new List<Point>();
        float? z = null;
        foreach (var w in words)
        {
            var m = PointWord.Match(w.Trim());
            if (!m.Success) continue;
            double x = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) + fx;
            double y = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) + fy;
            float v = float.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            bool air = false;
            int wait = 0;
            foreach (var flag in m.Groups[4].Value.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                if (flag == "a") air = true;
                else if (flag[0] == 'w' && int.TryParse(flag.AsSpan(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s)) wait = Math.Clamp(s, 0, RouteRecorder.MaxWait);
                else if (flag[0] == 'z' && int.TryParse(flag.AsSpan(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var h)) z = h;
            }
            points.Add(new Point(x, y, v, air, wait, z));
        }
        return points.Count >= 2 ? new DriveTrack(points) : null;
    }

    /// <summary>"640 metres", "1.2 kilometres".</summary>
    public static string LengthWords(double m) => m < 1000
        ? (m < 20 ? Bearings.Metres(m) : string.Create(CultureInfo.InvariantCulture, $"{Math.Round(m / 10) * 10:0} metres"))
        : string.Create(CultureInfo.InvariantCulture, $"{m / 1000:0.#} kilometres");

    static string N(double v) => Math.Round(v, 1).ToString("0.#", CultureInfo.InvariantCulture);

    // --- from the samples --------------------------------------------------------------------------------------------

    /// <summary>The track from the seat's samples (at least one each time its place changed, and one each 250 ms while it
    /// didn't): speeds over about a second round each, a stop of 2 s or more (within 1.5 m) one point with its wait (none
    /// at the start or the end: a drive begins and ends where it stood), the takeoff and landing of each jump, and the
    /// rest only where the line or the speed would stray. Null when it went under 5 m.</summary>
    public static DriveTrack? FromSamples(IReadOnlyList<Sample> raw)
    {
        int n = raw.Count;
        if (n < 2) return null;
        var s = new double[n];
        for (int i = 1; i < n; i++) s[i] = s[i - 1] + Dist(raw[i - 1].X, raw[i - 1].Y, raw[i].X, raw[i].Y);
        if (s[n - 1] < 5) return null;

        var v = new float[n];
        for (int i = 0, j = 0, k = 0; i < n; i++)
        {
            long t = raw[i].T;
            while (raw[j].T < t - 500) j++;
            if (k < i) k = i;
            while (k + 1 < n && raw[k + 1].T <= t + 500) k++;
            int a = j, b = k;
            if (b == a) (a, b) = (Math.Max(0, i - 1), Math.Min(n - 1, i + 1));
            long dt = raw[b].T - raw[a].T;
            v[i] = dt > 0 ? (float)((s[b] - s[a]) * 1000 / dt) : 0;
        }

        var wait = new int[n];
        var drop = new bool[n];
        for (int a = 0; a < n;)
        {
            int b = a;
            while (b + 1 < n && Dist(raw[a].X, raw[a].Y, raw[b + 1].X, raw[b + 1].Y) < StillWithin) b++;
            if (b > a && raw[b].T - raw[a].T >= StillFor)
            {
                if (a > 0 && b < n - 1) wait[a] = (int)Math.Min(RouteRecorder.MaxWait, Math.Round((raw[b].T - raw[a].T) / 1000.0));
                v[a] = 0;
                for (int i = a + 1; i <= b; i++) drop[i] = true;
                a = b + 1;
            }
            else a++;
        }

        var forced = new bool[n];
        forced[0] = true;
        int last = n - 1;
        while (drop[last]) last--;
        forced[last] = true;
        for (int i = 1; i <= last; i++)
        {
            if (drop[i]) continue;
            if (wait[i] > 0) forced[i] = true;
            if (raw[i].Air != raw[i - 1].Air) { forced[i] = true; if (!drop[i - 1]) forced[i - 1] = true; }
        }
        var idx = Enumerable.Range(0, last + 1).Where(i => !drop[i]).ToList();
        if (idx.Count < 2) return null;   // (all one stop: it went nowhere, however far it jiggled)

        // over the budget, the pace is let go before the line (counted half as much each time, then not at all), and only
        // then the line: off the track is what costs her, and the takeoffs, landings and stops keep their speeds anyway
        for (int round = 0; ; round++)
        {
            float speedWeight = round < 3 ? SpeedWeight / (1 << round) : 0;
            float tol = round <= 3 ? Tolerance : Tolerance * (1 << (round - 3));
            var keep = Simplify(raw, v, idx, forced, tol, speedWeight);
            // a point at least every MostApart metres (keep is in idx's order, a part of it)
            var kept = new List<int>();
            int qk = 0;
            double next = 0;
            foreach (int i in idx)
            {
                if (qk < keep.Count && i == keep[qk]) { kept.Add(i); next = s[i] + MostApart; qk++; }
                else if (qk < keep.Count && s[i] >= next && s[keep[qk]] - s[i] >= 5) { kept.Add(i); next = s[i] + MostApart; }
            }
            if (kept.Count > MostPoints && tol < MostTolerance) continue;
            var points = kept.Select(i => new Point(raw[i].X, raw[i].Y, MathF.Round(v[i], 1), raw[i].Air, wait[i], raw[i].Z)).ToList();
            return new DriveTrack(points);
        }
    }

    /// <summary>Douglas-Peucker between each two forced points over the samples left (idx), in metres with speed counted
    /// as <paramref name="speedWeight"/> metres a metre a second and height by HeightWeight: the indices kept, in order.</summary>
    static List<int> Simplify(IReadOnlyList<Sample> raw, float[] v, List<int> idx, bool[] forced, float tol, float speedWeight)
    {
        (double X, double Y, double V, double Z) At(int i) => (raw[i].X, raw[i].Y, v[i] * speedWeight, raw[i].Z * HeightWeight);
        var keep = new bool[idx.Count];
        int start = 0;
        for (int q = 1; q < idx.Count; q++)
        {
            if (!forced[idx[q]] && q < idx.Count - 1) continue;
            keep[start] = keep[q] = true;
            var stack = new Stack<(int, int)>();
            stack.Push((start, q));
            while (stack.Count > 0)
            {
                var (lo, hi) = stack.Pop();
                if (hi - lo < 2) continue;
                int worst = -1;
                double most = tol;
                for (int m = lo + 1; m < hi; m++)
                {
                    double d = FromSegment(At(idx[m]), At(idx[lo]), At(idx[hi]));
                    if (d > most) { most = d; worst = m; }
                }
                if (worst < 0) continue;
                keep[worst] = true;
                stack.Push((lo, worst));
                stack.Push((worst, hi));
            }
            start = q;
        }
        var kept = new List<int>();
        for (int q = 0; q < idx.Count; q++) if (keep[q]) kept.Add(idx[q]);
        return kept;
    }

    static double FromSegment((double X, double Y, double V, double Z) p, (double X, double Y, double V, double Z) a, (double X, double Y, double V, double Z) b)
    {
        double abx = b.X - a.X, aby = b.Y - a.Y, abv = b.V - a.V, abz = b.Z - a.Z;
        double len2 = abx * abx + aby * aby + abv * abv + abz * abz;
        double t = len2 < 1e-9 ? 0 : Math.Clamp(((p.X - a.X) * abx + (p.Y - a.Y) * aby + (p.V - a.V) * abv + (p.Z - a.Z) * abz) / len2, 0, 1);
        double dx = p.X - (a.X + abx * t), dy = p.Y - (a.Y + aby * t), dv = p.V - (a.V + abv * t), dz = p.Z - (a.Z + abz * t);
        return Math.Sqrt(dx * dx + dy * dy + dv * dv + dz * dz);
    }

    static double Dist(double ax, double ay, double bx, double by) => Math.Sqrt((ax - bx) * (ax - bx) + (ay - by) * (ay - by));
}
