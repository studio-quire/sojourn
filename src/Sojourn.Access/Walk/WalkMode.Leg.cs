using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using LibreMetaverse;
using Microsoft.Extensions.Logging;
using Sojourn.Render.World;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

namespace Sojourn.Access.Walk;

/// <summary>
/// A drive's waypoints (docs/access-app.md > Walk mode > A drive's waypoints): one leg's card (WaypointCard) kept going
/// while she rides, in two layers. The telling: where she is against the next point, whoever drives and whatever she's on
/// or on foot; each point as she gets to it, with the words its maker wrote there, and which is next, how far and which
/// way. The driving, on top of it where it can be done: straight from point to point in the air or on open water (a
/// RouteRun, as a route's drive has, over a track laid through the points), or steering along the road (RoadRun) with the
/// points picking the way at a junction. She sets the pace in either. The driving ending, by her or by itself, leaves the
/// telling going; Shift+E or //route resume drives again. On foot, where a leg gets out and walks, the same keys walk her
/// from point to point, by the app's own walk to a place.
/// Claude Opus 5.6, for the blind tester's question whether a vehicle could follow a group drive's HUD.
/// </summary>
public sealed partial class WalkMode
{
    const long LegEvery = 200, LegQuietMost = 60_000;
    // The next point's words held this long for the drive's own HUD to say them first, if she wears it (taken as said when they come
    // up to LegHeardBefore ahead of our counting the one before): heard from it, they aren't said again. Once it has said
    // one point's, the rest of a point's line doesn't wait, and its words are only said if the HUD hasn't in LegHudLate
    const long LegHudWait = 2500, LegHudLate = 5000, LegHeardBefore = 8000, LegHoldFor = 8000;
    // Further from the point than the nearest it's been by this, or by how near counts: said once
    const float LegStartBy = 40f;   // this near the first point she's at the start
    const float LegAway = 60f;
    // The track laid again from where she is: off it by LegWide for LegWideFor, or gone by the point without its counting;
    // LegRelays times for one point, then let go of
    const float LegWide = 30f;
    const long LegWideFor = 2000;
    const int LegRelays = 3;
    // On foot: a point not got to tried again this often, after this long
    const int LegTries = 2, LegTryAfter = 3000;
    // Paces no point asks for, at a point where the way turns (more than LegTurnFrom degrees), or that has to be gone right by
    const float LegOpen = 100f, LegTurnFrom = 20f, LegTight = 25f, LegTightPace = 8f;
    // A climb or drop of over LegRise steeper than LegSteep is flown up first, then along; or along, then down
    const float LegRise = 5f, LegSteep = 0.25f;
    // Something standing on the way: looked for as far as it takes to stop at RoadStopBraking and LegLookMore (LegLookMost
    // at most: the collision model's reach), stopped LegGap short of it; Up goes on regardless, past it by LegGoOn
    const float LegLookMore = 12f, LegLookMost = 64f, LegGap = 8f, LegGoOn = 30f, LegHalf = 1.5f;
    // At a junction the point used to pick the way by is LegPickFrom off it at least; a way is picked when it's within
    // LegPickWithin of the point's direction and nearer it than any other by LegPickClear (degrees)
    const float LegPickFrom = 15f, LegPickWithin = 70f, LegPickClear = 25f;
    // Straight over the ground: a card's next point no further than LegLandMost off, nor higher or lower than LegLandRise (a
    // flight's card, begun on the ground); looked ahead LegLandOver above the way, LegLandHalf to each side, stopped LegLandGap
    // short. A route walked and now ridden sets off by itself at LegRidePace
    const float LegLandMost = 150f, LegLandRise = 12f, LegLandOver = 0.5f, LegLandHalf = 0.7f, LegLandGap = 4f, LegRidePace = 4f;
    // On the ground: the seat no further than LegAloft over the floor or the water. Further up for LegAloftFor in a drive over the
    // ground (higher and longer than a horse's jump), it lets go
    const float LegAloft = 5f;
    const long LegAloftFor = 2000;
    // Let go of as it fell: down LegFellBy since it went up in the air, or falling faster than LegFellFast. Down once its height
    // has held for LegLanded (LegFallMost at most). Further than LegFellBelow under the way where she is, it's off it: not
    // flown up to the next point, and after a fall not driven on till it's back at the way's level. A point within
    // LegLevelWithin of her height is at her level
    const float LegFellBy = 1.5f, LegFellFast = 2f, LegFellBelow = 6f, LegLevelWithin = 3f;
    const long LegLanded = 1000, LegFallMost = 20_000;

    sealed class LegRun
    {
        public required string Name;
        public required IReadOnlyList<Waypoint> Points;   // each in the grid's metres
        public string? To, NextCard;
        public long CountedAt;                 // the last point counted
        public int Next;                       // the point she's on her way to; Points.Count once the last has counted
        public float Nearest = float.PositiveInfinity;   // the nearest she's been to it
        public bool AwayTold;
        public int Votes, Relays;
        public long LookAt, HoldUntil, SaidAt = Environment.TickCount64;
        public int Pace;                       // hers, an index into RoadPaces
        public bool Hud;                       // a drive HUD's card, not a plain list of places
        public bool Route;                     // a route's walks, ridden (RouteOtherWay), not a card's points
        public string Then = "";               // said at its end (a route's: what's left of it on foot)
        public bool OverLand;                  // being driven straight over the ground
        public long AloftSince;                // over the ground, the seat up in the air (LegAloft) since
        public float AloftZ;                   // its height then
        public LegFall? Fall;                  // let go of as it fell off the way, till it's back at the way's level
        public bool Hinted;                    // told that the points go on being said, and how to drive on
        public int Stop = -1;                  // the stop she's at or being taken to (its point), till she goes on
        public Vector2? StopAt;                // where the vehicle stood once there
        public (long At, int Point)? Say;      // a point that has counted, its line to come
        public bool HudSpeaks;                 // something of hers has said a point's words
        public (long At, int Point)? Owed;     // a point's words left to it, said if it hasn't by then
        public bool Walking;                   // on foot, being walked from point to point
        public bool Halt;                      // stopped by her, also between two walks (going up over water)
        public bool Rewalk;                    // a point left out meanwhile: walked on to the one after from where she is
        public bool BeaconOff;
        public Target? Beacon;                 // on the next point (one for each, so it's told as the same one tick to tick)
        public int BeaconFor = -1;
        public Vector2? GoneOn;                // something on the way she said to go on past
        public Vector2? BlockTold;
        public bool BlockStopTold;
        public long WrongWayAt = long.MinValue / 2;
        public readonly List<(long At, string Words)> Heard = new();   // what things she wears have said lately

        public Waypoint? Point => Next < Points.Count ? Points[Next] : null;
        /// <summary>The first stop at or after the next point, else the last point: how far a drive goes.</summary>
        public int End { get { for (int i = Next; i < Points.Count; i++) if (Points[i].Stop != null) return i; return Points.Count - 1; } }
        public string Last => To ?? Points[^1].Region;
    }

    /// <summary>A fall off the way, watched till the seat is down: its height as last seen, since when it's stayed there.</summary>
    sealed class LegFall(long at)
    {
        public readonly long At = at;
        public float LastZ = float.NaN;
        public long StillSince;
        public bool Down;                      // come to rest (or LegFallMost gone by), and said where
    }

    LegRun? _leg;
    readonly ConcurrentQueue<string> _legHeard = new();

    /// <summary>A line that comes by itself in its turn with what arrives, not cutting in on it (MainForm's Announce);
    /// its quoted parts are marked.</summary>
    public Action<string>? InTurn { get; set; }

    /// <summary>A leg's waypoints are being told (its card's name), driven or not.</summary>
    public string? LegName => _leg?.Name;
    /// <summary>The app is driving to them now (or stopping at the end of a stretch of them).</summary>
    public bool LegDriving => _leg != null && (_convoy is { Route.Leg: not null } or { Road.Leg: not null } || _routeEnding?.Run.Leg != null);

    /// <summary>Walks her to a spot (this region's metres) as //go does, round what's in the way and said as it goes: whether
    /// she got there, or null when she, or something else, ended it (Commands.WalkForAsync). The bool: the height given.</summary>
    public Func<Vector3, string, bool, Task<bool?>>? WalkTo { get; set; }

    static string Theirs(string words) => Sojourn.Core.Access.LineSources.Theirs(words);
    static string LegDistance(float m) => DriveTrack.LengthWords(m);
    string DriveKey => On ? "Shift+E" : "//route resume";

    void LegLog(string line)
    {
        Log($"leg: {line}");
        S.Log.LogInformation("leg: {Line}", line);
    }

