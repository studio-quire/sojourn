using System.Numerics;
using Sojourn.Core.Agents;
using Sojourn.Session.Collision;

namespace Sojourn.Access.Walk;

/// <summary>
/// Paths around what's in the way (M3), for `//go`, walk to, follow and the assistant's walks: the local collision
/// model's solid triangles (the renderer out of sight: prims by their physics shapes, only what's been drawn) laid on
/// a grid of 0.25 m cells over the walk's area plus a margin, what stands between knee and head height as obstacles;
/// nearer than the body's half width to them is blocked, and A* across it (eight ways) pays more near walls so it keeps
/// to the middle of gaps; then pulled straight wherever a line keeps that room, leaving the corners as waypoints.
/// The floor under each cell is followed out from where the avatar stands (after a blind tester's walk in
/// a jazz club found no way): from a cell to its neighbour, the highest surface no more than a step up (Step) or a
/// short drop down (Drop) from its floor, the ground among them, so stairs, a stage's steps, a ramp and a building's
/// floor over sloping ground are walked, while a surface out of reach (a stage with no steps, a table) is an obstacle;
/// what the floor can't reach is blocked. A goal inside something, or out of reach, moves to a spot round it that can be
/// reached, looked for GoalReach past where its floor meets hers or past a thing's own reach, so in the middle of a wide
/// stage or by name to a big building too (until then within GoalReach of the goal itself, and only 4 m
/// round it was looked at for where the floors meet, so those were no way): for a thing the bit of its foot nearest
/// her, for a person or a point the spot nearest them where that's worth the walk (Worth). Written by Claude Opus 5.5.
/// People, when the caller gives them (a `//go`, walk to), are gone round too (Claude Fable 5.2): each a disc the path keeps off as it does a wall, wider for someone dancing, and those sitting counted
/// too (Claude Opus 5.5: Someone). Unlike a wall, a person never makes for no way:
/// where the only way is through someone (a doorway they stand in, a ring of people round the goal), or the way round
/// is much longer (ThroughPerson), the path stops short of them and says who (Plan.InWay).
/// Floors over one another (Claude Opus 5.5): the walk is planned over nodes, a floor over a cell, so a
/// cell can hold the ground floor and an upstairs over it, a balcony and the path under it, a bridge and the road
/// below (Floors). The floor followed across from a node to the next cell joins the node already there at that height
/// or starts one, and a step goes only where the floor goes; walls, room kept, people and stuck spots count per node,
/// the goal's floor is the one under its height, and a line pulled straight follows the floor as the walk will, so it
/// stays on the floors the path took and its corners lead up the stairs in order. With one floor a cell, as until then,
/// an upstairs over where the walk began was taken for the ground floor under it, and the stairs led nowhere.
/// </summary>
public sealed class PathPlanner
{
    readonly AgentSession _s;
    readonly LocalCollision _rays;

    public const float Cell = 0.25f;
    const float Margin = 12f, MaxSpan = 200f;
    const float Knee = 0.45f, Head = 1.8f;
    /// <summary>The body's half width: nearer than this to anything solid is blocked (a 0.8 m doorway still passes).</summary>
    const float Body = 0.3f;
    /// <summary>A narrower body, for a second plan where the planner's own finds no way to the goal's floor
    /// (PlanAsync's narrower): only a cell with something in the way over it is blocked, so a squeeze a cell wide passes.
    /// With the cells a quarter of a metre, Body keeps a path's middle 0.375 to 0.625 m from what it passes (a gap of
    /// 0.75 to 1.25 m, by how it lies across the cells), where Second Life's avatar is 0.6 m wide and 0.45 deep
    /// (llGetAgentSize; the viewer's DEFAULT_AGENT_WIDTH and DEPTH, fixed whatever the shape; its physics shape, which
    /// residents describe as a capsule, isn't documented): so a 0.6 to 0.75 m gap she walks through is too tight for
    /// the planner as often as not. This one lets a path's middle come within 0.125 to 0.375 m of something, a gap of
    /// 0.25 to 0.75 m, some of which she won't fit (the stuck handling marks it and goes round).</summary>
    const float NarrowBody = 0.1f;
    /// <summary>How much longer than the way to where the floors meet by steps (Plan.AtMeeting) and on to the goal a
    /// narrower body's way may be and still be taken instead.</summary>
    const float NarrowLonger = 10f;
    /// <summary>The room a path keeps from walls where there's that much (a corner closer than this was bumped).</summary>
    const float Room = 0.55f;
    /// <summary>Two floors over a cell nearer than this are one (what a body stands on is the same within a knee's height;
    /// a floor over another with room for the body between is always further).</summary>
    const float Same = Knee;

    public PathPlanner(AgentSession s, LocalCollision rays)
    {
        _s = s;
        _rays = rays;
    }

    /// <summary>A plan: the waypoints after the start (the last is the goal, or the nearest free spot to it), whether the
    /// straight line was clear anyway, its length.</summary>
    public sealed record Plan(List<Vector2> Waypoints, bool Direct, float Length, bool GoalMoved)
    {
        /// <summary>The floor's height at the start and at the last waypoint; FloorKnown: the model has what the start
        /// stands on (else the floor was carried on level from the feet given, and both heights are only that).</summary>
        public float StartFloor { get; init; }
        public float GoalFloor { get; init; }
        public bool FloorKnown { get; init; }
        /// <summary>The people (indices into those given) the way goes round, when they alone keep it from being
        /// straight; empty when things are in the way too, or nobody is.</summary>
        public IReadOnlyList<int> Around { get; init; } = Array.Empty<int>();
        /// <summary>The person the way is cut short at (its last waypoint StandOff from them; no waypoints when that's
        /// where the walk starts): the only way on is through them, or the way round is much longer.</summary>
        public int? InWay { get; init; }
        /// <summary>The way ends on the goal's own floor: the one under its height, or with none under it within a
        /// body's height (someone hovering, a floor the model hasn't got), one it could be standing on. False: that
        /// floor is out of reach from here, and the way ends as near as it goes on another (meaningful where FloorKnown).</summary>
        public bool OnGoalFloor { get; init; } = true;
        /// <summary>For a goal out of reach whose floor was followed out to hers: how far from the goal they meet, in
        /// metres (a stage's edge, a balcony's; 0 where that couldn't be told); null otherwise.</summary>
        public float? Meets { get; init; }
        /// <summary>The way ends a storey or more (Storey) under the goal's floor, and that floor meets hers only Far or
        /// more from the goal, or never (a thing's): under them rather than beside them, as in the room under someone
        /// upstairs whom only a teleporter or a balcony at the far end reaches. A walk to them takes it for no way (the
        /// teleport, as for a room upstairs behind a shut door); following walks on and says they're above.</summary>
        public bool Beneath { get; init; }
        /// <summary>Stuck spots of ours (Block) that counted as walls in this plan, where each was marked.</summary>
        public IReadOnlyList<Vector2> Spots { get; init; } = Array.Empty<Vector2>();
        /// <summary>How many of its nodes were land she may not enter (BanLines), counted as walls.</summary>
        public int ShutLand { get; init; }
        /// <summary>The way ends where the goal's floor meets hers by steps she may well climb (asked for by wayOn),
        /// not at the spot nearest the goal: a walk going on by the region from there sets out up those steps.</summary>
        public bool AtMeeting { get; init; }
        /// <summary>Planned for a narrower body (NarrowBody) than the planner's, where with its own the goal's floor was
        /// out of reach or there was no way at all: the way passes somewhere its own body doesn't fit, which the region
        /// may let her through (another person's steps on Second Life, cut off at their foot as too tight).</summary>
        public bool Narrow { get; init; }
        /// <summary>For each waypoint, the lowest floor the way crosses getting there from the one before (from the start,
        /// for the first): a walk more than a metre under it has come off the way (Commands' walk of a narrow way).</summary>
        public IReadOnlyList<float> Lows { get; init; } = Array.Empty<float>();
        /// <summary>The floor under the goal's height over its cell, as the model has it, whether or not the way reaches
        /// it (the why line's "the floor under the goal's height"); null with no height given or none there.</summary>
        public float? Under { get; init; }
    }

    /// <summary>A surface the model has over a cell: flat enough to stand on or not, its heights there, and its prim (a
    /// local id in the region with handle <paramref name="Region"/>: near a border a neighbour's prims reach in).</summary>
    public readonly record struct Surface(bool Flat, float Lo, float Hi, uint Prim, ulong Region);

    /// <summary>Why a plan has no way, or ends short of a goal out of reach, for a walk's log (Commands' and the
    /// assistant's walks put it in the session log, where a tester's log says why a walk on Second Life went as it did):
    /// what was found, from where to where, the feet given and the floor taken under them, the ground and what the model
    /// has over the start's cell; how far her floor was followed (floor nodes over cells, those she can get to); over
    /// the goal's cell the floors her walk reached and how each stood, the floor under the goal's height and what the
    /// model has there; where the goal's floor meets hers, how far from the goal, how far the goal's floor is over hers
    /// (Rise) and the highest step up on the way from where they meet (Climb: the goal's floor followed out comes down
    /// drops, and through cells too tight for her, before it meets one of hers she can get to, so its height where they
    /// meet is often hers already); where her walk stops short of the goal's floor there (Shut); and the stuck spots of
    /// ours that counted as walls (Plan.Spots).</summary>
    public sealed record Diagnosis(string What, Vector2 From, Vector2 To, float Feet, float StartFloor, float? Ground, IReadOnlyList<Surface> AtStart,
        int Nodes, int Cells, int AllCells, int Open, IReadOnlyList<string> GoalNodes, float? Under, IReadOnlyList<Surface> AtGoal,
        float? Meets, float? Rise, float? Climb, IReadOnlyList<Vector2> Spots, Shut? Shut = null);

    /// <summary>Where the floors meet, the goal's floor in the cell beside hers (At, its height Floor) and why her walk
    /// can't go on onto it: State, how her walk has it (too tight, something in the way over it, a stuck spot of ours, or
    /// no floor of hers at that height, with the floors it has there); Near, for too tight, what it's too near (a step up
    /// of so much beside it, a drop, something in the way beside it, or any of those a corner from it); What, the model's
    /// surfaces that are that (over it, or over the cell beside it). Only where they meet by steps (a drop is its own
    /// why). Another person's steps on Second Life were "cut off" with nothing to say which of these it was.</summary>
    public sealed record Shut(Vector2 At, float Floor, string State, string? Near, IReadOnlyList<Surface> What);

    /// <summary>Whether a plan can be asked for now (the view is up): a null plan then means there's no way.</summary>
    public bool CanAsk => _rays.Ready;

    /// <summary>Spots to treat as walls (where a walk got stuck), in the frame of the region they were marked in and only
    /// there, until they expire or she plans a way in another; with a height (the
    /// avatar's middle where it stuck), only on the floor it was walking.</summary>
    readonly List<(Vector2 At, float R, float? Z, long Until, ulong Region)> _blocked = new();

    /// <summary>Land she may not enter for certain (Walk/BanLand.cs SureIn), by region: a test of a point of its frame at
    /// a floor's height, counted as walls in a plan (never where she stands); null: none known there.</summary>
    public Func<ulong, Func<Vector2, float, bool>?>? BanLines { get; set; }

