using LibreMetaverse;

namespace Sojourn.Access;

/// <summary>
/// A walk and the people standing where it would go (Claude Fable 5.2, 2026-11-09; the user left the choice of remedy
/// to us that day, and this is ours: docs/access-app.md at //go). A sighted resident walks round people without
/// thinking, and a blind one can't unless the app does it, so a `//go` or a Walk to plans round everyone on their feet
/// (PathPlanner's people), watches the next few metres as it goes for anyone who has stepped in since, and plans
/// afresh when someone has. Where the only way is through someone it stops short of them and says who: never the
/// teleport a walk with no way at all falls back to, since a person in a doorway is gone in a minute. People sitting
/// count too, and people dancing are given more room (Claude Opus 5.5, 2026-12-04, after a tester's friend went
/// visibly through dancers at clubs and ballrooms: Others, Dancing).
/// </summary>
public sealed partial class Commands
{
    /// <summary>The people one walk goes round.</summary>
    sealed class Bystanders(UUID to)
    {
        /// <summary>Who the walk is to, if it's to a person: never in their own walk's way.</summary>
        public readonly UUID To = to;
        /// <summary>Those the way was last planned round, in the planner's order, and where each stood then: what the
        /// way already allows for. Anyone else in it, or one of these somewhere else, has stepped in since.</summary>
        public readonly List<UUID> Given = new();
        public readonly Dictionary<UUID, Vector3> Stood = new();
        /// <summary>How many of Given are sitting (the plan's log line).</summary>
        public int Seated;
        /// <summary>What the person it's to sits on, if they're sitting: passed through by the plan (SeatOf).</summary>
        public IReadOnlySet<uint>? Through { get; init; }
        /// <summary>Someone in the way at the last look, and since when: said only once they've been there a moment
        /// (a person crossing the line is out of it again before she gets there).</summary>
        public (UUID Id, long Since)? Seen;
        /// <summary>Who a stretch ended for (Leg.Met; a straight walk's watch returning early).</summary>
        public UUID? Met;
        /// <summary>She set out from among people with no step to take that kept off them all (a landing point's pile,
        /// a knot of people talking): those who stood against her then. While she's still beside them they're left
        /// out of this walk's ways, so it leaves through them as every walk did before 2026-11-09, and everyone else
        /// is still gone round. Refusing there ("Not walking ...") left her where she was for people she was
        /// touching already.</summary>
        public readonly HashSet<UUID> Beside = new();
    }

    /// <summary>How many times one walk plans afresh round people stepping into its way; after that it keeps to the way
    /// it has (a crowd on the move: every new way would be stepped into as well).</summary>
    const int Dodges = 5;
    /// <summary>How far ahead a walk looks for someone who has stepped in, at least (further at speed: Stepped), and
    /// how near its line counts as in it (the planner's own ways keep 0.75 m or more from someone's middle).</summary>
    const float LookAhead = 4f, InLine = 0.7f;
    /// <summary>Walks go round people (the walk_round_people setting, on unless she turns it off: `//walkround`, World's
    /// menu, Alt+0's Walking). Off, walks take no notice of people, as before 2026-11-09: it's new and untried on
    /// Second Life, and she may simply prefer straight walks.</summary>
    public Func<bool> RoundPeople { get; set; } = () => true;
    /// <summary>SOJOURN_WALK_PEOPLE=0: off whatever the setting, for seeing what a grid does when one avatar walks into
    /// another (Second Life's answer isn't known: docs/access-testing.md).</summary>
    static readonly bool HeedByEnv = Environment.GetEnvironmentVariable("SOJOURN_WALK_PEOPLE") != "0";
    bool HeedPeople => HeedByEnv && RoundPeople();

    /// <summary>A way round people that's less than this much longer than the one it replaces (the straight line as a
    /// walk sets out, what was left of the old way when it changes) is the same walk to her: the plain "Walking ..."
    /// line, no count of stretches and no line for each. One person on open ground is always this (the planner
    /// asked directly: 0.05 to 0.85 m longer, the most for someone a metre dead ahead), and it was said as "around
    /// NAME: 2 stretches." and "2 of 2: ...", for a first stretch of 0.4 m when they stood beside her. People with
    /// walls about them, or several across the way, still make a way round that's said as one.</summary>
    const float Aside = 1f;
    /// <summary>A way planned afresh mid-walk that's this much longer than what was left says how far it is now: she
    /// was told the walk's length as it set out, and it isn't that any more.</summary>
    const float Further = 3f;

