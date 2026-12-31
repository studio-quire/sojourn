using System.Globalization;
using LibreMetaverse;

namespace Sojourn.Access;

/// <summary>
/// A recorded route's walk from one point to the next (docs/access-app.md > Walk mode > Recording a route > Played as it
/// was walked): straight there by the region's autopilot, before anything is planned, as the recorder keeps a point wherever
/// the walk strayed 0.8 m from the straight line (Walk/RouteWay.cs), so that line was walked and the region let her, whatever
/// the collision model makes of it. Until lately each was planned like any walk: on the blind tester's club route a point
/// 3.2 m off, up a few steps the model has as a wall, went by 58 m down off the stairs and round the building, stuck three
/// times and ended in a teleport, and shorter ones went round things that weren't in the way, onto corners only the plan
/// had, and stuck there. The planner still does what the line can't tell: someone standing on it, a high drop under it,
/// something put there since. Written by Claude Opus 5.6.
/// </summary>
public sealed partial class Commands
{
    /// <summary>A recorded stretch being walked, <paramref name="From"/> to <paramref name="To"/> (the walk's target) in the
    /// frame of the region it's walked in, and whether each one's height is the route's own.</summary>
    public sealed class Recorded(Vector3 from, bool fromGiven, Vector3 to, bool toGiven)
    {
        public readonly Vector3 From = from, To = to;

        /// <summary>Someone stood on the line as she set out, so it was planned.</summary>
        public bool Someone;
        /// <summary>She's been put back on the line once already.</summary>
        public bool WentBack;
        /// <summary>How the straight walk ended, where it didn't get there: stuck well short, or off an edge.</summary>
        public bool Stuck, Fell;
        /// <summary>A drop on it has been waited on once already, for a floor that hadn't loaded (LoadedAsync).</summary>
        public bool Waited;
        /// <summary>Her middle under this, she's off the way: FellBy under the lower end, as the recorder keeps a point
        /// where the walk goes half a metre over or under the line. An end whose line gives no height is within a metre of
        /// the one before.</summary>
        public float Low = float.MinValue;

        public void SetsOut(Vector3 her)
        {
            (Stuck, Fell, CameDownFast, _z) = (false, false, false, float.NaN);
            Low = Math.Min(her.Z, toGiven ? To.Z : her.Z - 1) - FellBy;
        }

        /// <summary>She's come down faster than FallRate since setting out, as off an edge, not walking down a slope. Under
        /// Low without it, she's only walked lower than the line's heights say: on a copy on foot of a motorbike's sky track
        /// (whose heights are the rider's, a metre or more over a walker's middle) nine of the twelve "came down off an
        /// edge" of the blind tester's walk were her walking down the track at walking pace, each paused.</summary>
        public bool CameDownFast;
        float _z = float.NaN;
        long _zAt;
        const float FallRate = 3.5f;

        /// <summary>Where she is now, and how fast the region says she's going up (negative, down).</summary>
        public void Saw(Vector3 her, float up)
        {
            long now = Environment.TickCount64;
            if (up < -FallRate || !float.IsNaN(_z) && now > _zAt && (_z - her.Z) * 1000f / (now - _zAt) > FallRate) CameDownFast = true;
            (_z, _zAt) = (her.Z, now);
        }

        /// <summary>Off the way: under Low, having come down fast to get there.</summary>
        public bool Below(Vector3 her) => her.Z < Low && CameDownFast;

        /// <summary>Whether a walk that stopped at <paramref name="her"/>, <paramref name="off"/> across, is short of the
        /// point: 2 m, as a planned walk's stick within that of its end ends it, or a metre under or over a point given with
        /// its height (at the foot of the steps it's up).</summary>
        public bool Short(Vector3 her, double off) => off >= 2 || toGiven && Math.Abs(her.Z - To.Z) >= 1;

        /// <summary>", up 5 metres", from as much as a planned way says it, where the point's height is given.</summary>
        public string RiseSaid(Vector3 her) => toGiven && Math.Abs(To.Z - her.Z) >= 1.5f
            ? $", {(To.Z > her.Z ? "up" : "down")} {Bearings.Metres(Math.Abs(To.Z - her.Z))}" : "";

