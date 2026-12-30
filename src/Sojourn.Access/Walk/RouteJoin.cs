using System.Globalization;

namespace Sojourn.Access.Walk;

/// <summary>
/// A route's end recorded anew (docs/access-app.md > Walk mode > Recording a route > Joining a new piece): the old route kept up to
/// where the new recording starts, and going on into it from there ("Goes on in NAME.", as a route in parts does). For the blind
/// tester, whose horse left the road for the last third of a 4.4 km route and who'd have ridden all of it again.
/// Written by Claude Opus 5.6.
/// </summary>
public static class RouteJoin
{
    /// <summary>How far from the old route's way the new one may start (m), and how far over or under it: a road above another.</summary>
    public const double Within = 25, Level = 6;

    /// <summary>The old route's lines up to the cut, with no line yet for what it goes on in; or why there are none (a sentence for the person).
    /// Kept and Whole: the metres of its way before the cut and in all, as far as its places are known. Off: how far the new start is from
    /// it. Step: the one it's cut in.</summary>
    public sealed record Kept(List<string>? Lines, string? Why, double Metres = 0, double Whole = 0, double Off = 0, int Step = 0);

    /// <summary>The route cut where its way passes nearest to a point (the grid's metres), its first region's corner at
    /// (<paramref name="cornerX"/>, <paramref name="cornerY"/>).</summary>
    public static Kept Cut(IReadOnlyList<string> lines, double cornerX, double cornerY, double x, double y, float? z)
    {
        var places = RouteReverse.Parse(lines, cornerX, cornerY, lenient: true).Places;
        var lineOf = new List<int> { -1 };
        for (int i = 0; i < lines.Count; i++) if (Commands.IsCommand(lines[i])) lineOf.Add(i);

        // the nearest place on its way: in which place's leg, how far along that, and the point itself
        double best = double.MaxValue, along = 0, whole = 0;
        int at = -1;
        float onLeg = 0;
        (double X, double Y, float? Z) cut = default;
        // (the nearest left out for its height, and how far the new start is over it: under it, a tunnel below the old way)
        double other = double.MaxValue;
        float over = 0;
        void Near(int k, double ax, double ay, float? az, double bx, double by, float? bz, float from)
        {
            double dx = bx - ax, dy = by - ay, len2 = dx * dx + dy * dy;
            double t = len2 < 1e-6 ? 0 : Math.Clamp(((x - ax) * dx + (y - ay) * dy) / len2, 0, 1);
            double px = ax + t * dx, py = ay + t * dy, off = Math.Sqrt((x - px) * (x - px) + (y - py) * (y - py));
            float? pz = az is { } a && bz is { } b ? a + (float)t * (b - a) : az ?? bz;
            if (off >= best) return;
            if (z is { } want && pz is { } has && Math.Abs(want - has) > Level)
            {
                if (off < other) (other, over) = (off, want - has);
                return;
            }
            (best, at, cut, onLeg) = (off, k, (px, py, pz), from + (float)(t * Math.Sqrt(len2)));
            along = whole + onLeg;
        }
        for (int k = 1; k < places.Count; k++)
        {
            var (was, p) = (places[k - 1], places[k]);
            // (past a teleport to somewhere else, or a move only the grid knows the end of, where it is can't be told from here)
            if (p.Island != 0 || !p.Known) break;
            if (p.Track is { } track)
            {
                var q = track.Points;
                for (int i = 1; i < q.Count; i++) Near(k, q[i - 1].X, q[i - 1].Y, q[i - 1].Z, q[i].X, q[i].Y, q[i].Z, track.S[i - 1]);
                whole += track.Length;
            }
            else if (p.By == RouteReverse.By.Walk && was.Known)
            {
                Near(k, was.X, was.Y, was.Z, p.X, p.Y, p.Z, 0);
                whole += Math.Sqrt((p.X - was.X) * (p.X - was.X) + (p.Y - was.Y) * (p.Y - was.Y));
            }
        }
        // (near enough only at another height: said so, not that it has no way, nor how far the way at its height is)
        if (other <= Within && best > Within)
            return new(null, $"Where the new one starts, the old one's way is {DriveTrack.LengthWords(Math.Abs(over))} {(over > 0 ? "below" : "above")} it, "
                + $"and they have to be within {Level:0} metres of each other's height to be joined.", Off: other);
        if (at < 0) return new(null, "It has no way whose places can be read.");
        if (best > Within) return new(null, $"The new one starts {DriveTrack.LengthWords(best)} from the nearest place on its way, and has to start within {Within:0}.", Off: best);
        if (along < 5) return new(null, "The new one starts where it does, so nothing of it would be left: play the new one by itself.", Off: best);

        var place = places[at];
        int line = lineOf[place.Step];
        var made = lines.Take(line).ToList();
        double fx = RouteReverse.Region(places[at - 1].X), fy = RouteReverse.Region(places[at - 1].Y);
        if (place.Track is { } whose)
        {
            if (whose.To(onLeg) is { } kept) made.Add(kept.Line(RouteReverse.Handle((0, fx, fy))));
        }
        // (its height only where the step it's cut in has one: a "Starts in" line's can be a teleport's, metres over the ground)
        else made.Add(string.Create(CultureInfo.InvariantCulture, $"//go xyz {cut.X - fx:0.#},{cut.Y - fy:0.#}") + (cut.Z is { } h && lines[line].Count(ch => ch == ',') >= 2 ? string.Create(CultureInfo.InvariantCulture, $",{h:0.#}") : ""));
        return new(made, null, along, whole, best, place.Step);
    }
}
