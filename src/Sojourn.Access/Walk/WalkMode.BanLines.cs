using Sojourn.Core.Agents;
using Vector2 = System.Numerics.Vector2;

namespace Sojourn.Access.Walk;

/// <summary>
/// Ban lines (docs/access-app.md > Walk mode > Ban lines): land she may not enter (BanLand), said as she heads for it and
/// stopped before when the app is driving. Claude Opus 5.5, after the blind tester rode a horse south over a
/// border into land only its group may enter: the region stood her up at its line and the horse went on without her,
/// into the next region, where she couldn't sit on it again. The region had told of that land 7 minutes before, from
/// its own side; nothing came as she came at it from the region next door.
/// - What's ahead, four times a second: the app's own drive's way (a route's track, the lane it steers along, the way
///   to the waypoints, where the one it drives after went) while it drives, as far as it takes to stop by the road's
///   braking (reckoned at 1 m/s/s, a second to react) and 15 m more, or 8 s of it, 30 m at least and 250 at most; else her own heading while she moves (a walk, a
///   ride, a drive of her own), bent as she's turning (a straight line off a bend runs into what's beside the road: in
///   her logs the region sent lines about 33 parcels on one ride, nearly all beside her road), 6 s of it, 20 m at least.
///   Each metre of it under the land's reach (BanLand.Closed.Reach) is looked up, the parcels she's in now excepted;
///   land not yet described there is asked about (BanLand.Ask), 30 m further on too. What her heading meets counts once
///   it's met at two looks running.
/// - Near, for her own driving and walking only: "Ban line, 6 metres, twelve o'clock." once it's within 3 s of her (6 m at
///   least), where the first was said further off (BanNear).
/// - Said once an approach (walk_bans): "Ban line, 30 metres, 12 o'clock: Hedge Garden in the next region; only its group
///   may enter." Again only once it hasn't been ahead for 20 s. With the sound on, the blocked sound from that way.
/// - The app's drive is held to a pace it can stop from 5 m before the land (the road's braking), and ends there once
///   it's stopped (or if it's under 2.5 m and still moving, with the vehicle stopped by its controls), saying why and how
///   to go on: a route's paused with its own words after; land closed by its flags alone she may be on the list of, so a
///   drive started again within 3 minutes of such a stop, its way going into that land, goes in (BanLand.LetThrough),
///   unless the region says no.
/// - The app's walk, standing, is stopped 3.5 m before land it's certain of (Closed.Sure; walks plan round it first:
///   PathPlanner.BanLines), and says why (BanStopWalk).
/// Every warning, hold and stop goes in the session log (`ban lines: ...`), with the land, how far, along what, and where
/// she was.
/// </summary>
public sealed partial class WalkMode
{
    /// <summary>Land closed to her, as the session has learned it.</summary>
    public BanLand Bans { get; }

    /// <summary>The app's walk stopped before land she may not enter, with the line why (Commands.StopForBanLine).</summary>
    public Action<string>? BanStopWalk { get; set; }

    /// <summary>A route is playing (Commands): a drive's end is said by it, with how to go on; a //drive typed alone isn't.</summary>
    public Func<bool>? RoutePlaying { get; set; }

    const long BanEvery = 250, BanAgain = 20_000, BanLetFor = 180_000, BanFresh = 1000;
    const float BanGap = 5f, BanTooClose = 2.5f, BanWalkStop = 3.5f, BanAskBeyond = 30f, BanMost = 250f;
    // braking reckoned gentler than a road's stop, and a second to react: over the line costs her the vehicle. The test's
    // kart, whose Down takes 5.6 m/s a press, held by the road's braking from 19 m at 8 m/s, stopped 3.5 m short
    const float BanBraking = 1f, BanReact = 1f;

    /// <summary>Closed land on a way: what, how far along the way from her, where (the grid's metres), along what way,
    /// when found and where she was then.</summary>
    sealed record BanHit(BanLand.Closed Land, float Along, Vector2 At, string Way, long Time, Vector2 From);

    /// <summary>The parcels she's in now (region, local id), as of the last look: open to her, whatever else says.</summary>
    public IReadOnlySet<(ulong, int)> BanInside => _banInside;