        /// <summary>The point of the line nearest her.</summary>
        public Vector3 Nearest(Vector3 her, float backBy = 0)
        {
            var d = To - From;
            float len = new Vector2(d.X, d.Y).Length();
            if (len < 0.01f) return From;
            float along = ((her.X - From.X) * d.X + (her.Y - From.Y) * d.Y) / len - backBy;
            return From + d * Math.Clamp(along / len, 0, 1);
        }

        /// <summary>Whether she's on the stretch, near enough for its line to say anything about the way from her: across as
        /// near as a step's end counts as at its point (RoutePointOff), and on its level as far as the route gives it (else
        /// she's come down off it, or got here another way).</summary>
        public bool On(Vector3 her)
        {
            var near = Nearest(her);
            if (Flat(her, near) > RoutePointOff) return false;
            if (fromGiven) return Math.Abs(her.Z - (toGiven ? near.Z : From.Z)) < 2;
            return !toGiven || Math.Abs(her.Z - To.Z) < 2 + 2 * Flat(her, To);
        }

        /// <summary>A planned way too long to be the one that was walked: over twice what's left of the stretch, and over
        /// 10 m more (what the planner goes round people by).</summary>
        public bool TooFar(List<System.Numerics.Vector2> way, Vector3 her)
        {
            float left = Flat(her, To);
            return Length(her, way) > Math.Max(2 * left, left + 10);
        }
    }

    enum Set { Straight, Planned, Elsewhere }

    /// <summary>How far under a recorded stretch's own slope the model's floor may lie and she's walked over it: an edge
    /// (looked for only against the recorded line, which may have none there where her own line from beside it does), and a
    /// drop never walked over on the recording's word alone (OnFromDrop), as she may have flown or jumped it.</summary>
    const float RecordedEdge = 2f;

    /// <summary>How a recorded stretch is set out on: straight; planned as any walk, for someone standing on the line or a
    /// high drop the model has under it (a floor it lacks high up reads so too); or Elsewhere, she isn't on it, so the
    /// recording says nothing of the way from her. Where her own line to the point goes over an edge that the recorded one
    /// keeps clear of (a step ends up to 2.5 m from its point), onto the recorded one first.</summary>
    async Task<Set> SetOutAsync(Recorded way, Vector3 her, Bystanders people, CancellationToken ct, ulong origin)
    {
        if (!way.On(her))
        {
            WalkNote(string.Create(CultureInfo.InvariantCulture, $"go: not on the way as recorded, from {way.From.X:0.0},{way.From.Y:0.0} to {way.To.X:0.0},{way.To.Y:0.0}: planned from {her.X:0.0},{her.Y:0.0},{her.Z:0.0}"));
            return Set.Elsewhere;
        }
        if (HeedPeople && Others(people.To).Any(p => new Vector2(p.Vel.X, p.Vel.Y).Length() <= 0.3f && ToLine(her, way.To, p.Pos) < 0.8f + p.Wider
                && Flat(p.Pos, her) > 0.3f && Flat(p.Pos, way.To) < Flat(her, way.To) + 0.3f
                && p.Pos.Z > Math.Min(her.Z, way.To.Z) - 1.5f && p.Pos.Z < Math.Max(her.Z, way.To.Z) + 1.5f))
        {
            WalkNote("go: someone standing on the way as recorded: planned");
            way.Someone = true;
            return Set.Planned;
        }
        var on = way.Nearest(her);
        float off = Flat(her, on);
        var hers = await DropAsync(her, way.To);
        if (hers.Deep > RecordedEdge)
        {
            // (from her own height: the line's is only known at an end that gives it)
            var recorded = off > 0.3f ? await DropAsync(new Vector3(on.X, on.Y, her.Z), way.To) : hers;
            if (off > 0.3f && recorded.Deep <= RecordedEdge && (await DropAsync(her, new Vector3(on.X, on.Y, her.Z))).Deep <= RecordedEdge)
            {
                WalkNote(string.Create(CultureInfo.InvariantCulture, $"go: straight from her the model has {hers.Said}, and none on the way as recorded, {off:0.0} m off: onto it first"));
                way.SetsOut(her);
                if (await ToTheLineAsync(way, on, ct, origin) == Leg.Fell) way.Fell = true;   // (its height is what the walk on then goes by)
                return Set.Straight;
            }
            if (Math.Max(hers.Deep, recorded.Deep) > OnFromDrop)
            {
                var drop = recorded.Deep > hers.Deep ? recorded : hers;
                if (await LoadedAsync(way, her, drop, ct, origin) && MeIn(origin) is { } now) return way.Fell ? Set.Straight : await SetOutAsync(way, now, people, ct, origin);
                WalkNote($"go: the way as recorded has {drop.Said} in the model: planned");
                return Set.Planned;
            }
        }
        WalkNote(string.Create(CultureInfo.InvariantCulture, $"go: straight, as recorded from {way.From.X:0.0},{way.From.Y:0.0} to {way.To.X:0.0},{way.To.Y:0.0}: from {her.X:0.00},{her.Y:0.00},{her.Z:0.00}, {off:0.0} m off that line{(hers.Deep > 0.5f ? $"; the model has {hers.Said}" : "")}"));
        return Set.Straight;
    }

