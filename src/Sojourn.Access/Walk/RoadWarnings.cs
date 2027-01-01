using System.Globalization;
using LibreMetaverse;
using Microsoft.Extensions.Logging;
using Sojourn.Core.Agents;
using Vector2 = System.Numerics.Vector2;

namespace Sojourn.Access.Walk;

/// <summary>
/// Driving along roads, she steers and the app warns (docs/access-roads.md > Mode 2), from the road model's latest
/// snapshot (RoadModel), behind walk mode's road cue (walk_road: off by default; both, text or sound, its volume
/// walk_road_volume). Only while she drives (her keys held by the seat's script), never on rails. On a thread of its own
/// below normal priority, ten passes a second, never the window's: where she is is the window tick's last word carried on
/// at its speed (none past 1.5 s, when the window's held).
/// - The edge: where she'll be in 1 to 1.5 s within a metre of the road's edge, a rumble from that side, quicker as it
///   nears (0.6 s apart at a metre, 0.12 s at the edge); words once as she nears it ("Edge on the right.").
/// - Off the road and back: her middle off the road for 0.4 s, a crunch and words once ("Off the road: it's 2 metres to
///   your left."); back on for 0.4 s, a rising note and "Back on the road.".
/// - Ahead: a bend of 25 degrees or more ("Bend right, 40 metres.", "Sharp bend left") and a junction with its ways
///   ("Junction, 30 metres: left and right.") about five seconds ahead (25 m at least), each once.
/// - Asked (walk mode's E, at any time while she drives): where she is on the road (WhereWords).
/// Claude Opus 5.5.
/// </summary>
public sealed class RoadWarnings
{
    const int Every = 100;
    const float EdgeNear = 1f, EdgeClear = 2f, Ahead1 = 1f, Ahead2 = 1.5f, MinSpeed = 1.5f;
    const long OffFor = 400, OnFor = 400, Stale = 1500, CalledFor = 60_000;
    const float BendAt = 25f, SharpAt = 70f, AheadSecs = 5f, AheadMin = 25f;

    readonly AgentSession _s;
    readonly WalkMode _walk;
    readonly RoadModel _model;
    readonly AccessSettings _set;
    int _errors;