    // --- starting, skipping, ending ------------------------------------------------------------------------------------

    /// <summary>A card played: its points told from now on, and driven where they can be. <paramref name="note"/>: anything
    /// about the card to say with it (points left out).</summary>
    public void LegStart(string name, WaypointCard card, string note, bool route = false, string then = "")
    {
        if (_leg is { Walking: true }) StopOthers?.Invoke();
        LegEnd();
        if (Me() is not { } b) { Line("Not in a region yet."); return; }
        var l = _leg = new LegRun { Name = name, Points = card.Points, To = card.To, NextCard = card.NextCard, Route = route, Hud = card.Hud, Then = then };
        // begun part of the way along (joining late, back after a crash): from the point she's by, unless that's the first
        // (the first of those about as near: a trail out and back passes its places twice. And by the first is at the start,
        // though the last is nearer: most riding trails end where they begin, and one walked by us was over as it started)
        float nearest = l.Points.Min(p => LegOff(p, b));
        int near = Enumerable.Range(0, l.Points.Count).First(i => LegOff(l.Points[i], b) <= nearest + 10);
        bool part = near > 0 && nearest <= MathF.Max(l.Points[near].Within, LegAway) && LegOff(l.Points[0], b) > MathF.Max(l.Points[0].Within, LegStartBy);
        if (part) l.Next = near;
        float length = 0;
        for (int i = 1; i < l.Points.Count; i++) length += Vector2.Distance(At(l.Points[i - 1]), At(l.Points[i]));
        LegLog($"a card of {l.Points.Count} points, {length:0} m, {l.Points.Count(p => p.Stop != null)} stops, {l.Points.Count(p => p.Words.Length > 0)} with words, from point {l.Next + 1} in {b.RegionName}; "
            + $"{card.Unread} lines not read{(card.Unknown.Count > 0 ? $"; not known: {string.Join(", ", card.Unknown)}" : "")}");
        string to = l.To is { } end ? $", to {Theirs(end)}" : "";
        string lead = (route ? $"Playing {Theirs(name)}, {LegDistance(length)}, and you're riding, so {b.SeatName ?? "your seat"} takes you.{note}"
                : $"{Theirs(name)}: {l.Points.Count} points, {LegDistance(length)}{to}.{note}")
            + (part ? $" You're by point {near + 1}, so it goes on from there." : "");
        if (!card.NearSaid) lead += $" It doesn't say how near a point counts, so {WaypointCard.UsualWithin:0} metres: if the drive has a card called *defaults, keep it in the same folder as this one.";
        if (card.NoAutopilot) lead += " Its maker asks for no autopilot on this leg, so whether I drive is yours to weigh.";
        LegSay($"{lead} {LegDrive(l, first: true)}");
    }

    /// <summary>How far she is over the ground from the nearest of a way's points, or of the straight lines between them.</summary>
    public float FarFrom(IReadOnlyList<Waypoint> points)
    {
        if (Me() is not { } b) return float.PositiveInfinity;
        var me = Global(b);
        float best = float.PositiveInfinity;
        for (int i = 0; i + 1 < points.Count; i++)
        {
            var (a, d) = (At(points[i]), At(points[i + 1]) - At(points[i]));
            float t = d.LengthSquared() < 0.01f ? 0 : Math.Clamp(Vector2.Dot(me - a, d) / d.LengthSquared(), 0, 1);
            best = MathF.Min(best, Vector2.Distance(me, a + d * t));
        }
        return best;
    }

    /// <summary>The leg put away, quietly: another begun, or a route.</summary>
    public void LegEnd()
    {
        if (_leg is not { } l) return;
        _leg = null;
        LegLog($"ended at point {Math.Min(l.Next + 1, l.Points.Count)} of {l.Points.Count}");
        if (_convoy is { Route.Leg: not null } or { Road.Leg: not null }) EndConvoy(null, "its waypoints put away");
        if (_routeEnding?.Run.Leg != null) _routeEnding = null;
    }

    /// <summary>//route stop: a drive under way stopped, the points told on; with none under way, the leg ended.</summary>
    public void LegStop()
    {
        if (_leg is not { } l) return;
        if (LegDriving || l.Walking) { RequestStop(); return; }
        LegEnd();
        LegSay($"No more waypoints: {Theirs(l.Name)} ended at point {Math.Min(l.Next + 1, l.Points.Count)} of {l.Points.Count}.");
    }

    /// <summary>//route skip: on to the point after the next.</summary>
    public void LegSkip()
    {
        if (_leg is not { } l || Me() is not { } b) return;
        if (l.Next >= l.Points.Count - 1) { LegSay($"{Theirs(l.Last)} is the last point, so there's none to go on to. //route stop ends the waypoints."); return; }
        var was = l.Points[l.Next];
        LegOn(l, l.Next + 1);
        l.Say = null;
        LegLog($"point {l.Next} left out by //route skip");
        if (_convoy is { Route: { Leg: not null } r }) _convoy.Route = LegTrack(l, b, r.Fly);
        LegSay($"Left out {Theirs(was.Region)}. {LegNext(l, b)}{LegAbout(l.Points[l.Next])}");
        if (l.Walking) { l.Rewalk = true; StopOthers?.Invoke(); }
    }

    /// <summary>Shift+E, //route resume: driving, she's given the wheel; not, it drives on.</summary>
    public void LegKey(bool give)
    {
        if (_leg is not { } l) return;
        if (_convoy is { Route.Leg: not null } or { Road.Leg: not null })
        {
            if (give) EndConvoy($"The wheel's yours: no longer {_convoy.Doing}.", "she took the wheel");
            else LegLine();
            return;
        }
        if (l.Walking) { if (give) StopKey(Me()); else LegLine(); return; }
        if (Me() is { Sitting: false }) { _ = LegWalkAsync(l); return; }
        if (_routeEnding?.Run.Leg != null) { Line("Stopping at a point just now: once it has, that drives on.", history: false); return; }
        LegSay(LegDrive(l, first: false));
    }

    void LegOn(LegRun l, int next) =>
        (l.Next, l.Nearest, l.AwayTold, l.Votes, l.Relays, l.HoldUntil, l.Stop, l.StopAt) = (next, float.PositiveInfinity, false, 0, 0, 0, -1, null);

    /// <summary>Said at once, an answer to her; its quoted parts marked.</summary>
    void LegSay(string text)
    {
        if (_leg is { } l) l.SaidAt = Environment.TickCount64;
        Line(text);
    }

    // --- the driving -----------------------------------------------------------------------------------------------------

    enum LegWay { None, Air, Water, Road, Land }

    /// <summary>Drives on from here, if it can: the words saying so, with what's next, or why it can't.</summary>
    string LegDrive(LegRun l, bool first)
    {
        if (Me() is not { } b) return "Not in a region yet.";
        string next = LegNext(l, b) + (first && l.Point is { } to ? LegAbout(to) : "");
        if (l.Point is not { } p) return $"That was the last point, {Theirs(l.Last)}.";
        if (!b.Sitting) return $"You're on foot, so I'll say the points as you get to them, with a beacon on the next. {DriveKey} walks you from one to the next. {next}";
        string seat = b.SeatName ?? "your seat";
        string? cant = !KeysKept ? $"{seat} hasn't taken your keys, so you're riding it, not driving it" : _railTrack != null ? $"{seat} runs on rails"
            : Throttle != null ? $"{seat} runs on a throttle" : null;
        if (cant != null) return $"I can't drive here: {cant}. I'll say the points as you get to them. {next}";
        var how = LegHow(l, p, b, out string why);
        LegLog($"to drive: {how.ToString().ToLowerInvariant()}{(why.Length > 0 ? $" ({why})" : "")}, {b.Pos.Z:0} m up, point {l.Next + 1} {LegOff(p, b):0} m off at {p.Z:0}");
        if (how == LegWay.None) return $"{why} I'll say the points as you get to them. {next}";
        float speed = SeatSpeed(1000) ?? Speed(b);
        if (speed > 1 || l.Route && l.Pace == 0) l.Pace = Array.IndexOf(RoadPaces, RoadPaces.Skip(1).MinBy(v => MathF.Abs(v - (speed > 1 ? speed : LegRidePace))));
        l.OverLand = how == LegWay.Land;
        (l.Stop, l.StopAt, l.Relays) = (-1, null, 0);
        bool road = how == LegWay.Road;
        if (_convoy is { } was) EndConvoy($"No longer {was.Doing}: driving to the waypoints instead.");
        if (road) RoadStart(b, Road!.Current!, l);
        else LegStraight(l, b, how == LegWay.Air);
        string pace = l.Pace == 0 ? "" : $" at {SpeedWords(RoadPaces[l.Pace])}";
        string what = road ? $"Steering along the road{pace}, the way to each point" : how == LegWay.Air ? $"Flying straight from point to point{pace}" : $"Going straight from point to point{pace}";
        if (!first) return $"{what}.{(l.Pace == 0 ? " Up sets off." : "")} {next}";
        string keys = road ? "Up and Down set the pace, Left and Right pick another way at a junction, Shift+E gives you the wheel, Space stops."
            : "Up and Down set the pace, Left or Right gives you the wheel, Space stops.";
        return $"{next} {what}. {(On ? "" : "In walk mode, ")}{(l.Pace == 0 ? "Up sets off: " : "")}{keys}";
    }