    /// <summary>Whether a way <paramref name="more"/> metres longer than the one before it is a step aside for people
    /// and nothing else (things in the way too, a goal out of reach or a way cut short of someone have their own words).</summary>
    static bool SameWalk(Route r, float more) => more < Aside && r is { Around.Count: > 0, Moved: false, InWay: null };

    /// <summary>Someone in her region: their middle there (a seated person's through their seat), how they're moving
    /// (seated, as their seat is), whether they're sitting, and the disc a way keeps off them (PathPlanner.Someone).</summary>
    readonly record struct Near(UUID Id, Vector3 Pos, Vector3 Vel, bool Seated, float R)
    {
        /// <summary>How much further than someone standing still they take up round their middle.</summary>
        public float Wider => R - Walk.PathPlanner.PersonR;
    }

    /// <summary>Everyone in this region but her (and <paramref name="except"/>), standing or sitting, as the region last
    /// had them. Sitting people count since 2026-12-04: a seated avatar has no body to bump, but walking through one is
    /// walking through someone all the same to everyone watching, and couples' dances and ballrooms seat their dancers
    /// (a blind tester's friend went visibly through dancers at clubs and ballrooms). One whose seat isn't in view is
    /// left out, as where they are can't be told.</summary>
    List<Near> Others(UUID except)
    {
        var list = new List<Near>();
        if (_s.Region is not { } w || _ops.Client is not { } c) return list;
        foreach (var (_, av) in w.Avatars)
        {
            if (av.ID == c.Self.AgentID || av.ID == except) continue;
            float r = Dancing(w, av) ? Walk.PathPlanner.DancerR : Walk.PathPlanner.PersonR;
            if (av.ParentID == 0) { list.Add(new(av.ID, av.Position, av.Velocity, false, r)); continue; }
            if (!w.TryRegionPosition(av, out var at) || !w.Prims.TryGetValue(av.ParentID, out var seat)) continue;
            list.Add(new(av.ID, at, _s.Objects.RootOf(w, seat).Velocity, true, r));
        }
        return list;
    }

    /// <summary>What someone sits on (its root's local id), for a walk to them to plan through, when it's small (a dance
    /// ball, a pose ball, a stool or a chair, a metre and a bit across at most): without it the seat was their floor, out
    /// of reach of hers (the test's dance ball, its top 0.8 m over the ground), and the walk went by their trail to where
    /// they last stood and on into them. A sofa or a bench stays a thing in the way, and they a goal out of reach on it,
    /// walked to as near as the way goes, as before. Null when they're standing, it isn't in view, or it's bigger.</summary>
    IReadOnlySet<uint>? SeatOf(UUID who)
    {
        if (who == UUID.Zero || _s.Region is not { } w || w.AvatarById(who) is not { ParentID: not 0 } av || !w.Prims.TryGetValue(av.ParentID, out var on))
            return null;
        var seat = _s.Objects.RootOf(w, on);
        return Math.Max(seat.Scale.X, seat.Scale.Y) <= 1.3f ? new HashSet<uint> { seat.LocalID } : null;
    }

    /// <summary>Everyone on their feet: those a walk can be held up against (a seated avatar has no body to stop her).</summary>
    IEnumerable<Near> OnFoot(UUID except) => Others(except).Where(p => !p.Seated);

    /// <summary>Second Life's own dances (the old dance balls play these).</summary>
    internal static readonly HashSet<UUID> BuiltInDances = new[]
    {
        Animations.DANCE1, Animations.DANCE2, Animations.DANCE3, Animations.DANCE4,
        Animations.DANCE5, Animations.DANCE6, Animations.DANCE7, Animations.DANCE8,
    }.ToHashSet();

