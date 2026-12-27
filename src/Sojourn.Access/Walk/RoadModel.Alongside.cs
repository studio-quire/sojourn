using Vector2 = System.Numerics.Vector2;

namespace Sojourn.Access.Walk;

/// <summary>
/// The road beside where she stands. A rez zone is often a lay-by: paved as the road is, wider than it's long or nearly,
/// and open to the road down one side. Traced from her seat its middle runs a few metres to its own end, so in one
/// lay-by it had the road "known 2 m, then the road
/// known ends" with sixty metres of road eight metres to her left, and stopped as it started. So where
/// she's standing still and the paving runs on a short way only, the paving she can see across to is looked over for a
/// road that runs on, the way nearer her heading: the middle is then that road's, with a slant from her seat onto it.
/// Standing only: moving, the trace is from where she is, as before. Written by Claude Opus 5.6.
/// </summary>
public sealed partial class RoadModel
{
    const float AlongsideUnder = 1.5f;      // m/s: slower than this she's standing, or about to set off
    const float ShortUnder = 30f;           // a place whose paving runs on less than this, before and behind her together
    const float AlongsideReach = 18f, AlongsideKnown = 25f, AlongsideRuns = 35f;
    const float JoinLeast = 8f, JoinSlant = 1.6f;   // the slant onto it: at least this long, and this times how far to the side

    /// <summary>Whether what she's on is a short place, not a road: the trace dead-ends near, or the paving doesn't run on
    /// along its own way through her.</summary>
    bool ShortHere(Vector2 car, Vector2 heading, float known, string ends)
    {
        if (known < 15 && ends.StartsWith("the road known ends", StringComparison.Ordinal)) return true;
        var at = Inward(car);
        var d = Narrowest(at, heading, 90);
        return RunOn(at, d, ShortUnder) + RunOn(at, -d, ShortUnder) < ShortUnder;
    }

    ((List<RoadPoint> Line, List<RoadJunction> Junctions, List<RoadBend> Bends, float Known, string Ends) Traced, float Joins)? Alongside(
        Vector2 car, Vector2 heading)
    {
        // the middles of what's paved round her, reached over paving all the way, where it runs on well both ways
        var found = new List<(Vector2 Mid, Vector2 Dir, float Off)>();
        for (int turn = 0; turn < 360; turn += 15)
        {
            var dir = Turned(heading, turn);
            for (float far = 4; far <= AlongsideReach && PavedTo(car, car + dir * far); far += 2)
            {
                var p = car + dir * far;
                var d = Narrowest(p, heading, 90);
                if (Vector2.Dot(d, heading) < 0) d = -d;
                if (Cross(p, d) is not { } cs || cs.L + cs.R is < WayMin or > 2 * MaxHalf - 1) continue;
                var mid = p + new Vector2(d.Y, -d.X) * ((cs.R - cs.L) / 2);
                if (RunOn(mid, d, AlongsideRuns) + RunOn(mid, -d, AlongsideRuns) < AlongsideRuns) continue;
                // (the same road met from another side)
                if (found.Any(f => Vector2.Dot(f.Dir, d) > 0.9f && MathF.Abs(Cross2(f.Dir, mid - f.Mid)) < 3)) continue;
                found.Add((mid, d, MathF.Abs(Cross2(d, mid - car))));
            }
        }
        ((List<RoadPoint>, List<RoadJunction>, List<RoadBend>, float, string), float)? best = null;
        float bestKnown = AlongsideKnown;
        foreach (var (mid, dir, off) in found.OrderBy(f => f.Off).Take(4))
        {
            // (from level with her or a little before it, so the slant has the road to meet; the trace needs paving to start on)
            var from = mid + dir * MathF.Max(0, Vector2.Dot(car - mid, dir));
            if (!D(from)) from = mid;
            var (_, line, junctions, bends, known, ends) = Trace(from, dir);
            if (known < bestKnown) continue;
            // where to meet it: nothing in between but paving, a road still ahead of there, no junction before it (not
            // handled). The easiest slant first, then longer ones, then steeper: something stood right before her scooter
            float slant = MathF.Max(JoinLeast, off * JoinSlant);
            var meets = Enumerable.Range(0, line.Count).Where(i => Vector2.Dot(line[i].At - car, dir) > 0
                && Vector2.Distance(line[i].At, car) is var far && far >= MathF.Max(5, off * 1.05f) && far <= slant + 14
                && known - line[i].Along >= 10 && !junctions.Any(j => j.Along <= line[i].Along) && PavedTo(car, line[i].At)).ToList();
            if (meets.Count == 0) continue;
            int at = meets.FindIndex(i => Vector2.Distance(line[i].At, car) >= slant) is var easy and >= 0 ? meets[easy] : meets[^1];
            float joins = Vector2.Distance(car, line[at].At), shift = joins - line[at].Along;
            var way = Vector2.Normalize(line[at].At - car);
            var whole = new List<RoadPoint>();
            for (float s = 0; s < joins - TraceStep / 2; s += TraceStep) whole.Add(new RoadPoint(car + way * s, way, line[at].Left, line[at].Right, s));
            whole.AddRange(line.Skip(at).Select(x => x with { Along = x.Along + shift }));
            best = ((whole, junctions.Select(j => j with { Along = j.Along + shift }).ToList(),
                bends.Where(b => b.Along >= line[at].Along).Select(b => b with { Along = b.Along + shift }).ToList(), known + shift, ends), joins);
            bestKnown = known + 10;   // (a road further off only when a good deal more of it is known)
        }
        return best;
    }

    /// <summary>Paved all the way in a straight line.</summary>
    bool PavedTo(Vector2 a, Vector2 b)
    {
        float len = Vector2.Distance(a, b);
        for (float s = 0.5f; s < len; s += 0.5f) if (!D(a + (b - a) * (s / len))) return false;
        return D(b);
    }
}