    public void Block(Vector2 at, float radius, TimeSpan forHowLong, float? z = null)
    {
        lock (_blocked) _blocked.Add((at, radius, z, Environment.TickCount64 + (long)forHowLong.TotalMilliseconds, _s.Region?.Handle ?? 0));
    }

    /// <summary>Every stuck spot taken back (a walk's first plan found no way with them counted: Commands.RouteAsync);
    /// how many there were.</summary>
    public int UnblockAll()
    {
        long now = Environment.TickCount64;
        lock (_blocked)
        {
            _blocked.RemoveAll(x => x.Until < now);
            int n = _blocked.Count;
            _blocked.Clear();
            return n;
        }
    }

    /// <summary>Every stuck spot taken out and handed over, to be put back (Restore) where a plan without them is no
    /// better (Commands.RouteAsync: a goal out of reach with them counted).</summary>
    public List<(Vector2 At, float R, float? Z, long Until, ulong Region)> TakeAll()
    {
        long now = Environment.TickCount64;
        lock (_blocked)
        {
            var all = _blocked.Where(x => x.Until >= now).ToList();
            _blocked.Clear();
            return all;
        }
    }

    public void Restore(IEnumerable<(Vector2 At, float R, float? Z, long Until, ulong Region)> spots)
    {
        lock (_blocked) _blocked.AddRange(spots);
    }

    /// <summary>A stuck spot marked at <paramref name="at"/> no longer counts (it shut her in: Commands' walk).</summary>
    public void Unblock(Vector2 at)
    {
        lock (_blocked) _blocked.RemoveAll(x => x.At == at);
    }

    /// <summary>A path from <paramref name="from"/> (feet at <paramref name="feet"/>) to <paramref name="to"/>, both in the
    /// agent's region frame; null when there's no way (or the view can't be asked). <paramref name="toZ"/>: the goal's
    /// height (a person's middle, a point given, for a thing where a body at its foot would have its middle), which picks
    /// the floor it's on where floors lie over one another: the floor under it within a body's height, else the highest
    /// at or under it, else the lowest (none: the floor nearest the start's); and tells a goal in a closed room of its own
    /// (no way) from one up on a stage beside this floor (the nearest spot below it). <paramref name="people"/>: where
    /// people are (their middles, standing or sitting) and how wide, for the way to go round them. <paramref name="thing"/>: the goal is a thing's,
    /// reaching this many metres across from the point given (its linked set's boxes), whose inside, closed all round as
    /// a room with no door is, is never a space of its own: the bit of its foot nearest her. <paramref name="why"/>: the
    /// reasons when there's no way or the goal is out of reach (the walk log has them either way).
    /// <paramref name="wayOn"/>: for a walk that goes on from its end by the region (Commands.OnFromAsync), a person or
    /// a point out of reach whose floor meets hers by steps she may well climb has the way end where they meet, not at
    /// the spot nearest it (Plan.AtMeeting). <paramref name="narrower"/>: where that finds no way to the goal's floor
    /// (none at all, or the goal out of reach on a floor of its own, or for a person or a point on its own), planned
    /// again for a narrower body (NarrowBody), whose way is taken where it gets her onto the goal's floor (Plan.Narrow);
    /// the reasons said are the first plan's.</summary>
    public async Task<Plan?> PlanAsync(Vector2 from, float feet, Vector2 to, IReadOnlySet<uint>? passable = null, CancellationToken ct = default,
        float? toZ = null, IReadOnlyList<Someone>? people = null, float? thing = null, Action<Diagnosis>? why = null, bool wayOn = false,
        bool narrower = false)
    {
        if (!_rays.Ready) return null;
        var lo = Vector2.Min(from, to) - new Vector2(Margin);
        var hi = Vector2.Max(from, to) + new Vector2(Margin);
        if (hi.X - lo.X > MaxSpan || hi.Y - lo.Y > MaxSpan)
        {
            // too far to plan in one go: the first stretch toward it
            var dir = Vector2.Normalize(to - from);
            return await PlanAsync(from, feet, from + dir * (MaxSpan / 2 - Margin), passable, ct, null, people, why: why);
        }
        var w = _s.Region;
        float? Ground(float x, float y) => w?.TerrainHeight(x, y);
        // near the ground the floor may follow it up and down hills; in a skybox, only a few storeys either way
        // (the ground not known yet there counts as near: Solve takes the floor as level where it isn't known)
        bool nearGround = Ground(from.X, from.Y) is not { } g0 || feet - g0 < 10f;
        float zMin = feet - 3, zMax = feet + 12;
        if (nearGround)
            for (float y = lo.Y; y <= hi.Y + 4; y += 4)
                for (float x = lo.X; x <= hi.X + 4; x += 4)
                    if (Ground(Math.Min(x, hi.X), Math.Min(y, hi.Y)) is { } g) { zMin = MathF.Min(zMin, g - 2); zMax = MathF.Max(zMax, g + 12); }
        var got = await _rays.SolidsAsync(new Vector3(lo, zMin), new Vector3(hi, zMax), passable, ct);
        if (got is not { } solids) return null;
        Diagnosis? found = null;
        var plan = await Task.Run(() => Solve(solids, from, feet, to, toZ, lo, hi, nearGround ? Ground : null, people, thing,
            d => found = d, wayOn), ct);
        // (the planner's body too wide for the way the region walks her: another person's steps on Second Life,
        // whose foot the planner found too tight while the region carried her up them every time. Only for a way onto the
        // goal's floor where the first had none: a way round, a stand-in on her own floor, are as the planner has them)
        if (narrower && (plan == null || plan.Beneath || plan.GoalMoved && plan.InWay == null && (!plan.OnGoalFloor || thing == null)))
        {
            var narrow = await Task.Run(() => Solve(solids, from, feet, to, toZ, lo, hi, nearGround ? Ground : null, people, thing,
                _ => { }, wayOn, NarrowBody), ct);
            // (not a way round far longer than walking to where the floors meet and up the steps there by the region: her
            // club's curved stairs on Second Life, steps of 0.53 m in the model, a point 3.5 m off up them
            // was "Walking 66 metres ...: 41 stretches", up other steps and back down these, stuck on the way)
            if (narrow is { FloorKnown: true, Beneath: false, InWay: null, OnGoalFloor: true }
                && (plan == null || plan.Beneath || !plan.OnGoalFloor || plan.GoalMoved && !narrow.GoalMoved)
                && !(plan is { AtMeeting: true } && narrow.Length > plan.Length + (plan.Meets ?? 0) + NarrowLonger))
                plan = narrow with { Narrow = true };
        }
        if (found is { } diagnosis)
        {
            if (WalkMode.Logging) WalkMode.Log(Say(diagnosis, (_, id) => $"#{id}"));
            why?.Invoke(diagnosis);
        }
        return plan;
    }