    public RoadWarnings(AgentSession s, WalkMode walk, RoadModel model, AccessSettings set)
    {
        _s = s;
        _walk = walk;
        _model = model;
        _set = set;
        new Thread(Loop) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "road warnings" }.Start();
    }

    void Loop()
    {
        while (true)
        {
            Thread.Sleep(Every);
            try { Pass(Environment.TickCount64); }
            catch (Exception x) when (x is not OutOfMemoryException)
            {
                if (_errors++ < 3) _s.Log.LogInformation("road: warnings: a pass failed: {Type}: {Message}", x.GetType().Name, x.Message);
            }
        }
    }

    // where she was last: on the road or off it (null: not known), since when the other was seen
    bool? _on;
    long _otherSince;
    bool _offSaid;
    // the edge: when the next rumble may sound, whether its words were said this time
    long _edgeNext;
    bool _edgeSaid;
    // bends and junctions said, by kind and where they are (global, to 8 m), when
    readonly Dictionary<(char, long, long), long> _called = new();

    void Reset()
    {
        _on = null;
        _offSaid = _edgeSaid = false;
        _otherSince = 0;
    }

    /// <summary>Where she is now and how she's moving, in the snapshot's frame; null when not driving or not known.</summary>
    (RoadSnapshot Snap, Vector2 P, Vector2 Vel, WalkMode.Body B)? Now(long now)
    {
        var seen = _walk.Seated;
        if (seen is null || !seen.Driving || seen.Rails || now - seen.At > Stale) return null;
        var snap = _model.Current;
        if (snap == null || now - snap.At > 3000) return null;
        var b = seen.Body;
        float age = (now - seen.At) / 1000f;
        var vel = new Vector2(b.Vel.X, b.Vel.Y);
        var p = snap.FromRegion(b.Region, new Vector2(b.Pos.X, b.Pos.Y) + vel * age);
        return (snap, p, vel, b);
    }

    void Pass(long now)
    {
        // (flying a route the road's far below, or not on the way: "Off the road: it's 3 metres to your right", 40 m up)
        if (_set.WalkMode("road") == "off" || _walk.RouteFlying) { Reset(); return; }
        if (Now(now) is not var (snap, p, vel, b))
        {
            if (_walk.Seated is not { Driving: true }) Reset();
            return;
        }
        int k = snap.CellAt(p);
        if (k < 0) return;
        float speed = vel.Length();
        var heading = speed > 0.5f ? vel / speed : new Vector2(MathF.Cos(b.Yaw), MathF.Sin(b.Yaw));
        // (the app steering along the road says its own junctions, the road's end and coming off it; bends are still
        // called, as what it slows for)
        bool steering = _walk.RoadSteering;
        if (steering) Reset();
        else OnAndOff(snap, p, heading, b, snap.Labels[k] == RoadModel.Road, now);
        // (nor the edge while the app drives anything, unless asked for: 487 "Edge on the right" and 121 "The road ends ahead"
        // on the blind tester's car ride of a route, the app steering; walk_road_app_steering)
        bool quiet = _walk.AppSteering && !_set.WalkRoadAppSteering;
        if (!steering && !quiet && _on == true && speed >= MinSpeed) Edge(snap, p, vel, heading, b, now);
        Ahead(snap, p, speed, heading, b, now, junctions: !steering);
        foreach (var old in _called.Where(kv => now - kv.Value > CalledFor).Select(kv => kv.Key).ToList()) _called.Remove(old);
    }

    void OnAndOff(RoadSnapshot snap, Vector2 p, Vector2 heading, WalkMode.Body b, bool on, long now)
    {
        if (_on == null) { _on = on; _otherSince = 0; return; }
        if (on == _on) { _otherSince = 0; return; }
        if (_otherSince == 0) { _otherSince = now; return; }
        if (now - _otherSince < (on ? OnFor : OffFor)) return;
        _on = on;
        _otherSince = 0;
        if (!on)
        {
            _offSaid = true;
            _edgeSaid = false;
            var (by, side) = Nearest(snap, p, heading);
            _walk.RoadCue(CueSounds.Cue.RoadOff, b, side ?? 0, by is { } d ? Inv($"Off the road: it's {Metres(d)} to your {(side < 0 ? "left" : "right")}.") : "Off the road.", urgent: true);
        }
        else if (_offSaid)
        {
            _offSaid = false;
            _walk.RoadCue(CueSounds.Cue.RoadOn, b, 0, "Back on the road.", urgent: true);
        }
    }

    void Edge(RoadSnapshot snap, Vector2 p, Vector2 vel, Vector2 heading, WalkMode.Body b, long now)
    {
        float near = float.MaxValue;
        Vector2 at = p;
        foreach (var t in (ReadOnlySpan<float>)[Ahead1, Ahead2])
        {
            var q = p + vel * t;
            int k = snap.CellAt(q);
            if (k < 0) continue;   // (beyond the model: not known)
            float e = snap.EdgeAt(k);
            if (e < near) (near, at) = (e, q);
        }
        if (near > EdgeClear) _edgeSaid = false;
        if (near > EdgeNear || now < _edgeNext) return;
        // which side: the nearer edge across her way there, or where she'd leave the road on the way there if that's off it;
        // neither near (the road ends straight ahead of her): ahead
        var right = new Vector2(heading.Y, -heading.X);
        if (snap.EdgeAt(snap.CellAt(at)) <= 0)
        {
            float run = snap.Run(p, heading, Vector2.Distance(p, at));
            at = p + heading * MathF.Max(0, run - 0.25f);
        }
        float toRight = snap.Run(at, right, 20), toLeft = snap.Run(at, -right, 20);
        int side = MathF.Min(toRight, toLeft) > 1.5f ? 0 : toRight <= toLeft ? 1 : -1;
        _edgeNext = now + (long)(120 + 480 * Math.Clamp(near / EdgeNear, 0, 1));
        string? words = null;
        if (!_edgeSaid) { _edgeSaid = true; words = side > 0 ? "Edge on the right." : side < 0 ? "Edge on the left." : "The road ends ahead."; }
        _walk.RoadCue(CueSounds.Cue.RoadEdge, b, side, words, urgent: true);
    }

    void Ahead(RoadSnapshot snap, Vector2 p, float speed, Vector2 heading, WalkMode.Body b, long now, bool junctions)
    {
        // (the snapshot is up to a second old: what's ahead is that much nearer)
        float travelled = Vector2.Distance(snap.Car, p);
        float reach = MathF.Max(AheadMin, speed * AheadSecs);
        foreach (var bend in snap.Bends)
        {
            float d = bend.Along - travelled;
            if (d < 6 || d > reach || MathF.Abs(bend.Turn) < BendAt || !Call('b', snap, bend.At, now)) continue;
            string sharp = MathF.Abs(bend.Turn) >= SharpAt ? "Sharp bend" : "Bend";
            _walk.RoadCue(CueSounds.Cue.RoadBend, b, MathF.Sign(bend.Turn), Inv($"{sharp} {(bend.Turn > 0 ? "right" : "left")}, {Metres(d, true)}."), urgent: false);
        }
        foreach (var j in snap.Junctions)
        {
            float d = j.Along - travelled;
            if (!junctions || d < 4 || d > reach + 10 || !Call('j', snap, j.At, now)) continue;
            var words = j.Open ? Inv($"An open area ahead, {Metres(d, true)}.") : Inv($"Junction, {Metres(d, true)}: {Ways(j.Ways)}.");
            _walk.RoadCue(CueSounds.Cue.RoadJunction, b, 0, words, urgent: false);
        }
    }

    /// <summary>True the first time a bend or a junction (kind) at a place (within 8 m, where the model puts it moving a
    /// little from one second to the next) is called in a minute.</summary>
    bool Call(char kind, RoadSnapshot snap, Vector2 at, long now)
    {
        Utils.LongToUInts(snap.Region, out var rx, out var ry);
        long kx = (long)Math.Floor((rx + at.X) / 8), ky = (long)Math.Floor((ry + at.Y) / 8);
        for (long dx = -1; dx <= 1; dx++)
            for (long dy = -1; dy <= 1; dy++)
                if (_called.ContainsKey((kind, kx + dx, ky + dy))) return false;
        _called[(kind, kx, ky)] = now;
        return true;
    }

    /// <summary>A junction's ways, left to right: "left and right", "left, straight on and right".</summary>
    internal static string Ways(IReadOnlyList<RoadWay> ways)
    {
        var words = ways.OrderBy(w => w.Turn).Select(w => RoadModel.WayWord(w.Turn)).ToList();
        return words.Count switch
        {
            0 => "no way on known",
            1 => $"the way on {words[0]}",
            _ => string.Join(", ", words.Take(words.Count - 1)) + " and " + words[^1],
        };
    }

    /// <summary>The nearest road within 10 m of a point off it, and its side (-1 left, 1 right) from the way she's going.</summary>
    static (float? By, int? Side) Nearest(RoadSnapshot snap, Vector2 p, Vector2 heading)
    {
        if (snap.NearestRoad(p, 10f) is not { } q) return (null, null);
        var right = new Vector2(heading.Y, -heading.X);
        return (Vector2.Distance(p, q), Vector2.Dot(q - p, right) >= 0 ? 1 : -1);
    }

    internal static string Metres(float d, bool round = false)
    {
        if (round) d = d < 50 ? MathF.Round(d / 5) * 5 : MathF.Round(d / 10) * 10;
        int m = Math.Max(1, (int)MathF.Round(d));
        return m == 1 ? "1 metre" : $"{m} metres";
    }

    static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

    /// <summary>Where she is on the road, for walk mode's E: on it (how far from its middle, how wide), the next bend and
    /// junction; off it (how far the road is, which side); or why it can't say.</summary>
    public string WhereWords()
    {
        if (_set.WalkMode("road") == "off")
            return "Road warnings are off. Alt+0, Driving and trains, turns them on.";
        long now = Environment.TickCount64;
        var seen = _walk.Seated;
        if (seen is null || !seen.Driving) return "The road is told while you drive: seated on something whose script has your keys.";
        if (seen.Rails) return "On rails: the road isn't told here.";
        if (Now(now) is not var (snap, p, vel, b)) return "The road isn't known here yet.";
        int k = snap.CellAt(p);
        if (k < 0) return "The road isn't known here yet.";
        float speed = vel.Length();
        var heading = speed > 0.5f ? vel / speed : new Vector2(MathF.Cos(b.Yaw), MathF.Sin(b.Yaw));
        var parts = new List<string>();
        if (snap.Labels[k] == RoadModel.Road)
        {
            var right = new Vector2(heading.Y, -heading.X);
            // across the road's own way where it's traced, else across hers
            var across = snap.Line.Count > 0 ? new Vector2(snap.Line[0].Dir.Y, -snap.Line[0].Dir.X) : right;
            if (Vector2.Dot(across, right) < 0) across = -across;
            float r = snap.Run(p, across, 20), l = snap.Run(p, -across, 20);
            float off = (l - r) / 2;
            string where = MathF.Abs(off) < 0.5f ? "in its middle" : Inv($"{Metres(MathF.Abs(off))} {(off > 0 ? "right" : "left")} of its middle");
            parts.Add(Inv($"On the road, {where}, {Metres(l + r)} wide"));
        }
        else
        {
            var (by, side) = Nearest(snap, p, heading);
            parts.Add(by is { } d ? Inv($"Off the road: it's {Metres(d)} to your {(side < 0 ? "left" : "right")}") : "Off the road, none known within 10 metres");
        }
        float travelled = Vector2.Distance(snap.Car, p);
        foreach (var bend in snap.Bends.Where(x => x.Along - travelled > 2 && MathF.Abs(x.Turn) >= BendAt).Take(1))
        {
            parts.Add(Inv($"{(MathF.Abs(bend.Turn) >= SharpAt ? "sharp bend" : "bend")} {(bend.Turn > 0 ? "right" : "left")} in {Metres(bend.Along - travelled, true)}"));
        }
        if (snap.Junctions.FirstOrDefault(x => x.Along - travelled > 2) is { } j)
            parts.Add(j.Open ? Inv($"an open area in {Metres(j.Along - travelled, true)}") : Inv($"junction in {Metres(j.Along - travelled, true)}: {Ways(j.Ways)}"));
        if (parts.Count == 1 && snap.Labels[k] == RoadModel.Road)
            parts.Add(Inv($"known for {Metres(MathF.Max(0, snap.Known - travelled), true)}, then {snap.Ends}"));
        return string.Join(". ", parts.Select((x, i) => i == 0 ? x : char.ToUpperInvariant(x[0]) + x[1..])) + ".";
    }
}
