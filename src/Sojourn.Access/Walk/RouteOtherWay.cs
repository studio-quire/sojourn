using System.Globalization;
using LibreMetaverse;
using By = Sojourn.Access.Walk.RouteReverse.By;
using Do = Sojourn.Access.Walk.RouteReverse.Do;

namespace Sojourn.Access.Walk;

/// <summary>
/// A route gone the other way than it was recorded (docs/access-app.md > Walk mode > Recording a route > On foot, or
/// riding): one ridden or driven, walked; one walked, ridden. The blind tester's and another person's ask, after
/// 4.5 km of road recorded on a horse and tries at turning its drive into walks by hand.
/// - Walked: each `//drive` becomes `//go xyz` lines along its track, in the frames the player reads them in, and what was
///   done to the vehicle goes (touching it or its rezzer, sitting on it, waiting for it, standing up from it).
/// - Ridden: the walks' points, and any drive's, as waypoints in the grid's metres for a vehicle to be driven to (WalkMode.Leg.cs),
///   its notes said where they stand; up to the first thing that needs her on foot.
/// Places by RouteReverse.Parse, which follows the lines' frames as the player does. Claude Opus 5.6.
/// </summary>
public static class RouteOtherWay
{
    // Walked: a point where the straight line would stray more than Stray from the track, or Climb from its height, and at
    // least one each MostApart. The track itself strays half a metre from where it went (DriveTrack), and a road's a few wide
    const double Stray = 0.8, Climb = 1.2, MostApart = 60;
    // Walked: how much lower a walker's middle is than a rider's, which is what a drive's track has (on the blind tester's
    // motorbike, as she walked its sky track, the points were 0.5 to 2 m over her: one day). Short of the most, as a
    // point a little under her is reached and one too far over her isn't
    const float SeatOver = 1f;
    // Ridden: a vehicle cuts corners a walk doesn't, so fewer points; how near one counts, and the least between two
    const double RideStray = 1.0;
    const float RideWithin = 5f;
    const double RideApart = 6;

    /// <summary>The route's lines for someone on foot, or why there are none (words for the person, a sentence); how far its
    /// drives go, and whether they've a jump.</summary>
    public sealed record OnFoot(List<string>? Lines, string? Why, double Metres = 0, int Jumps = 0);

    /// <summary>Points for a vehicle in the grid's metres, how far they go, and the step from which it needs her on foot
    /// (null: none does).</summary>
    public sealed record Riding(List<Waypoint> Points, double Metres, int? OnFootFrom);

    static string Verb(string line) => Commands.IsCommand(line) ? line.TrimStart()[2..].TrimStart('/').TrimStart().Split((char[]?)null, 2)[0].ToLowerInvariant().TrimEnd(':') : "";
    static string N(double v) => Math.Round(v, 1).ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>The route has a drive in it.</summary>
    public static bool Drives(IReadOnlyList<string> lines) => lines.Any(l => Verb(l) == "drive");

    public static OnFoot Walked(IReadOnlyList<string> lines)
    {
        var places = RouteReverse.Parse(lines, lenient: true).Places;
        var lineOf = new List<int> { -1 };
        for (int i = 0; i < lines.Count; i++) if (Commands.IsCommand(lines[i])) lineOf.Add(i);
        var walks = new Dictionary<int, List<string>>();   // a drive's line: the walks instead
        var gone = new HashSet<int>();
        double metres = 0;
        int jumps = 0;
        for (int k = 1; k < places.Count; k++)
        {
            if (places[k] is not { By: By.Drive, Track: { } track } p) continue;
            if (track.Flown) return new(null, $"Step {p.Step} was flown, so there's no walking it.");
            track = track.Played(out _);   // (as it's driven: not into a hole it fell in)
            metres += track.Length;
            jumps += track.Points.Where((q, i) => q.Air && (i == 0 || !track.Points[i - 1].Air)).Count();
            var o = walks[lineOf[p.Step]] = new();
            var from = places[k - 1];
            double fx = RouteReverse.Region(from.X), fy = RouteReverse.Region(from.Y);
            float? told = null;
            // (where the vehicle was in the air, over a jump, its height is none a walk can reach: written without one, nor
            // kept for it. The blind tester's walk of a motorbike's sky track paused at jump after jump, 2 or 3 m under the
            // point with nothing there to stand on)
            var ground = track.Points.Select(q => q.Air ? q with { Z = null } : q).ToList();
            foreach (var q in Thinned(ground, Stray, Climb, MostApart))
            {
                bool level = q.Z is { } z && (told is not { } was || Math.Abs(z - was) > 1);
                o.Add($"//go xyz {N(q.X - fx)},{N(q.Y - fy)}" + (level ? $",{N(q.Z!.Value - SeatOver)}" : ""));
                if (level) told = q.Z;
                (fx, fy) = (RouteReverse.Region(q.X), RouteReverse.Region(q.Y));
            }
            // what was done to the vehicle: before the drive, back to the last move; after it, up to standing up
            for (int i = lineOf[p.Step] - 1; i >= 0 && Verb(lines[i]) is "" or "touch" or "pause" or "sit" or "stand" or "unsit"; i--)
                if (Commands.IsCommand(lines[i])) gone.Add(i);
            var after = new List<int>();
            for (int i = lineOf[p.Step] + 1; i < lines.Count; i++)
            {
                var v = Verb(lines[i]);
                if (v is not ("" or "touch" or "pause" or "stand" or "unsit")) break;
                if (v != "") after.Add(i);
                if (v is "stand" or "unsit") { gone.UnionWith(after); break; }
            }
        }
        if (walks.Count == 0) return new(null, "It has no drive in it: it's a route on foot already.");
        var made = new List<string>();
        for (int i = 0; i < lines.Count; i++)
            if (walks.TryGetValue(i, out var w)) made.AddRange(w);
            else if (!gone.Contains(i)) made.Add(lines[i]);
        return new(made, null, metres, jumps);
    }