    /// <summary>A seat named for dancing: a couples' dance ball, a ballroom's dancers, a club's group mover (Second Life's
    /// word for a dance system people sit on: her friend's "unplugged group mover" at a club, 2026-12-09).</summary>
    internal static readonly System.Text.RegularExpressions.Regex DanceWords = new(@"danc|dans[ea]|tanz|ballroom|waltz|tango|salsa|foxtrot|\bbaile\b|\bballo\b|\bmovers?\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Whether someone looks to be dancing, so a way keeps further off them (PathPlanner.DancerR): playing one of
    /// Second Life's own dances, or an animation that something in view started and they neither wear nor sit on (a
    /// club's dance machine or dance ball, a partner's couples' dance worn on the body), or sitting on something named
    /// for dancing. A dance from a HUD of their own can't be told from an AO's stand, which comes the same way (others
    /// never see a HUD), nor a seat's own dance from a chair's sit but by its name; those count as standing or sitting.
    /// The same signs as a person's Their animations (MainForm.TheirThings.cs).</summary>
    bool Dancing(Sojourn.Core.World.RegionWorld w, Avatar av)
    {
        List<Animation> anims;
        lock (av) anims = av.Animations?.ToList() ?? new();
        Primitive? seat = av.ParentID != 0 && w.Prims.TryGetValue(av.ParentID, out var on) ? _s.Objects.RootOf(w, on) : null;
        foreach (var a in anims)
        {
            if (BuiltInDances.Contains(a.AnimationID)) return true;
            var source = a.AnimationSourceObjectID;
            if (source == UUID.Zero || source == av.ID || w.PrimById(source) is not { } prim) continue;
            _s.Objects.IsAttachment(w, prim, out var wearer, out var root);
            if (wearer?.ID == av.ID || seat != null && root.LocalID == seat.LocalID) continue;
            return true;
        }
        return seat?.Properties?.Name is { Length: > 0 } name && DanceWords.IsMatch(name);
    }

    /// <summary>The seats of people sitting near the way from <paramref name="from"/> to <paramref name="to"/> whose
    /// names haven't come yet, asked for and waited on a moment, so a dance ball's name can tell its dancers (Dancing).</summary>
    async Task NameSeatsAsync(Vector3 from, Vector3 to)
    {
        if (!HeedPeople || _s.Region is not { } w) return;
        var lo = new Vector2(Math.Min(from.X, to.X) - 6, Math.Min(from.Y, to.Y) - 6);
        var hi = new Vector2(Math.Max(from.X, to.X) + 6, Math.Max(from.Y, to.Y) + 6);
        var unnamed = new List<Primitive>();
        foreach (var (_, av) in w.Avatars)
            if (av.ParentID != 0 && w.Prims.TryGetValue(av.ParentID, out var on) && _s.Objects.RootOf(w, on) is { Properties: null } seat
                && w.TryRegionPosition(av, out var at) && at.X >= lo.X && at.Y >= lo.Y && at.X <= hi.X && at.Y <= hi.Y && !unnamed.Contains(seat))
                unnamed.Add(seat);
        if (unnamed.Count == 0) return;
        try { await _s.Objects.FetchAsync(w, unnamed, TimeSpan.FromSeconds(1), CancellationToken.None); }
        catch (Exception) { /* (unnamed, they count as sitting) */ }
    }

    /// <summary>The people a way from <paramref name="from"/> is planned round: everyone still, standing or sitting, and
    /// anyone moving who's near enough to be about there still as she passes. Notes them in <paramref name="people"/>.</summary>
    List<Walk.PathPlanner.Someone>? ToGoRound(Bystanders people, Vector3 from)
    {
        people.Given.Clear();
        people.Stood.Clear();
        people.Seen = null;
        people.Seated = 0;
        if (!HeedPeople) return null;
        List<Walk.PathPlanner.Someone>? at = null;
        foreach (var p in Others(people.To))
        {
            if (new Vector2(p.Vel.X, p.Vel.Y).Length() > 0.3f && Flat(p.Pos, from) > 6) continue;
            people.Stood[p.Id] = p.Pos;
            // (those she set out from among, while she's beside them: allowed for, so not said as stepping in, but not gone round)
            if (people.Beside.Contains(p.Id) && Flat(p.Pos, from) < AtHerSide + p.Wider) continue;
            people.Given.Add(p.Id);
            if (p.Seated) people.Seated++;
            (at ??= new()).Add(new(new(p.Pos.X, p.Pos.Y, p.Pos.Z), p.R));
        }
        return at;
    }

    /// <summary>Someone who has stepped into the next few metres of the line from <paramref name="at"/> to
    /// <paramref name="to"/> since the way was planned, and stayed a moment; null otherwise. Beside her or behind
    /// (someone walking along with her) isn't in it, nor is someone ahead walking the same way as fast as she is (the
    /// person she's going somewhere with: she isn't gaining on them, and each step of theirs read as stepping in
    /// again). It looks two seconds of her own going ahead, LookAhead at least: seeing someone takes a moment here
    /// and the new way another, and at a run 4 m is gone in under a second.</summary>
    UUID? Stepped(Bystanders people, Vector3 at, Vector3 to)
    {
        var line = new Vector2(to.X - at.X, to.Y - at.Y);
        float len = line.Length();
        if (len < 0.5f) return null;
        var dir = line / len;
        var mine = _ops.Client?.Self.Velocity ?? Vector3.Zero;
        float speed = Vector2.Dot(new Vector2(mine.X, mine.Y), dir);
        float ahead = Math.Min(len, Math.Max(LookAhead, speed * 2));
        UUID? found = null;
        float nearest = float.MaxValue;
        foreach (var p in Others(people.To))
        {
            if (Math.Abs(p.Pos.Z - at.Z) > 2) continue;
            if (people.Stood.TryGetValue(p.Id, out var was) && Flat(was, p.Pos) < 0.4f) continue;
            var rel = new Vector2(p.Pos.X - at.X, p.Pos.Y - at.Y);
            float along = Vector2.Dot(rel, dir), inLine = InLine + p.Wider;
            if (along < 0.3f || along > ahead + inLine || along >= nearest) continue;
            if ((rel - dir * Math.Min(along, ahead)).Length() >= inLine) continue;
            float theirs = Vector2.Dot(new Vector2(p.Vel.X, p.Vel.Y), dir);
            if (theirs > 1 && theirs > speed - 0.5f) continue;
            (found, nearest) = (p.Id, along);
        }
        long now = Environment.TickCount64;
        if (found is not { } id) { people.Seen = null; return null; }
        if (people.Seen is not { } seen || seen.Id != id) { people.Seen = (id, now); return null; }
        return now - seen.Since >= 250 ? id : null;
    }

    /// <summary>Someone she's up against on the way toward <paramref name="to"/>: on their feet within 1.2 m, ahead of
    /// her (within 60 degrees of the way she's heading: someone at her side isn't what a walk has stuck on).</summary>
    UUID? Against(Bystanders people, Vector3 at, Vector3 to)
    {
        var line = new Vector2(to.X - at.X, to.Y - at.Y);
        if (!HeedPeople || line.Length() < 0.1f) return null;
        var dir = Vector2.Normalize(line);
        UUID? found = null;
        float nearest = 1.2f;
        foreach (var p in OnFoot(people.To))
        {
            var rel = new Vector2(p.Pos.X - at.X, p.Pos.Y - at.Y);
            if (Math.Abs(p.Pos.Z - at.Z) > 2 || rel.Length() >= nearest || Vector2.Dot(rel, dir) <= 0.5f * rel.Length()) continue;
            (found, nearest) = (p.Id, rel.Length());
        }
        return found;
    }

    /// <summary>How near counts as standing against her: the room a way keeps from people where it can.</summary>
    const float AtHerSide = 1.1f;

    /// <summary>Notes those against her (within AtHerSide, further for someone dancing; standing or sitting) as the
    /// people she sets out from among, when there are two or more; false when there aren't. One person can't hem her in
    /// on open ground; with walls they can (a doorway they stand in), and that's the way being through them, which this
    /// isn't for.</summary>
    bool SetsOutAmong(Bystanders people, Vector3 at)
    {
        var beside = Others(people.To).Where(p => Flat(p.Pos, at) < AtHerSide + p.Wider && Math.Abs(p.Pos.Z - at.Z) < 2).Select(p => p.Id).ToList();
        if (!HeedPeople || beside.Count < 2) return false;
        people.Beside.UnionWith(beside);
        return true;
    }

    /// <summary>A walk to a person's spot beside them counts as reached within this (the region's autopilot walks her
    /// to within 0.0 to 0.3 m of a point it's sent, in her logs).</summary>
    const double BesideReach = 1.2;
    /// <summary>A walk to a person cut short of someone else this near them (beside them, dancing with them) is as near
    /// them as there's room: it ends there as a walk to them does, not as one cut short of someone in the way.</summary>
    const float BesideWithin = 3f;

    /// <summary>She's within <paramref name="gap"/> and half a metre of someone a walk is to, on their floor: there's
    /// no walk to make (the region's autopilot let go that near was a step into them).</summary>
    static bool AlreadyBeside(Vector3 me, Vector3 them, double gap) => Flat(me, them) <= gap + 0.5 && !OtherFloor(me, them);

    /// <summary>A walk to a person: its end moved to the spot <paramref name="gap"/> short of them (1.5 m, the walk's
    /// stop) on the way's own line, which keeps the room the way keeps from everyone else, walked to as a point. Until
    /// 2026-12-04 the region's autopilot was sent to their middle and let go 1.5 m out, and on Second Life she went on
    /// to end 0.5 to 0.8 m from them (the blind tester's logs, every walk to a person from 2026-11-21 to 11-29): up
    /// against them, and in among a dancer's moves (a tester's friend at clubs and ballrooms). A way cut short of
    /// someone beside them (BesideWithin) ends at the cut as near them as there's room. Their own disc isn't kept off
    /// on the way (they're the walk's end); a way round things to a stand-in, or along their trail, is as it was.</summary>
    Route BesideThem(Route r, Vector3 from, Vector3 target, double gap)
    {
        if (r.Moved || r.Trail || r.Legs.Count == 0) return r;
        if (r.InWay != null && Flat(new Vector3(r.Legs[^1].X, r.Legs[^1].Y, target.Z), target) >= BesideWithin) return r;
        // to another floor: within the last stretch only, and only one long enough, so the spot is on their floor and
        // not back down the stairs that lead up to them (shorter: walked to them and let go, as before)
        if (Math.Abs(r.Rise) >= 1 || OtherFloor(from, target))
        {
            var lastFrom = r.Legs.Count > 1 ? new Vector3(r.Legs[^2].X, r.Legs[^2].Y, target.Z) : from;
            if (r.InWay != null || Flat(lastFrom, target) < gap + 0.5) return r;
            var end = UpTo(lastFrom, new List<System.Numerics.Vector2> { r.Legs[^1] }, target, (float)gap);
            return end.Count == 0 ? r : r with { Legs = r.Legs.Take(r.Legs.Count - 1).Append(end[^1]).ToList(), Beside = true };
        }
        var legs = UpTo(from, r.Legs, target, (float)gap);
        return legs.Count == 0 ? r : r with { Legs = legs, InWay = null, Beside = true };
    }

    /// <summary>The way from <paramref name="from"/> through <paramref name="legs"/>, ended where it first comes within
    /// <paramref name="gap"/> of <paramref name="them"/> (across); the way as it is where it never does; none when she's
    /// that near already.</summary>
    static List<System.Numerics.Vector2> UpTo(Vector3 from, List<System.Numerics.Vector2> legs, Vector3 them, float gap)
    {
        var t = new System.Numerics.Vector2(them.X, them.Y);
        var p = new System.Numerics.Vector2(from.X, from.Y);
        var kept = new List<System.Numerics.Vector2>();
        if (System.Numerics.Vector2.Distance(p, t) <= gap) return kept;
        foreach (var q in legs)
        {
            // (where along p to q it comes within gap of them: |p + s(q - p) - t| = gap, the nearer root, p being outside)
            var d = q - p;
            var f = p - t;
            float a = d.LengthSquared(), b = 2 * System.Numerics.Vector2.Dot(f, d), c = f.LengthSquared() - gap * gap, disc = b * b - 4 * a * c;
            if (a > 1e-6f && disc >= 0 && (-b - MathF.Sqrt(disc)) / (2 * a) is var s && s >= 0 && s <= 1)
            {
                kept.Add(p + d * s);
                return kept;
            }
            kept.Add(q);
            p = q;
        }
        return kept;
    }

    /// <summary>A walk to a person ended beside them: "Finished walking: Kestrel is 1 metre, twelve o'clock." (where they
    /// are now, from where she stands), starting as a walk's end always does. The walk log has how far apart they are.</summary>
    string FinishedBeside(UUID who, string what)
    {
        if (Person(who)?.Pos is not { } at) return $"Finished walking: {what} isn't here now.";
        if (_ops.Me()?.Pos is not { } me) return $"Finished walking: {what} is near.";
        var line = string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"go: ended beside them, {Flat(me, at):0.0} m from them at {at.X:0.00},{at.Y:0.00},{at.Z:0.00}; at {me.X:0.00},{me.Y:0.00},{me.Z:0.00}");
        if (WalkMode is { } wm) wm.Note(line);
        else Walk.WalkMode.Log(line);
        return $"Finished walking: {what} is {_ops.Where(at) ?? Bearings.MetresTenths(Flat(me, at))}.";
    }

