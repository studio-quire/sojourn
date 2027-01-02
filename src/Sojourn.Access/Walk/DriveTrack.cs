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
/// where its height became N metres (since then, for a track that runs over itself; builds before pass over it), and
/// `,f` on the first point of one that was flown (since then; WasFlown, and WalkMode.Flight.cs plays it). Points
/// are kept where they matter, not every couple of metres: the track's line strays no more than half a metre from where
/// it went and its speed no more than about 0.8 m/s from how fast, with a point at least every 30 m; the replay lays its
/// own every 2.5 m between them. Written by Claude Opus 5.5, for the blind tester's grid drive with jumps.
/// </summary>
public sealed class DriveTrack
{
    /// <summary>A point: where (the grid's metres), how fast it went there (m/s), whether it was in the air, how long
    /// it stood still there (seconds; 0: it didn't), and how high (null: a track kept without heights). Fly: the drive
    /// it's of was flown (all its points or none, so whatever is made of them stays so).</summary>
    public readonly record struct Point(double X, double Y, float V, bool Air = false, int Wait = 0, float? Z = null, bool Fly = false);

    /// <summary>The seat as the region placed it while recording: when, where (the grid's metres), in the air, how high;
    /// Held, driving after someone close ahead (a stop made then was waited behind them, and isn't kept as one); Clear, how
    /// far over the floor (null: not known).</summary>
    public readonly record struct Sample(long T, double X, double Y, bool Air, float Z, bool Held = false, float? Clear = null);

    public readonly IReadOnlyList<Point> Points;
    /// <summary>How far along the track each point is, metres.</summary>
    public readonly float[] S;
    public float Length => S[^1];
    /// <summary>About how long the drive took as recorded, stops included, seconds.</summary>
    public readonly double Secs;
    /// <summary>It was flown (WasFlown), not driven along a road or a track, however high.</summary>
    public bool Flown => Points[0].Fly;
    /// <summary>Stops left out as it was recorded: waited behind the one she was driving after (FromSamples).</summary>
    public int StopsLeftOut { get; init; }