    /// <summary>A plan in a line, for a walk's log: from where (her feet) to where (the goal's height), and what came of
    /// it: no way, straight, or its stretches' corners, a goal out of reach and how far short the way ends, where it was
    /// cut short of someone (where they stand), and the floors at its two ends.</summary>
    public static string Line(Vector2 from, float feet, Vector2 to, float? toZ, Plan? plan, bool canAsk, IReadOnlyList<Someone>? people = null,
        int seated = 0)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        static string P(Vector2 p) => FormattableString.Invariant($"{p.X:0.00},{p.Y:0.00}");
        int dancing = people?.Count(p => p.R > PersonR) ?? 0;
        var who = new[] { seated > 0 ? $"{seated} seated" : null, dancing > 0 ? $"{dancing} dancing" : null }.OfType<string>().ToList();
        var line = string.Create(inv, $"plan from {P(from)} (feet {feet:0.00}) to {P(to)}{(toZ is { } z ? string.Create(inv, $" (height {z:0.00})") : "")}")
                   + (people is { Count: > 0 } ? $", {people.Count} people{(who.Count > 0 ? $" ({string.Join(", ", who)})" : "")}" : "") + ": ";
        if (plan == null) return line + (canAsk ? "no way" : "not asked (not in a region)");
        var floors = string.Create(inv, $"her floor {plan.StartFloor:0.00}, the end's {plan.GoalFloor:0.00}")
                     + (plan.FloorKnown ? "" : " (nothing under her in the model: carried on level)");
        if (plan.Direct && !plan.GoalMoved && plan.InWay == null) return line + $"straight; {floors}";
        line += $"{plan.Waypoints.Count} {(plan.Waypoints.Count == 1 ? "stretch" : "stretches")} by {string.Join(" ", plan.Waypoints.Select(P))}";
        if (plan.GoalMoved && plan.Waypoints.Count > 0)
            line += string.Create(inv, $"; the goal out of reach, the way ending {Vector2.Distance(plan.Waypoints[^1], to):0.0} m short of it")
                    + (plan.Meets is { } mt ? string.Create(inv, $" (the floors meet {mt:0.0} m from it{(plan.AtMeeting ? ": it ends there" : "")})") : "")
                    + (plan.OnGoalFloor ? "" : " on another floor");
        if (plan.InWay is { } w && people != null && w < people.Count)
            line += string.Create(inv, $"; cut short of someone at {people[w].At.X:0.0},{people[w].At.Y:0.0},{people[w].At.Z:0.0}{(people[w].R > PersonR ? " (dancing)" : "")}");
        if (plan.Around.Count > 0) line += $"; round {plan.Around.Count} of them";
        if (plan.Beneath) line += "; beneath the goal: no way";
        if (plan.Narrow) line += "; planned for a narrower body, the planner's own having no way onto the goal's floor (its why line says why)";
        return line + $"; {floors}{SpotsSaid(plan.Spots)}" + (plan.ShutLand > 0 ? $"; land she may not enter counted as walls ({plan.ShutLand * Cell * Cell:0} square metres)" : "");
    }

    /// <summary>Stuck spots of ours that counted as walls in a plan, for its line (none: nothing).</summary>
    static string SpotsSaid(IReadOnlyList<Vector2> spots) => spots.Count == 0 ? ""
        : $"; {spots.Count} stuck {(spots.Count == 1 ? "spot" : "spots")} of ours counted as walls, at "
          + string.Join(" ", spots.Select(p => FormattableString.Invariant($"{p.X:0.0},{p.Y:0.0}")));

    /// <summary>A diagnosis in a line, its things named by <paramref name="thing"/> (a prim's region handle and local id).</summary>
    public static string Say(Diagnosis d, Func<ulong, uint, string> thing)
    {
        static string F(float v) => v.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        static string P(Vector2 p) => FormattableString.Invariant($"{p.X:0.00},{p.Y:0.00}");
        string Surfaces(IReadOnlyList<Surface> list) => list.Count == 0 ? "nothing"
            : string.Join(", ", list.Select(s => $"{(s.Flat ? "flat" : "upright")} {F(s.Lo)}-{F(s.Hi)} {thing(s.Region, s.Prim)}"));
        var line = $"{d.What}, from {P(d.From)} to {P(d.To)}: feet {F(d.Feet)}, her floor {F(d.StartFloor)} (the ground {(d.Ground is { } g ? F(g) : "unknown")}; over her cell "
                   + $"{Surfaces(d.AtStart)}); {d.Nodes} floor nodes over {d.Cells} of {d.AllCells} cells, {d.Open} she can get to; over the goal's cell "
                   + (d.GoalNodes.Count > 0 ? $"her walk reaches {string.Join(", ", d.GoalNodes)}" : "no floor of hers")
                   + (d.Under is { } u ? $", the floor under the goal's height {F(u)}" : ", no floor under the goal's height")
                   + $" (the model has {Surfaces(d.AtGoal)})";
        if (d.Meets is { } m)
            line += m <= 0 ? "; where the goal's floor meets hers can't be told"
                : $"; the goal's floor meets hers {F(m)} m from it" + (d.Rise is { } r ? $", {F(MathF.Abs(r))} m {(r >= 0 ? "over" : "under")} hers" : "")
                  + (d.Climb is { } c && c > 0.05f && (d.Rise is not { } r2 || MathF.Abs(c - r2) > 0.05f) ? $", by steps up of at most {F(c)} m" : "");
        if (d.Shut is { } s)
            line += $"; her walk stops there: beside it the goal's floor at {P(s.At)} ({F(s.Floor)}) {s.State}" + (s.Near != null ? $", {s.Near}" : "")
                    + (s.What.Count > 0 ? $" ({Surfaces(s.What)})" : "");
        return line + SpotsSaid(d.Spots);
    }

    /// <summary>A step up the floor may take from one cell to the next (stairs, a kerb, a stage's steps), and how far
    /// down it may drop (off a step, a low stage); further down is an edge.</summary>
    const float Step = 0.4f, Drop = 1.2f;
    /// <summary>The floors meeting by steps up of at most this, the way there is taken to go on to the goal for a walk
    /// that goes on by the region (wayOn), though the planner can't take it: Second Life's avatar climbs more than Step,
    /// and the blind tester walks up another person's steps, 0.39 to 0.41 m in the model. Not a stage or a
    /// balcony's edge, which the walk would only be stopped at.</summary>
    const float WayOnClimb = 0.6f;
    /// <summary>How far a goal out of reach (inside a bar, on a stage with no steps) may be from its stand-in: this much
    /// past where its floor meets hers (a stage's edge) or past a thing's own reach, and as far from the goal itself
    /// where neither is known. Also how much further a spot nobody stands at may be than the nearest spot (Solve).</summary>
    public const float GoalReach = 6f;
    /// <summary>Plan.Beneath: a stand-in this much or more under the goal's floor is a storey under it, which a stage
    /// isn't (a stage a metre or two high, however wide, is walked to its foot); and its floor meeting hers this far or
    /// further from the goal is too far off for her to be beside them. Under that, she's walked under them as before
    /// one day (a balcony's edge, a pillar: until then 4 m was as far as where the floors meet was looked for).</summary>
    public const float Storey = 2.5f, Far = 4f;
    /// <summary>Where to take her for a person or a point out of reach (Solve): a metre nearer it is worth this many
    /// metres further to walk. A walk straight toward it is always worth it, a detour only for a good part of it: round
    /// a stage 14 m across (some 28 m further) to be 8 m nearer, and not to be 6 m nearer.</summary>
    const float Worth = 4f;
    /// <summary>A spot is at a thing's foot when the line on from it to the thing's middle leaves the floor she can walk
    /// within this far and never comes back to it (beside it, half a metre or so from it).</summary>
    const float FootBy = 0.5f;
    /// <summary>A person as the path sees them: a disc this wide round their middle, so with the body's own half width
    /// the path's line stays 0.75 m from it (two avatars touch at about 0.6 to 0.75), and a metre where there's room.</summary>
    public const float PersonR = 0.45f;
    /// <summary>Someone dancing (Commands.WalkPeople.cs tells): a dance carries the hips and arms well off the spot the
    /// region has them at, so a way 0.75 m from their middle went visibly through them (a blind tester's friend at clubs
    /// and ballrooms). This disc keeps the line 1.05 m off, 1.3 m where there's room.</summary>
    public const float DancerR = 0.75f;

    /// <summary>Someone a way goes round: their middle and the disc they take up (PersonR, DancerR).</summary>
    public readonly record struct Someone(Vector3 At, float R = PersonR);
    /// <summary>How far short of someone in the way a path cut at them ends (as a walk to a person stops).</summary>
    public const float StandOff = 1.5f;
    /// <summary>What going through someone costs the search, in cells: paid once, on stepping from clear of people to
    /// too near one (so once for a person, or for a knot of people standing together, however the way would cross
    /// them). With what being that near anything costs, a way round is walked up to 10 to 12 m longer than the way
    /// through, and past that the path ends short of them (asked directly, a wall across the way: someone in the
    /// middle of its metre-wide doorway, round the wall's end is walked at 11.3 m further and not at 12.2; someone
    /// to one side of a doorway 1.5 m wide, whom the way would only brush, at 10.4 and not at 11.3). Until the
    /// evening of one day it was 30 for each cell too near someone: some 45 m for a way through a person's
    /// middle, a long way to send her round for one person who'll likely have moved on, and 8 m for a way that
    /// brushed a single cell of theirs.</summary>
    const float ThroughPerson = 38f;

    /// <summary>Whether a body standing on a floor at <paramref name="floor"/> has its middle at <paramref name="z"/>
    /// (give or take: someone on that floor, not on one over or under it).</summary>
    static bool StandsOn(float z, float floor) => z >= floor - 0.3f && z <= floor + 2.6f;

    Plan? Solve(Solids solids, Vector2 from, float feet, Vector2 to, float? toZ, Vector2 lo, Vector2 hi, Func<float, float, float?>? ground,
        IReadOnlyList<Someone>? people, float? thing, Action<Diagnosis> why, bool wayOn = false, float body = Body)
    {
        var tris = solids.Triangles;
        int nx = (int)MathF.Ceiling((hi.X - lo.X) / Cell), ny = (int)MathF.Ceiling((hi.Y - lo.Y) / Cell);
        int cells = nx * ny;
        // what stands over each cell, a list per cell: each triangle's heights over it, whether it's flat enough to
        // stand on (its top a floor the walk may step onto), and whether it faces up (a floor's top, not a ceiling)
        var head = new int[cells];
        Array.Fill(head, -1);
        var links = new List<int>();
        var los = new List<float>();
        var his = new List<float>();
        var flats = new List<bool>();
        var ups = new List<bool>();
        var owners = new List<int>();   // (each span's triangle, whose prim and region the walk's log of why names)
        for (int t = 0; t + 2 < tris.Count; t += 3)
        {
            Vector3 a = tris[t], b = tris[t + 1], c = tris[t + 2];
            var n = Vector3.Cross(b - a, c - a);
            float len = n.Length();
            if (len < 1e-9f) continue;
            float up = MathF.Abs(n.Z / len);
            float tzLo = MathF.Min(a.Z, MathF.Min(b.Z, c.Z)), tzHi = MathF.Max(a.Z, MathF.Max(b.Z, c.Z));
            // where it lies across the grid: nudged 2 mm back from the way it faces and over a cell only if it reaches
            // half a millimetre into it, so a wall's side lying on a cell's edge counts in the cell the wall stands in
            // and not the free one beside it (2026-11-11: builds and walks on round numbers put a stairwell's walls on
            // cell edges, and a stair a metre wide between them came out with no cell a body fits in)
            var back = new Vector2(n.X, n.Y) * (-0.002f / len);
            Vector2 a2 = new Vector2(a.X, a.Y) + back, b2 = new Vector2(b.X, b.Y) + back, c2 = new Vector2(c.X, c.Y) + back;
            int i0 = Math.Max(0, (int)((MathF.Min(a2.X, MathF.Min(b2.X, c2.X)) - lo.X) / Cell)), i1 = Math.Min(nx - 1, (int)((MathF.Max(a2.X, MathF.Max(b2.X, c2.X)) - lo.X) / Cell));
            int j0 = Math.Max(0, (int)((MathF.Min(a2.Y, MathF.Min(b2.Y, c2.Y)) - lo.Y) / Cell)), j1 = Math.Min(ny - 1, (int)((MathF.Max(a2.Y, MathF.Max(b2.Y, c2.Y)) - lo.Y) / Cell));
            if (i0 > i1 || j0 > j1) continue;
            for (int j = j0; j <= j1; j++)
                for (int i = i0; i <= i1; i++)
                {
                    var c0 = new Vector2(lo.X + i * Cell, lo.Y + j * Cell);
                    if (!Overlaps(a2, b2, c2, c0 + new Vector2(0.0005f), c0 + new Vector2(Cell - 0.0005f))) continue;
                    // its heights over this cell: a floor's, its plane at the cell's corners, within the triangle's own
                    // (a long sloping roof or ramp spans metres, but little over one cell); anything steeper, the part
                    // of it over the cell (SpanOver). Until lately an upright one stood over every cell it crossed
                    // with all its height: a stair's side, foot to top, was a wall 2.2 m high at its foot as at its top
                    // (the blind tester's partner's steps on Second Life: "upright 52.12-54.32" beside their foot at
                    // the deck's 52.41, and the same over a cell 1.4 m up them, where the deck's floor was cut off)
                    float zl = tzLo, zh = tzHi;
                    if (up >= 0.7f)
                    {
                        float Z(float x, float y) => a.Z - (n.X * (x - a.X) + n.Y * (y - a.Y)) / n.Z;
                        float z00 = Z(c0.X, c0.Y), z10 = Z(c0.X + Cell, c0.Y), z01 = Z(c0.X, c0.Y + Cell), z11 = Z(c0.X + Cell, c0.Y + Cell);
                        zl = Math.Clamp(MathF.Min(MathF.Min(z00, z10), MathF.Min(z01, z11)), tzLo, tzHi);
                        zh = Math.Clamp(MathF.Max(MathF.Max(z00, z10), MathF.Max(z01, z11)), tzLo, tzHi);
                    }
                    else if (SpanOver(new(a2, a.Z), new(b2, b.Z), new(c2, c.Z), c0 + new Vector2(0.0005f), c0 + new Vector2(Cell - 0.0005f)) is { } over)
                        (zl, zh) = over;
                    int k = j * nx + i;
                    links.Add(head[k]);
                    head[k] = los.Count;
                    los.Add(zl);
                    his.Add(zh);
                    flats.Add(up >= 0.7f);
                    ups.Add(n.Z > 0);
                    owners.Add(t / 3);
                }
        }
        // (as arrays: every step of the floor-following reads them)
        var link = links.ToArray();
        var spanLo = los.ToArray();
        var spanHi = his.ToArray();
        var flat = flats.ToArray();
        var faceUp = ups.ToArray();
        // the ground's height under each cell, asked once (+infinity: not known there)
        var groundZ = new float[ground != null ? cells : 0];
        Array.Fill(groundZ, float.NaN);
        float? GroundAt(int k)
        {
            if (ground == null) return null;
            float v = groundZ[k];
            if (float.IsNaN(v)) groundZ[k] = v = ground(lo.X + (k % nx + 0.5f) * Cell, lo.Y + (k / nx + 0.5f) * Cell) ?? float.PositiveInfinity;
            return float.IsPositiveInfinity(v) ? null : v;
        }
        // a cell's floor coming from a neighbour's at f: the highest surface (or the ground) within a step up and a drop
        // down; none: out of reach from there. Level: nothing known under the avatar (flying, hovering, on what the model
        // hasn't got), so the floor goes on at its height wherever nothing else is in reach, as a walk in the air
        bool level = false;
        float? FloorFrom(int k, float f)
        {
            float best = level ? f : float.NegativeInfinity;
            // near the ground: where its height isn't known yet (a patch not sent), the floor goes on level
            if (ground != null) { var g = GroundAt(k) ?? f; if (g <= f + Step && g >= f - Drop) best = g; }
            for (int e = head[k]; e >= 0; e = link[e])
                if (flat[e] && spanHi[e] <= f + Step && spanHi[e] >= f - Drop && spanHi[e] > best) best = spanHi[e];
            return best > float.NegativeInfinity ? best : null;
        }
        // something in the body's height band over a floor at f: a wall crossing it, a table top within it
        bool Obstructed(int k, float f)
        {
            float sLo = f + Knee, sHi = f + Head;
            for (int e = head[k]; e >= 0; e = link[e])
                if (spanHi[e] >= sLo && spanLo[e] <= sHi) return true;
            return false;
        }
        // the floor under a point at height z, whether or not the walk reaches it: the highest surface facing up (or the
        // ground) a little above it to 2.5 m below (a person's middle, a thing on it, a point on the ground). A ceiling's
        // underside is no floor: a light hung just under it is in the room below, not on the floor upstairs
        float? SurfaceUnder(int k, float z)
        {
            float gf = float.NegativeInfinity;
            if (GroundAt(k) is { } gg && gg <= z + 0.2f && gg >= z - 2.5f) gf = gg;
            for (int e = head[k]; e >= 0; e = link[e])
                if (flat[e] && faceUp[e] && spanHi[e] <= z + 0.2f && spanHi[e] >= z - 2.5f && spanHi[e] > gf) gf = spanHi[e];
            return gf > float.NegativeInfinity ? gf : null;
        }

        (int, int) CellOf(Vector2 p) => (Math.Clamp((int)((p.X - lo.X) / Cell), 0, nx - 1), Math.Clamp((int)((p.Y - lo.Y) / Cell), 0, ny - 1));
        Vector2 Centre(int i, int j) => new(lo.X + (i + 0.5f) * Cell, lo.Y + (j + 0.5f) * Cell);
        var (si, sj) = CellOf(from);
        var (gi, gj) = CellOf(to);

        // the floor followed out from where the avatar stands (four ways), a node for each floor reached over a cell: one
        // that can't be reached is as good as solid, and so is one with something in the way over its floor (the floor
        // goes no further from there)
        int count = 0, cap = cells + cells / 8 + 16;
        var nodeCell = new int[cap];
        var nodeFloor = new float[cap];
        var nodeNext = new int[cap * 4];
        var nodeSolid = new bool[cap];
        var firstAt = new int[cells];
        var sameCell = new int[cap];   // the cell's node made before this one (each cell's list, newest first)
        Array.Fill(firstAt, -1);
        int Add(int k, float f)
        {
            if (count == nodeCell.Length)
            {
                int more = count + count / 2;
                Array.Resize(ref nodeCell, more);
                Array.Resize(ref nodeFloor, more);
                Array.Resize(ref nodeNext, more * 4);
                Array.Resize(ref nodeSolid, more);
                Array.Resize(ref sameCell, more);
            }
            nodeCell[count] = k;
            nodeFloor[count] = f;
            sameCell[count] = firstAt[k];
            firstAt[k] = count;
            nodeNext.AsSpan(count * 4, 4).Fill(Floors.None);
            return count++;
        }
        var queue = new Queue<int>();
        int sc = sj * nx + si;
        // (the feet as walk mode reckons them can be a little off either way: the floor under them within reach of it)
        int start;
        if (FloorFrom(sc, feet + 0.4f) is { } f0 && f0 >= feet - 0.5f) start = Add(sc, f0);
        else { start = Add(sc, feet); level = true; }
        queue.Enqueue(start);
        while (queue.TryDequeue(out int n))
        {
            int k = nodeCell[n];
            float f = nodeFloor[n];
            if (n != start && Obstructed(k, f)) { nodeSolid[n] = true; continue; }
            int i = k % nx, j = k / nx;
            for (int d = 0; d < 4; d++)
            {
                int ii = i + (d == 0 ? 1 : d == 1 ? -1 : 0), jj = j + (d == 2 ? 1 : d == 3 ? -1 : 0);
                if (ii < 0 || jj < 0 || ii >= nx || jj >= ny) { nodeNext[n * 4 + d] = Floors.OffGrid; continue; }
                int kk = jj * nx + ii;
                if (FloorFrom(kk, f) is not { } fk) continue;
                int m = firstAt[kk];
                while (m >= 0 && MathF.Abs(nodeFloor[m] - fk) >= Same) m = sameCell[m];
                if (m < 0) { m = Add(kk, fk); queue.Enqueue(m); }
                nodeNext[n * 4 + d] = m;
            }
        }
        var fl = new Floors(nx, ny, count, nodeCell, nodeFloor, nodeNext, out var renumbered);
        int nodes = fl.Count;
        var floor = fl.FloorOf;
        var solid = new bool[nodes];
        for (int n = 0; n < count; n++) solid[renumbered[n]] = nodeSolid[n];
        start = renumbered[start];
        float startFloor = floor[start];
        long now = Environment.TickCount64;
        var spotted = new bool[nodes];   // (solid by a stuck spot alone, for the walk's log of why)
        var stuckSpots = new List<Vector2>();
        // a stuck spot: the cells whose middles are within its radius, but never where she stands now (her body's width and
        // a cell). Counted in whole cells from the spot's own cell, a spot 0.7 m ahead reached about 0.9 m back, over
        // where she stood when it was marked and the cells either side: planned again from there, she was shut in, one
        // node she could get to, and the walk's first stick was "no way" (the scripted test's wall put across
        // a walk; the blind tester's walk at 17:36 one day went the same way, stuck once and then no way, which
        // this may have been)
        lock (_blocked)
        {
            _blocked.RemoveAll(x => x.Until < now || x.Region != solids.Region);
            foreach (var (spot, r, z, _, _) in _blocked)
            {
                int ci = (int)((spot.X - lo.X) / Cell), cj = (int)((spot.Y - lo.Y) / Cell), cr = (int)MathF.Ceiling(r / Cell) + 1;
                bool counted = false;
                for (int j = cj - cr; j <= cj + cr; j++)
                    for (int i = ci - cr; i <= ci + cr; i++)
                        if (i >= 0 && j >= 0 && i < nx && j < ny && Vector2.Distance(Centre(i, j), spot) <= r && Vector2.Distance(Centre(i, j), from) > Body + Cell)
                            for (int m = fl.First[j * nx + i]; m < fl.First[j * nx + i + 1]; m++)
                                if (!solid[m] && (z is not { } zz || StandsOn(zz, floor[m]))) solid[m] = spotted[m] = counted = true;
                if (counted) stuckSpots.Add(spot);
            }
        }
        // land she may not enter (a ban line), as walls: the region would push her back at its edge (Walk/BanLand.cs)
        var closed = new bool[nodes];
        int closedNodes = 0;
        if (BanLines?.Invoke(solids.Region) is { } shutLand)
            for (int j = 0; j < ny; j++)
                for (int i = 0; i < nx; i++)
                {
                    var cc = Centre(i, j);
                    if (Vector2.Distance(cc, from) <= Body + Cell) continue;
                    for (int m = fl.First[j * nx + i]; m < fl.First[j * nx + i + 1]; m++)
                        if (!solid[m] && shutLand(cc, floor[m])) { solid[m] = closed[m] = true; closedNodes++; }
                }

        // people on a floor (their middle within a body's height of it, standing or sitting): that floor's nodes under
        // each one's disc
        bool[]? stood = null;
        if (people != null)
            foreach (var (stands, r) in people)
            {
                int ci = (int)MathF.Floor((stands.X - lo.X) / Cell), cj = (int)MathF.Floor((stands.Y - lo.Y) / Cell), cr = (int)MathF.Ceiling(r / Cell);
                for (int j = cj - cr; j <= cj + cr; j++)
                    for (int i = ci - cr; i <= ci + cr; i++)
                    {
                        if (i < 0 || j < 0 || i >= nx || j >= ny || Vector2.Distance(Centre(i, j), new Vector2(stands.X, stands.Y)) > r) continue;
                        for (int m = fl.First[j * nx + i]; m < fl.First[j * nx + i + 1]; m++)
                            if (!solid[m] && StandsOn(stands.Z, floor[m])) (stood ??= new bool[nodes])[m] = true;
                    }
            }
        bool StoodAt(Someone p)
        {
            if (stood == null) return false;
            var (i, j) = CellOf(new Vector2(p.At.X, p.At.Y));
            for (int m = fl.First[j * nx + i]; m < fl.First[j * nx + i + 1]; m++)
                if (stood[m] && StandsOn(p.At.Z, floor[m])) return true;
            return false;
        }

        // how far each node is from anything solid on its floor; too close for the avatar's body is blocked, and the path
        // keeps to the middle of what it passes through where there's room (a corner shaved too close is bumped). People
        // count for the room kept (clear) and for where the path goes (blocked), but not for what can be got to at all
        // (hard: things only), so someone standing in the only doorway doesn't make the room behind them a closed one
        var clearOfThings = fl.Clearance(solid);
        var clear = clearOfThings;
        if (stood != null)
        {
            var both = (bool[])solid.Clone();
            for (int m = 0; m < nodes; m++) if (stood[m]) both[m] = true;
            clear = fl.Clearance(both);
        }
        var hard = new bool[nodes];
        var blocked = new bool[nodes];
        // (a narrower body nearer things, never nearer people: what she brushes past there is someone)
        for (int m = 0; m < nodes; m++) { hard[m] = clearOfThings[m] < body; blocked[m] = clear[m] < body || clear[m] < clearOfThings[m] && clear[m] < Body; }
        // standing against a wall: the floor around the start is free (else nothing could leave it). Standing right by
        // someone, those cells that take her no nearer them than she is: she leaves away from them, not brushing past
        bool TowardSomeone(Vector2 cell)
        {
            foreach (var p in people!)
            {
                var them = new Vector2(p.At.X, p.At.Y);
                float gap = Vector2.Distance(cell, them);
                if (gap < p.R + Body + Cell && gap < Vector2.Distance(from, them) - 0.01f && StoodAt(p)) return true;
            }
            return false;
        }
        int near = (int)MathF.Ceiling(Body / Cell) + 1;
        for (int dj = -near; dj <= near; dj++)
            for (int di = -near; di <= near; di++)
            {
                int i = si + di, j = sj + dj;
                if (i < 0 || j < 0 || i >= nx || j >= ny) continue;
                for (int m = fl.First[j * nx + i]; m < fl.First[j * nx + i + 1]; m++)
                {
                    if (solid[m] || MathF.Abs(floor[m] - startFloor) > Drop) continue;
                    hard[m] = false;
                    blocked[m] = stood != null && clear[m] < Body && TowardSomeone(Centre(i, j));
                }
            }
        hard[start] = blocked[start] = false;
        // (too near someone, as against too near a thing: what the search pays ThroughPerson for. A spot against a thing
        // is entered only off an edge, landing beside a stage: someone standing there nearer than the stage's side is
        // stepped in among too)
        bool[]? byPeople = null;
        if (stood != null)
        {
            byPeople = new bool[nodes];
            for (int m = 0; m < nodes; m++) byPeople[m] = blocked[m] && (!hard[m] || clear[m] < clearOfThings[m]);
        }
        // where a body can get to from here (as A* moves; four ways reach what its eight do, since a diagonal is only
        // taken past two corners it could step into)
        var open = new bool[nodes];
        open[start] = true;
        queue.Enqueue(start);
        while (queue.TryDequeue(out int n))
            for (int d = 0; d < 4; d++)
            {
                int m = fl.Next[n * 4 + d];
                if (m < 0 || open[m] || !fl.Enters(n, m, false, hard, solid)) continue;
                open[m] = true;
                queue.Enqueue(m);
            }

        int CellNode(int m) => fl.CellOf[m];
        Vector2 At(int m) => Centre(CellNode(m) % nx, CellNode(m) / nx);
        // the goal's floor: where it has a height, the floor under that (the goal upstairs or on the ground floor under
        // it), and none there if the walk doesn't reach that floor over this cell. With nothing under the height within a
        // body's (a thing's middle high in a tower, a light hung from a ceiling, someone hovering), the highest floor
        // reached there at or under it, else the lowest; with no height, the floor nearest the start's
        int gCell = gj * nx + gi;
        float? under = toZ is { } tz0 ? SurfaceUnder(gCell, tz0) : null;
        int goal = -1;
        if (under is { } u)
        {
            for (int m = fl.First[gCell]; m < fl.First[gCell + 1]; m++)
                if (goal < 0 || MathF.Abs(floor[m] - u) < MathF.Abs(floor[goal] - u)) goal = m;
            if (goal >= 0 && !level && MathF.Abs(floor[goal] - u) >= Same) goal = -1;
        }
        else if (toZ is { } tz1)
        {
            for (int m = fl.First[gCell]; m < fl.First[gCell + 1]; m++)
                if (floor[m] <= tz1 + 0.2f && (goal < 0 || floor[m] > floor[goal])) goal = m;
            if (goal < 0)
                for (int m = fl.First[gCell]; m < fl.First[gCell + 1]; m++)
                    if (goal < 0 || floor[m] < floor[goal]) goal = m;
        }
        else
            for (int m = fl.First[gCell]; m < fl.First[gCell + 1]; m++)
                if (goal < 0 || MathF.Abs(floor[m] - startFloor) < MathF.Abs(floor[goal] - startFloor)) goal = m;
        // the floor a stand-in is sought on, if one is needed: the goal's own; none known (a height with nothing under it
        // over a cell the floor never reached), any
        float? want = under ?? (goal >= 0 ? floor[goal] : toZ == null ? startFloor : null);

        // where the goal's floor meets hers, for a goal out of reach: its floor followed out (up a step, down any drop to
        // 10 m) to the first cell where hers is beside it, stepping across or down (a stage with no steps, a balcony over
        // the ground), and how far that is from the goal, in cells; a goal inside something (a block, a chair someone
        // sits on) is followed out through it to the floor round it first, and through a wall it touches too, so a sofa
        // against a closed room's wall meets the floor outside. Hers is only where she can get to (a crack too narrow
        // for her behind a stage isn't). 0 where it can't be told (nothing under the goal's height, a space too small
        // to stand in). Null: it never does, the goal is in a space of its own (a room behind a closed door, a pen, a
        // room upstairs whose door is shut, a closed box in the air within the heights planned, some 12 m over the
        // ground or her feet, or hers is one; a skybox higher up isn't in the plan at all, and the way goes to the ground
        // under it). As far as the grid goes: until lately only 4 m round the goal, and a goal in the middle of a
        // wide stage was taken for one in a closed room.
        // With maxDrop, followed out only by steps down of at most that and met only so: where it meets hers by steps
        // (another person's steps), which can be further than an edge it drops off onto hers
        // (for the log: how far the goal's floor is over hers where they meet, and the highest step up on the way; and
        // where: her node there, and the goal's floor in the cell beside it, which her walk doesn't go on onto).
        // Each floor it comes to over a cell is followed on, as the walk's nodes are: until lately a cell was taken
        // once, at the first floor to reach it, so off a platform's far edge down to the ground and round under a deck
        // came before down the steps onto it, the deck's cells were taken for the ground under them, and the goal's
        // floor never met hers ("no way: the goal is in a space of its own" for a platform up steps from a deck 2.3 m
        // over the ground, with the ground in reach of the search; met at the steps' foot with it 20 m down)
        float? meets = null, meetRise = null, meetClimb = null;
        int meetNode = -1, meetCell = -1;
        float meetFloor = 0;
        float? Meets(int g, float z, float maxDrop = float.PositiveInfinity)
        {
            if (SurfaceUnder(g, z) is not { } gf) return 0;
            bool inside = Obstructed(g, gf);
            // the goal's floor over each cell it's followed to, a state for each floor over one (within Same: the same
            // floor), each cell's a list newest first; and the highest drop on the way out there: a step up, coming back
            var stCell = new List<int>();
            var stFloor = new List<float>();
            var stClimb = new List<float>();
            var stNext = new List<int>();
            var firstSt = new int[cells];
            Array.Fill(firstSt, -1);
            int State(int k, float f, float c)
            {
                stCell.Add(k); stFloor.Add(f); stClimb.Add(c); stNext.Add(firstSt[k]);
                return firstSt[k] = stCell.Count - 1;
            }
            bool Seen(int k, float f)
            {
                for (int s = firstSt[k]; s >= 0; s = stNext[s]) if (MathF.Abs(stFloor[s] - f) < Same) return true;
                return false;
            }
            int gi0 = g % nx, gj0 = g / nx;
            var q = new Queue<int>();
            q.Enqueue(State(g, gf, 0));
            while (q.TryDequeue(out int st))
            {
                int k = stCell[st], i = k % nx, j = k / nx;
                float f = stFloor[st], c = stClimb[st];
                bool through = inside && Obstructed(k, f);   // (still in what the goal is inside)
                for (int d = 0; d < 4; d++)
                {
                    int ii = i + (d == 0 ? 1 : d == 1 ? -1 : 0), jj = j + (d == 2 ? 1 : d == 3 ? -1 : 0);
                    if (ii < 0 || jj < 0 || ii >= nx || jj >= ny) continue;
                    int kk = jj * nx + ii;
                    float best = float.NegativeInfinity;
                    if (GroundAt(kk) is { } g2 && g2 <= f + Step) best = g2;
                    for (int e = head[kk]; e >= 0; e = link[e])
                        if (flat[e] && spanHi[e] <= f + Step && spanHi[e] > best) best = spanHi[e];
                    if (best > float.NegativeInfinity && Seen(kk, best)) continue;
                    // stepping across or down into this space: they meet at an edge (a floor the walk reaches here, and not
                    // one under this space's own, as the ground floor is under a room upstairs)
                    for (int m = fl.First[kk]; m < fl.First[kk + 1]; m++)
                        if (open[m] && floor[m] <= f + Step && floor[m] >= best - Same && f - floor[m] <= maxDrop)
                        {
                            (meetRise, meetClimb) = (gf - floor[m], MathF.Max(c, f - floor[m]));
                            (meetNode, meetCell, meetFloor) = (m, k, f);
                            return MathF.Sqrt((ii - gi0) * (ii - gi0) + (jj - gj0) * (jj - gj0));
                        }
                    if (best == float.NegativeInfinity || f - best > MathF.Min(10, maxDrop) || !through && Obstructed(kk, best)) continue;
                    q.Enqueue(State(kk, best, MathF.Max(c, f - best)));
                }
            }
            return stCell.Count >= 16 ? null : 0;   // (smaller: the inside of something, not a place to stand)
        }
        // what the model has over a cell between two heights, the nearest the middle first, the first few: each surface
        // once a prim (its lowest and highest over the cell), as a mesh floor is many triangles
        // (a triangle's prim, and the region whose local id that is)
        (uint Prim, ulong Region) Owner(int tri)
        {
            ulong region = solids.Region;
            foreach (var (fromTri, r) in solids.Holders) if (tri >= fromTri) region = r;
            return (tri < solids.Prims.Count ? solids.Prims[tri] : 0, region);
        }
        List<Surface> Spans(int k, float zLo, float zHi)
        {
            var by = new Dictionary<((uint, ulong), bool), Surface>();
            for (int e = head[k]; e >= 0; e = link[e])
            {
                if (spanHi[e] < zLo || spanLo[e] > zHi) continue;
                var owner = Owner(owners[e]);
                var key = (owner, flat[e]);
                by[key] = by.TryGetValue(key, out var s) ? s with { Lo = MathF.Min(s.Lo, spanLo[e]), Hi = MathF.Max(s.Hi, spanHi[e]) }
                    : new Surface(flat[e], spanLo[e], spanHi[e], owner.Prim, owner.Region);
            }
            float mid = (zLo + zHi) / 2;
            return by.Values.OrderBy(s => MathF.Min(MathF.Abs(s.Hi - mid), MathF.Abs(s.Lo - mid))).Take(5).ToList();
        }
        List<string> Nodes(int k)
        {
            var list = new List<string>();
            for (int m = fl.First[k]; m < fl.First[k + 1]; m++)
                list.Add(FormattableString.Invariant($"{floor[m]:0.00}") + (spotted[m] ? " (a stuck spot of ours)" : closed[m] ? " (land she may not enter)" : solid[m] ? " (something in the way over it)"
                    : !open[m] ? (hard[m] ? " (too tight)" : " (cut off)") : " (open)"));
            return list;
        }
        // what's beside a node across one of its sides that it's too near: a side the floor doesn't go on from (a step up
        // too high, a drop past Drop), or a node there with something in the way over it
        (string Near, List<Surface> What)? Beside(int n, int k, int d)
        {
            int i = k % nx + (d == 0 ? 1 : d == 1 ? -1 : 0), j = k / nx + (d == 2 ? 1 : d == 3 ? -1 : 0);
            if (i < 0 || j < 0 || i >= nx || j >= ny) return null;
            int kk = j * nx + i, m = fl.Next[n * 4 + d];
            float f = floor[n];
            if (m >= 0)
                return closed[m] ? ("beside land she may not enter", new List<Surface>())
                    : solid[m] && !spotted[m] ? ("beside something in the way", Spans(kk, floor[m] + Knee, floor[m] + Head)) : null;
            if (m != Floors.None) return null;
            // (the lowest floor too high to step up onto, else the highest under the drop)
            float up = float.PositiveInfinity, down = GroundAt(kk) is { } g && g < f - Drop ? g : float.NegativeInfinity;
            for (int e = head[kk]; e >= 0; e = link[e])
                if (flat[e])
                {
                    if (spanHi[e] > f + Step && spanHi[e] <= f + Head) up = MathF.Min(up, spanHi[e]);
                    else if (spanHi[e] < f - Drop) down = MathF.Max(down, spanHi[e]);
                }
            if (up < float.PositiveInfinity) return (FormattableString.Invariant($"beside a step up of {up - f:0.00} m"), Spans(kk, up - 0.05f, up));
            if (down > float.NegativeInfinity) return (FormattableString.Invariant($"beside a drop of {f - down:0.00} m"), new List<Surface>());
            return ("beside a side with no floor", new List<Surface>());
        }
        // where the floors meet, the goal's floor in the cell beside hers and how her walk has it (for the log)
        Shut? ShutWhere()
        {
            // (only where they meet by steps: met by a drop, the drop is why, and what's beside the cell under it isn't)
            if (meetCell < 0 || meetClimb is not { } mc || mc > WayOnClimb) return null;
            int k = meetCell, n = -1;
            for (int m = fl.First[k]; m < fl.First[k + 1]; m++)
                if (MathF.Abs(floor[m] - meetFloor) < Same && (n < 0 || MathF.Abs(floor[m] - meetFloor) < MathF.Abs(floor[n] - meetFloor))) n = m;
            var at = Centre(k % nx, k / nx);
            if (n < 0)
            {
                var have = Nodes(k);
                return new Shut(at, meetFloor, have.Count == 0 ? "no floor of hers there" : $"no floor of hers at that height (hers there {string.Join(", ", have)})",
                    null, Spans(k, meetFloor - 0.05f, meetFloor));
            }
            if (spotted[n]) return new Shut(at, floor[n], "a stuck spot of ours", null, new List<Surface>());
            if (closed[n]) return new Shut(at, floor[n], "land she may not enter", null, new List<Surface>());
            if (solid[n]) return new Shut(at, floor[n], "something in the way over it", null, Spans(k, floor[n] + Knee, floor[n] + Head));
            if (hard[n])
            {
                // (too near: what's beside it across a side, else across a corner, by either way round)
                for (int d = 0; d < 4; d++)
                    if (Beside(n, k, d) is { } b) return new Shut(at, floor[n], "too tight", b.Near, b.What);
                foreach (var (a, b2) in new[] { (0, 2), (0, 3), (1, 2), (1, 3) })
                    foreach (var (p, q) in new[] { (a, b2), (b2, a) })
                        if (fl.Next[n * 4 + p] is var x && x >= 0 && !solid[x] && Beside(x, fl.CellOf[x], q) is { } c)
                            return new Shut(at, floor[n], "too tight", "a corner from " + c.Near["beside ".Length..], c.What);
                return new Shut(at, floor[n], "too tight", null, new List<Surface>());
            }
            return new Shut(at, floor[n], open[n] ? "open" : "cut off", null, new List<Surface>());
        }
        // (why there's no way, or the goal is out of reach, for the walk's log)
        Diagnosis Why(string what)
        {
            float gz = toZ ?? startFloor + 1;
            return new Diagnosis(what, from, to, feet, startFloor, GroundAt(sc), Spans(sc, feet - 1.5f, feet + 2f), nodes, fl.Cells, cells, open.Count(x => x),
                Nodes(gCell), under, Spans(gCell, gz - 3f, gz + 1f), meets * Cell, meetRise, meetClimb, stuckSpots, ShutWhere());
        }
        bool goalMoved = false, beneath = false, atMeeting = false;
        if (goal < 0 || !open[goal])
        {
            // how far out its stand-in may be, in cells: GoalReach past where the goal's floor meets hers (a stage's
            // edge however far in the goal is, a balcony's) or past a thing's own reach (a big block or building), else
            // GoalReach. A goal in a space of its own has none, no way, but for a thing's: its own inside, closed all
            // round as a room with no door is, is never one
            float past = 0;
            if (toZ is { } tz)
            {
                meets = Meets(gCell, tz);
                if (meets == null && thing == null) { why(Why("no way: the goal is in a space of its own")); return null; }
                past = meets ?? 0;
            }
            if (thing is { } across) past = MathF.Max(past, across / Cell);
            // a walk going on by the region from its end (wayOn), to a person or a point whose floor meets hers by steps
            // she may well climb: the way ends where they meet, at the foot of those steps, not at the spot nearest the
            // goal across, which can be the far side of an edge from them (another person's deck on Second Life:
            // its north edge 5.5 m from him with a fall in front of it, where the foot of his steps is 8.7 m from him).
            // A floor a metre or more over or under hers, so steps and not a step: a seat or a low stage as before
            bool BySteps() => meetNode >= 0 && meetClimb is { } mc && mc <= WayOnClimb && meetRise is { } mr && MathF.Abs(mr) >= 1;
            if (wayOn && thing == null && !level && toZ is { } tz2 && meets != null && !BySteps())
            {
                // (the nearest meeting an edge, a drop onto hers: looked for again by steps alone, else as it was)
                var nearest0 = (meets, meetRise, meetClimb, meetNode, meetCell, meetFloor);
                if (Meets(gCell, tz2, WayOnClimb) is { } bySteps and > 0 && BySteps()) meets = bySteps;
                else (meets, meetRise, meetClimb, meetNode, meetCell, meetFloor) = nearest0;
            }
            atMeeting = wayOn && thing == null && !level && BySteps();
            int standIn = meetNode;
            if (!atMeeting)
            {
                // the goal inside something (a bar, a chair, a block) or out of reach where this space meets it (up on a
                // stage with no steps, a balcony): the spots round it that can be got to, a floor more than 1.5 m over or
                // under the goal's counting that height as distance too, looked for in rings out from the goal as far as
                // that (r), for a thing only until none nearer nor as good can come, and for a person or a point twice as
                // far, as her side of a wide stage can be further than that when the nearest spot is round the back
                const float Tie = 0.5f / Cell;
                float reach = (thing ?? 0) / Cell;
                var cand = new List<(int M, float D, float Flat)>();
                float nearest = float.MaxValue, bestD = float.MaxValue, bestFlat = 0;
                int r = (int)MathF.Ceiling(GoalReach / Cell + past), aside = (int)(GoalReach / Cell), rings = thing != null ? r : 2 * r;
                for (int ring = 0; ring <= rings && (thing == null || ring <= nearest + aside + MathF.Max(Tie, reach)); ring++)
                    for (int dj = -ring; dj <= ring; dj++)
                        for (int di = -ring; di <= ring; di += dj == -ring || dj == ring ? 1 : 2 * ring)
                        {
                            int ii = gi + di, jj = gj + dj;
                            if (ii < 0 || jj < 0 || ii >= nx || jj >= ny) continue;
                            for (int m = fl.First[jj * nx + ii]; m < fl.First[jj * nx + ii + 1]; m++)
                            {
                                // (not where only standing there already lets her be, against a wall or a stage's side)
                                if (!open[m] || clearOfThings[m] < body) continue;
                                // (a spot with room round it before one against the edge, where the region's walk rides up it)
                                float rise = want is { } wf ? MathF.Abs(floor[m] - wf) : 0, dz = level || rise <= 1.5f ? 0 : rise / Cell;
                                float d = di * di + dj * dj + dz * dz + (clear[m] < Room ? 16 : 0);
                                if (d > rings * rings) continue;
                                cand.Add((m, MathF.Sqrt(d), MathF.Sqrt(di * di + dj * dj)));
                                nearest = MathF.Min(nearest, MathF.Sqrt(d));
                            }
                        }
                // and one nobody stands at before any where someone does, up to GoalReach further than the nearest spot,
                // as far out as the rings go: capped at r, a person's or a point's nearest spot 6 to 12 m out (a height
                // between floors counting) had every free spot refused and only one where someone stood taken (the blind
                // tester's walks to another person from her deck, one day and 22: "no way: nothing she can get to within
                // 12 m", her deck's nearest spot about 7 m from him counting the 2 m between them)
                float within = MathF.Min(rings, nearest + aside);
                bool anyFree = cand.Any(c => c.D <= within && !blocked[c.M]);
                foreach (var (m, d, flatD) in cand)
                    if (d <= within && blocked[m] != anyFree && d < bestD) (bestD, bestFlat) = (d, flatD);
                // (at a thing's foot: the line on from the spot to the goal leaves the floor she walks within FootBy and never
                // comes back to it; not out on open ground, nor against something else on the way)
                int gi0 = gi, gj0 = gj;
                bool Foot(int m)
                {
                    int k0 = CellNode(m);
                    float x = k0 % nx, y = k0 / nx, dx = gi0 - x, dy = gj0 - y, len = MathF.Sqrt(dx * dx + dy * dy);
                    int steps = (int)MathF.Ceiling(len * 2);
                    bool left = false;
                    for (int s = 1; s <= steps; s++)
                    {
                        float t = (float)s / steps;
                        int k = (int)MathF.Round(y + dy * t) * nx + (int)MathF.Round(x + dx * t);
                        bool on = false;
                        for (int n = fl.First[k]; n < fl.First[k + 1] && !on; n++) on = open[n] && MathF.Abs(floor[n] - floor[m]) < Same;
                        if (!on) left = true;
                        else if (left || len * t * Cell > FootBy) return false;
                    }
                    return left;
                }
                // which. For a thing, the nearest for her to walk to of those at its foot within its own reach of the
                // nearest spot (or within half a metre of that): any side of a thing is at it. For a person or a point, of
                // the spots nearest the goal round about them (where no step is any nearer: a stage's side level with them,
                // the corner nearest them, either side of a bar), the one where being nearer is worth the walk, a metre
                // nearer the goal for every Worth metres further to walk. So she's walked to her side of a bar or a block,
                // to her side of a wide stage rather than round it to be a little nearer, and round it to someone near its
                // far edge; and following someone about its middle, she stays on her side until the far one would be
                // nearer by a quarter of the walk round. Until the evening of one day the nearest spot and, of spots
                // within half a metre of it, the one nearest her: deep in a stage, round it for a few centimetres
                // (round about: by the distance alone, as the room kept along a side would make a dip of every corner)
                var dOf = new float[nodes];
                var plain = new float[nodes];
                Array.Fill(dOf, float.NaN);
                foreach (var (m, d, _) in cand)
                    if (blocked[m] != anyFree) (dOf[m], plain[m]) = (d, clear[m] < Room ? MathF.Sqrt(MathF.Max(0, d * d - 16)) : d);
                var spots = new List<int>();
                foreach (var (m, d, flatD) in cand)
                {
                    if (float.IsNaN(dOf[m])) continue;
                    if (thing != null)
                    {
                        if (d <= bestD + Tie && flatD <= bestFlat + Tie || d <= bestD + MathF.Max(Tie, reach) && Foot(m)) spots.Add(m);
                        continue;
                    }
                    bool low = true;
                    for (int dj = -1; dj <= 1 && low; dj++)
                        for (int di = -1; di <= 1 && low; di++)
                            if ((di != 0 || dj != 0) && fl.Neighbour(m, di, dj, hard) is var k && k >= 0 && !float.IsNaN(dOf[k]) && plain[k] < plain[m] - 1e-3f) low = false;
                    if (low) spots.Add(m);
                }
                if (spots.Count == 0) { why(Why(FormattableString.Invariant($"no way: nothing she can get to within {rings * Cell:0.#} m of the goal"))); return null; }
                // how far she'd walk to each (as A* moves, people aside): out from where she stands, until no spot left can
                // be worth more than the best so far
                var walked = new float[nodes];
                Array.Fill(walked, float.MaxValue);
                var isSpot = new bool[nodes];
                foreach (var m in spots) isSpot[m] = true;
                int left = spots.Count, best = -1;
                float bestCost = float.MaxValue, leastLeft = spots.Min(m => dOf[m]);
                var reached = new PriorityQueue<int, float>();
                walked[start] = 0;
                reached.Enqueue(start, 0);
                while (left > 0 && reached.TryDequeue(out int cur, out float w))
                {
                    if (w > walked[cur]) continue;
                    if (thing == null && leastLeft + w / Worth >= bestCost) break;
                    if (isSpot[cur])
                    {
                        isSpot[cur] = false;
                        left--;
                        float cost = thing != null ? w : dOf[cur] + w / Worth;
                        if (cost < bestCost) (bestCost, best) = (cost, cur);
                        if (thing != null) break;
                        if (dOf[cur] <= leastLeft)
                        {
                            leastLeft = float.MaxValue;
                            foreach (var m in spots) if (isSpot[m]) leastLeft = MathF.Min(leastLeft, dOf[m]);
                        }
                    }
                    for (int dj = -1; dj <= 1; dj++)
                        for (int di = -1; di <= 1; di++)
                        {
                            if (di == 0 && dj == 0) continue;
                            int k = fl.Neighbour(cur, di, dj, hard);
                            if (k < 0 || !fl.Enters(cur, k, di != 0 && dj != 0, hard, solid)) continue;
                            float nw = w + (di != 0 && dj != 0 ? 1.4142f : 1f);
                            if (nw >= walked[k]) continue;
                            walked[k] = nw;
                            reached.Enqueue(k, nw);
                        }
                }
                if (best < 0) best = spots.MinBy(m => dOf[m]);
                // (and of spots right by it about as near, within half a metre, the one nearest her: back from a stage's side
                // where there's room)
                if (thing == null)
                {
                    var by = At(best);
                    float most = dOf[best] + Tie, bestFrom = Vector2.DistanceSquared(by, from);
                    foreach (var (m, d, _) in cand)
                        if (d <= most && !float.IsNaN(dOf[m]) && MathF.Abs(floor[m] - floor[best]) < Same && Vector2.Distance(At(m), by) <= Tie * Cell
                            && Vector2.DistanceSquared(At(m), from) < bestFrom)
                            (best, bestFrom) = (m, Vector2.DistanceSquared(At(m), from));
                }
                standIn = best;
            }
            goal = standIn;
            (gi, gj) = (CellNode(standIn) % nx, CellNode(standIn) / nx);
            goalMoved = true;
            beneath = !atMeeting && !level && under is { } ug && ug - floor[standIn] >= Storey && (meets is not { } mt || mt * Cell >= Far);
            why(Why(beneath ? "no way: the goal out of reach, the nearest the way goes a storey under it"
                : atMeeting ? "the goal out of reach, the way ending where the floors meet" : "the goal out of reach"));
        }
        var goalAt = goalMoved ? Centre(gi, gj) : to;
        int? inWay = null;
        IReadOnlyList<int> around = Array.Empty<int>();
        // (a straight way's lowest floor: the lower of its two ends)
        Plan Made(List<Vector2> pts, bool direct, float length, List<float>? lows = null) =>
            new(pts, direct, length, goalMoved)
            {
                StartFloor = startFloor, GoalFloor = floor[goal], FloorKnown = !level, Around = around, InWay = inWay,
                OnGoalFloor = level || (under is { } uf ? MathF.Abs(floor[goal] - uf) < Same : toZ is not { } tzf || StandsOn(tzf, floor[goal])),
                Meets = meets * Cell, Beneath = beneath, Spots = stuckSpots, AtMeeting = atMeeting, ShutLand = closedNodes,
                Lows = lows ?? pts.Select(_ => MathF.Min(startFloor, floor[goal])).ToList(), Under = under,
            };
        bool Roomy(int m, float need) => !blocked[m] && (clear[m] >= need || NearEnd(m));
        bool NearEnd(int m)
        {
            int i = CellNode(m) % nx, j = CellNode(m) / nx;
            return Math.Abs(i - si) <= near && Math.Abs(j - sj) <= near || Math.Abs(i - gi) <= near && Math.Abs(j - gj) <= near;
        }
        // (off an edge, onto the floor beside what it stepped off: as Enters, but not in among people)
        bool Lands(int m) => !solid[m] && byPeople?[m] != true;
        if (fl.Clear(start, goal, m => Roomy(m, Room), Lands)) return Made(new List<Vector2> { goalAt }, true, Vector2.Distance(from, goalAt));

        // straight but for people: they're what the way goes round (for the caller's words)
        bool peopleOnly = stood != null && fl.Clear(start, goal, m => !hard[m] && (clearOfThings[m] >= Room || NearEnd(m)), m => !solid[m]);

        // (so many cells searched with no end to it, people among them: the way as if nobody were there, cut at the first)
        var path = fl.AStar(hard, solid, byPeople, clear, start, goal)
            ?? (stood != null ? fl.AStar(hard, solid, null, clearOfThings, start, goal) : null);
        if (path == null) { why(Why("no way: the search found no path to the goal's floor")); return null; }
        // through someone: the only way, or the way round is much longer. Cut StandOff short of them
        int first = byPeople != null ? path.FindIndex(1, m => byPeople[m]) : -1;
        if (first > 0 && people != null)
        {
            var hit = At(path[first]);
            // (whose cells these are: the person whose disc is nearest, one on this floor before one over or under it)
            float Far(int p) => Vector2.Distance(new(people[p].At.X, people[p].At.Y), hit) - people[p].R + (StoodAt(people[p]) ? 0 : 10);
            int who = 0;
            for (int p = 1; p < people.Count; p++) if (Far(p) < Far(who)) who = p;
            var them = new Vector2(people[who].At.X, people[who].At.Y);
            int end = first - 1;
            // (as far again past a dancer's wider disc)
            while (end > 0 && Vector2.Distance(At(path[end]), them) < StandOff + people[who].R - PersonR) end--;
            inWay = who;
            goalMoved = false;   // (not the goal's stand-in any more: where the way was cut)
            goal = path[end];
            (gi, gj) = (CellNode(goal) % nx, CellNode(goal) / nx);
            goalAt = At(goal);
            if (end == 0) return Made(new List<Vector2>(), false, 0);
            path.RemoveRange(end + 1, path.Count - end - 1);
            if (fl.Clear(start, goal, m => Roomy(m, Room), Lands)) return Made(new List<Vector2> { goalAt }, true, Vector2.Distance(from, goalAt));
        }
        else if (peopleOnly && people != null)
        {
            // whoever stands too near the straight line for it to pass
            var line = to - from;
            var list = new List<int>();
            for (int p = 0; p < people.Count; p++)
            {
                var rel = new Vector2(people[p].At.X, people[p].At.Y) - from;
                float t = Math.Clamp(Vector2.Dot(rel, line) / MathF.Max(line.LengthSquared(), 1e-6f), 0, 1);
                if (Vector2.Distance(rel, line * t) < people[p].R + Room + Cell && StoodAt(people[p])) list.Add(p);
            }
            around = list;
        }
        // pulled straight: from each corner, the furthest node along the path still in a clear line that keeps the
        // room the path itself had between the two (all of Room where there's that much, else as much as its tightest
        // spot there: a squeeze, or a stage's edge stepped off beside its side, lets only the stretch through it come
        // as close, and not the whole walk), the line followed over the floor as the walk will be, so it ends on that
        // node and not on a floor over or under it.
        // For a narrower body, a squeeze its own body doesn't fit is a stretch of its own, from the last spot before it
        // with the planner's room to the first after it, and the lines either side keep that room: else a line pulled
        // through the squeeze came as close to everything along it, a stair's edge too
        var pts = new List<Vector2>();
        var lows = new List<float>();
        var tight = new float[path.Count];
        bool narrow = body < Body;
        bool Squeeze(int q) => narrow && !NearEnd(path[q]) && clear[path[q]] < Body;
        int at = 0;
        while (at < path.Count - 1)
        {
            float t = Room;
            for (int q = at; q < path.Count; q++) tight[q] = t = NearEnd(path[q]) ? t : MathF.Min(t, clear[path[q]]);
            int next = at + 1, furthest = path.Count - 1;
            if (narrow)
            {
                bool inSqueeze = Squeeze(at + 1);
                for (int q = at + 2; q < path.Count; q++)
                    if (Squeeze(q) != inSqueeze) { furthest = inSqueeze ? q : q - 1; break; }
            }
            for (int k = furthest; k > at + 1; k--)
            {
                float need = tight[k] - 0.01f;
                if (fl.Clear(path[at], path[k], m => Roomy(m, need), Lands)) { next = k; break; }
            }
            float low = floor[path[at]];
            for (int q = at + 1; q <= next; q++) low = MathF.Min(low, floor[path[q]]);
            lows.Add(low);
            at = next;
            pts.Add(at == path.Count - 1 ? goalAt : At(path[at]));
        }
        float length = 0;
        var prev = from;
        foreach (var p in pts) { length += Vector2.Distance(prev, p); prev = p; }
        return Made(pts, false, length, lows);
    }

    /// <summary>
    /// The floors a walk reaches, as nodes: a floor over a cell, as many to a cell as there are floors over one another
    /// there. Each node's neighbour across each side of its cell (Next: 4 n + 0 east, 1 west, 2 north, 3 south) is the
    /// node the floor goes on to there: None where it doesn't (an edge, a step up too high, an obstructed node's own
    /// sides), OffGrid past the grid. Numbered by cell, so a pass over the nodes in order is a pass over the grid's rows
    /// (First[k] to First[k + 1] are cell k's). What was a cell's in the planner before (room from walls, a line of sight,
    /// A*) is a node's here, the eight ways out of a node found through its sides: a diagonal only where both ways round
    /// its corner come to the same node.
    /// </summary>
    sealed class Floors
    {
        public const int None = -1, OffGrid = -2;
        public readonly int Nx, Ny, Count;
        public readonly int[] First, CellOf, Next;
        public readonly float[] FloorOf;
        /// <summary>The cells with a node at all.</summary>
        public readonly int Cells;

        /// <summary>From the nodes as the floor-following made them (in the order it reached them): renumbered by cell,
        /// <paramref name="renumbered"/> saying where each went.</summary>
        public Floors(int nx, int ny, int count, int[] cellOf, float[] floorOf, int[] next, out int[] renumbered)
        {
            Nx = nx;
            Ny = ny;
            Count = count;
            First = new int[nx * ny + 1];
            for (int n = 0; n < count; n++) First[cellOf[n] + 1]++;
            for (int k = 0; k < nx * ny; k++)
            {
                if (First[k + 1] > 0) Cells++;
                First[k + 1] += First[k];
            }
            var fill = (int[])First.Clone();
            renumbered = new int[count];
            for (int n = 0; n < count; n++) renumbered[n] = fill[cellOf[n]]++;
            CellOf = new int[count];
            FloorOf = new float[count];
            Next = new int[count * 4];
            for (int n = 0; n < count; n++)
            {
                int to = renumbered[n];
                CellOf[to] = cellOf[n];
                FloorOf[to] = floorOf[n];
                for (int d = 0; d < 4; d++) Next[to * 4 + d] = next[n * 4 + d] is var m && m >= 0 ? renumbered[m] : m;
            }
        }

        static int Side(int di, int dj) => di > 0 ? 0 : di < 0 ? 1 : dj > 0 ? 2 : 3;

        /// <summary>The node one step (eight ways) from <paramref name="n"/>, or below 0; a diagonal not past a
        /// <paramref name="hard"/> corner.</summary>
        public int Neighbour(int n, int di, int dj, bool[] hard)
        {
            if (dj == 0 || di == 0) return Next[n * 4 + Side(di, dj)];
            int sx = Side(di, 0), sy = Side(0, dj);
            int a = Next[n * 4 + sx], b = Next[n * 4 + sy];
            if (a < 0 || b < 0 || hard[a] || hard[b]) return None;
            int m = Next[a * 4 + sy];
            return m >= 0 && m == Next[b * 4 + sx] ? m : None;
        }

        /// <summary>Whether a walk may step from <paramref name="n"/> into <paramref name="m"/>, its neighbour: not into
        /// a hard node, except off an edge (straight across a side, more than a step down). A stage's or a platform's edge
        /// drops onto the floor right beside it, which from that floor is against a wall, the stage's side.</summary>
        public bool Enters(int n, int m, bool diagonal, bool[] hard, bool[] solid) =>
            !hard[m] || !diagonal && !solid[m] && FloorOf[m] < FloorOf[n] - PathPlanner.Step;

        /// <summary>Metres from each node's middle to the nearest solid thing on its floor, a solid node or a side the
        /// floor doesn't go on from (a two-pass chamfer distance, the passes in row order as on a plain grid).</summary>
        public float[] Clearance(bool[] solid)
        {
            const float D = 1.4142f;
            var d = new float[Count];
            for (int n = 0; n < Count; n++) d[n] = solid[n] ? 0 : 1e6f;
            float Of(int m) => m >= 0 ? d[m] : m == None ? 0 : 1e6f;
            // the node diagonally across a corner, by way of either side: where the two ways come to different floors
            // (a corner where the floor changes level, a stage's edge beside the top of its steps), the clearer, as
            // the other is a floor over or under this one's
            float Corner(int n, int a, int b)
            {
                int x = Next[n * 4 + a], y = Next[n * 4 + b];
                float v = -1;
                if (x >= 0) v = Of(Next[x * 4 + b]);
                if (y >= 0) v = MathF.Max(v, Of(Next[y * 4 + a]));
                return v >= 0 ? v : x == None || y == None ? 0 : 1e6f;
            }
            for (int n = 0; n < Count; n++)
            {
                if (solid[n]) continue;
                float v = d[n];
                v = MathF.Min(v, Of(Next[n * 4 + 1]) + 1);
                v = MathF.Min(v, Of(Next[n * 4 + 3]) + 1);
                v = MathF.Min(v, Corner(n, 1, 3) + D);
                v = MathF.Min(v, Corner(n, 0, 3) + D);
                d[n] = v;
            }
            for (int n = Count - 1; n >= 0; n--)
            {
                if (solid[n]) continue;
                float v = d[n];
                v = MathF.Min(v, Of(Next[n * 4 + 0]) + 1);
                v = MathF.Min(v, Of(Next[n * 4 + 2]) + 1);
                v = MathF.Min(v, Corner(n, 0, 2) + D);
                v = MathF.Min(v, Corner(n, 1, 2) + D);
                d[n] = v;
            }
            for (int n = 0; n < Count; n++) d[n] = d[n] >= 1e5f ? 1e3f : MathF.Max(0, (d[n] - 0.5f) * Cell);
            return d;
        }

        /// <summary>Whether every node the straight line between two nodes' cells passes through is <paramref name="ok"/>,
        /// following the floor across each cell side it crosses, and it comes to <paramref name="n1"/> itself. A node it
        /// steps down into off an edge needs only to be <paramref name="lands"/> (as Enters: it lands beside what it
        /// stepped off), and so does the first (a path's corner where it landed).</summary>
        public bool Clear(int n0, int n1, Func<int, bool> ok, Func<int, bool>? lands = null)
        {
            // a supercover walk: steps along whichever axis' next cell boundary comes first
            int x0 = CellOf[n0] % Nx, y0 = CellOf[n0] / Nx, x1 = CellOf[n1] % Nx, y1 = CellOf[n1] / Nx;
            int dx = Math.Abs(x1 - x0), dy = Math.Abs(y1 - y0), sx = Math.Sign(x1 - x0), sy = Math.Sign(y1 - y0);
            int x = x0, y = y0, cur = n0, prev = -1, ex = Side(sx, 0), ey = Side(0, sy);
            double tx = dx == 0 ? double.PositiveInfinity : 0.5 / dx, ty = dy == 0 ? double.PositiveInfinity : 0.5 / dy;
            double stepX = dx == 0 ? double.PositiveInfinity : 1.0 / dx, stepY = dy == 0 ? double.PositiveInfinity : 1.0 / dy;
            for (int n = 0; n <= dx + dy; n++)
            {
                if (!ok(cur) && !(lands != null && (prev < 0 || FloorOf[cur] < FloorOf[prev] - PathPlanner.Step) && lands(cur))) return false;
                if (x == x1 && y == y1) return cur == n1;
                prev = cur;
                if (tx < ty) { cur = Next[cur * 4 + ex]; x += sx; tx += stepX; }
                else if (ty < tx) { cur = Next[cur * 4 + ey]; y += sy; ty += stepY; }
                else
                {
                    // through a corner: both neighbours count too, and both ways round it come to the same node
                    int a = Next[cur * 4 + ex], b = Next[cur * 4 + ey];
                    if (a < 0 || b < 0 || !ok(a) || !ok(b)) return false;
                    cur = Next[a * 4 + ey];
                    if (cur != Next[b * 4 + ex]) return false;
                    x += sx; y += sy; tx += stepX; ty += stepY; n++;
                }
                if (cur < 0) return false;
            }
            return cur == n1;
        }

        /// <summary><paramref name="hard"/>: nodes no path enters (but off an edge: Enters); <paramref name="people"/>:
        /// the nodes too near a person, which a path steps in among only at ThroughPerson's price.</summary>
        public List<int>? AStar(bool[] hard, bool[] solid, bool[]? people, float[] clear, int start, int goal)
        {
            int gi = CellOf[goal] % Nx, gj = CellOf[goal] / Nx;
            var g = new float[Count];
            Array.Fill(g, float.MaxValue);
            var came = new int[Count];
            var closed = new bool[Count];
            var open = new PriorityQueue<int, float>();
            float H(int n)
            {
                int dx = Math.Abs(CellOf[n] % Nx - gi), dy = Math.Abs(CellOf[n] / Nx - gj);
                return Math.Max(dx, dy) + 0.4142f * Math.Min(dx, dy);
            }
            g[start] = 0;
            open.Enqueue(start, H(start));
            int expanded = 0;
            while (open.TryDequeue(out int cur, out _))
            {
                if (cur == goal)
                {
                    var path = new List<int> { cur };
                    while (cur != start) { cur = came[cur]; path.Add(cur); }
                    path.Reverse();
                    return path;
                }
                if (closed[cur]) continue;
                closed[cur] = true;
                if (++expanded > 400_000) return null;
                for (int dj = -1; dj <= 1; dj++)
                    for (int di = -1; di <= 1; di++)
                    {
                        if (di == 0 && dj == 0) continue;
                        // (no cutting a blocked corner)
                        int k = Neighbour(cur, di, dj, hard);
                        if (k < 0 || closed[k] || !Enters(cur, k, di != 0 && dj != 0, hard, solid)) continue;
                        // dearer close to walls, so it keeps to the middle of a gap or a corridor
                        float near = MathF.Max(0, (Room + 0.2f - clear[k]) / (Room + 0.2f));
                        float ng = g[cur] + (di != 0 && dj != 0 ? 1.4142f : 1f) * (1 + 3 * near) + (people != null && people[k] && !people[cur] ? ThroughPerson : 0);
                        if (ng >= g[k]) continue;
                        g[k] = ng;
                        came[k] = cur;
                        open.Enqueue(k, ng + H(k));
                    }
            }
            return null;
        }
    }

    /// <summary>The lowest and highest a triangle is over a square (x and y): the triangle clipped to the square's four
    /// sides (as a column up through it), its corners' heights; null where nothing of it is left, or the clipping
    /// outgrew its room (a sliver so thin its sides cross back and forth: the caller keeps its whole height).</summary>
    static (float Lo, float Hi)? SpanOver(Vector3 a, Vector3 b, Vector3 c, Vector2 min, Vector2 max)
    {
        Span<Vector3> p = stackalloc Vector3[16], q = stackalloc Vector3[16];
        p[0] = a; p[1] = b; p[2] = c;
        int n = Side(p, 3, q, 0, min.X, 1);
        n = Side(q, n, p, 0, max.X, -1);
        n = Side(p, n, q, 1, min.Y, 1);
        n = Side(q, n, p, 1, max.Y, -1);
        if (n <= 0) return null;
        float lo = p[0].Z, hi = p[0].Z;
        for (int i = 1; i < n; i++) { lo = MathF.Min(lo, p[i].Z); hi = MathF.Max(hi, p[i].Z); }
        return (lo, hi);

        // (the polygon's part on one side of a line x or y = at, the side sign gives; -1: it outgrew the room)
        static int Side(Span<Vector3> from, int count, Span<Vector3> to, int axis, float at, float sign)
        {
            if (count <= 0) return count;
            int m = 0;
            for (int i = 0; i < count; i++)
            {
                Vector3 s = from[i], e = from[(i + 1) % count];
                float ds = sign * ((axis == 0 ? s.X : s.Y) - at), de = sign * ((axis == 0 ? e.X : e.Y) - at);
                if (m + 2 > to.Length) return -1;
                if (ds >= 0) to[m++] = s;
                if (ds >= 0 != de >= 0) to[m++] = s + (e - s) * (ds / (ds - de));
            }
            return m;
        }
    }

    /// <summary>Whether a triangle (2D) overlaps an axis-aligned square: separating axes (the square's two, the
    /// triangle's three edges' normals).</summary>
    static bool Overlaps(Vector2 a, Vector2 b, Vector2 c, Vector2 min, Vector2 max)
    {
        if (MathF.Max(a.X, MathF.Max(b.X, c.X)) < min.X || MathF.Min(a.X, MathF.Min(b.X, c.X)) > max.X) return false;
        if (MathF.Max(a.Y, MathF.Max(b.Y, c.Y)) < min.Y || MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) > max.Y) return false;
        Span<Vector2> sq = stackalloc Vector2[4] { min, new(max.X, min.Y), max, new(min.X, max.Y) };
        Span<Vector2> tri = stackalloc Vector2[3] { a, b, c };
        for (int e = 0; e < 3; e++)
        {
            var p = tri[e];
            var q = tri[(e + 1) % 3];
            var axis = new Vector2(q.Y - p.Y, p.X - q.X);
            if (axis.LengthSquared() < 1e-12f) continue;
            float tMin = float.MaxValue, tMax = float.MinValue, sMin = float.MaxValue, sMax = float.MinValue;
            foreach (var v in tri) { float d = Vector2.Dot(v, axis); tMin = MathF.Min(tMin, d); tMax = MathF.Max(tMax, d); }
            foreach (var v in sq) { float d = Vector2.Dot(v, axis); sMin = MathF.Min(sMin, d); sMax = MathF.Max(sMax, d); }
            if (tMax < sMin || sMax < tMin) return false;
        }
        return true;
    }
}