    /// <summary>The last ban line warning said (or that would have been, its cue off), for the agent API.</summary>
    public string? BanLastWarning { get; private set; }

    volatile BanHit? _banDrive;
    /// <summary>What's been said of a parcel this approach: when, how far off, when it was last ahead, the near one said.</summary>
    sealed class BanTold { public long Said, Ahead; public float SaidAlong; public bool Near; }
    readonly Dictionary<(ulong, int), BanTold> _banTold = new();
    volatile HashSet<(ulong, int)> _banInside = new();
    (ulong Region, int Id, long At, bool Unsure)? _banStop;
    /// <summary>A drive started again soon after a stop before land closed by its flags alone, till its way is known.</summary>
    (ulong Region, int Id, long At)? _banLetIf;
    long _banAt, _banWalkAt, _banTurnAt, _banWatchAt;
    bool _banConvoyWas, _banBlocked;
    float _banTurnWas, _banTurn;            // the way she was going at the last look (radians), and how fast it turns
    (ulong, int)? _banSeen;                 // what her heading met at the last look (said once met at two running)
    string? _banHeldFor;

    /// <summary>How far ahead her own heading is looked along: 6 s of it, 20 m at least, 150 at most.</summary>
    static float BanReachAhead(float speed) => Math.Clamp(speed * 6f, 20f, 150f);

    static float BanReach(float speed) => Math.Clamp(MathF.Max(MathF.Max(30f, speed * 8f), speed * speed / (2 * BanBraking) + speed * BanReact + BanGap + 15f), 30f, BanMost);