    /// <summary>A person's name as names are said here (so it can be typed back), or "someone".</summary>
    async Task<string> NameOfAsync(UUID id) => (await _ops.PeopleAsync(96)).FirstOrDefault(p => p.Id == id)?.Name ?? "someone";

    static string Cap(string s) => s.Length > 0 && char.IsLower(s[0]) ? char.ToUpperInvariant(s[0]) + s[1..] : s;

    /// <summary>"Kestrel", "Kestrel and Mira", "3 people".</summary>
    async Task<string> NamesAsync(IReadOnlyList<UUID> ids) =>
        ids.Count == 1 ? await NameOfAsync(ids[0])
        : ids.Count == 2 ? $"{await NameOfAsync(ids[0])} and {await NameOfAsync(ids[1])}"
        : $"{ids.Count} people";

    /// <summary>Someone in her region, standing or sitting (Others), or null when they aren't there now.</summary>
    Near? Person(UUID who)
    {
        foreach (var p in Others(UUID.Zero)) if (p.Id == who) return p;
        return null;
    }

    /// <summary>Whether someone is on the very spot a walk is to (within a metre), not merely on the way to it.</summary>
    bool StandsAt(UUID who, Vector3 target) => Person(who) is { } p && Flat(p.Pos, target) < 1;

    /// <summary>"standing there" or "sitting there" (in Second Life's sense: a dance ball's dancer too).</summary>
    string There(UUID who) => Person(who) is { Seated: true } ? "sitting there" : "standing there";

