using Vector2 = System.Numerics.Vector2;

namespace Sojourn.Access.Walk;

/// <summary>
/// How fast a route's drive takes the bends of its track (docs/access-app.md > Walk mode > Recording a route > A drive > Bends). The
/// pace asked was the recording's alone: recorded on a motorbike, played in a car. A bend's pace is the one steering along the road
/// takes (RoadLatAcc across), round the widest curve that stays within Within of the track there: a track is kept as straight lines
/// up to half a metre from the way it went (DriveTrack), so a gentle curve is a corner every 10 to 20 m, and read as corners would
/// slow a motorbike on it. And at a region's border the keys stay as they were till the region over it has sent the seat, some
/// Held seconds: no faster over it than keeps within HeldWithin of the track going straight on that long, and leaves room to slow
/// after it. Worked out a metre at a time as the drive comes to it, and kept.
/// Written by Claude Opus 5.6, after the blind tester's car ride of a motorbike's 23.7 km.
/// </summary>
sealed class TrackBends(Func<float, Vector2> at, float length)
{
    // a bend is looked at over Near to Far metres each side of a place; Floor the slowest it asks, Fast one that's no limit
    const float Within = 1f, Near = 8f, Far = 30f, Floor = 2.5f, Fast = 40f, Across = WalkMode.RoadLatAcc;
    const float Held = 1.5f, HeldWithin = 2f, Before = 10f, Braking = 2.5f;

    readonly Dictionary<int, float> _bend = new(), _border = new();

    /// <summary>The fastest round the track's bend at a place along it (Fast where it's as good as straight).</summary>
    public float Bend(int s)
    {
        if (_bend.TryGetValue(s, out var known)) return known;
        float radius = 0;
        var here = at(s);
        for (float w = Near; w <= Far; w += 2)
        {
            Vector2 a = here - at(MathF.Max(0, s - w)), b = at(MathF.Min(length, s + w)) - here;
            float la = a.Length(), lb = b.Length();
            if (la < 2 || lb < 2) break;
            float turn = MathF.Abs(MathF.Atan2(a.X * b.Y - a.Y * b.X, Vector2.Dot(a, b))), m = (la + lb) / 2;
            // (a curve turning that far over m each side leaves the corner by an eighth of the two multiplied)
            if (radius > 0 && m * turn > 8 * Within) break;
            radius = MathF.Max(radius, m / MathF.Max(turn, 1e-3f));
        }
        return _bend[s] = radius == 0 ? Fast : Math.Clamp(MathF.Sqrt(Across * radius), Floor, Fast);
    }

    /// <summary>The fastest over the border between this metre of the track and the next; Fast where there's none (a border every
    /// 256 m of the grid: in a bigger region one that isn't there slows it only where the track bends).</summary>
    public float Border(int s)
    {
        if (_border.TryGetValue(s, out var known)) return known;
        Vector2 p = at(s), q = at(MathF.Min(length, s + 1));
        if (Tile(p) == Tile(q)) return _border[s] = Fast;
        var way = p - at(MathF.Max(0, s - Before));
        if (way.Length() < 2) return _border[s] = Fast;
        way = Vector2.Normalize(way);
        float v = Floor;
        while (v < Fast && Holds(v + 0.25f)) v += 0.25f;
        return _border[s] = v;

        bool Holds(float to)
        {
            float held = to * Held;
            for (int x = 1; s + x <= length && x <= held + to * to / (2 * Braking); x++)
            {
                float bend = Bend(s + x);
                if (x > held) { if (to * to > bend * bend + 2 * Braking * (x - held)) return false; continue; }
                var off = at(s + x) - p;
                if (to > bend || MathF.Abs(off.X * way.Y - off.Y * way.X) > HeldWithin) return false;
            }
            return true;
        }
    }

    static (int, int) Tile(Vector2 p) => ((int)MathF.Floor(p.X / 256), (int)MathF.Floor(p.Y / 256));

    /// <summary>The pace from <paramref name="s"/> for the bends and borders up to <paramref name="to"/> along it, braking at
    /// Braking once <paramref name="react"/> metres on.</summary>
    public float Pace(float s, float to, float react)
    {
        float v = Fast;
        for (int k = (int)s; k <= to && k <= length; k++)
        {
            float most = MathF.Min(Bend(k), Border(k));
            if (most < v) v = MathF.Min(v, MathF.Sqrt(most * most + 2 * Braking * MathF.Max(0, k - s - react)));
        }
        return v;
    }

    /// <summary>A border from a little before a place to a little past it that the track bends at: the keys held over it as they were would
    /// take it off the track.</summary>
    public bool BendsOver(float s)
    {
        for (int k = Math.Max(0, (int)s - 12); k <= s + 12 && k <= length; k++) if (Border(k) < BendsUnder) return true;
        return false;
    }
    const float BendsUnder = 8f;
}
