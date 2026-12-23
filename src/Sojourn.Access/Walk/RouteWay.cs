using LibreMetaverse;

namespace Sojourn.Access.Walk;

/// <summary>
/// What a recorded route says about the way between its points (docs/access-app.md > Walk mode > Recording a route >
/// Played as it was walked). The recorder keeps a point where the walk would stray more than 0.8 m from the straight line
/// between two (heights counting half again, so 0.53 m up or down), so that line was walked, give or take that: better
/// evidence of a way than the collision model's, which has real builds' steps as walls and lacks their floors (her club
/// route: a point 3.2 m off up a few steps went by a planned way of 58 m). Only for a route that begins with the
/// recorder's "Starts in" line (one played backwards and a route's parts have it too): nobody may have walked straight
/// between a handwritten route's points. Places by RouteReverse.Parse, which follows the lines' frames as the player does.
/// Written by Claude Opus 5.6.
/// </summary>
public sealed class RouteWay
{
    /// <summary>Where a line's walk was walked from: the point before, as an offset from the line's own, and its height
    /// where its line gave one.</summary>
    public readonly record struct Before(float X, float Y, float? Z);

    /// <summary>How near a point the walk goes on to the next: FlowMost where the way hardly turns, nearer the more it does,
    /// so the line on from there passes within CornerCut of the point (cut by 1.5 m at a sharp turn, it left the recorded
    /// way for whatever the corner goes round), and no nearer than FlowLeast, about what a look each 125 ms can catch.</summary>
    public const float FlowMost = 1.5f, FlowLeast = 0.6f, CornerCut = 0.5f;

    /// <summary>A turn back over a border and forward again: back within Back of where it began, never more than Around
    /// from there.</summary>
    const double Back = 1.5, Around = 4;

    readonly List<RouteReverse.Place> _places;
    readonly Dictionary<int, int> _byLine = new();   // a line: its place
    readonly List<int> _lineOf = new();              // a step (from 1): its line
    readonly IReadOnlyList<string> _lines;

    RouteWay(IReadOnlyList<string> lines)
    {
        _lines = lines;
        _lineOf.Add(-1);
        for (int i = 0; i < lines.Count; i++) if (Commands.IsCommand(lines[i])) _lineOf.Add(i);
        _places = RouteReverse.Parse(lines, lenient: true).Places;
        for (int k = 0; k < _places.Count; k++) if (_places[k].By != RouteReverse.By.Start) _byLine[_lineOf[_places[k].Step]] = k;
    }

    /// <summary>The way of a route's lines, or null for one the recorder didn't write.</summary>
    public static RouteWay? Of(IReadOnlyList<string> lines)
    {
        int first = lines.ToList().FindIndex(Commands.IsCommand);
        return first > 0 && lines.Take(first).Any(l => RouteReverse.StartsLine.IsMatch(l)) ? new RouteWay(lines) : null;
    }

    /// <summary>Where line <paramref name="i"/>'s walk was walked from; null where it isn't a walk to a point, or the route
    /// doesn't say (after a drive, or where she stood up from a seat).</summary>
    public Before? From(int i)
    {
        if (!_byLine.TryGetValue(i, out int k) || _places[k].By != RouteReverse.By.Walk || k == 0) return null;
        var (p, q) = (_places[k], _places[k - 1]);
        if (!Joined(q, p) || q.By == RouteReverse.By.Drive || q.Seat || q.Things.Any(t => t.Kind is RouteReverse.Do.Sit or RouteReverse.Do.Stand)) return null;
        return new((float)(q.X - p.X), (float)(q.Y - p.Y), q.By == RouteReverse.By.Walk ? Commands.PointHeight(_lines[_lineOf[q.Step]]) : q.Z);
    }