    /// <summary>A high drop on a recorded stretch that may only be a bridge not come yet: she came into the region under
    /// JustIn ago, or it's further off than what a region sends first (FarOff). Up to DropShy short of it, looking again as
    /// she goes, and a wait there of up to LoadWait; true once the model has a floor there (or she came down off the way).
    /// False where it's a drop still, or nothing says it might not be. The blind tester's trail: 3 s over a
    /// border the ground under a trestle bridge had come and the bridge 60 m on hadn't, so it was planned round, no way
    /// was found, and a teleport she hadn't asked for was tried. Walked straight at that same moment it would have held:
    /// the region has its bridge whether we've been sent it or not; the wait is for the drops that are real, flown or
    /// jumped when they were recorded.</summary>
    async Task<bool> LoadedAsync(Recorded way, Vector3 her, (float Deep, string Said, Vector3 First) drop, CancellationToken ct, ulong origin)
    {
        long InFor() => Environment.TickCount64 - _s.RegionSince;
        if (way.Waited || _ops.Client is not { } c || InFor() > JustIn && Flat(her, drop.First) < FarOff) return false;
        way.Waited = true;
        way.SetsOut(her);
        long start = Environment.TickCount64, movedAt = start;
        var (last, first) = (her, drop.First);
        Vector3? sent = null;
        WalkNote(string.Create(CultureInfo.InvariantCulture, $"go: the way as recorded has {drop.Said} in the model, the first {Flat(her, first):0} m on, {InFor() / 1000.0:0} s into the region: maybe not loaded, so up to it, looking again"));
        _say("A drop ahead, or something that hasn't loaded yet: going up to it to see.");
        while (true)
        {
            if (ct.IsCancellationRequested) return false;
            if (MeIn(origin) is { } at)
            {
                long now = Environment.TickCount64;
                if (Flat(at, last) > 0.3f) (last, movedAt) = (at, now);
                way.Saw(at, c.Self.Velocity.Z);
                if (way.Below(at)) { way.Fell = true; CancelAutoPilot(); return true; }
                var look = await DropAsync(at, way.To);
                if (ct.IsCancellationRequested) return false;
                if (look.Deep <= OnFromDrop)
                {
                    WalkNote(string.Create(CultureInfo.InvariantCulture, $"go: no drop there any more after {(now - start) / 1000.0:0.0} s, {InFor() / 1000.0:0} s into the region, from {at.X:0.0},{at.Y:0.0}"));
                    return true;
                }
                first = look.First;
                float left = Flat(at, first), room = left - DropShy;
                if (room > 1)
                {
                    var to = at + (first - at) * (room / left);
                    if (sent is not { } was || Flat(was, to) > 2)
                    {
                        sent = to;
                        var g = GlobalIn(to, origin);
                        AutoPilotTo(c, g.X, g.Y, at.Z, ct);
                    }
                }
                else if (sent != null) { sent = null; CancelAutoPilot(); }
                if (now - movedAt > LoadWait) break;
            }
            else if (Environment.TickCount64 - movedAt > LoadWait) break;
            await Task.Delay(300, CancellationToken.None);
        }
        CancelAutoPilot();
        WalkNote(string.Create(CultureInfo.InvariantCulture, $"go: a drop there still, {Flat(last, first):0} m ahead, {(Environment.TickCount64 - start) / 1000.0:0} s on"));
        return false;
    }