    /// <summary>On foot: walked to the next point, and on from each to the one after, to a stop or the last. The points are
    /// told as they count, before she's quite at one, and each walk goes to the point itself, so no corner's cut.</summary>
    async Task LegWalkAsync(LegRun l)
    {
        if (WalkTo is not { } walk || Me() is not { } from) return;
        if (l.Point is null) { LegSay($"That was the last point, {Theirs(l.Last)}."); return; }
        (l.Walking, l.Halt) = (true, false);
        LegLog($"to walk: from point {l.Next + 1}, {LegOff(l.Point, from):0} m off, in {from.RegionName}");
        string? why = null;
        int tries = 0;
        var triedAt = default(Vector3);
        try
        {
            // (each point in turn, though ones close together count, the last too and so the leg's end, from the one before: gone
            // by the next that hadn't counted, corners were cut and the end never walked to)
            for (int i = l.Next; i < l.Points.Count && (_leg == l || l.Next >= l.Points.Count) && Me() is { Sitting: false } b; i++)
            {
                var p = l.Points[i];
                Utils.LongToUInts(b.Region, out var gx, out var gy);
                var to = new Vector3((float)(p.X - gx), (float)(p.Y - gy), p.Z ?? b.Pos.Z);
                string what = i == l.Points.Count - 1 ? "the last point" : "the next point";
                float? fly = p.Z != null ? await LegFlownAsync(to) : null;
                if (l.Rewalk) { l.Rewalk = false; i = l.Next - 1; continue; }
                if (l.Halt) { why = "ended"; break; }
                bool? got;
                if (fly is { } height)
                {
                    got = await LegFlyAsync(l, At(p), height, what);
                    if (got == true && _legFlown && (i == l.Points.Count - 1 || !await LegWetAsync(l.Points[i])) && await LegFootingAsync()) await LegDownAsync();
                }
                else got = await walk(to, what, p.Z != null);
                if (got == null && l.Rewalk) { l.Rewalk = false; i = l.Next - 1; continue; }
                // (once more, twice at most: a friend riding alongside stood in the way a moment, or she overshot a point while
                // her PC was held up, and the blind tester had to start it again each time)
                // (a second time only if the first got her anywhere)
                if (got == false && !l.Halt && Me() is { } st && (tries == 0 || tries < LegTries && Vector3.Distance(st.Pos, triedAt) > 1))
                {
                    (tries, triedAt) = (tries + 1, st.Pos);
                    LegLog($"point {i + 1} not got to: tried again in {LegTryAfter / 1000.0:0} s");
                    for (long t = Environment.TickCount64; Environment.TickCount64 - t < LegTryAfter && !l.Halt && !l.Rewalk && _leg == l;) await Task.Delay(100);
                    if (!l.Halt && !l.Rewalk) i--;
                    else if (l.Rewalk) { l.Rewalk = false; i = l.Next - 1; }
                    else { why = "ended"; break; }
                    continue;
                }
                if (got != true) { why = got == null ? "ended" : "not got to"; break; }
                tries = 0;
                // (the tick counts it at two looks; one that wants more than being there, its height or its region, may not)
                for (int k = 0; k < 10 && _leg == l && l.Next == i; k++) await Task.Delay(200);
                if (_leg == l && l.Next == i) { why = "not counted"; LegSay($"I'm at the point as near as I can walk, but it hasn't counted. //route skip goes on to the one after."); break; }
                // (what's at the stop, and next, may still be waiting for her HUD to say it first: before the key that goes on)
                for (int k = 0; p.Stop != null && k < 20 && _leg == l && l.Say != null; k++) await Task.Delay(200);
                if (p.Stop != null) { why = "a stop"; break; }
            }
        }
        finally { l.Walking = l.Rewalk = false; LegStillUp(); }
        LegLog($"no longer walking to them: {why ?? (_leg == l ? "seated" : "at the end")}");
        if (_leg == l && l.Point != null && why != "not counted" && (why == "a stop" || !l.Hinted)) LegTell(l, LegOnAgain(l).Trim());
    }

    /// <summary>How the way to the next point can be driven from here: along a road she's on; straight, on open water; or
    /// straight, flying, on something Page Up raises. Anything else would be a guess at the way, so it isn't (why says).</summary>
    LegWay LegHow(LegRun l, Waypoint p, Body b, out string why)
    {
        why = "";
        long now = Environment.TickCount64;
        var snap = Road?.Current is { } s && now - s.At < 3000 ? s : null;
        bool rises = TakesUpDown && _seatLearned is { Rises: true } k && k.Seat == b.SeatName;
        var w = S.Region;
        float ground = w?.TerrainHeight(b.Pos.X, b.Pos.Y) ?? float.NegativeInfinity, water = w?.Simulator?.WaterHeight ?? float.NegativeInfinity;
        float floor = MathF.Max(ground, snap is { Region: var sr } && sr == b.Region ? snap.Floor : float.NegativeInfinity);
        float up = p.Z is { } z ? z - b.Pos.Z : 0, off = Vector2.Distance(At(p), Global(b));
        bool onRoad = snap is { Line.Count: > 0 } && (snap.Position is { On: true } || snap.Position is { OffBy: { } by } && by <= RoadOffBy);
        // (up in the air over a road, it isn't on it)
        bool aloft = rises && b.Pos.Z - MathF.Max(floor, water) > LegAloft;
        // Ridden over the ground till now, and well under the way where she is: off it, not somewhere to fly up from. Her horse
        // fell 12 m through a cave's floor, and Shift+E flew it straight up under that floor, where it stuck in the air for good
        // (the blind tester). After a fall the app saw, not driven on at all till it's back at the way's level;
        // otherwise only what would have been flown or refused as overhead (a card's way over a valley is above her too).
        // Cards flown from the start (OverLand not set) fly as before
        string seat = b.SeatName ?? "Your seat";
        if (l.Fall is { Down: false }) { why = $"{seat} is still coming down: once it's down, I'll say where it is."; return LegWay.None; }
        float? below = l.OverLand ? LegBelowWay(l, b) : null;
        if (l.Fall != null && !(below >= LegFellBelow)) l.Fall = null;
        bool fallen = below >= LegFellBelow;
        string Fallen() => $"{seat} is {Bearings.Metres(below!.Value)} below the way here. {LegBelowDo(l, b)}";
        // A ground card is driven over the ground, never flown: a route's walks, ridden (near each other and where the ground is:
        // straight along them, whatever it's on), and a plain card's next point about level with her while she's on the ground.
        // Page Up raising her horse by hand made both fly: the trail's third point flown to at a pace of 2 m/s on a horse
        // galloping through the air at 30, a Down sending it backward, and 68 m past the point the drive gave up (the blind
        // tester). Up in the air already on something that flies, it's hers to bring down first.
        if (l.Route)
        {
            if (aloft)
            {
                why = $"{seat} is up in the air, and the route is on the ground: bring it down first, then {DriveKey} drives on.";
                return LegWay.None;
            }
            if (fallen && (l.Fall != null || MathF.Abs(up) >= LegLandRise)) { why = Fallen(); return LegWay.None; }
            return LegWay.Land;
        }
        // (on a road a point further up is a hill, unless it's steeper than any road)
        bool overhead = up > (onRoad ? 30 : 10) && up > off * LegSteep;
        bool onWater = floor < water - 0.5f && b.Pos.Z > water - 1 && b.Pos.Z < water + 4;
        bool byLand = !l.Hud && !onRoad && !onWater && !overhead && b.Pos.Z - MathF.Max(floor, water) <= LegAloft
            && off < LegLandMost && MathF.Abs(up) < LegLandRise;
        if (fallen && (l.Fall != null || !byLand)) { why = Fallen(); return LegWay.None; }
        if (TakesUpDown && !byLand && (overhead || aloft || !onRoad && !onWater && (rises || b.Pos.Z - MathF.Max(ground, water) > 100))) return LegWay.Air;
        if (overhead) { why = $"The next point is {Bearings.Metres(up)} above you, and {b.SeatName ?? "your seat"} doesn't take Page Up and Page Down, so I can't take it there."; return LegWay.None; }
        if (onRoad)
        {
            if (!_set.WalkRoadSteer) { why = "Steering along roads is turned off, in Alt+0 under Driving and trains, so the driving's yours."; return LegWay.None; }
            // a road set off along the wrong way takes her on along it till a junction; asked again, that way it is
            var to = Vector2.Normalize(At(p) - Global(b));
            if (off > MathF.Max(p.Within, 40) && Vector2.Dot(to, snap!.Line[0].Dir) < -0.5f && now - l.WrongWayAt > 15_000)
            {
                l.WrongWayAt = now;
                why = $"The road ahead goes away from the next point. Turn round first, or {DriveKey} again goes this way.";
                return LegWay.None;
            }
            return LegWay.Road;
        }
        if (onWater) return LegWay.Water;
        // a trail's card on a horse, off any road (the blind tester's ask)
        if (!l.Hud && off < LegLandMost && MathF.Abs(up) < LegLandRise) return LegWay.Land;
        why = (off >= LegLandMost ? "The next point is too far off to go straight at it, and I" : "I") + " can't see a road or open water here to take, so the driving's yours."
            + (TakesUpDown ? $" If {b.SeatName ?? "it"} flies, hold Page Up in walk mode till it rises, then {DriveKey}." : "");
        return LegWay.None;
    }

