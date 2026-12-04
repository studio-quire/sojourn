using System.Globalization;
using LibreMetaverse;
using Sojourn.Core.World;
using NV2 = System.Numerics.Vector2;
using NV3 = System.Numerics.Vector3;

namespace Sojourn.Access;

/// <summary>
/// At a show, among the audience (Claude Opus 5.5, 2026-12-04). A tester's friend, blind, took performers' teleport
/// offers at live shows and landed up on the stage beside them, in front of everyone, and had the assistant move her
/// back a few metres; she asked that at live shows and DJ sets a blind person be set down about 4 m away. So a teleport
/// to someone up on a stage before an audience (`//go tp person`, the assistant's, a walk's fallback) lands among the
/// audience, and an offer of theirs that lands her up there beside them moves her down to it: about 4 m from them on the
/// audience's side, at the audience's level, facing them, clear of people, and what she hears says where they are. The
/// setting walk_audience, on (`//audience`, Alt+0's Walking).
/// A stage is told from a friend's deck or a platform by who's around, from the collision model (AudienceAsync): their
/// floor is 0.3 to 2.4 m over the floors of at least three people within 15 m who can see them (nothing solid between
/// their eyes and the performer's head), more than are up there with them; and a spot on those people's floor about
/// 4 m out that's clear, in sight of them and reachable from where those people are. Anything short of that, and she
/// lands beside them as before: a friend alone up on a deck, a party on a raised floor, someone upstairs over a room
/// of people, a booth at the dance floor's own level.
/// </summary>
public sealed partial class Commands
{
    /// <summary>The setting walk_audience: on unless she turns it off.</summary>
    public Func<bool> AmongAudience { get; set; } = () => true;
    /// <summary>The collision model's rays: the floors under people, what's between them and the stage.</summary>
    public Sojourn.Session.Collision.LocalCollision? Rays { get; set; }

    /// <summary>How far round them, across, an audience is looked for.</summary>
    const float AudienceWithin = 15f;
    /// <summary>How far their floor is over an audience's: a stage's height, from a step's (a kerb, a dance floor's edge
    /// is less) to under a storey (an upstairs room or a balcony over a room of people is more).</summary>
    const float StageLow = 0.3f, StageHigh = 2.4f;
    /// <summary>People below who can see them that make an audience: one or two are people passing, a friend's friends
    /// below their deck.</summary>
    const int AudienceAtLeast = 3;
    /// <summary>How far out from them she's set down: 4 m (her ask), then ring by ring further where that's on the stage
    /// still, out of sight of them or taken (a deep stage, a crowded front).</summary>
    static readonly float[] SetDownAt = { 4, 5, 6, 7, 8, 10, 12 };
    /// <summary>Either side of the audience's way from them, in degrees, nearest first.</summary>
    static readonly int[] SetDownTurns = { 0, 20, -20, 40, -40, 60, -60, 80, -80 };
    /// <summary>Spots the rays let through that are planned to (reached from the audience) before giving up.</summary>
    const int SetDownPlans = 4;

    /// <summary>What a look round someone made of it: up on a stage before an audience, with the spot to set her down at
    /// (where her middle goes), or not, and why (for the log). Known: the model and the people were there to judge by
    /// (not: nothing under them in the model yet, or they aren't in view). Off: she isn't up there beside them, so
    /// there's nothing to move her from.</summary>
    sealed record Show(string Why, Vector3? Spot = null, bool Known = true, bool Off = false);