    /// <summary>"Kestrel is in the way, 2 metres, twelve o'clock" (where they are now, from her); "Kestrel is standing
    /// there, ..." when it's the walk's own spot they're on.</summary>
    async Task<string> InWayAsync(UUID who, Vector3 target)
    {
        var line = $"{Cap(await NameOfAsync(who))} is {(StandsAt(who, target) ? There(who) : "in the way")}";
        return Person(who) is { } p && _ops.Where(p.Pos) is { } where ? $"{line}, {where}" : line;
    }

    /// <summary>The way goes only as far as someone in it, said as the walk sets out or changes.</summary>
    async Task<string> OnlyAsFarAsync(UUID who, Vector3 target)
    {
        var name = Cap(await NameOfAsync(who));
        return StandsAt(who, target) ? $"{name} is {There(who)}, so only as far as them."
            : $"{name} is in the way and there's no short way round, so only as far as them.";
    }

    /// <summary>She's too near someone standing in the only way to take a step toward them: said, and no walk.</summary>
    async Task<string> NotWalkingAsync(UUID who, Vector3 target, string what) =>
        $"Not walking to {what}: {await InWayAsync(who, target)}{(StandsAt(who, target) ? "" : ", and there's no short way round")}.";

    /// <summary>A walk ended short of someone standing in its way: Radegast's line with who and where they are. True
    /// when that's within 2.5 m of where it was going all the same. <paramref name="letGo"/>: the region's autopilot is
    /// still walking her (not let go by the caller already: letting go twice is two steps on).</summary>
    async Task<bool> EndInWayAsync(UUID who, Vector3 target, bool letGo = true)
    {
        if (letGo) CancelAutoPilot();
        await Task.Delay(700, CancellationToken.None);   // (coming to a stop: the distance said is where she stands)
        if (_ops.Me() is not { } me) return false;
        double off = Flat(me.Pos, target);
        var over = string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"go: walk over, someone in the way: {off:0.0} m off {target.X:0.00},{target.Y:0.00}; at {me.Pos.X:0.00},{me.Pos.Y:0.00},{me.Pos.Z:0.00}");
        if (WalkMode is { } wm) wm.Note(over);
        else Walk.WalkMode.Log(over);
        _say($"Finished walking, {OffWords(off)} from the destination: {await InWayAsync(who, target)}.");
        return off < 2.5;
    }

    /// <summary>How far from the destination a walk ended, as its last line says it.</summary>
    static string OffWords(double off) => off < 3 ? (off < 1 ? "under a metre" : Bearings.MetresTenths(off)) : Bearings.Metres(off);
}