    /// <summary>The window's tick (four times a second): what's ahead, said, and the drive's hit kept for ConvoyTick.</summary>
    void BanTick(Body b, long now)
    {
        if (now - _banAt < BanEvery) return;
        _banAt = now;
        var me = Global(b);
        _banInside = Bans.Inside(me, b.Pos.Z, now);
        if (now - _banWatchAt >= 1000 && S.Client is { } wc) { _banWatchAt = now; Bans.Watch(wc, now); }
        // (a drive started again soon after a stop before land closed by its flags alone: she's on its list, as she was told,
        // where its way goes on into that land; one started after she drove round it by hand doesn't, and it stays closed:
        // let through for the session, the app would drive into it on the way back. Neon's audit)
        // (weighed once the drive has a way: steering along the road has none till its first decision lays the lane, nor driving
        // after someone till they're seen. Looked at before that, about one start in five, the stop went unweighed and she was
        // stopped there again: Neon's audit)
        bool convoy = _convoy != null;
        if (convoy && !_banConvoyWas)
        {
            _banLetIf = _banStop is { Unsure: true } st && now - st.At < BanLetFor ? (st.Region, st.Id, st.At) : null;
            _banStop = null;
        }
        else if (!convoy) _banLetIf = null;
        _banConvoyWas = convoy;
        float speed = Speed(b), reach = BanReach(MathF.Max(speed, SeatSpeed(1000) ?? 0));
        var client = S.Client;
        // (her height over the ground, where her region's terrain has come; else the way's looked at at her own height: taken
        // as 0, a sky track's way was looked at on the ground below, Neon's audit)
        float? over = Bans.GroundAt(me) is { } g0 ? MathF.Max(0, b.Pos.Z - g0) : null;
        BanHit? hit = null;
        if (_convoy is { } c && DriveWay(c, b, me) is { } way)
        {
            hit = FirstClosed(way, reach, "drive", c.Doing, b, me, over, now, client);
            if (_banLetIf is { } li)
            {
                _banLetIf = null;
                bool into = hit is { } lh && lh.Land.Region == li.Region && lh.Land.Id == li.Id;
                if (into) { Bans.LetThrough(li.Region, li.Id); hit = null; }
                Note(Inv($"ban lines: a drive started {(now - li.At) / 1000.0:0} s after stopping before parcel {li.Id}, land closed by its flags: {(into ? "its way goes into it: let through" : "its way doesn't go into it first: not let through")}"));
            }
            _banDrive = hit;
        }
        else
        {
            _banDrive = null;
            if (speed > 0.5f)
            {
                // along the way she's turning, as fast as she's turning (on a bend a straight line runs off the road into
                // whatever's beside it); flying, or well up, the height goes on as it's going, else it follows the ground
                float heading = MathF.Atan2(b.Vel.Y, b.Vel.X);
                float dt = (now - _banTurnAt) / 1000f;
                float turn = speed > 1f && dt is > 0.05f and < 1f ? Math.Clamp(Wrap(heading - _banTurnWas) / dt, -1f, 1f) : 0f;
                _banTurn = _banTurn * 0.5f + turn * 0.5f;
                (_banTurnWas, _banTurnAt) = (heading, now);
                bool aloft = b.Flying || over > 10f;
                float rise = Math.Clamp(b.Vel.Z / speed, -1f, 1f);
                float ahead = BanReachAhead(speed);
                var ray = new List<(Vector2 P, float? Z)> { (me, aloft ? b.Pos.Z : null) };
                var at = me;
                for (float d = 2f; d <= ahead + BanAskBeyond; d += 2f)
                {
                    // (turned at most a quarter round: past that, where she'll be is anyone's guess)
                    float th = heading + Math.Clamp(_banTurn * d / speed, -MathF.PI / 2, MathF.PI / 2);
                    at += new Vector2(MathF.Cos(th), MathF.Sin(th)) * 2f;
                    ray.Add((at, aloft ? b.Pos.Z + rise * d : null));
                }
                hit = FirstClosed(ray, ahead, "ahead", null, b, me, over, now, client);
                // (said once met at two looks running: a heading sweeping across it as she turns isn't heading for it)
                var seen = hit is { } hs ? (hs.Land.Region, hs.Land.Id) : ((ulong, int)?)null;
                if (hit != null && _banSeen != seen) { _banSeen = seen; hit = null; }
                else _banSeen = seen;
            }
            else (_banSeen, _banTurn) = (null, 0);
        }
        if (hit != null) BanSay(hit, b, now);
        BanWalk(hit, b, now);
        if (_banTold.Count > 64) foreach (var old in _banTold.Where(kv => now - kv.Value.Ahead > 10 * 60_000).Select(kv => kv.Key).ToList()) _banTold.Remove(old);
    }

    /// <summary>The app's drive's way on from her (the grid's metres; a height where it's held to one or a route's track
    /// has its own, else null: on the ground at her height over it), or null where it has none.</summary>
    List<(Vector2 P, float? Z)>? DriveWay(Convoy c, Body b, Vector2 me)
    {
        var way = new List<(Vector2, float?)>();
        if (c.Route is { } r)
        {
            if (r.P.Length < 2) return null;
            // (eased toward the road's lane where the track runs along it, as the drive aims: WalkMode.RouteLane.cs)
            if (r is { Lane: not null, Fly: null, Leg: null }) { RouteLaneWay(r, b, me, way); return way.Count > 1 ? way : null; }
            int i = r.SegmentAt(r.Along);
            bool flown = r.Fly != null;
            // (a track recorded with its heights goes at them, on the ground too: off a hill onto a high bridge, her height over
            // the hill isn't the bridge's over the valley)
            bool heights = !flown && r.Z(r.Along) != null;
            way.Add((me, flown || heights ? b.Pos.Z : null));
            for (int k = i + 1; k < r.P.Length; k++)
            {
                if (r.S[k] - r.Along > BanMost + BanAskBeyond) break;
                float? z = !flown ? r.Track.Points[k].Z : r.Track.Points[k].Z is { } tz ? tz
                    : r.LegHigh is { } lh && k < lh.Length && Bans.GroundAt(r.P[k]) is { } g ? g + lh[k] : b.Pos.Z;
                way.Add((r.P[k], z));
            }
            return way.Count > 1 ? way : null;
        }
        if (c.Road is { Path: { P.Length: > 1 } path })
        {
            // (from the lane's point nearest her on)
            int near = 0;
            float best = float.MaxValue;
            for (int k = 0; k < path.P.Length; k++)
            {
                float d = Vector2.DistanceSquared(path.P[k], me);
                if (d < best) (best, near) = (d, k);
            }
            way.Add((me, null));
            for (int k = near + 1; k < path.P.Length; k++) way.Add((path.P[k], null));
            return way.Count > 1 ? way : null;
        }
        if (c.Route == null && c.Road == null && c.Way.Count > 0)
        {
            way.Add((me, null));
            foreach (var p in c.Way) way.Add((p, null));
            return way;
        }
        return null;
    }

    /// <summary>The first closed land along a way within reach, the parcels she's in now excepted; on the way, the first
    /// place not yet known (within reach and 30 m on) asked about.</summary>
    BanHit? FirstClosed(List<(Vector2 P, float? Z)> way, float reach, string kind, string? doing, Body b, Vector2 me, float? over, long now, LibreMetaverse.GridClient? client)
    {
        float along = 0;
        bool tried = false;
        for (int i = 0; i + 1 < way.Count && along <= reach + BanAskBeyond; i++)
        {
            var (a, za) = way[i];
            var (e, ze) = way[i + 1];
            float len = Vector2.Distance(a, e);
            if (len < 1e-3f) continue;
            for (float t = i == 0 ? 0.5f : 0f; t < len && along + t <= reach + BanAskBeyond; t += 1f)
            {
                var p = Vector2.Lerp(a, e, t / len);
                float z = za is { } z0 && ze is { } z1 ? z0 + (z1 - z0) * t / len : over is { } o && Bans.GroundAt(p) is { } g ? g + o : b.Pos.Z;
                if (along + t <= reach && Bans.At(p, z, _banInside) is { } land)
                    return new BanHit(land, along + t, p, doing ?? kind, now, me);
                if (!tried && client != null && !Bans.KnownAt(p)) { tried = true; Bans.Ask(client, p, now); }
            }
            along += len;
        }
        return null;
    }

    /// <summary>A warning, once an approach: again only once it's not been ahead for 20 s.</summary>
    void BanSay(BanHit h, Body b, long now)
    {
        var key = (h.Land.Region, h.Land.Id);
        bool again = !_banTold.TryGetValue(key, out var told) || now - told.Ahead > BanAgain;
        if (again) _banTold[key] = told = new BanTold { Said = now, SaidAlong = h.Along };
        told!.Ahead = now;
        if (!again) { BanNear(h, b, told, now); return; }
        var line = BanWords(h, b);
        bool driving = h.Way != "ahead";
        BanLastWarning = driving ? line + " I'll stop before it." : line;
        Note(Inv($"ban lines: warned of {h.Land.Log}, {h.Along:0} m ahead along {(driving ? $"the way it's {h.Way}" : "her heading")}, at {Where(h.At)}; she at {b.RegionName} {b.Pos.X:0.0},{b.Pos.Y:0.0},{b.Pos.Z:0.0} at {Speed(b):0.0} m/s{(b.Sitting ? $" on {b.SeatName ?? "a seat"}" : "")}"));
        if (_set.WalkSound("bans")) Sounds.Play(CueSounds.Cue.Blocked, _set.WalkLevel("bans"), Around(b, MathF.Atan2(h.At.Y - Global(b).Y, h.At.X - Global(b).X)));
        if (_set.WalkText("bans")) Line(driving ? line + " I'll stop before it." : line, history: false);
    }

    /// <summary>Her own driving or walking (not the app's: its drives and walks stop by themselves): a short one again
    /// once it's within 3 s of her, 6 m at least, where the first was said further off than that, so she still has time
    /// to turn (her ask). Once an approach, as the first.</summary>
    void BanNear(BanHit h, Body b, BanTold told, long now)
    {
        // (nor just after the app's walk was stopped before it: that said why, and its walk is let go of then)
        if (told.Near || h.Way != "ahead" || Walking?.Invoke() != null || now - _banWalkAt < 5000) return;
        float near = BanNearAt(MathF.Max(Speed(b), SeatSpeed(1000) ?? 0));
        if (h.Along > near || told.SaidAlong <= near * 1.3f) return;
        told.Near = true;
        var line = $"Ban line, {RoadWarnings.Metres(h.Along)}, {BanClock(h, b)}.";
        BanLastWarning = line;
        Note(Inv($"ban lines: near: {h.Land.Log}, {h.Along:0.0} m ahead along her heading (first said {told.SaidAlong:0} m off, {(now - told.Said) / 1000.0:0.0} s before), at {Where(h.At)}; she at {b.RegionName} {b.Pos.X:0.0},{b.Pos.Y:0.0},{b.Pos.Z:0.0} at {Speed(b):0.0} m/s{(b.Sitting ? $" on {b.SeatName ?? "a seat"}" : "")}"));
        if (_set.WalkSound("bans")) Sounds.Play(CueSounds.Cue.Blocked, _set.WalkLevel("bans"), Around(b, MathF.Atan2(h.At.Y - Global(b).Y, h.At.X - Global(b).X)));
        if (_set.WalkText("bans")) Line(line, history: false);
    }

    /// <summary>How near the short second warning comes: 3 s of her speed, 6 m at least.</summary>
    static float BanNearAt(float speed) => MathF.Max(6f, speed * 3f);

    /// <summary>"Ban line, 30 metres, 12 o'clock: Hedge Garden in Eastmoor; only its group may enter." (the region named
    /// where it's not hers)</summary>
    string BanWords(BanHit h, Body b) =>
        $"Ban line{(h.Way == "ahead" ? "" : " on the way")}, {RoadWarnings.Metres(h.Along, true)}, {BanClock(h, b)}: {LandWords(h.Land, b.Region)}; {h.Land.WhoMay}.";

    /// <summary>Where the way meets it, by the clock from where she faces.</summary>
    string BanClock(BanHit h, Body b)
    {
        var me = Global(b);
        double toward = Bearings.Compass(me.X, me.Y, h.At.X, h.At.Y);
        double facing = Compass(b.Yaw + (b.Sitting ? LearnedFacing(b) ?? 0 : 0));
        return Bearings.Clock(toward - facing);
    }

    /// <summary>The land by its name, and its region where that isn't hers: "Hedge Garden in Eastmoor", "land with no name".</summary>
    static string LandWords(BanLand.Closed land, ulong mine) => land.Called + (land.Region != mine && land.RegionName.Length > 0 ? $" in {land.RegionName}" : "");

    /// <summary>A place of the grid as region and point, for the log.</summary>
    string Where(Vector2 g)
    {
        foreach (var w in S.VisibleRegions())
        {
            LibreMetaverse.Utils.LongToUInts(w.Handle, out var rx, out var ry);
            float x = g.X - rx, y = g.Y - ry;
            if (x >= 0 && y >= 0 && x < w.SizeX && y < w.SizeY) return Inv($"{w.Name} {x:0},{y:0}");
        }
        return Inv($"{g.X:0},{g.Y:0} (the grid's metres)");
    }

    // --- the app's drive held and stopped -----------------------------------------------------------------------------

    /// <summary>From ConvoyTick, once its aim and pace are decided: closed land on the drive's way caps its pace to what
    /// stops 5 m before it, and ends the drive there, saying why. False when it ended the drive.</summary>
    bool BanHold(Convoy c, Body b, Vector2 me, float pace, long now, ref float target, ref bool waiting)
    {
        if (_banBlocked && c.Route is { Leg: null } r0) r0.Blocked = false;
        _banBlocked = false;
        if (_banDrive is not { } h || now - h.Time > BanFresh)
        {
            if (_banHeldFor != null) { Note($"ban lines: no longer holding the drive for {_banHeldFor}"); _banHeldFor = null; }
            return true;
        }
        float d = MathF.Max(0, h.Along - Vector2.Distance(me, h.From));
        bool paced = c.Route != null || c.Road != null;
        float room = MathF.Sqrt(2 * BanBraking * MathF.Max(0, d - BanGap - pace * BanReact));
        if (paced && room < target)
        {
            target = room;
            if (c.Route is { } r) { r.Blocked = true; _banBlocked = r.Leg == null; }
            else if (c.Road is { } rd) rd.Limit = "the ban line";
            waiting |= room < 0.3f && pace < 0.5f;
            if (_banHeldFor != h.Land.Log)
            {
                _banHeldFor = h.Land.Log;
                Note(Inv($"ban lines: holding the drive ({c.Doing}) for {h.Land.Log}, {d:0} m ahead: its pace {room:0.0} m/s at most, to stop {BanGap:0} m before it; she at {b.RegionName} {b.Pos.X:0.0},{b.Pos.Y:0.0} at {pace:0.0} m/s"));
            }
        }
        bool there = d <= BanGap + 1.5f && pace < 0.5f;
        bool tooNear = d <= BanTooClose;
        bool notPacedStop = !paced && d <= Room(pace) + BanGap + 2f;
        if (!there && !tooNear && !notPacedStop) return true;
        var land = h.Land;
        string what = LandWords(land, b.Region);
        string goes = c.Route is { Leg: null } ? ", and the route's track goes into it" : c.Road != null ? ", and the road goes into it" : c.Route?.Leg != null ? ", on the way to the next point" : $", where {c.Name} went";
        // how to go on: a route's own words follow (//route resume, skip, stop), and a leg's (DriveKey drives on)
        bool route = c.Route is { Leg: null } && RoutePlaying?.Invoke() == true;
        string how = route
            ? land.Sure ? " To get past, drive round it yourself to where the track comes out." : " If you're on its list, //route resume drives on into it; if not, drive round it yourself to where the track comes out."
            : c.Route is { Leg: null } ? land.Sure ? " Drive round it yourself." : " If you're on its list, the same //drive again goes into it; if not, drive round it yourself."
            : c.Route?.Leg != null ? land.Sure ? " Drive round it yourself." : " If you're on its list, driving on goes into it; if not, drive round it yourself."
            : c.Road != null ? land.Sure ? " Drive round it yourself." : $" If you're on its list, {DriveKey} drives on into it; if not, drive round it yourself."
            : land.Sure ? "" : " If you're on its list, driving after them again goes in.";
        // (stopped there by its pace; nearer, or driving after someone, still moving: stopped by its controls)
        bool moving = !there && Moving(b);
        string stopping = moving && StartVehicleStop(b, "a ban line", heldUp: true) is { } not ? $" {not}" : "";
        var line = $"{(moving ? "Stopping" : "Stopped")} {RoadWarnings.Metres(d)} before {what}{goes}: {land.WhoMay}, so I've let go of the keys.{stopping}{how}";
        Note(Inv($"ban lines: stopped the drive ({c.Doing}) {d:0.0} m before {land.Log}{(tooNear && moving ? ", too near to stop by its pace: stopped by its controls" : "")}; she at {b.RegionName} {b.Pos.X:0.0},{b.Pos.Y:0.0},{b.Pos.Z:0.0} at {pace:0.0} m/s"));
        _banStop = (land.Region, land.Id, now, !land.Sure);
        _banHeldFor = null;
        _banDrive = null;
        EndConvoy(line, "a ban line");
        // (a //drive typed alone hands its end to nobody to say)
        if (c.Route is { Leg: null } && !route) Line(line);
        return false;
    }

    // --- the app's walk ---------------------------------------------------------------------------------------------

    /// <summary>The app's own walk (a //go, a follow, a route's walk), standing: land it's certain of 3.5 m ahead on her
    /// heading stops it, once in 10 s.</summary>
    void BanWalk(BanHit? h, Body b, long now)
    {
        if (h is not { Way: "ahead" } || b.Sitting || !h.Land.Sure || h.Along > BanWalkStop || Walking?.Invoke() is not { } target || now - _banWalkAt < 10_000) return;
        _banWalkAt = now;
        var land = h.Land;
        string what = LandWords(land, b.Region);
        Note(Inv($"ban lines: stopped the walk to {target.Name} {h.Along:0.0} m before {land.Log}; she at {b.RegionName} {b.Pos.X:0.0},{b.Pos.Y:0.0},{b.Pos.Z:0.0}"));
        BanStopWalk?.Invoke($"Stopped before {what}, just ahead: {land.WhoMay}.");
    }

}