    /// <summary>Whether <paramref name="who"/> is up on a stage before an audience, and if so where to set her down
    /// among it (the class's summary has how it's told). <paramref name="from"/>: where she is, the side she comes from
    /// where the audience is all round them. <paramref name="besideThem"/>: she's landed beside them, and is only to be
    /// moved if she's up there on their floor.</summary>
    async Task<Show> AudienceAsync(UUID who, Vector3 from, bool besideThem = false)
    {
        if (Rays is not { Ready: true } rays || _s.Region is not { } w) return new("no collision model", Known: false);
        if (Person(who) is not { } them) return new("they aren't in view", Known: false);
        var at = them.Pos;
        if (Beyond(at)) return new("they're over the region's edge", Known: false);
        var seats = SmallSeats(w, out var onBig);
        if (onBig.Contains(who)) return new("they're sitting on something big, so their floor can't be told", Known: false);
        var round = Others(who).Where(p => !onBig.Contains(p.Id) && Flat(p.Pos, at) <= AudienceWithin && p.Pos.Z > at.Z - StageHigh - 3 && p.Pos.Z < at.Z + 3).ToList();
        // the floor under each middle, a small seat left out so a seated person's is the floor under their chair
        var down = new List<(NV3 From, NV3 Dir, float Max)> { Down(at) };
        down.AddRange(round.Select(p => Down(p.Pos)));
        var me = _ops.Me()?.Pos;
        if (besideThem && me is { } mp) down.Add(Down(mp));
        if (await rays.CollideManyAsync(down, seats) is not { } floors) return new("no collision model", Known: false);
        if (Under(w, floors.Hits[0], down[0].From, at) is not { } stage) return new("nothing under them in the model", Known: false);
        if (besideThem && me is { } her)
        {
            if (Under(w, floors.Hits[^1], down[^1].From, her) is not { } mine) return new("nothing under her in the model", Known: false);
            if (Math.Abs(mine - stage) > StageLow || Flat(her, at) > 6) return new(string.Create(CultureInfo.InvariantCulture, $"she isn't up there beside them (her floor {mine:0.00}, theirs {stage:0.00})"), Off: true);
        }
        var floorOf = new Dictionary<UUID, float>();
        for (int i = 0; i < round.Count; i++)
            if (Under(w, floors.Hits[i + 1], down[i + 1].From, round[i].Pos) is { } f) floorOf[round[i].Id] = f;
        int up = round.Count(p => floorOf.TryGetValue(p.Id, out var f) && Math.Abs(f - stage) < StageLow && Flat(p.Pos, at) <= 6);
        var below = round.Where(p => floorOf.TryGetValue(p.Id, out var f) && stage - f >= StageLow && stage - f <= StageHigh && Flat(p.Pos, at) >= 1.5f).ToList();
        // who of them can see them: nothing solid between their eyes and the performer's head (someone in front doesn't hide them)
        var head = new NV3(at.X, at.Y, at.Z + 0.5f);
        var sights = below.Select(p => Sight(new NV3(p.Pos.X, p.Pos.Y, p.Pos.Z + 0.5f), head)).ToList();
        var seeing = new List<Near>();
        if (sights.Count > 0 && await rays.CollideManyAsync(sights, seats) is { } seen)
            for (int i = 0; i < below.Count; i++)
                if (seen.Hits[i] is not { Avatar: false }) seeing.Add(below[i]);
        string counts = $"{seeing.Count} below who can see them{(below.Count > seeing.Count ? $" ({below.Count - seeing.Count} more who can't)" : "")}, {up} up there with them";
        if (seeing.Count < AudienceAtLeast || seeing.Count <= up) return new(string.Create(CultureInfo.InvariantCulture, $"their floor {stage:0.00}; {counts}: not before an audience"));
        // the audience's floor: the one most of them share (to 0.3 m), the nearer them on a tie
        var byFloor = seeing.Select(p => (p, f: floorOf[p.Id])).ToList();
        var (_, lf) = byFloor.OrderByDescending(x => byFloor.Count(y => Math.Abs(y.f - x.f) < StageLow)).ThenBy(x => Flat(x.p.Pos, at)).First();
        var onIt = byFloor.Where(x => Math.Abs(x.f - lf) < StageLow).ToList();
        if (onIt.Count < 2) return new(string.Create(CultureInfo.InvariantCulture, $"their floor {stage:0.00}; {counts}, but no two on one floor: not before an audience"));
        float level = onIt.Select(x => x.f).OrderBy(f => f).ElementAt(onIt.Count / 2);
        string stood = string.Create(CultureInfo.InvariantCulture, $"up {stage - level:0.0} m over {onIt.Count} of them on the audience's floor ({level:0.00}); {counts}");
        // the audience's way from them (all round them: her side)
        var centre = new NV2(at.X, at.Y);
        var sum = onIt.Aggregate(NV2.Zero, (s, x) => s + NV2.Normalize(new NV2(x.p.Pos.X, x.p.Pos.Y) - centre + new NV2(1e-4f)));
        var away = new NV2(from.X - at.X, from.Y - at.Y);
        double toward = sum.Length() >= 0.25f * onIt.Count ? Math.Atan2(sum.Y, sum.X)
            : away.Length() > 0.5f ? Math.Atan2(away.Y, away.X)
            : Math.Atan2(onIt[0].p.Pos.Y - at.Y, onIt[0].p.Pos.X - at.X);
        var spots = new List<NV2>();
        foreach (var r in SetDownAt)
            foreach (var turn in SetDownTurns)
            {
                double a = toward + turn * Math.PI / 180;
                var s = centre + r * new NV2((float)Math.Cos(a), (float)Math.Sin(a));
                if (s.X >= 1 && s.Y >= 1 && s.X < 255 && s.Y < 255) spots.Add(s);
            }
        // each spot: the floor there the audience's (down from over a body's height: something under that, a table, a
        // stage's own floor, isn't), and them in sight from it; clear of everyone
        var asks = new List<(NV3 From, NV3 Dir, float Max)>();
        foreach (var s in spots)
        {
            asks.Add((new NV3(s.X, s.Y, level + 1.8f), -NV3.UnitZ, 2.5f));
            asks.Add(Sight(new NV3(s.X, s.Y, level + 1.5f), head));
        }
        if (await rays.CollideManyAsync(asks, seats) is not { } looked) return new($"{stood}; no collision model for a spot", Known: false);
        var everyone = Others(UUID.Zero);
        var fit = new List<(NV2 At, float Floor)>();
        for (int i = 0; i < spots.Count; i++)
        {
            var s = spots[i];
            var spotAt = new Vector3(s.X, s.Y, level + 1);
            if (Under(w, looked.Hits[2 * i], asks[2 * i].From, spotAt, 2.5f) is not { } f || Math.Abs(f - level) > 0.35f) continue;
            if (looked.Hits[2 * i + 1] is { Avatar: false }) continue;
            if (everyone.Any(p => NV2.Distance(new NV2(p.Pos.X, p.Pos.Y), s) < p.R + AmongBy && Math.Abs(p.Pos.Z - (f + 1)) < 2.5f)) continue;
            fit.Add((s, f));
        }
        if (fit.Count == 0) return new($"{stood}: a stage, but no clear spot on the audience's floor in sight of them within {SetDownAt[^1]:0} m");
        // and reached from the audience: walked to the nearest of them on its floor (not in a tall thing, behind a wall)
        float half = FeetZ?.Invoke() is { } feet && me is { } mz ? Math.Clamp(mz.Z - feet, 0.5f, 1.5f) : 0.95f;
        foreach (var (s, f) in fit.Take(SetDownPlans))
        {
            var near = onIt.MinBy(x => NV2.Distance(new NV2(x.p.Pos.X, x.p.Pos.Y), s)).p;
            if (!await ReachedAsync(s, f, near)) continue;
            var spot = new Vector3(s.X, s.Y, f + half + 0.3f);
            return new(string.Create(CultureInfo.InvariantCulture,
                $"{stood}: a stage; set down {NV2.Distance(s, centre):0.0} m out at {s.X:0.00},{s.Y:0.00},{spot.Z:0.00}"), spot);
        }
        return new($"{stood}: a stage, but no spot in sight of them that the audience's floor reaches within {SetDownAt[^1]:0} m");
    }

    /// <summary>A ray down from a little over someone's middle, to their floor.</summary>
    static (NV3, NV3, float) Down(Vector3 mid) => (new NV3(mid.X, mid.Y, mid.Z + 0.2f), -NV3.UnitZ, 4.5f);

    /// <summary>A ray from an eye to a head, stopping short of the head's own body.</summary>
    static (NV3, NV3, float) Sight(NV3 eye, NV3 head)
    {
        var d = head - eye;
        float len = d.Length();
        return (eye, len > 1e-3f ? d / len : NV3.UnitZ, Math.Max(0.1f, len - 0.6f));
    }

    /// <summary>The floor under a point: what a ray down met, or the ground where that's higher or it met nothing (the
    /// model has no ground); null when neither is within <paramref name="within"/> under it (flying, or nothing loaded
    /// there yet). Someone met on the way down isn't a floor.</summary>
    static float? Under(RegionWorld w, Sojourn.Render.World.CollideHit? hit, NV3 from, Vector3 mid, float within = 2.2f)
    {
        float? floor = hit is { Avatar: false } h ? from.Z - h.Distance : null;
        if (w.TerrainHeight(mid.X, mid.Y) is { } g && g <= from.Z && (floor is not { } f || g > f)) floor = g;
        return floor is { } z && mid.Z - z <= within ? z : null;
    }

    /// <summary>The seats people sit on that are small (a chair, a stool, a dance ball: SeatOf's size), their roots' local
    /// ids, for rays down to pass through; and who sits on anything bigger (a bench, a sofa, a stage with its stools in
    /// it), whose floor isn't told: a ray down from them meets the seat, and with it left out would pass the stage too.</summary>
    HashSet<uint> SmallSeats(RegionWorld w, out HashSet<UUID> onBig)
    {
        var small = new HashSet<uint>();
        onBig = new HashSet<UUID>();
        foreach (var (_, av) in w.Avatars)
        {
            if (av.ParentID == 0 || !w.Prims.TryGetValue(av.ParentID, out var on)) continue;
            var seat = _s.Objects.RootOf(w, on);
            if (Math.Max(seat.Scale.X, seat.Scale.Y) <= 1.3f) small.Add(seat.LocalID);
            else onBig.Add(av.ID);
        }
        return small;
    }

    /// <summary>A spot on the audience's floor reached from where one of them is: a way planned from it to them, its start
    /// on that floor, ending with them, not much round. Without the planner, the rays' word stands.</summary>
    async Task<bool> ReachedAsync(NV2 spot, float floor, Near them)
    {
        if (Planner is not { CanAsk: true } planner) return true;
        var to = new NV2(them.Pos.X, them.Pos.Y);
        Walk.PathPlanner.Plan? plan;
        try { plan = await planner.PlanAsync(spot, floor, to, SeatOf(them.Id), default, them.Pos.Z); }
        catch (Exception x) { WalkNote($"audience: {x.Message}"); return false; }
        if (plan is not { FloorKnown: true, Beneath: false } p || Math.Abs(p.StartFloor - floor) > 0.35f) return false;
        var end = p.Waypoints.Count > 0 ? p.Waypoints[^1] : spot;
        return NV2.Distance(end, to) < 2.5f && p.Length < NV2.Distance(spot, to) + 8;
    }

    /// <summary>A look round someone, in the session's log (her logs say how real venues were read).</summary>
    void AudienceNote(string name, Vector3 at, Show show) =>
        WalkNote(string.Create(CultureInfo.InvariantCulture, $"audience: {name} at {at.X:0.00},{at.Y:0.00},{at.Z:0.00}: {show.Why}"));

    /// <summary>Said once a session, the first time she's set down among the audience: how to stay beside them.</summary>
    string AudienceOff() => Interlocked.Exchange(ref _audienceTold, 1) == 0 ? " //audience off lands you beside them." : "";
    int _audienceTold;

    /// <summary>Counts landings looked at: a newer one ends the look at an older.</summary>
    int _landingGen;
    /// <summary>When the app last said the arrival of a teleport it didn't start ("Arrived in Bay City.", MainForm.Teleported:
    /// not within a few seconds of one of its own), Environment.TickCount64.</summary>
    public Func<long> ArrivalSaidAt { get; set; } = () => 0;

    /// <summary>A teleport offer she took (AgentSession.LureTaken): once it has landed her, if that's up on a stage
    /// beside the one who offered it with an audience below, she's moved down among it (OnStageAsync).</summary>
    public void LureTaken(UUID from, string name)
    {
        int gen = Interlocked.Increment(ref _landingGen);
        if (!AmongAudience() || _ops.Client is not { } c) return;
        long taken = Environment.TickCount64;
        ulong region = c.Network.CurrentSim?.Handle ?? 0;
        var was = _ops.Me()?.Pos;
        _ = Task.Run(async () =>
        {
            try
            {
                // landed: in another region, or here a jump of a few metres (a run goes under a metre and a half between
                // two looks); a minute at most
                long until = Environment.TickCount64 + 60_000;
                while (true)
                {
                    await Task.Delay(250);
                    if (gen != Volatile.Read(ref _landingGen) || Environment.TickCount64 > until) return;
                    if (_ops.Client is not { Network.CurrentSim: { } sim } || _ops.Me() is not { } me) continue;
                    if (sim.Handle != region) { if (sim.AgentMovementComplete) break; continue; }
                    if (was is { } w0 && Flat(me.Pos, w0) > 3) break;
                    was = me.Pos;
                }
                await OnStageAsync(from, name, gen, (taken, region));
            }
            catch (Exception e) { WalkNote($"audience: after an offer: {e.GetType().Name}: {e.Message}"); }
        });
    }

    /// <summary>She's just landed beside <paramref name="who"/> (their offer, or her own teleport to them where their floor
    /// wasn't in the model from afar): looked at as the region's people and things come in, for up to 20 s, and if it's
    /// up on a stage before an audience, she's set down among it (SetDownAsync). Given up when she moves or sits, a walk
    /// or a teleport of hers starts, or another landing comes. <paramref name="offer"/>: when the offer was taken, and
    /// the region she was in then.</summary>
    async Task OnStageAsync(UUID who, string name, int gen, (long Taken, ulong From)? offer = null)
    {
        await Task.Delay(1500);
        if (_ops.Me() is not { } landed) return;
        string? said = null;
        Show? last = null;
        for (long until = Environment.TickCount64 + 20_000; Environment.TickCount64 < until;)
        {
            if (last != null) await Task.Delay(1000);
            if (gen != Volatile.Read(ref _landingGen) || !AmongAudience()) return;
            if (_ops.Me() is not { } me || _ops.Client is not { } c) return;
            if (c.Self.SittingOn != 0 || Flat(me.Pos, landed.Pos) > 2 || _walk != null || OwnTeleport)
            {
                WalkNote($"audience: after landing beside {name}: she moved, sat or set off, so left where she is");
                return;
            }
            var show = last = await AudienceAsync(who, me.Pos, besideThem: true);
            if (show.Why != said) AudienceNote(name, Person(who)?.Pos ?? me.Pos, show);
            said = show.Why;
            if (show.Spot is { } spot)
            {
                name = await NameOfAsync(who) is var n && n != "someone" ? n : name;
                // (from another region, its "Arrived in Bay City." not said: held back as one of the app's own by the
                // move's teleport, or by one of hers just before, so the line names the region)
                var landedIn = offer is { } o && c.Network.CurrentSim is { } sim && sim.Handle != o.From && ArrivalSaidAt() < o.Taken ? me.Region : null;
                await SetDownAsync(who, name, spot, landedIn);
                return;
            }
            if (show.Off) return;
        }
        if (last is { Known: false }) WalkNote($"audience: after landing beside {name}: not told in 20 s, so left where she is");
    }

    /// <summary>Moves her from beside <paramref name="who"/> up on the stage down to <paramref name="spot"/> among the
    /// audience: a teleport within the region, facing them, said with where they are; walked where a teleport there
    /// would land elsewhere (the parcel's landing point, the region's telehub, as at most clubs: an offer's own landing
    /// isn't held to them, a teleport of hers is).</summary>
    async Task SetDownAsync(UUID who, string name, Vector3 spot, string? landedIn = null)
    {
        var lead = landedIn != null ? $"You landed in {landedIn}, up on the stage beside " : "You landed up on the stage beside ";
        if (SentElsewhere(spot) is { } why)
        {
            WalkNote($"audience: a teleport down to the audience wouldn't land there ({why}), so walked");
            _say($"{lead}{name}, so walking you down among the audience.");
            if (!await WalkAsync(spot, "the audience", 0.6)) return;
            var t = await FaceAsync(who);
            _say($"{name} is {(t is { } p ? _ops.Where(p) ?? "near" : "not here now")}.{AudienceOff()}");
            return;
        }
        if (await TeleportThereAsync(spot, spot, "the audience") is { } wrong)
        {
            _say($"{lead}{name}, and moving you down among the audience didn't work. {wrong}");
            return;
        }
        var them = await FaceAsync(who);
        _say($"{lead}{name}, so you're moved down among the audience: {name} is {(them is { } q ? _ops.Where(q) ?? "near" : "not here now")}.{AudienceOff()}");
    }

    /// <summary>Turns her to face someone (on the desktop; Second Life turns the avatar), and where they are now, or null
    /// when they aren't in view.</summary>
    async Task<Vector3?> FaceAsync(UUID who)
    {
        if ((await _ops.PeopleAsync(64)).FirstOrDefault(p => p.Id == who)?.Pos is not { } them || _ops.Me() is not { } me) return null;
        await _ops.DoAsync("TesselAgent", "move", new System.Text.Json.Nodes.JsonObject
        {
            ["face"] = Bearings.Compass(me.Pos.X, me.Pos.Y, them.X, them.Y), ["secs"] = 0.3, ["wait"] = true,
        });
        return them;
    }
}