    /// <summary>LoadedAsync: how long after coming into a region its things may still be coming (ms); how far off they may
    /// not have come however long she's been in it; how far short of a drop she stands; how long she stands there (ms).</summary>
    const int JustIn = 45_000, LoadWait = 12_000;
    const float FarOff = 40f, DropShy = 4f;

    /// <summary>The deepest drop the model has under the straight line between two heights of her middle, and its words;
    /// 0 where there's no model to ask. First: where the way first goes over one of more than OnFromDrop.</summary>
    async Task<(float Deep, string Said, Vector3 First)> DropAsync(Vector3 from, Vector3 to)
    {
        if (WalkMode is not { } walk) return (0, "", to);
        float half = FeetZ?.Invoke() is { } feet && _ops.Me() is { } me ? Math.Clamp(me.Pos.Z - feet, 0.5f, 1.5f) : 0.95f;
        var got = await walk.DeepestOnWayAsync(new(from.X, from.Y, from.Z - half), new(to.X, to.Y, to.Z - half), OnFromDrop);
        return got is { } d ? (d.Deep, string.Create(CultureInfo.InvariantCulture, $"a drop of {d.Deep:0.0} m at {d.At.X:0.0},{d.At.Y:0.0}"), new(d.First.X, d.First.Y, d.First.Z)) : (0, "", to);
    }

    /// <summary>By the region's autopilot to a point of the recorded line a couple of metres off at most.</summary>
    async Task<Leg> ToTheLineAsync(Recorded way, Vector3 at, CancellationToken ct, ulong origin)
    {
        if (_ops.Client is not { } c || MeIn(origin) is not { } her) return Leg.Cancelled;
        const double there = 0.4;
        var g = GlobalIn(AimFor(at, origin, there), origin);
        AutoPilotTo(c, g.X, g.Y, her.Z, ct);
        float? under = FeetZ?.Invoke() is { } feet ? way.Low - (her.Z - feet) : null;
        return await LegAsync(at, there, ct, origin, fallUnder: under);
    }

    /// <summary>Stuck on a recorded stretch beside its line (a corner cut on from the point before, a post at a rail's end):
    /// back onto it, a metre back from where she stuck, to go on straight from there; once a stretch. Null where she
    /// was on it already, got no nearer it, or an edge lies between: something's on the line itself, so a way round it is
    /// planned.</summary>
    async Task<Leg?> BackOnLineAsync(Recorded way, CancellationToken ct, ulong origin)
    {
        if (way.WentBack || MeIn(origin) is not { } her) return null;
        way.WentBack = true;
        float off = Flat(her, way.Nearest(her));
        if (off < 0.4f) return null;
        var on = way.Nearest(her, backBy: 1f);
        if ((await DropAsync(her, new Vector3(on.X, on.Y, her.Z))).Deep > RecordedEdge) return null;
        WalkNote(string.Create(CultureInfo.InvariantCulture, $"go: {off:0.0} m off the way as recorded: back onto it at {on.X:0.00},{on.Y:0.00}, and on from there"));
        _say("Something's in the way; back onto the recorded way.");
        var got = await ToTheLineAsync(way, on, ct, origin);
        if (got != Leg.Stalled) return got;
        CancelAutoPilot();
        return MeIn(origin) is { } now && Flat(now, way.Nearest(now)) > off - 0.3f ? null : got;
    }
}