    const float Tolerance = 0.5f;       // the line strays no more than this from where it went, metres
    const float SpeedWeight = 0.6f;     // a metre a second counts as this many metres: about 0.8 m/s of speed within the tolerance
    const float HeightWeight = 0.25f;   // a metre of height counts as this many: heights within 2 m between points
    const float FlownHeightWeight = 0.6f;   // ... flown, within 1 m: nothing but the track says how high to be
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
            if (p.Fly && z == null) sb.Append(",f");   // (on the first alone)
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
        bool fly = false;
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
                else if (flag == "f") fly = true;
                else if (flag[0] == 'w' && int.TryParse(flag.AsSpan(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s)) wait = Math.Clamp(s, 0, RouteRecorder.MaxWait);
                else if (flag[0] == 'z' && int.TryParse(flag.AsSpan(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var h)) z = h;
            }
            points.Add(new Point(x, y, v, air, wait, z, fly));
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
    /// rest only where the line or the speed would stray. Flown, going straight up or down isn't standing still, and the
    /// heights are kept closer. Null when it went under 5 m.</summary>
    public static DriveTrack? FromSamples(IReadOnlyList<Sample> raw)
    {
        int n = raw.Count;
        if (n < 2) return null;
        var s = new double[n];
        for (int i = 1; i < n; i++) s[i] = s[i - 1] + Dist(raw[i - 1].X, raw[i - 1].Y, raw[i].X, raw[i].Y);
        if (s[n - 1] < 5) return null;
        bool flown = WasFlown(raw);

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
        var theirs = new bool[n];   // a stop waited behind the one she drove after: kept as a point, no wait, lifted below
        for (int a = 0; a < n;)
        {
            int b = a;
            while (b + 1 < n && Dist(raw[a].X, raw[a].Y, raw[b + 1].X, raw[b + 1].Y) < StillWithin
                && !(flown && Math.Abs(raw[a].Z - raw[b + 1].Z) >= StillWithin)) b++;
            if (b > a && raw[b].T - raw[a].T >= StillFor)
            {
                int held = 0;
                for (int i = a; i <= b; i++) if (raw[i].Held) held++;
                if (a > 0 && b < n - 1)
                {
                    if (held * 2 > b - a + 1) theirs[a] = true;
                    else wait[a] = (int)Math.Min(RouteRecorder.MaxWait, Math.Round((raw[b].T - raw[a].T) / 1000.0));
                }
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
            if (wait[i] > 0 || theirs[i]) forced[i] = true;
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
            var keep = Simplify(raw, v, idx, forced, tol, speedWeight, flown ? FlownHeightWeight : HeightWeight);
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
            var points = kept.Select(i => new Point(raw[i].X, raw[i].Y, MathF.Round(v[i], 1), raw[i].Air, wait[i], raw[i].Z, flown)).ToList();
            var left = Enumerable.Range(0, kept.Count).Where(k => theirs[kept[k]]).ToList();
            return new DriveTrack(left.Count > 0 ? Lifted(points, left) : points) { StopsLeftOut = left.Count };
        }
    }

    // --- flown -------------------------------------------------------------------------------------------------------
    // A flight told from a drive along a raised track by the floor under it: the road or track it's on is a metre or two
    // under a vehicle's seat, however high it runs. A seat's usual height over the floor is its lowest on the ride (3 m at
    // most: a flight that never came down hasn't one), and FlownOver more than that is off the floor. A jump is that too,
    // so a flight is off it for FlownFor on end; and a floor the collision model hasn't got looks like nothing at all for
    // FloorWithin down, so that much alone only counts where it's most of the way.
    // A low flight is told by how it wavers. In the blind tester's logs of December, her bikes and her car were over 1.5 m
    // above their lowest at 0 to 2 in a hundred places while moving, 3,800 of them, and the carpet another person flew along
    // the road at 63 in a hundred, 2 to 5 m over it, but over FlownOver at only 11.

    /// <summary>Over the floor by this much more than the seat's usual: off it.</summary>
    public const float FlownOver = 4f;
    const float WaverOver = 1.5f, WaverShare = 0.4f;
    const long WaverFor = 3000;
    /// <summary>No floor nearer than this: as likely one the collision model hasn't got.</summary>
    public const float FloorWithin = 60f;
    const long FlownFor = 6000;

    static bool WasFlown(IReadOnlyList<Sample> raw)
    {
        var clears = raw.Where(x => x.Clear != null).Select(x => x.Clear!.Value).OrderBy(x => x).ToList();
        if (clears.Count < 20) return false;
        float usual = Math.Min(3f, clears[clears.Count / 20]), low = usual + FlownOver;
        double known = 0, off = 0, sure = 0, waver = 0;
        long? since = null, wavers = null;
        long longest = 0, longWaver = 0;
        for (int i = 1; i < raw.Count; i++)
        {
            if (raw[i].Clear is not { } clear) continue;
            double d = Dist(raw[i - 1].X, raw[i - 1].Y, raw[i].X, raw[i].Y);
            known += d;
            if (clear <= usual + WaverOver || clear > FloorWithin) wavers = null;
            else
            {
                waver += d;
                wavers ??= raw[i].T;
                longWaver = Math.Max(longWaver, raw[i].T - wavers.Value);
            }
            if (clear <= low) { since = null; continue; }
            off += d;
            if (clear <= FloorWithin) sure += d;
            since ??= raw[i].T;
            longest = Math.Max(longest, raw[i].T - since.Value);
        }
        return longest >= FlownFor && (sure >= known * 0.2 || off >= known * 0.6) || longWaver >= WaverFor && waver >= known * WaverShare;
    }

    /// <summary>The track as it's flown (WalkMode.Flight.cs): no jumps, which the recorder reads in a flight wherever its
    /// height over the floor changes, and as it was otherwise: what Played changes is for what drives on the ground. A
    /// point with no pace and no wait is a crossing's moment with no news, not a stop: the pace right beside it. (Kept, the
    /// blind tester's carpet crept 60 m at 1.5 m/s after one border.)</summary>
    public DriveTrack AsFlown() => new(Points.Select((p, i) => p with { Air = false, Fly = true, V = p.V >= 1.5f || p.Wait > 0 ? p.V : BesideV(i) }).ToList());

    float BesideV(int i)
    {
        float v = Points[i].V;
        for (int k = i - 1; k >= 0 && S[i] - S[k] < 1 && Points[k].Wait == 0; k--) v = MathF.Max(v, Points[k].V);
        for (int k = i + 1; k < Points.Count && S[k] - S[i] < 1 && Points[k].Wait == 0; k++) v = MathF.Max(v, Points[k].V);
        return v;
    }

    // --- stops taken out ---------------------------------------------------------------------------------------------
    // A stop made only because of the one she drove after (they stopped, so she did, behind them), or one she takes out of a
    // route she has (another person stopped often while leading her, so she could catch up): no wait there, and
    // the pace isn't left to dip to a crawl where it was. The slowing to it and the setting off from it are lifted to the
    // slower of the paces either side, but never faster round a bend than this track went round bends about as sharp
    // elsewhere (a quarter of those it took slower), so a stop at a turn still slows for the turn.

    const float DipReach = 200f;    // a stop's slowing and setting off looked for this far each side of it
    const float DipSlack = 0.3f;    // ... as far as the pace keeps rising going away from it, within this
    const float BendOver = 15f;     // a bend: how far the way turns over this far each side of a point
    const double BendFrom = 20 * Math.PI / 180;   // under this, no bend to slow for
    const float BendAlike = 0.8f;   // bends this sharp of it or sharper are its like
    const int BendSeen = 3;         // fewer bends alike than this elsewhere: kept as recorded there

    /// <summary>The track with no stops on the way (none at all: itself): the count taken out and their seconds of
    /// waiting.</summary>
    public (DriveTrack Track, int Stops, int Secs) WithoutStops()
    {
        var stops = Enumerable.Range(0, Points.Count).Where(i => Points[i].Wait > 0).ToList();
        if (stops.Count == 0) return (this, 0, 0);
        return (new DriveTrack(Lifted(Points, stops)), stops.Count, stops.Sum(i => Points[i].Wait));
    }

    /// <summary>The track up to <paramref name="s"/> along it, its end no wait; null with under 5 m of it.</summary>
    public DriveTrack? To(float s)
    {
        if (s < 5) return null;
        if (s >= S[^1] - 0.5f) return this;
        int i = 1;
        while (S[i] < s) i++;
        var (a, b) = (Points[i - 1], Points[i]);
        float t = Math.Clamp((s - S[i - 1]) / Math.Max(S[i] - S[i - 1], 0.01f), 0, 1);
        var at = b with { X = a.X + (b.X - a.X) * t, Y = a.Y + (b.Y - a.Y) * t, Z = a.Z is { } az && b.Z is { } bz ? az + (bz - az) * t : b.Z, Wait = 0 };
        return new DriveTrack([.. Points.Take(i), at]);
    }

    /// <summary>The track from <paramref name="s"/> along it on; null with under 5 m left.</summary>
    public DriveTrack? From(float s)
    {
        if (S[^1] - s < 5) return null;
        int i = 1;
        while (S[i] <= s) i++;
        var (a, b) = (Points[i - 1], Points[i]);
        float t = Math.Clamp((s - S[i - 1]) / Math.Max(S[i] - S[i - 1], 0.01f), 0, 1);
        var at = b with { X = a.X + (b.X - a.X) * t, Y = a.Y + (b.Y - a.Y) * t, Z = a.Z is { } az && b.Z is { } bz ? az + (bz - az) * t : b.Z, Wait = 0 };
        return new DriveTrack([at, .. Points.Skip(i)]);
    }

    /// <summary>A route's lines with the stops taken out of every `//drive` (each rewritten in its own frame, its words
    /// worked out again; every other line as it was): how many drives, stops and seconds of waiting went, and the drives'
    /// time without them.</summary>
    public static (List<string> Lines, int Drives, int Stops, int Secs, double DriveSecs) WithoutStops(IReadOnlyList<string> lines)
    {
        var o = new List<string>(lines.Count);
        int drives = 0, stops = 0, secs = 0;
        double driveSecs = 0;
        foreach (var line in lines)
        {
            var t = line.Trim();
            var words = t.StartsWith("//") ? t[2..].TrimStart('/').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) : [];
            if (words.Length == 0 || !words[0].TrimEnd(':').Equals("drive", StringComparison.OrdinalIgnoreCase) || Parse(words.Skip(1), 0) is not { } track)
            {
                o.Add(line);
                continue;
            }
            drives++;
            var (without, n, s) = track.WithoutStops();
            o.Add(n > 0 ? without.Line(0) : line);
            (stops, secs, driveSecs) = (stops + n, secs + s, driveSecs + without.Secs);
        }
        return (o, drives, stops, secs, driveSecs);
    }

    /// <summary>Consecutive `//drive` lines where the second begins where the first ends, within a metre, as one line, so a
    /// drive given as several drives on through where one meets the next instead of stopping there: the route recorder
    /// HUD's pages (tools/routehud, for a friend who can see to record one), each a drive a script's memory could send.
    /// The second is read in the region the first ends in, as a route reads the step after a drive, so its points are
    /// moved into the first's frame by that region's corner. Flown drives are left as they are.</summary>
    public static List<string> JoinMeeting(List<string> lines)
    {
        static string[]? DriveWords(string line)
        {
            var t = line.TrimStart();
            if (!t.StartsWith("//")) return null;
            var w = t[2..].TrimStart('/').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            return w.Length > 1 && w[0].TrimEnd(':').Equals("drive", StringComparison.OrdinalIgnoreCase) ? w : null;
        }
        var o = new List<string>(lines.Count);
        foreach (var line in lines)
        {
            if (o.Count > 0 && DriveWords(o[^1]) is { } a && DriveWords(line) is { } b
                && a.LastOrDefault(w => PointWord.IsMatch(w)) is { } aw && b.Skip(1).Where(w => PointWord.IsMatch(w)).ToList() is { Count: >= 2 } bp
                && !a.Any(w => PointWord.IsMatch(w) && w.Contains(",f")) && !bp[0].Contains(",f"))
            {
                var am = PointWord.Match(aw);
                var bm = PointWord.Match(bp[0]);
                double ax = double.Parse(am.Groups[1].Value, CultureInfo.InvariantCulture), ay = double.Parse(am.Groups[2].Value, CultureInfo.InvariantCulture);
                double sx = Math.Floor(ax / 256) * 256, sy = Math.Floor(ay / 256) * 256;
                double bx = double.Parse(bm.Groups[1].Value, CultureInfo.InvariantCulture) + sx, by = double.Parse(bm.Groups[2].Value, CultureInfo.InvariantCulture) + sy;
                if (Dist(ax, ay, bx, by) <= 1)
                {
                    var sb = new StringBuilder(o[^1].TrimEnd());
                    // (the second's height at its first point, where it differs from the first's there, carried onto its next
                    // point if that has none of its own)
                    static string? ZOf(string w) => PointWord.Match(w).Groups[4].Value.Split(',', StringSplitOptions.RemoveEmptyEntries).LastOrDefault(f => f[0] == 'z');
                    string? z = ZOf(bp[0]);
                    if (z == a.Where(w => PointWord.IsMatch(w)).Select(ZOf).LastOrDefault(f => f != null)) z = null;
                    foreach (var w in bp.Skip(1))
                    {
                        var m = PointWord.Match(w);
                        string flags = m.Groups[4].Value;
                        if (z != null && !flags.Contains(",z")) flags += "," + z;
                        z = null;
                        sb.Append(' ').Append(N(double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) + sx)).Append(',')
                          .Append(N(double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) + sy)).Append(',').Append(m.Groups[3].Value).Append(flags);
                    }
                    o[^1] = sb.ToString();
                    continue;
                }
            }
            o.Add(line);
        }
        return o;
    }

    /// <summary>The points with the stops at <paramref name="stops"/> (indices) taken out: no wait, and each one's dip
    /// lifted (above). A dip is found for every stop, the others' too (a wait, or standing still), so none of them counts
    /// as how fast the track takes a bend.</summary>
    static List<Point> Lifted(IReadOnlyList<Point> pts, IReadOnlyCollection<int> stops)
    {
        int n = pts.Count;
        var o = pts.ToList();
        if (n < 3) return o;
        var s = new float[n];
        for (int i = 1; i < n; i++) s[i] = s[i - 1] + (float)Dist(pts[i - 1].X, pts[i - 1].Y, pts[i].X, pts[i].Y);
        var v = pts.Select(p => p.V).ToArray();
        var lift = stops.ToHashSet();

        // each stop's dip: back from it as far as the pace keeps rising, and on from it the same; its pace, the slower side's
        // (a side that ran into the track's start or end isn't one: it set off or came to a stand there)
        var dips = new List<(int From, int To, float? Pace, bool Lift)>();
        var inDip = new bool[n];
        for (int k = 1; k < n - 1; k++)
        {
            bool here = lift.Contains(k);
            if (!here && pts[k].Wait == 0 && pts[k].V >= 0.5f) continue;
            int l = k, r = k;
            while (l > 0 && !pts[l - 1].Air && s[k] - s[l - 1] <= DipReach && v[l - 1] >= v[l] - DipSlack) l--;
            while (r < n - 1 && !pts[r + 1].Air && s[r + 1] - s[k] <= DipReach && v[r + 1] >= v[r] - DipSlack) r++;
            float? left = l > 0 ? v[l] : null, right = r < n - 1 ? v[r] : null;
            float? pace = left is { } a && right is { } b ? MathF.Min(a, b) : left ?? right;
            // (the points between its shoulders, and the stop itself whatever: a landing just before it ends the look back)
            int from = Math.Min(l + 1, k), to = Math.Max(r - 1, k);
            dips.Add((from, to, pace, here));
            for (int i = from; i <= to; i++) inDip[i] = true;
        }

        // how far the way turns about each point, and what the track went round bends at, away from any stop
        var bend = new double[n];
        for (int i = 0; i < n; i++)
        {
            var (ax, ay) = At(pts, s, s[i] - BendOver);
            var (cx, cy) = At(pts, s, s[i] + BendOver);
            double h1 = Math.Atan2(pts[i].Y - ay, pts[i].X - ax), h2 = Math.Atan2(cy - pts[i].Y, cx - pts[i].X);
            bool both = Dist(ax, ay, pts[i].X, pts[i].Y) > 1 && Dist(cx, cy, pts[i].X, pts[i].Y) > 1;
            bend[i] = both ? Math.Abs(Math.IEEERemainder(h2 - h1, 2 * Math.PI)) : 0;
        }
        var taken = Enumerable.Range(0, n).Where(i => !inDip[i] && !pts[i].Air && pts[i].Wait == 0 && v[i] >= 1.5f && bend[i] >= BendFrom * BendAlike)
            .Select(i => (Bend: bend[i], V: v[i])).ToList();
        float Cap(int i)
        {
            if (bend[i] < BendFrom) return float.MaxValue;
            var alike = taken.Where(t => t.Bend >= bend[i] * BendAlike).Select(t => t.V).OrderBy(x => x).ToList();
            return alike.Count >= BendSeen ? alike[alike.Count / 4] : 0;   // (0: as recorded)
        }

        foreach (var (from, to0, pace, here) in dips)
        {
            if (!here || pace is not { } p) continue;
            for (int i = from; i <= to0; i++)
            {
                float to = MathF.Round(MathF.Min(p, Cap(i)), 1);
                if (to > o[i].V) o[i] = o[i] with { V = to };
            }
        }
        foreach (int k in lift) if (k >= 0 && k < n) o[k] = o[k] with { Wait = 0 };
        return o;
    }

    /// <summary>Where along the points' line <paramref name="along"/> metres is (clamped to its ends).</summary>
    static (double X, double Y) At(IReadOnlyList<Point> pts, float[] s, float along)
    {
        if (along <= 0) return (pts[0].X, pts[0].Y);
        if (along >= s[^1]) return (pts[^1].X, pts[^1].Y);
        int lo = 0, hi = s.Length - 1;
        while (hi - lo > 1) { int mid = (lo + hi) / 2; if (s[mid] <= along) lo = mid; else hi = mid; }
        float len = s[hi] - s[lo];
        double t = len > 1e-3f ? (along - s[lo]) / len : 0;
        return (pts[lo].X + (pts[hi].X - pts[lo].X) * t, pts[lo].Y + (pts[hi].Y - pts[lo].Y) * t);
    }

    /// <summary>Douglas-Peucker between each two forced points over the samples left (idx), in metres with speed counted
    /// as <paramref name="speedWeight"/> metres a metre a second and height by <paramref name="heightWeight"/>: the indices kept, in order.</summary>
    static List<int> Simplify(IReadOnlyList<Sample> raw, float[] v, List<int> idx, bool[] forced, float tol, float speedWeight, float heightWeight)
    {
        (double X, double Y, double V, double Z) At(int i) => (raw[i].X, raw[i].Y, v[i] * speedWeight, raw[i].Z * heightWeight);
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
    static double Dist(Point a, Point b) => Dist(a.X, a.Y, b.X, b.Y);

    // --- as played -----------------------------------------------------------------------------------------------------

    const double TurnsBackCos = -0.5;   // the way on over 120 degrees from the way it came ...
    const float TurnsBackPace = 3f;     // ... at a stop or no faster than this: it went back
    const double Retrace = 3;           // the way back within this of the way it came, and on again within this of where it turned back
    const float BackAtMost = 60f, OnAgainWithin = 100f;
    /// <summary>A stop on a grade steeper than this (rise over run, either way) isn't made, ...</summary>
    public const double SlopeStop = 0.15;
    const float SlopeSpan = 10f, SlopeSpanLeast = 8f;   // ... the grade over this either side of it, on the ground, at least the least in all

    /// <summary>The track as a drive plays it (WalkMode.Replay.cs), with what was changed, for the log:
    /// - where it went back the way it came and then on again past where it turned back (by her replay's log, her bike
    ///   landed a jump on a ramp, stood 3 s, went about 13 m back down it and came up again), it goes straight on from
    ///   where it turned back: a replay never drives backward, so it would have turned round to drive down the ramp. Only a way
    ///   back that retraces the way it came (in plan) and a way on that comes back past where it turned: a three-point
    ///   turn or a tight hairpin is played as before, turned round forward;
    /// - a stop recorded on a slope steeper than SlopeStop (by the track's heights, whole metres, over about 10 m either
    ///   side) isn't made: a vehicle let go there rolls back (her bike, on that ramp, at 1.8 m/s with Up pressed, till
    ///   the drive let go), and one stopped on a steep climb can't always set off again. Its slowing to it and setting off from it are lifted, as a copy without its stops
    ///   lifts them (Lifted);
    /// - a hole it fell into and was lifted out of is driven past, straight over (Falls).</summary>
    public DriveTrack Played(out List<string> changes)
    {
        changes = new();
        var pts = Points.ToList();
        Falls(pts, changes);
        for (int i = 1; i + 1 < pts.Count; i++)
        {
            if (!TurnsBack(pts, i)) continue;
            var s = AlongOf(pts);
            int j = i + 1;
            while (j + 1 < pts.Count && s[j] - s[i] <= BackAtMost && !TurnsBack(pts, j)) j++;
            if (j + 1 >= pts.Count || s[j] - s[i] > BackAtMost || !Retraces(pts, s, i, j)) continue;
            // on again: the first place after it turned forward as far from there as where it turned back was
            double far = Dist(pts[i], pts[j]);
            int k = j + 1;
            while (k < pts.Count && s[k] - s[j] <= OnAgainWithin && Dist(pts[k], pts[j]) < far) k++;
            if (k >= pts.Count || s[k] - s[j] > OnAgainWithin) continue;
            var again = OnSegment(pts[k - 1], pts[k], pts[j], far);
            if (Dist(again, pts[i]) > Retrace || pts.Skip(i).Take(k - i + 1).Any(p => p.Air)) continue;
            double left = s[k] - s[i] - Dist(pts[k], pts[i]);
            pts.RemoveRange(i + 1, k - 1 - i);
            if (Dist(again, pts[i]) > 0.5) pts.Insert(i + 1, again);
            changes.Add(string.Create(CultureInfo.InvariantCulture, $"went back the way it came at {s[i]:0} m along, {s[j] - s[i]:0} m, then on again: {left:0} m left out"));
        }
        var at = AlongOf(pts);
        var sloped = new List<int>();
        var said = new List<string>();
        for (int i = 1; i + 1 < pts.Count; i++)
        {
            if (pts[i].Wait <= 0 || Grade(pts, at, i) is not { } g || Math.Abs(g) <= SlopeStop) continue;
            sloped.Add(i);
            said.Add(string.Create(CultureInfo.InvariantCulture, $"{pts[i].Wait} s at {at[i]:0} m along ({g * 100:0}%)"));
        }
        if (sloped.Count > 0)
        {
            pts = Lifted(pts, sloped);
            changes.Add($"{sloped.Count} {(sloped.Count == 1 ? "stop" : "stops")} on a slope not made: {string.Join(", ", said)}");
        }
        at = AlongOf(pts);
        var bordered = new List<int>();
        said.Clear();
        for (int i = 1; i + 1 < pts.Count; i++)
        {
            if (pts[i].Wait <= 0 || pts[i].Fly || FromBorder(pts[i].X, pts[i].Y) > BorderStop) continue;
            bordered.Add(i);
            said.Add(string.Create(CultureInfo.InvariantCulture, $"{pts[i].Wait} s at {at[i]:0} m along"));
        }
        if (bordered.Count > 0)
        {
            pts = Lifted(pts, bordered);
            changes.Add($"{bordered.Count} {(bordered.Count == 1 ? "stop" : "stops")} at a border not made (a crossing held up, most likely): {string.Join(", ", said)}");
        }
        if (BorderDips(pts) is { Count: > 0 } dips) changes.Add($"the pace's dip at {(dips.Count == 1 ? "a border" : dips.Count + " borders")} lifted: {string.Join(", ", dips)}");
        return changes.Count == 0 ? this : new DriveTrack(pts);
    }

    // --- at a border ---------------------------------------------------------------------------------------------------
    // A vehicle crossing into another region is often held on the line a second or several while the region hands it over,
    // and a recording keeps that as a stop (the blind tester's partner's, with the route recorder HUD: stops of
    // 8, 8 and 3 s within 6 m at the Cryphia-Region 27 border, and 6 of the 19 in his routes that day within 5 m of one). Played
    // as recorded, the drive brought her car to rest on the line, where it was held again, 22 to 38 s, and read as stuck.
    // So a stop within BorderStop of a border isn't made (as one on a slope isn't: Lifted), which also keeps the car from
    // resting within a few metres of one (a stop is waited from up to 6 m before its point, and overrun by a metre or two).
    // And the pace's dip there, the vehicle slowed as it was handed over (9.5-11.9, then 4.5, then 10-12.4 m/s within 30 m
    // at the Pak-Gangwon border, played as a Down to a standstill), is lifted within BorderDip of the border to the slower of
    // the paces BorderDipFrom either side of it. A region's edges are every 256 m of the grid, as on Second Life (an OpenSim
    // region larger than that has lines inside it treated as borders too: a stop there left out, a dip lifted).
    const double BorderStop = 8;
    const float BorderDip = 10f, BorderDipFrom = 15f, BorderDipBy = 1f;

    /// <summary>How far a place of the grid is from the nearest region edge (every 256 m), metres.</summary>
    internal static double FromBorder(double x, double y)
    {
        double fx = x - Math.Floor(x / 256) * 256, fy = y - Math.Floor(y / 256) * 256;
        return Math.Min(Math.Min(fx, 256 - fx), Math.Min(fy, 256 - fy));
    }

    /// <summary>The pace within BorderDip of each border the track crosses on the ground lifted to the slower of the paces
    /// BorderDipFrom before and after the crossing, where it's at least BorderDipBy under that (not at a stop or in the
    /// air): where along each was lifted, and to what.</summary>
    static List<string> BorderDips(List<Point> pts)
    {
        var said = new List<string>();
        if (pts.Count < 3 || pts[0].Fly) return said;
        var s = AlongOf(pts);
        float end = s[^1];
        float Pace(float along)
        {
            if (along <= 0) return pts[0].V;
            if (along >= end) return pts[^1].V;
            int i = Array.FindLastIndex(s, x => x <= along);
            if (i >= pts.Count - 1) return pts[^1].V;
            float len = s[i + 1] - s[i];
            return len > 1e-3f ? pts[i].V + (pts[i + 1].V - pts[i].V) * (along - s[i]) / len : pts[i].V;
        }
        for (int i = 0; i + 1 < pts.Count; i++)
        {
            var (a, b) = (pts[i], pts[i + 1]);
            if (Math.Floor(a.X / 256) == Math.Floor(b.X / 256) && Math.Floor(a.Y / 256) == Math.Floor(b.Y / 256)) continue;
            // where along the segment the line is met (the nearer, where it crosses both)
            double t = 1;
            foreach (var (p, q) in new[] { (a.X, b.X), (a.Y, b.Y) })
            {
                if (Math.Floor(p / 256) == Math.Floor(q / 256)) continue;
                double line = Math.Floor(Math.Max(p, q) / 256) * 256;
                t = Math.Min(t, Math.Abs(q - p) > 1e-6 ? (line - p) / (q - p) : 0);
            }
            float at = s[i] + (float)(Math.Clamp(t, 0, 1) * (s[i + 1] - s[i]));
            if (at - BorderDipFrom < 0 || at + BorderDipFrom > end) continue;   // (setting off or coming to a stand there)
            float floor = MathF.Round(MathF.Min(Pace(at - BorderDipFrom), Pace(at + BorderDipFrom)), 1);
            bool any = false;
            for (int k = 0; k < pts.Count; k++)
            {
                if (MathF.Abs(s[k] - at) > BorderDip || pts[k].Air || pts[k].Wait > 0 || pts[k].V > floor - BorderDipBy) continue;
                pts[k] = pts[k] with { V = floor };
                any = true;
            }
            if (any) said.Add(string.Create(CultureInfo.InvariantCulture, $"{at:0} m along, to {floor:0.#} m/s"));
        }
        return said;
    }

    const double FallWithin = 6;        // stuck: all within this of one place ...
    const double FallSecs = 20;         // ... for at least this long
    const float FallDeep = 1.8f;        // ... this far under the way both before and after it (heights are whole metres)
    const double FallAcross = 45;       // the way before and the way after no further apart than this
    const double FallGrade = 0.35;      // ... nor one steeper from the other

    /// <summary>Holes left out: the drive went off the road, sat stuck well under it, and was back up on it with nothing it could
    /// have driven up (moved by hand). Played as recorded it goes down into the same hole and there's no hand: the blind
    /// tester's motorbike, off the road at a corner of four regions, 3 m down for 75 s, stuck there again on replay.
    /// The road ran straight on over it, as it mostly will: what fell was the vehicle.</summary>
    static void Falls(List<Point> pts, List<string> changes)
    {
        for (int i = 1; i + 1 < pts.Count; i++)
        {
            if (pts[i].Wait <= 0 && pts[i].V > 1 || pts[i].Z is not { } low) continue;
            // the stay round here: from the first point near it to the last
            int a = i, b = i;
            while (a > 0 && Dist(pts[a - 1], pts[i]) <= FallWithin && Math.Abs((pts[a - 1].Z ?? low) - low) <= 1) a--;
            while (b < pts.Count - 1 && Dist(pts[b + 1], pts[i]) <= FallWithin && Math.Abs((pts[b + 1].Z ?? low) - low) <= 1) b++;
            double secs = pts[a].Wait;
            for (int k = a + 1; k <= b; k++) secs += pts[k].Wait + Dist(pts[k - 1], pts[k]) / Math.Max(0.5, (pts[k - 1].V + pts[k].V) / 2);
            if (secs < FallSecs) { i = b; continue; }
            // the way it came off, and the first of it again, on the ground
            int from = a - 1, to = b + 1;
            while (from > 0 && Dist(pts[from], pts[a]) < FallAcross && (pts[from].Air || !(pts[from].Z - low >= FallDeep))) from--;
            while (to < pts.Count - 1 && Dist(pts[to], pts[b]) < FallAcross && (pts[to].Air || !(pts[to].Z - low >= FallDeep))) to++;
            if (from < 0 || to >= pts.Count || pts[from].Air || pts[to].Air || !(pts[from].Z - low >= FallDeep) || !(pts[to].Z - low >= FallDeep)) { i = b; continue; }
            // back up by hand: from the hole's last to the way again steeper than anything's driven
            double up = Dist(pts[b], pts[to]), across = Dist(pts[from], pts[to]);
            bool lifted = Enumerable.Range(b, to - b).Any(k => pts[k + 1].Air || pts[k + 1].Z - pts[k].Z > 1.5 && (pts[k + 1].Z - pts[k].Z) / Math.Max(Dist(pts[k], pts[k + 1]), 0.1) > 2 * FallGrade);
            if (!lifted || across > FallAcross || Math.Abs((pts[to].Z - pts[from].Z)!.Value) > Math.Max(1, FallGrade * across)) { i = b; continue; }
            float at = AlongOf(pts)[a];
            // (the pace as before it slid: it had slowed as it went)
            float pace = Math.Max(3, Math.Min(10, pts.Take(from + 1).TakeLast(4).Max(p => p.V)));
            pts[from] = pts[from] with { V = Math.Max(pts[from].V, pace), Wait = 0 };
            pts[to] = pts[to] with { V = Math.Max(pts[to].V, pace) };
            pts.RemoveRange(from + 1, to - from - 1);
            changes.Add(string.Create(CultureInfo.InvariantCulture, $"fell off the way at {at:0} m along and was stuck {secs:0} s, {pts[from].Z - low:0} m down, till moved: driven straight past, {across:0} m ({up:0} m out of it)"));
            i = from + 1;
        }
    }

    static float[] AlongOf(List<Point> pts)
    {
        var s = new float[pts.Count];
        for (int i = 1; i < pts.Count; i++) s[i] = s[i - 1] + (float)Dist(pts[i - 1], pts[i]);
        return s;
    }

    /// <summary>The way on from point i turns back on the way it came there (the ways in and out each from a point a metre
    /// or more off), on the ground, at a stop or slowly.</summary>
    static bool TurnsBack(List<Point> pts, int i)
    {
        var p = pts[i];
        if (p.Air || p.Wait <= 0 && p.V > TurnsBackPace) return false;
        int a = i - 1, b = i + 1;
        while (a > 0 && Dist(pts[a], p) < 1) a--;
        while (b < pts.Count - 1 && Dist(pts[b], p) < 1) b++;
        double ix = p.X - pts[a].X, iy = p.Y - pts[a].Y, ox = pts[b].X - p.X, oy = pts[b].Y - p.Y;
        double li = Math.Sqrt(ix * ix + iy * iy), lo = Math.Sqrt(ox * ox + oy * oy);
        return li >= 1 && lo >= 1 && (ix * ox + iy * oy) / (li * lo) < TurnsBackCos;
    }

    /// <summary>The way from point i back to j (its points and the middles between) lies along the way it came to i, within
    /// Retrace in plan (the way it came over as far as the way back went and 10 m more: a jump's arc counts, as the way back
    /// from a landing passes under it).</summary>
    static bool Retraces(List<Point> pts, float[] s, int i, int j)
    {
        float from = s[i] - (s[j] - s[i]) - 10;
        int first = i;
        while (first > 0 && s[first - 1] >= from) first--;
        if (first > 0) first--;
        bool Near(double x, double y)
        {
            for (int m = first; m < i; m++)
                if (FromLine(x, y, pts[m], pts[m + 1]) <= Retrace) return true;
            return false;
        }
        for (int m = i + 1; m <= j; m++)
            if (!Near(pts[m].X, pts[m].Y) || !Near((pts[m - 1].X + pts[m].X) / 2, (pts[m - 1].Y + pts[m].Y) / 2)) return false;
        return true;
    }

    static double FromLine(double x, double y, Point a, Point b)
    {
        double abx = b.X - a.X, aby = b.Y - a.Y, len2 = abx * abx + aby * aby;
        double t = len2 < 1e-9 ? 0 : Math.Clamp(((x - a.X) * abx + (y - a.Y) * aby) / len2, 0, 1);
        return Dist(x, y, a.X + abx * t, a.Y + aby * t);
    }

    /// <summary>The place between a and b (b at least <paramref name="far"/> from c, a nearer) that's that far from c, with
    /// the pace and height there.</summary>
    static Point OnSegment(Point a, Point b, Point c, double far)
    {
        double lo = 0, hi = 1;
        for (int n = 0; n < 40; n++)
        {
            double mid = (lo + hi) / 2;
            if (Dist(a.X + (b.X - a.X) * mid, a.Y + (b.Y - a.Y) * mid, c.X, c.Y) < far) lo = mid; else hi = mid;
        }
        double t = hi;
        float? z = a.Z is { } za && b.Z is { } zb ? MathF.Round(za + (zb - za) * (float)t) : b.Z;
        return new Point(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.V + (b.V - a.V) * (float)t, false, 0, z, a.Fly);
    }

    /// <summary>The track's grade at point i (rise over run, below 0 going down) from its heights over SlopeSpan either
    /// side on the ground (not into a jump's arc); null without heights or with under SlopeSpanLeast of ground.</summary>
    static double? Grade(List<Point> pts, float[] s, int i)
    {
        if (pts[i].Z is null) return null;
        (double S, double Z)? End(int dir)
        {
            (double S, double Z)? end = null;
            for (int m = i; m + dir >= 0 && m + dir < pts.Count; m += dir)
            {
                var (p, q) = (pts[m], pts[m + dir]);
                if (q.Air || p.Z is not { } zp || q.Z is not { } zq) break;
                float d = Math.Abs(s[m + dir] - s[i]);
                if (d >= SlopeSpan)
                {
                    double t = (SlopeSpan - Math.Abs(s[m] - s[i])) / Math.Max(1e-3, Math.Abs(s[m + dir] - s[m]));
                    return (s[i] + dir * SlopeSpan, zp + (zq - zp) * t);
                }
                end = (s[m + dir], zq);
            }
            return end;
        }
        var back = End(-1) ?? (s[i], pts[i].Z!.Value);
        var on = End(+1) ?? (s[i], pts[i].Z!.Value);
        return on.S - back.S >= SlopeSpanLeast ? (on.Z - back.Z) / (on.S - back.S) : null;
    }
}