    /// <summary>The route's points for a vehicle, its first region's corner at (<paramref name="cornerX"/>, <paramref name="cornerY"/>).</summary>
    public static Riding Ridden(IReadOnlyList<string> lines, double cornerX, double cornerY)
    {
        var places = RouteReverse.Parse(lines, cornerX, cornerY, lenient: true).Places;
        var raw = new List<(DriveTrack.Point P, int Step, string There)>();
        int? onFoot = null;
        string Notes(RouteReverse.Place p) => string.Join(" ", p.Things.Where(t => t.Kind == Do.Note && !RouteLoops.Starts.IsMatch(t.Line)).Select(t => RouteLoops.Words(t.Line)));
        // (what's done to a vehicle before its own drive is the vehicle's, and standing up from it after)
        bool OnFootAt(int k)
        {
            if (k + 1 < places.Count && places[k + 1].By == By.Drive) return false;
            var things = places[k].Things;
            int off = places[k].By == By.Drive ? things.FindIndex(t => t.Kind == Do.Stand) : -1;
            return things.Skip(off + 1).Any(t => t.Kind is Do.Touch or Do.Sit);
        }
        if (places[0].Known) raw.Add((new(places[0].X, places[0].Y, 0, Z: places[0].Z), 0, Notes(places[0])));
        for (int k = 1; k < places.Count; k++)
        {
            var p = places[k];
            if (p.Island != 0 || !p.Known || p.By == By.Teleport || OnFootAt(k - 1)) { onFoot = p.Step; break; }
            if (p.Track is { } track)
            {
                if (track.Flown) { onFoot = p.Step; break; }
                var pts = Thinned(track.Played(out _).Points, RideStray, 2 * Climb, MostApart);
                for (int i = 0; i < pts.Count; i++) raw.Add((pts[i], p.Step, i == pts.Count - 1 ? Notes(p) : ""));
            }
            else raw.Add((new(p.X, p.Y, 0, Z: p.Z), p.Step, Notes(p)));
        }
        if (onFoot == null && OnFootAt(places.Count - 1)) onFoot = lines.Count(Commands.IsCommand);
        // each kept apart enough for a vehicle to be past one before the next; one with something written there always is
        var points = new List<Waypoint>();
        double metres = 0;
        for (int i = 0; i < raw.Count; i++)
        {
            var (q, step, there) = raw[i];
            bool last = i == raw.Count - 1;
            double d = points.Count == 0 ? double.MaxValue : Off(points[^1].X, points[^1].Y, q.X, q.Y);
            if (d < RideApart && there.Length == 0 && !last) continue;
            // (the end is the end: the one just before it goes instead, unless something's written there)
            if (last && d < RideApart && points.Count > 1 && points[^1].There.Length == 0) points.RemoveAt(points.Count - 1);
            points.Add(new Waypoint($"step {Math.Max(1, step)}", q.X, q.Y, q.Z, RideWithin, "") { Global = true, There = there });
        }
        for (int i = 1; i < points.Count; i++) metres += Off(points[i - 1].X, points[i - 1].Y, points[i].X, points[i].Y);
        return new(points, metres, onFoot);
    }

    static double Off(double ax, double ay, double bx, double by) => Math.Sqrt((ax - bx) * (ax - bx) + (ay - by) * (ay - by));

    /// <summary>The points that matter: the ends, and each where the straight line between two would stray over
    /// <paramref name="stray"/> from the way or <paramref name="climb"/> from its height; more between two further apart than
    /// <paramref name="apart"/>.</summary>
    static List<DriveTrack.Point> Thinned(IReadOnlyList<DriveTrack.Point> pts, double stray, double climb, double apart)
    {
        var keep = new SortedSet<int> { 0, pts.Count - 1 };
        var todo = new Stack<(int A, int B)>();
        todo.Push((0, pts.Count - 1));
        while (todo.TryPop(out var s))
        {
            var (a, b) = (pts[s.A], pts[s.B]);
            double dx = b.X - a.X, dy = b.Y - a.Y, len2 = dx * dx + dy * dy, worst = 1;
            int at = -1;
            for (int i = s.A + 1; i < s.B; i++)
            {
                var p = pts[i];
                double t = len2 < 1e-6 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / len2, 0, 1);
                double off = Off(p.X, p.Y, a.X + t * dx, a.Y + t * dy) / stray;
                if (p.Z is { } z && a.Z is { } az && b.Z is { } bz) off = Math.Max(off, Math.Abs(z - (az + t * (bz - az))) / climb);
                if (off > worst) (worst, at) = (off, i);
            }
            if (at < 0) continue;
            keep.Add(at);
            todo.Push((s.A, at));
            todo.Push((at, s.B));
        }
        var o = new List<DriveTrack.Point>();
        foreach (var i in keep)
        {
            if (o.Count > 0 && Off(o[^1].X, o[^1].Y, pts[i].X, pts[i].Y) is var d && d > apart)
            {
                var a = o[^1];
                int n = (int)Math.Ceiling(d / apart);
                for (int j = 1; j < n; j++)
                {
                    float t = j / (float)n;
                    o.Add(new(a.X + (pts[i].X - a.X) * t, a.Y + (pts[i].Y - a.Y) * t, pts[i].V, Z: a.Z is { } az && pts[i].Z is { } bz ? az + (bz - az) * t : null));
                }
            }
            o.Add(pts[i]);
        }
        return o;
    }
}