    /// <summary>How near line <paramref name="i"/>'s point its walk may go on to the next point's.</summary>
    public float FlowWithin(int i)
    {
        if (From(i) is not { } from || _byLine[i] + 1 >= _places.Count) return FlowMost;
        var (p, n) = (_places[_byLine[i]], _places[_byLine[i] + 1]);
        if (!Joined(p, n)) return FlowMost;
        var before = new Vector2(-from.X, -from.Y);
        var after = new Vector2((float)(n.X - p.X), (float)(n.Y - p.Y));
        if (before.Length() < 0.1f || after.Length() < 0.1f) return FlowMost;
        float cos = Vector2.Dot(before, after) / (before.Length() * after.Length());
        return cos <= 0 ? FlowLeast : Math.Clamp(CornerCut / MathF.Max(MathF.Sqrt(MathF.Max(0, 1 - cos * cos)), 0.01f), FlowLeast, FlowMost);
    }

    /// <summary>The steepest a way may be, rise over run, for a point on it given with its height to be walked on through: a
    /// ramp or a road uphill, where steps (0.5 and steeper) are still arrived at whole. The recorder gives a height wherever
    /// it changed by over a metre, so on a hill each of her club route's points had one, and was a full stop: 27 in
    /// its first 84 steps, another person beside her seeing her pause and turn at them.</summary>
    public const float Slope = 0.4f;

    /// <summary>Whether line <paramref name="i"/>'s point is given with its height, on a way no steeper than Slope both to
    /// it and on from it. False where the route doesn't say how high it came from.</summary>
    public bool Gentle(int i)
    {
        if (From(i) is not { } from || Height(_byLine[i]) is not { } z || _byLine[i] + 1 >= _places.Count) return false;
        int k = _byLine[i];
        var (p, n) = (_places[k], _places[k + 1]);
        if (!Joined(p, n) || n.By != RouteReverse.By.Walk) return false;
        // (a point without a height is within a metre of the last one that has one)
        float? low = null;
        for (int j = k - 1; j >= 0 && low == null && Joined(_places[j], p); j--) low = Height(j);
        if (low is not { } was) return false;
        float run = new Vector2(from.X, from.Y).Length(), on = new Vector2((float)(n.X - p.X), (float)(n.Y - p.Y)).Length();
        return MathF.Abs(z - was) <= Slope * run && MathF.Abs((Height(k + 1) ?? z) - z) <= Slope * on;
    }

    float? Height(int k) => _places[k].By == RouteReverse.By.Walk ? Commands.PointHeight(_lines[_lineOf[_places[k].Step]]) : (float?)_places[k].Z;

    /// <summary>The line up to which the walks from line <paramref name="i"/> on only turn back over a border and come
    /// forward again to where the step before ended, with nothing done on the way (a wait, a touch, a note, a seat, a change
    /// of level): left out, she walks on from where she is. Null where they don't. Her route recorded on 1527 has one at
    /// Region 21's edge with Region 18, 0.8 m past it, 2.6 m back, 2.8 m on, which another person beside her saw as stopping and
    /// turning back. Only over a border, where a crossing's own jerk can have written it: elsewhere someone who walks back and
    /// forth may have been opening a door by it. The point it comes back to is in the region it left, so the frame the next
    /// line is read in is the one it would have been.</summary>
    public int? TurnsBack(int i)
    {
        if (!_byLine.TryGetValue(i, out int k) || k == 0) return null;
        var start = _places[k - 1];
        if (start.By != RouteReverse.By.Walk) return null;
        bool over = false;
        int? to = null;
        for (int j = k; j < _places.Count; j++)
        {
            var p = _places[j];
            double off = Math.Sqrt((p.X - start.X) * (p.X - start.X) + (p.Y - start.Y) * (p.Y - start.Y));
            if (p.By != RouteReverse.By.Walk || !Joined(start, p) || off > Around || p.Z is { } z && start.Z is { } sz && Math.Abs(z - sz) > 1) break;
            if (Region(p) != Region(start)) over = true;
            else if (over && off <= Back) to = _lineOf[p.Step];
            if (p.Things.Count > 0) break;
        }
        return to;
    }

    static bool Joined(RouteReverse.Place a, RouteReverse.Place b) => a.Island == b.Island && a.Known && b.Known;
    static (double, double) Region(RouteReverse.Place p) => (Math.Floor(p.X / 256), Math.Floor(p.Y / 256));
}