    void LegStraight(LegRun l, Body b, bool fly)
    {
        CancelStop(quiet: true);
        ReleaseAll();
        if (_seatLearned?.Seat != b.SeatName) _seatLearned = new SeatLearned(b.SeatName);
        var run = LegTrack(l, b, fly ? new Flight() : null);
        var c = _convoy = new Convoy("the waypoints", UUID.Zero, ConvoyGap, _seatLearned!) { Route = run };
        ConvoyLog($"driving to the waypoints, {(fly ? "flying" : l.OverLand ? "over the ground" : "on the water")}: from point {l.Next + 1} to {run.LegEnd + 1} of {l.Points.Count}, {run.Track.Length:0} m, her pace {RoadPaces[l.Pace]:0} m/s, in {b.RegionName}");
        ConvoyLog($"the seat driven: {b.SeatName ?? "your seat"}");
        new Thread(() => ConvoyPresses(c)) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "convoy presses" }.Start();
    }

    /// <summary>The track from where she is through the points to the next stop, or the last: straight between them, slower
    /// where it turns; flown, up before it goes along and along before it goes down where that's steep.</summary>
    static RouteRun LegTrack(LegRun l, Body b, Flight? fly)
    {
        int from = l.Next, end = l.End;
        double x = Global(b).X, y = Global(b).Y;
        float z = b.Pos.Z;
        var pts = new List<DriveTrack.Point> { new(x, y, LegOpen, Z: fly != null ? z : null, Fly: fly != null) };
        var high = new List<float> { z };   // (over the ground: how high each is, for looking along the way)
        var at = new int[end - from + 1];
        for (int i = from; i <= end; i++)
        {
            var p = l.Points[i];
            double dx = p.X - x, dy = p.Y - y, d = Math.Sqrt(dx * dx + dy * dy);
            if (d < 1 && i < end) { at[i - from] = pts.Count - 1; continue; }
            float to = p.Z ?? z, rise = to - z;
            if (fly != null && MathF.Abs(rise) > LegRise && (i == from && rise > 0 || MathF.Abs(rise) > d * LegSteep))
            {
                double k = Math.Min(0.5, d / 2);
                pts.Add(rise > 0 ? new(x + dx / Math.Max(d, 0.01) * k, y + dy / Math.Max(d, 0.01) * k, LegOpen, Z: to, Fly: true)
                    : new(p.X - dx / Math.Max(d, 0.01) * k, p.Y - dy / Math.Max(d, 0.01) * k, LegOpen, Z: z, Fly: true));
            }
            float v = LegOpen;
            if (i < end)
            {
                var q = l.Points[i + 1];
                double turn = Math.Abs(Math.IEEERemainder(Math.Atan2(q.Y - p.Y, q.X - p.X) - Math.Atan2(dy, dx), 2 * Math.PI)) * 180 / Math.PI;
                if (turn > LegTurnFrom) v = MathF.Max(4, 14 - (float)(turn - LegTurnFrom) / 9);
                if (p.Within <= LegTight) v = MathF.Min(v, LegTightPace);
            }
            pts.Add(new(p.X, p.Y, v, Z: fly != null ? to : null, Fly: fly != null));
            while (high.Count < pts.Count) high.Add(to);
            at[i - from] = pts.Count - 1;
            (x, y, z) = (p.X, p.Y, to);
        }
        var run = new RouteRun(new DriveTrack(pts)) { Fly = fly, Flown = fly != null, Leg = l, LegFrom = from, LegEnd = end, LegHigh = l.OverLand ? high.ToArray() : null };
        run.LegS = at.Select(k => run.S[k]).ToArray();
        return run;
    }

    /// <summary>Each decision of a straight drive, before it's made: the track laid again from here where she's wide of it,
    /// or has gone by the next point without its counting. False when that's happened too often, and it's ended.</summary>
    bool LegKeep(Convoy c, ref RouteRun r, Body b, Vector2 me, long now, float ground)
    {
        var l = r.Leg!;
        if (r.Off <= LegWide) r.OffSince = 0;
        else if (r.OffSince == 0) r.OffSince = now;
        bool wide = r.OffSince != 0 && now - r.OffSince > LegWideFor;
        bool by = l.Point is { } p && l.Next >= r.LegFrom && l.Next < r.LegEnd && l.Votes == 0 && !LegThere(p, b)
            && r.Along > r.LegS[l.Next - r.LegFrom] + MathF.Max(5, ground);
        if (!wide && !by) return true;
        float off = l.Point is { } to ? LegOff(to, b) : r.Off;
        LegLog($"{(wide ? $"{r.Off:0} m off the way" : $"gone by point {l.Next + 1} without its counting")}, {off:0} m from it: the way laid again from here ({l.Relays + 1} of {LegRelays})");
        if (++l.Relays > LegRelays)
        {
            bool moving = Moving(b);
            string? not = moving ? StartVehicleStop(b, "the point not reached", heldUp: true) : null;
            EndConvoy($"I can't get close enough to the next point, {Theirs(l.Point?.Region ?? l.Last)}: I'm {Bearings.Metres(off)} from it, so I've let go of the keys"
                + (!moving ? "." : not == null ? " and I'm stopping." : $". {not}"));
            return false;
        }
        c.Route = r = LegTrack(l, b, r.Fly);
        r.GotOnAt = now;
        return true;
    }

    /// <summary>A straight drive's pace, each decision: hers at most; standing while hers is 0 (in the air at whatever
    /// height); something standing on the way stopped short of; and before it first flies, whether Page Up raises it.
    /// False when it ended. <paramref name="done"/>: nothing more to decide this time.</summary>
    bool LegPace(Convoy c, RouteRun r, Body b, long now, Vector2 me, float ground, float reach, ref float target, ref bool waiting, out bool done)
    {
        var l = r.Leg!;
        done = false;
        r.Blocked = false;
        // over the ground, up in the air further and longer than a jump: let go, hers to bring down (no Down meanwhile, the
        // convoy's air; on her horse in the air one sent it backward). Going down meanwhile, it fell off the way: said so, and
        // watched till it's down (LegFallWatch), with nothing to press meanwhile: told to bring it down and drive on, the blind
        // tester pressed Down as her horse fell 12 m through a cave's floor, then Shift+E, which flew it up under that floor
        // to stick there.
        // (Weighed and left, the outside audit of one day: SeatClear is the raw height over the floor the collision model
        // has, without AirSample's guards (under 30 m, moving up or down), so a deck or bridge the model lacks, over 5 m above
        // what it has, reads as the air under a vehicle sitting flat on it: a real risk, not mended yet. It wasn't that day's
        // let-go, whose seat really fell, and the fall's words don't change it: a seat sitting flat doesn't go down.)
        if (!l.OverLand || !(SeatClear > LegAloft)) l.AloftSince = 0;
        else if (l.AloftSince == 0) (l.AloftSince, l.AloftZ) = (now, b.Pos.Z);
        else if (now - l.AloftSince > LegAloftFor)
        {
            float dropped = l.AloftZ - b.Pos.Z;
            bool falling = dropped > LegFellBy || b.Vel.Z < -LegFellFast;
            LegLog($"up in the air over the ground for {now - l.AloftSince} ms, {SeatClear:0.0} m over the floor{(falling ? $", {dropped:0.0} m down since, falling" : "")}: let go");
            string seat = b.SeatName ?? "The vehicle";
            if (falling)
            {
                l.Fall = new LegFall(now);
                EndConvoy($"{seat} fell off the way{(dropped >= 1 ? $", {Bearings.Metres(dropped)} so far" : "")}, so I've let go of the keys. Once it's down, I'll say where it is.");
            }
            else EndConvoy($"{seat} is up in the air, and the way to the points is on the ground, so I've let go of the keys. Bring it down, then {DriveKey} drives on.");
            return false;
        }
        if (l.Pace == 0)
        {
            (target, waiting, done, r.GotOnAt) = (0, true, true, now);
            if (r.Fly is { } f0) (c.Lift, f0.PushAt, f0.State) = (0, 0, ", standing");
            return true;
        }
        if (r.Fly is { } f && !c.Learned.Rises)
        {
            (target, waiting, done, r.GotOnAt) = (0, true, true, now);
            if (f.PushAt == 0) (f.PushAt, f.PushZ, f.PushV) = (now, b.Pos.Z, ground);
            c.Lift = _k[(int)K.Up] || _k[(int)K.Down] ? 0 : 1;
            f.State = $", trying Page Up, {b.Pos.Z - f.PushZ:0.0} m so far";
            if (b.Pos.Z - f.PushZ >= 1)
            {
                (c.Learned.Rises, f.Rose, c.Lift, f.PushAt) = (true, true, 0, 0);
                ConvoyLog("route: Page Up raises it");
            }
            // (a plane's Page Up is its throttle: it rolls off along the ground, or off the platform it's on. Down there is
            // its nose, so nothing's pressed to stop it)
            else if (ground > f.PushV + 2 && c.Lift > 0 && now - f.PushAt > 300 && b.Pos.Z - f.PushZ < 0.5f)
            {
                EndConvoy($"Page Up sets {b.SeatName ?? "the vehicle"} going along rather than up, as a plane's does, so I can't fly it. I've let go of the keys. Page Down usually slows one.");
                return false;
            }
            else if (now - f.PushAt > FlyNoMoveFor)
                return FlyEnds(b, $"Page Up isn't raising {b.SeatName ?? "the vehicle"}, so I can't fly it to the points. I've let go of the keys", " It may need starting first, or something may be over it.");
            return true;
        }
        target = MathF.Min(target, RoadPaces[l.Pace]);
        LegLook(r, b, me, ground, reach, now);
        if (_legAhead is not { } a || now - a.Time > 1000 || l.GoneOn is { } past && Vector2.Distance(past, a.At) < LegGoOn) { l.BlockStopTold &= ground < 1; return true; }
        float d = Vector2.Distance(me, a.At), room = MathF.Sqrt(2 * RoadStopBraking * MathF.Max(0, d - (l.OverLand ? LegLandGap : LegGap) - ground * 0.3f));
        if (room >= target) return true;
        (target, r.Blocked) = (room, true);
        waiting |= room < 0.3f && ground < 0.5f;
        if (waiting) r.GotOnAt = now;
        if (l.BlockTold is not { } told || Vector2.Distance(told, a.At) > LegGoOn)
        {
            (l.BlockTold, l.BlockStopTold) = (a.At, false);
            LegLog($"{a.What} standing on the way {d:0} m ahead, in {b.RegionName}: stopping short of it");
            if (ground > 1) ByItself($"{a.What} ahead, {Bearings.Metres(d)}: I'll stop short of it.", history: false);
        }
        if (waiting && !l.BlockStopTold)
        {
            l.BlockStopTold = true;
            LegSay($"Stopped: {(a.What is "Land" or "The ground" ? a.What.ToLowerInvariant() : a.What)} is in the way, {Bearings.Metres(d)} ahead. Up goes on anyway; Left or Right gives you the wheel.");
        }
        return true;
    }

    sealed record LegHit(Vector2 At, string What, long Time);
    volatile LegHit? _legAhead;
    Vector2? _legSeen;       // met at the last look: taken once it's there at two running (what moves on isn't in the way)
    long _legLookAt;
    volatile bool _legLooking;

    /// <summary>What stands on the way, four times a second: rays at her height (and just over the water, on it) toward where
    /// it aims and on along the track, and the ground or the shore under the same way. People and what's moving don't count:
    /// friends ride ahead.</summary>
    void LegLook(RouteRun r, Body b, Vector2 me, float ground, float reach, long now)
    {
        if (_legLooking || now - _legLookAt < 250 || !_rays.Ready || S.Region is not { } w || w.Handle != b.Region) return;
        if (r.Fly is { Hold: true }) { _legAhead = null; return; }   // (going up or down where it stands)
        (_legLookAt, _legLooking) = (now, true);
        Utils.LongToUInts(b.Region, out var gx, out var gy);
        var corner = new Vector2(gx, gy);
        float far = MathF.Min(MathF.Min(LegLookMost, r.S[^1] - r.Along + 2), ground * ground / (2 * RoadStopBraking) + ground * 0.6f + LegLookMore);
        float water = w.Simulator?.WaterHeight ?? 20;
        var way = new List<Vector2> { me };
        for (float k = reach; k < far + 12; k += 12) way.Add(r.At(r.Along + MathF.Min(k, far)));
        var rays = new List<(Vector3 From, Vector3 Dir, float Max)>();
        var from = new List<(Vector2 At, Vector2 Dir, float Along)>();
        (Vector2 At, string What, float Along)? shore = null;
        float along = 0;
        for (int i = 0; i + 1 < way.Count && along < far; i++)
        {
            var d = way[i + 1] - way[i];
            float len = d.Length();
            if (len < 0.5f) continue;
            d /= len;
            for (float k = 1; k < len && shore == null && r.LegHigh == null; k += 1)   // (a spit 4 m wide was seen at one look and not the next)
            {
                var g = way[i] + d * k;
                if (RegionAt(g) is not { } on) continue;
                Utils.LongToUInts(on.Handle, out var wx, out var wy);
                if (on.TerrainHeight(g.X - wx, g.Y - wy) is { } h && h > (r.Fly != null ? b.Pos.Z - 1.5f : water - 0.3f))
                    shore = (g, r.Fly != null ? "The ground" : "Land", along + k);
            }
            var right = new Vector2(d.Y, -d.X);
            if (r.LegHigh != null)
            {
                // over the ground, along its rise and fall: a level look meets every hill
                float z0 = High(way[i], along), z1 = High(way[i + 1], along + len);
                var slant = new Vector3(d.X * len, d.Y * len, z1 - z0);
                foreach (float side in (ReadOnlySpan<float>)[-LegLandHalf, LegLandHalf])
                {
                    var a = way[i] + right * side;
                    rays.Add((new Vector3(a.X - corner.X, a.Y - corner.Y, z0), Vector3.Normalize(slant), slant.Length()));
                    from.Add((a, d, along));
                }
                along += len;
                continue;
            }
            foreach (float side in (ReadOnlySpan<float>)[-LegHalf, 0, LegHalf])
                foreach (float z in r.Fly != null ? [b.Pos.Z] : (float[])[b.Pos.Z, water + 0.5f])
                {
                    var a = way[i] + right * side;
                    rays.Add((new Vector3(a.X - corner.X, a.Y - corner.Y, z), new Vector3(d.X, d.Y, 0), len));
                    from.Add((a, d, along));
                }
            along += len;
        }
        // where the ground is about where the way has it, the ground; else (a bridge, a deck) the way's own height, as she's over it now
        float High(Vector2 g, float s)
        {
            float z = r.HighAt(r.Along + s) + Math.Clamp(b.Pos.Z - r.HighAt(r.Along), -2, 2);
            if (RegionAt(g) is { } on)
            {
                Utils.LongToUInts(on.Handle, out var wx, out var wy);
                if (on.TerrainHeight(g.X - wx, g.Y - wy) is { } h && MathF.Abs(h + 1.1f - z) < 2.5f) z = h + 1.1f;
            }
            return z + LegLandOver;
        }
        if (rays.Count == 0) { _legLooking = false; return; }
        _ = Run(b.Region, b.Linkset);

        async Task Run(ulong region, IReadOnlySet<uint>? set)
        {
            try
            {
                if (await _rays.CollideManyAsync(rays, set) is not { } batch || batch.Region != region) return;
                var met = shore;
                CollideHit? hit = null;
                for (int i = 0; i < batch.Hits.Length; i++)
                    if (InTheWay(batch.Hits[i]) is { Avatar: false } h && from[i].Along + h.Distance is var s && (met is not { } m || s < m.Along) && !Moves(h) && !Ridden(h))
                        (met, hit) = ((from[i].At + from[i].Dir * h.Distance, "", s), h);
                var was = _legSeen;
                _legSeen = met?.At;
                if (met is not { } n) { _legAhead = null; return; }
                if (was is { } last && Vector2.Distance(last, n.At) < 4) _legAhead = new LegHit(n.At, hit is { } x ? Obstacle(x) : n.What, Environment.TickCount64);
            }
            catch (Exception) { /* a region left meanwhile: the next look asks again */ }
            finally { _legLooking = false; }
        }

        bool Moves(CollideHit h) => S.VisibleRegions().FirstOrDefault(v => v.Handle == (h.Region != 0 ? h.Region : b.Region)) is { } v
            && v.Prims.TryGetValue(h.LocalId, out var p) && V(S.Objects.RootOf(v, p).Velocity).Length() > 0.5f;

        // someone sitting on it is company, as a person is: a friend's horse standing still 1 m in front of hers, its rider
        // waiting to go round the trail with her, stopped the trail there (the blind tester's ride with a friend)
        bool Ridden(CollideHit h) => S.VisibleRegions().FirstOrDefault(v => v.Handle == (h.Region != 0 ? h.Region : b.Region)) is { } v
            && v.Prims.TryGetValue(h.LocalId, out var p) && S.Objects.RootOf(v, p).LocalID is var root
            && v.Avatars.Values.Any(a => a.ParentID != 0 && v.Prims.TryGetValue(a.ParentID, out var on) && S.Objects.RootOf(v, on).LocalID == root);
    }

    /// <summary>Up and Down while it drives straight: her pace a step, as when it steers along a road; stopped for something
    /// on the way, Up goes on past it.</summary>
    void LegPaceKey(RouteRun r, K key)
    {
        var l = r.Leg!;
        if (key == K.Fwd && l.Pace > 0 && r.Blocked && l.BlockStopTold && _legAhead is { } a)
        {
            l.GoneOn = a.At;
            LegLog("going on past it: Up");
            Line("Going on.", history: false);
            return;
        }
        int was = l.Pace;
        l.Pace = Math.Clamp(l.Pace + (key == K.Fwd ? 1 : -1), 0, RoadPaces.Length - 1);
        float v = RoadPaces[l.Pace];
        LegLog($"her pace {v:0} m/s ({(key == K.Fwd ? "Up" : "Down")})");
        Line(l.Pace == 0 ? was == 0 ? "Standing. Up sets off." : "Stopping. Up sets off again." : l.Pace == was ? $"{SpeedWords(v)}, the most." : $"{SpeedWords(v)}.", history: false);
    }

    /// <summary>The driving over, by her or by itself: said, with that the points go on and what drives again.</summary>
    void LegLetGo(string? line)
    {
        _legAhead = null;
        if (_leg is not { } l) { if (line != null) Line(line); return; }
        if (l.Stop >= 0) l.StopAt = Me() is { } b ? Global(b) : null;
        if (line == null) return;
        if (line.Contains("isn't moving", StringComparison.Ordinal) && l.Point is { } to && Me() is { } at) line += LegBorder(at, to);
        // ("... instead.": another drive's own words come next; one saying how to drive on already has it, once, as "up in the
        // air ... then Shift+E drives on." didn't; and while it falls there's nothing to drive on with)
        if (!line.EndsWith("instead.", StringComparison.Ordinal) && !line.Contains($"{DriveKey} drives on", StringComparison.Ordinal) && l.Fall is not { Down: false })
            line += LegOnAgain(l);
        LegSay(line);
    }

    /// <summary>Stood still at a border on the way: that, and whether there's a region past it.</summary>
    string LegBorder(Body b, Waypoint to)
    {
        if (S.Region is not { } w || w.Handle != b.Region) return "";
        Utils.LongToUInts(b.Region, out var gx, out var gy);
        var me = Global(b);
        var way = At(to) - me;
        if (way.Length() < 1 || ToEdge(me, way /= way.Length(), gx, gy, w.SizeX, w.SizeY) is var edge && edge > 8) return "";
        return RegionAt(me + way * (edge + 8)) is { } past ? $" You're at the border into {past.Name}: it may be full, or not let you in."
            : $" You're at the edge of {b.RegionName}, and I see no region past it: it may be down.";
    }

    string LegOnAgain(LegRun l)
    {
        string goes = Me() is { Sitting: false } ? "walks" : "drives";
        string on = l.Hinted ? $" {DriveKey} {goes} on." : $" I'll still say the points; {DriveKey} {goes} on.";
        l.Hinted = true;
        return on;
    }

    /// <summary>The vehicle stopped where a drive goes no further by itself: at a stop, or at the last point.</summary>
    void LegArrived(LegRun l, int at)
    {
        if (l != _leg) return;
        LegLog($"at point {at + 1} of {l.Points.Count}, {(at == l.Points.Count - 1 ? "the last" : "a stop")}");
        var p = l.Points[at];
        string there = p.There.Length > 0 ? $" {Theirs(p.There)}" : "";
        l.Say = null;
        if (at >= l.Points.Count - 1)
        {
            LegEnd();
            LegTell(l, l.Route ? $"{(l.Then.Length > 0 ? "That's as far as it's ridden" : "Route finished")}: {Theirs(l.Name)}.{there}{l.Then}"
                : $"That's the end of the waypoints, {Theirs(l.Last)}.{there}{LegNextCard(l)}");
            return;
        }
        if (l.Next <= at) { LegOn(l, at + 1); l.CountedAt = Environment.TickCount64; }
        var b = Me();
        (l.Stop, l.StopAt) = (at, b is { } on ? Global(on) : null);
        // (what's next is said here, not as the stop was come to: it may be to get off)
        string next = b is { } me ? $" {LegNext(l, me)}{LegAbout(l.Points[l.Next], LegSaidIt(l, l.Points[l.Next], l.CountedAt - LegHeardBefore))}" : "";
        LegTell(l, $"At the stop in {Theirs(p.Region)}.{there}{next} {DriveKey} drives on when you're ready.");
    }

    // --- along a road ----------------------------------------------------------------------------------------------------

    /// <summary>The way at a junction toward the points: the one that sets off nearest the direction of the first point ahead
    /// that isn't right at the junction or before it, where no other does nearly as well; else -1, and she's asked.</summary>
    static int LegPick(LegRun l, RoadWay[] ways, Vector2 j, Vector2 me, out string toward)
    {
        toward = "";
        for (int i = l.Next; i < l.Points.Count && i < l.Next + 4; i++)
        {
            var to = At(l.Points[i]) - j;
            if (to.Length() < LegPickFrom) continue;
            if (Vector2.Dot(to, j - me) < 0 && Vector2.Distance(At(l.Points[i]), me) < Vector2.Distance(j, me)) continue;
            toward = l.Points[i].Region;
            var by = Enumerable.Range(0, ways.Length).Select(k => (K: k, Off: MathF.Abs(Wrap(MathF.Atan2(to.Y, to.X) - MathF.Atan2(ways[k].Dir.Y, ways[k].Dir.X))) * 180 / MathF.PI))
                .OrderBy(x => x.Off).ToArray();
            return by[0].Off <= LegPickWithin && (by.Length == 1 || by[1].Off - by[0].Off >= LegPickClear) ? by[0].K : -1;
        }
        return -1;
    }

    /// <summary>How far along the lane the stop (or the last point) is that it's to stop at; null while that isn't on the
    /// lane yet.</summary>
    static float? LegRoadStop(LegRun l, RoadPath p, float s, Vector2 me)
    {
        int k = l.Stop >= 0 ? l.Stop : l.Next >= l.Points.Count ? l.Points.Count - 1 : l.End;
        var at = At(l.Points[k]);
        var (along, _) = p.Project(at, s - 5, p.Length);
        if (Vector2.Distance(p.At(along), at) <= 20) return MathF.Max(0, along - s);
        // (it has counted, and the road goes no nearer: here)
        return k < l.Next && Vector2.Dot(at - me, p.Dir(s)) <= 0 ? 0 : null;
    }

    // --- the telling -------------------------------------------------------------------------------------------------------

    static Vector2 At(Waypoint p) => new((float)p.X, (float)p.Y);

    /// <summary>How far she is from a point over the ground: as the HUD counts it, height apart.</summary>
    static float LegOff(Waypoint p, Body b) => Vector2.Distance(At(p), Global(b));

    /// <summary>She's got to a point: within its metres over the ground, its height only where the card asks for it, and in
    /// its region where it asks for that.</summary>
    static bool LegThere(Waypoint p, Body b) => LegOff(p, b) <= p.Within && (p.AltWithin <= 0 || p.Z is not { } z || MathF.Abs(z - b.Pos.Z) <= p.AltWithin)
        && (!p.SameRegion || p.Region.Equals(b.RegionName, StringComparison.OrdinalIgnoreCase));

    string LegWhere(Waypoint p, Body b)
    {
        var d = At(p) - Global(b);
        string where = LegDistance(d.Length()) + (d.Length() < 1 ? "" : $", {Bearings.Clock(Bearings.Compass(0, 0, d.X, d.Y) - Compass(Facing(b)))}");
        return p.Z is { } z && MathF.Abs(z - b.Pos.Z) >= 10 ? $"{where}, {LegDistance(MathF.Abs(z - b.Pos.Z))} {(z > b.Pos.Z ? "above" : "below")}" : where;
    }

    /// <summary>How far the seat is under the card's way where she is: its height along the line from the point before the next
    /// to the next, at the spot nearest her (the next's alone at the first). Null where they have no heights.</summary>
    float? LegBelowWay(LegRun l, Body b)
    {
        if (l.Point is not { Z: { } to } p) return null;
        if (l.Next == 0 || l.Points[l.Next - 1] is not { Z: { } from } q) return to - b.Pos.Z;
        var (a, d) = (At(q), At(p) - At(q));
        float t = d.LengthSquared() < 0.01f ? 1 : Math.Clamp(Vector2.Dot(Global(b) - a, d) / d.LengthSquared(), 0, 1);
        return from + (to - from) * t - b.Pos.Z;
    }

    /// <summary>What she can do, under the way: it isn't flown up there; where the card's nearest point at her level is.</summary>
    string LegBelowDo(LegRun l, Body b)
    {
        var me = Global(b);
        int level = -1;
        for (int i = 0; i < l.Points.Count; i++)
            if (l.Points[i].Z is { } z && MathF.Abs(z - b.Pos.Z) <= LegLevelWithin && LegOff(l.Points[i], b) < LegLandMost && (level < 0 || LegOff(l.Points[i], b) < LegOff(l.Points[level], b)))
                level = i;
        string near = level >= 0 ? $" The nearest of its points at about your height is point {level + 1}, {LegWhere(l.Points[level], b)}." : "";
        return $"The way is above you, and I won't try to take it up there: ride back to where the way is at your level, or stand up.{near}";
    }

    /// <summary>After a fall off the way: once the seat's height holds (LegLanded), or LegFallMost on, where it is said, and what to do.</summary>
    void LegFallWatch(LegRun l, LegFall fall, Body b, long now)
    {
        if (!b.Sitting) { (fall.Down, l.Fall) = (true, null); return; }   // (stood up meanwhile: nothing to say of it)
        if (float.IsNaN(fall.LastZ) || MathF.Abs(b.Pos.Z - fall.LastZ) > 0.3f) (fall.LastZ, fall.StillSince) = (b.Pos.Z, now);
        bool still = now - fall.StillSince >= LegLanded;
        if (!still && now - fall.At < LegFallMost) return;
        fall.Down = true;
        float? below = LegBelowWay(l, b);
        LegLog($"after the fall: {b.Pos.Z:0.0} m up{(below is { } u ? $", {u:0.0} m under the way" : "")}, {(still ? "come to rest" : "not seen to")} in {(now - fall.At) / 1000.0:0.0} s");
        string seat = b.SeatName ?? "Your seat";
        if (!(below >= LegFellBelow))
        {
            l.Fall = null;
            LegTell(l, $"{seat} is down{(below is { } u2 && MathF.Abs(u2) < LegLevelWithin ? ", about level with the way" : "")}.{LegOnAgain(l)}");
            return;
        }
        LegTell(l, $"{seat} is {(still ? "down" : "still moving")}, {Bearings.Metres(below!.Value)} below the way. {LegBelowDo(l, b)}");
    }

    /// <summary>"Next, Ross, 290 metres, ten o'clock."</summary>
    string LegNext(LegRun l, Body b) => l.Point is not { } p ? "" : $"Next, {Theirs(p.Region)}, {LegWhere(p, b)}{(p.Stop != null ? ", a stop" : l.Next == l.Points.Count - 1 ? ", the last" : "")}.";

    /// <summary>Each tick: whether the next point has been got to (at two looks running, as a crossing's first moment can put
    /// her a region off), or one after it while she drives herself and cuts a corner; getting further from it.</summary>
    void LegTick(Body b, long now)
    {
        while (_legHeard.TryDequeue(out var heard)) if (_leg is { } on) LegHeard(on, heard, now);
        if (_leg is not { } l || now < l.LookAt) return;
        l.LookAt = now + LegEvery;
        LegSpeak(l, false);
        // fallen: no point counts while it falls, nor while it's under the way after (points count by the ground's metres: on the
        // test's deck, taken away, the next two counted 40 m over the falling seat, and the leg ended)
        if (l.Fall is { } fall)
        {
            if (!fall.Down && !LegDriving) LegFallWatch(l, fall, b, now);
            if (l.Fall is { Down: false } || l.Fall != null && LegBelowWay(l, b) >= LegFellBelow) return;
            l.Fall = null;
        }
        if (l.Point is not { } p || SeatInDoubt(b)) return;
        // at a stop: the next doesn't count till she's gone on from it (they can be nearer each other than counts)
        if (l.Stop >= 0)
        {
            if (LegDriving || l.StopAt is { } stood && Vector2.Distance(stood, Global(b)) < 10) return;
            l.Stop = -1;
        }
        if (now < l.HoldUntil) return;
        float off = LegOff(p, b);
        l.Votes = LegThere(p, b) ? l.Votes + 1 : 0;
        if (l.Votes >= 2) { LegReached(l, b, off, now); return; }
        l.Nearest = MathF.Min(l.Nearest, off);
        if (LegDriving && _convoy?.Road == null || off < l.Nearest + 15) return;
        for (int i = l.Next + 1; l.Next > 0 && !p.NoSkip && i < Math.Min(l.Points.Count, l.Next + 5); i++)
            if (LegThere(l.Points[i], b) && LegOff(l.Points[i], b) < off)
            {
                LegLog($"by point {i + 1} with point {l.Next + 1} not got to, {l.Nearest:0} m the nearest: on from there");
                LegOn(l, i);
                return;
            }
        if (l.AwayTold || off < l.Nearest + MathF.Max(LegAway, p.Within)) return;
        l.AwayTold = true;
        LegLog($"getting further from point {l.Next + 1}: {off:0} m, {l.Nearest:0} the nearest");
        LegTell(l, $"Getting further from {Theirs(p.Region)}: {LegWhere(p, b)}.");
    }

    void LegReached(LegRun l, Body b, float off, long now)
    {
        int i = l.Next;
        var p = l.Points[i];
        LegSpeak(l, true);   // (the one before, if it's still to be said)
        l.CountedAt = now;
        LegLog($"point {i + 1} of {l.Points.Count} got to in {b.RegionName} {b.Pos.X:0},{b.Pos.Y:0},{b.Pos.Z:0}, {off:0} m from it ({p.Within:0} counts){(p.Words.Length > 0 ? ", with words" : "")}{(p.Stop != null ? ", a stop" : "")}{(LegDriving ? "" : ", not driving")}");
        LegOn(l, i + 1);
        if (p.Stop != null) { if (LegDriving) l.Stop = i; else l.HoldUntil = now + LegHoldFor; }
        l.Say = (now + (l.Point is { Words.Length: > 0 } && !l.HudSpeaks && !(LegDriving && p.Stop != null) ? LegHudWait : 0), i);
    }

    /// <summary>The line for a point that has counted, once its words have had their time to come from the HUD, or now.</summary>
    void LegSpeak(LegRun l, bool now)
    {
        long t = Environment.TickCount64;
        if (l.Owed is var (late, owed) && t >= late)
        {
            l.Owed = null;
            if (!LegSaidIt(l, l.Points[owed], t - LegHudLate - LegHeardBefore)) { LegLog($"point {owed + 1}'s words said, as something of hers hasn't"); LegTell(l, Theirs(l.Points[owed].Words)); }
        }
        if (l.Say is not var (at, i) || !now && t < at)
        {
            // a long way between points: how far it still is, once a minute as she goes
            if (l.Say == null && t - l.SaidAt > LegQuietMost && l.Point is { } to && Me() is { } on && !SeatInDoubt(on) && Speed(on) > 1) LegTell(l, $"{Theirs(to.Region)}, {LegWhere(to, on)}.");
            return;
        }
        l.Say = null;
        if (Me() is not { } b) return;
        var p = l.Points[i];
        bool last = i == l.Points.Count - 1, driving = LegDriving;
        var said = new List<string>();
        bool stopping = driving && (last || p.Stop != null);   // (what's there, and next, is said once it has stopped)
        if (p.There.Length > 0 && !stopping) said.Add(Theirs(p.There));
        if (last && l.Route) said.Add(driving ? "" : $"{(l.Then.Length > 0 ? "That's as far as it's ridden" : "Route finished")}: {Theirs(l.Name)}.{l.Then}");
        else if (last) said.Add($"That's the last point, {Theirs(l.Last)}{(driving ? ": I'll stop there" : ", and the end of the waypoints")}.");
        else if (p.Stop != null) said.Add((driving ? "I'll stop here" : "A stop") + (p.Stop.Length > 0 ? $": {p.Stop}." : "."));
        if (l.Point is { } q && !stopping)
        {
            bool heard = q.Words.Length > 0 && LegSaidIt(l, q, l.CountedAt - LegHeardBefore), left = !heard && l.HudSpeaks && q.Words.Length > 0;
            if (left) l.Owed = (t + LegHudLate, l.Next);
            said.Add(LegNext(l, b) + LegAbout(q, heard || left));
            if (q.Words.Length > 0) LegLog($"point {l.Next + 1}'s words {(heard ? "left out, as something of hers said them" : left ? "left for something of hers to say" : "said")}");
        }
        else if (last && !driving) said.Add(LegNextCard(l).Trim());
        // taken by the app from point to point: only what's written there, the last few and every tenth said (Commands.Going)
        if ((l.Walking || driving && l.OverLand) && !_set.WalkEveryStep && !last && p.Stop == null && p.There.Length == 0 && l.Point is { Stop: null } to2 && LegAbout(to2).Length == 0 && l.Next < l.Points.Count - 1)
        {
            if ((i + 1) % 10 == 0) LegTell(l, $"Point {i + 1} of {l.Points.Count}.");
            else History(Sojourn.Core.Access.LineSources.Plain(string.Join(" ", said.Where(s => s.Length > 0))));
            return;
        }
        LegTell(l, string.Join(" ", said.Where(s => s.Length > 0)));
        if (last && !driving) LegEnd();
    }

    /// <summary>Something of hers has said a point's words since then.</summary>
    static bool LegSaidIt(LegRun l, Waypoint p, long since) => p.Heard.Count > 0 && l.Heard.Any(h => h.At > since && LegIsIt(p, h.Words));
    static bool LegIsIt(Waypoint p, string bare) => p.Heard.Count > 0 && p.Heard.All(piece => bare.Contains(piece, StringComparison.Ordinal));

    /// <summary>What the card has about a point, after where it is: " Caution. Mind the crane. Fuel there."</summary>
    static string LegAbout(Waypoint p, bool wordsHeard = false) =>
        (p.Caution && !p.Words.Contains("caution", StringComparison.OrdinalIgnoreCase) ? " Caution." : "") + (p.Words.Length > 0 && !wordsHeard ? $" {Theirs(p.Words)}" : "")
        + (p.Fuel ? " Fuel there." : "") + (p.RezArea ? " A rez area there." : "");

    static string LegNextCard(LegRun l) => l.NextCard is { } card ? $" The next leg's card is {Theirs(card.TrimStart('*').Trim())}." : "";

    /// <summary>Said in its turn with what else arrives.</summary>
    void LegTell(LegRun l, string text)
    {
        if (text.Length == 0) return;
        l.SaidAt = Environment.TickCount64;
        if (InTurn is not { } turn) { Line(text); return; }
        var plain = Sojourn.Core.Access.LineSources.Plain(text);
        Kept(plain);
        turn(text);
        Lines?.Invoke(plain);
    }

    /// <summary>A line from something of hers, in chat or to her alone, from the network's thread: a drive's HUD says the
    /// card's words both ways (her log of a drive with one).</summary>
    void LegHear(string words)
    {
        if (_leg != null && words is { Length: > 0 }) _legHeard.Enqueue(words);
    }

    void LegHeard(LegRun l, string words, long now)
    {
        l.Heard.RemoveAll(h => now - h.At > 30_000);
        var bare = WaypointCard.Bare(WaypointCard.Said(words));
        l.Heard.Add((now, bare));
        // (its words may name people: that it spoke, and whether the card has them at a point near here)
        int at = Enumerable.Range(Math.Max(0, l.Next - 2), 5).FirstOrDefault(i => i < l.Points.Count && LegIsIt(l.Points[i], bare), -1);
        l.HudSpeaks |= at >= 0;
        LegLog($"something of hers spoke, {words.Length} characters{(at >= 0 ? $", point {at + 1}'s words" : ", none of the points' about here")}; point {l.Next + 1} is next, {(l.Point is { } p && Me() is { } b ? $"{LegOff(p, b):0} m off" : "none")}");
    }

    /// <summary>E, //route: how it's going: who's driving and how fast, the next point, how far in all.</summary>
    public void LegLine()
    {
        if (_leg is not { } l || Me() is not { } b) return;
        var parts = new List<string>();
        if (l.Stop >= 0 && !LegDriving) parts.Add($"At the stop in {Theirs(l.Points[l.Stop].Region)}.{(l.Points[l.Stop].There.Length > 0 ? $" {Theirs(l.Points[l.Stop].There)}" : "")}");
        if (_convoy is { Road: { Leg: not null } rr } c) parts.Add(RoadDriveWords(c, rr, b));
        else if (LegDriving)
            parts.Add(l.Pace == 0 ? "Standing: Up sets off."
                : $"Driving to the waypoints at {SpeedWords(SeatSpeed(1000) ?? Speed(b))}, your pace {Bearings.Metres(RoadPaces[l.Pace])} a second{(_convoy?.Route is { Blocked: true } && _legAhead is { } a ? $", slower for {a.What} ahead" : "")}.");
        if (l.Point is { } p)
        {
            float left = Vector2.Distance(At(p), Global(b));
            for (int i = l.Next + 1; i < l.Points.Count; i++) left += Vector2.Distance(At(l.Points[i - 1]), At(l.Points[i]));
            parts.Add($"{LegNext(l, b)}{LegAbout(p)} Point {l.Next + 1} of {l.Points.Count}, {LegDistance(left)} to go, to {Theirs(l.Last)}.");
        }
        if (l.Walking) parts.Insert(0, "Walking to the points.");
        else if (!LegDriving && b.Sitting && SeatDriven) parts.Add($"{DriveKey} drives.");
        else if (!b.Sitting) parts.Add($"{DriveKey} walks you there.");
        LegSay(string.Join(" ", parts));
    }

    /// <summary>The next point as the beacon's target (B).</summary>
    Target? LegBeacon()
    {
        if (_leg is not { Point: { } p } l) return null;
        if (l.BeaconFor != l.Next)
            (l.BeaconFor, l.Beacon) = (l.Next, new Target(p.Region, () =>
            {
                if (Me() is not { } b) return null;
                Utils.LongToUInts(b.Region, out var gx, out var gy);
                return new Vector3((float)(p.X - gx), (float)(p.Y - gy), p.Z ?? b.Pos.Z);
            }, false));
        return l.Beacon;
    }

    /// <summary>The beacon sounds on it while she finds the way herself: not driven there, nor carried by someone or rails.</summary>
    bool LegBeaconQuiet(Body b) => _leg is not { } l || l.BeaconOff || _convoy != null || _routeEnding != null || l.Stop >= 0 || b.Sitting && !SeatDriven;

    /// <summary>For the agent API (SojournWalk status).</summary>
    public JsonObject? LegStatus()
    {
        if (_leg is not { } l) return null;
        return new JsonObject
        {
            ["name"] = l.Name, ["next"] = l.Next + 1, ["points"] = l.Points.Count, ["driving"] = LegDriving, ["walking"] = l.Walking, ["pace"] = RoadPaces[l.Pace],
            ["how"] = _convoy is { Road.Leg: not null } ? "road" : _convoy?.Route is { Leg: not null } r ? r.Fly != null ? "air" : "water" : null,
            ["stop"] = l.Stop >= 0 ? l.Stop + 1 : null, ["blocked"] = _convoy?.Route is { Blocked: true },
        };
    }
}
