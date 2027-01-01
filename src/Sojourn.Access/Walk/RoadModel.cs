using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LibreMetaverse;
using Microsoft.Extensions.Logging;
using Sojourn.Core.Agents;
using Sojourn.Core.World;
using Sojourn.Session.Collision;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

namespace Sojourn.Access.Walk;

/// <summary>Where she is on the road (RoadModel.Position): on it, how far right of its middle (negative left), how wide
/// it is there and how far each edge is from her, and how far her heading is turned from the road's (degrees, right
/// positive); off it, how far the nearest road is and on which side.</summary>
public sealed record RoadPosition(bool On, float Offset, float Width, float Left, float Right, float Turned, float? OffBy, string? OffSide);

/// <summary>A point of the road's middle traced ahead: where, the way it runs, its half widths to the left and right
/// edges, and how far along the trace it is.</summary>
public readonly record struct RoadPoint(Vector2 At, Vector2 Dir, float Left, float Right, float Along);

/// <summary>A way out of a junction: its direction, turned from the way she comes (degrees, right positive), how wide it is
/// and how far it was seen to run.</summary>
public readonly record struct RoadWay(Vector2 Dir, float Turn, float Width, float Length);

/// <summary>A junction ahead: its middle, how far along, its ways (the way she comes left out); Open: an area much wider
/// than a road (a freight hub, a car park), its ways not listed.</summary>
public sealed record RoadJunction(Vector2 At, float Along, IReadOnlyList<RoadWay> Ways, bool Open);

/// <summary>A bend ahead: where it starts (and how far along the trace), how far it turns (degrees, right positive) and over
/// how long.</summary>
public readonly record struct RoadBend(Vector2 At, float Along, float Turn, float Length);

/// <summary>
/// The road model, one second's: the road around the car as a raster of 0.5 m cells in the frame of the region she was in
/// (Region, Origin), each cell's label (Labels: RoadModel.Road and the rest), how far each road cell is from the road's
/// edge (EdgeCells, in thirds of a cell: EdgeAt), where she is on it, its middle traced ahead with its widths, junctions with their ways and
/// bends. Made on the road log's thread; read from any (nothing in it changes).
/// </summary>
public sealed record RoadSnapshot(ulong Region, string RegionName, Vector2 Origin, byte[] Labels, byte[] EdgeCells, long At,
    Vector2 Car, Vector2 Heading, float Floor, float Speed, RoadPosition? Position, IReadOnlyList<RoadPoint> Line,
    IReadOnlyList<RoadJunction> Junctions, IReadOnlyList<RoadBend> Bends, float Known, string Ends, string Basis, double Ms, int Triangles)
{
    public const float Cell = RoadModel.Cell;
    public const int N = RoadModel.N;

    /// <summary>How far along Line she's on the road it's of, when she stands in a place beside it (a lay-by, a rez zone);
    /// 0 when she's on it already (RoadModel.Alongside).</summary>
    public float Joins { get; init; }

    /// <summary>The cell holding a point (this snapshot's frame), or -1 outside the raster.</summary>
    public int CellAt(Vector2 p)
    {
        int i = (int)MathF.Floor((p.X - Origin.X) / Cell), j = (int)MathF.Floor((p.Y - Origin.Y) / Cell);
        return (uint)i < N && (uint)j < N ? j * N + i : -1;
    }

    /// <summary>How far a cell's middle is from the road's edge, metres (0 off the road).</summary>
    public float EdgeAt(int k) => k >= 0 && Labels[k] == RoadModel.Road ? MathF.Max(0, EdgeCells[k] * (Cell / 3) - Cell / 2) : 0;

    bool IsRoad(Vector2 p) => CellAt(p) is var k and >= 0 && Labels[k] == RoadModel.Road;

    /// <summary>How far the road runs from a point along a direction, metres (a quarter metre at a time), up to max.</summary>
    public float Run(Vector2 from, Vector2 dir, float max)
    {
        float t = 0;
        while (t < max && IsRoad(from + dir * (t + 0.25f))) t += 0.25f;
        return t;
    }

    /// <summary>The nearest road cell's middle within reach of a point, or null.</summary>
    public Vector2? NearestRoad(Vector2 p, float reach)
    {
        int r = (int)MathF.Ceiling(reach / Cell);
        int ci = (int)MathF.Floor((p.X - Origin.X) / Cell), cj = (int)MathF.Floor((p.Y - Origin.Y) / Cell);
        float best = reach * reach;
        Vector2? found = null;
        for (int j = Math.Max(0, cj - r); j <= Math.Min(N - 1, cj + r); j++)
            for (int i = Math.Max(0, ci - r); i <= Math.Min(N - 1, ci + r); i++)
            {
                if (Labels[j * N + i] != RoadModel.Road) continue;
                var q = new Vector2(Origin.X + (i + 0.5f) * Cell, Origin.Y + (j + 0.5f) * Cell);
                float d = Vector2.DistanceSquared(p, q);
                if (d < best) (best, found) = (d, q);
            }
        return found;
    }

    /// <summary>A point in another region's frame (one she's in now, after a crossing) in this snapshot's.</summary>
    public Vector2 FromRegion(ulong region, Vector2 p)
    {
        if (region == Region) return p;
        Utils.LongToUInts(region, out var rx, out var ry);
        Utils.LongToUInts(Region, out var mx, out var my);
        return p + new Vector2((float)((double)rx - mx), (float)((double)ry - my));
    }
}

/// <summary>
/// The road under and around a car, for driving along roads (docs/access-roads.md; docs/access-gaps.md 26): rebuilt about
/// once a second while she's seated on something that isn't on rails and drives or moves, on the road log's thread below
/// normal priority (RoadLog runs it), never the window's, no work per frame. Silent: what it makes goes in the session log
/// (`road: model` lines) and to the agent API (SojournRoad), and later to the warnings while she steers.
///
/// How: the collision model's solid triangles over a square 100 m across, its middle 20 m ahead of the car, at the road's
/// level (a few metres either way, more where the ground climbs); each cell's surfaces that face up (the ground among
/// them, a part's top within 15 cm of it kept over it); the floor followed out from the car's, a step at most 0.45 m a
/// cell, so a bridge over the road or a road under it is a floor of its own; what stands on the floor from 0.5 to 2 m
/// over it is in the way. The floor under the car is what a ray down from the seat meets, unless that's much nearer than
/// the seat rides over its floor (a parked car she's driven against). Each surface is road by any of three signals, so
/// a wrong guess about Second Life costs tuning, not a rebuild: its name or its object's says road ("Atoll Road", "Route
/// 3", "LDPW_..."; not "sidewalk", "kerb", "sign", "rez"); its middle and its object's lie on road land (a parcel the
/// Lindens own that's long and narrow, or one named as a road, never one named as something else); its top texture is one
/// a surface road by name or land has. Where none of these finds a road and she's on a part, the floor she's on is the road
/// when it's bounded as a sky track is, by drops and walls (TrackFloor). Bare ground on road land is road 8 m or more from
/// road pieces, and only on a parcel that has none (a road's parcel is wider than its pieces). A parcel the region says she may not enter (or one only its list
/// may enter) is shut. What stands on the road counts as road for its shape. Gaps between road pieces up to a metre are
/// closed. Then the road's middle traced from the car every 2 m (the middle of the cross-section, which gives the width),
/// a junction where the cross-section widens (its ways by runs out from its middle: 3.5 m wide or more, running on 15 m
/// or more; one way only is a bend; its middle where the ways meet), an open area where it stays wide.
///
/// The numbers are proposals (docs/access-roads.md > What's built): change them when measurement says so, and check a
/// change against her drives with tools/roadreplay.py (the same build over a log's scene, offline: Walk/RoadReplay.cs).
/// Claude Opus 5.5; her first road on Second Life read again and the signals changed; the floor she's
/// on as a track, what's in the way by the part of a triangle over each cell, the trace's start in from the edge and its
/// way past the model's edge, one day (her hairpin on Region 26's sky track).
/// </summary>
public sealed partial class RoadModel
{
    // the raster
    internal const float Cell = 0.5f, Side = 100f, Ahead = 20f;
    internal const int N = (int)(Side / Cell);
    const int K = 4;                        // surfaces kept over a cell
    const float Merge = 0.15f;              // two surfaces nearer than this over a cell are one, the higher kept (a part over the ground)
    const float Step = 0.45f;               // the most the floor rises or falls from a cell to the next
    const float Clear = 0.5f, Body = 2f;    // solid from this over the floor up to this is in the way
    const float UpFacing = 0.8f;            // a triangle at most 37 degrees from flat is a surface to drive on
    // when
    const long Every = 1000, Idle = 5000, LogEvery = 3000, ActiveAfterMoving = 10_000;
    const int LineCap = 2500;
    // the trace
    const float TraceStep = 2f, MaxAhead = 60f, MaxHalf = 20f, WayMin = 3.5f, WayRun = 15f, OpenAfter = 30f;
    const float GroundAway = 8f;            // bare ground on road land is road only this far from road pieces
    // the signals' weights: a surface or a parcel is road at RoadAt
    const float NameWeight = 2f, LandWeight = 2f, TextureWeight = 2f, RoadAt = 2f;
    const float LindensWeight = 1.5f, ParcelNameWeight = 2f, NarrowWeight = 1f, RoadLandAt = 2f;
    // the floor she's on as the road where no signal makes one (a resident's track in the sky): a track when at most this
    // share of its edges is open to other ground or paving at its level, and none of it is further than this from an edge
    // and it runs on at least this far from her (a car or a bench she's driven onto isn't a road)
    const float TrackOpenAtMost = 0.35f, TrackDeepAtMost = 15f, TrackRunsOn = 25f;

    /// <summary>A cell's label.</summary>
    public const byte Nothing = 0, Road = 1, NotRoad = 2, Shut = 3, InTheWay = 4, Water = 5;

    public static string LabelWord(byte label) => label switch
    {
        Road => "road", NotRoad => "not road", Shut => "shut", InTheWay => "in the way", Water => "water", _ => "nothing drivable",
    };

    static readonly Regex RoadWords = new(
        @"(?<![a-z])(road|roads|roadway|street|route|highway|hwy|freeway|motorway|avenue|boulevard|blvd|asphalt|tarmac|intersection|crossroads?|ldpw|rd)(?![a-z])",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);
    static readonly Regex NotRoadWords = new(
        @"(?<![a-z])(sidewalk|pavement|kerb|curb|sign|signs|lamp|light|barrier|fence|rail|railing|wall|bench|cone|tree|grass|verge|lawn|rez|parking|carpark|abandoned)(?![a-z])",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    static readonly Regex RunTogether = new(@"(?<=[a-z])(?=[A-Z])", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Whether a name says road (true), says something beside one (false), or neither (null).</summary>
    internal static bool? SaysRoad(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        // (words run together, as Route 6's "GreatWallCobbleRoad"; its grassed road is a road, where grass alone isn't)
        name = RunTogether.Replace(name, " ");
        if (NotRoadWords.IsMatch(name)) return false;
        return RoadWords.IsMatch(name) ? true : null;
    }

    // (the session's: none in a replay, which calls Build alone)
    readonly AgentSession _s = null!;
    readonly WalkMode _walk = null!;
    readonly RoadLog _log = null!;
    readonly IRoadWorld _world;

    public RoadModel(AgentSession s, WalkMode walk, LocalCollision rays, RoadLog log)
    {
        _s = s;
        _walk = walk;
        _log = log;
        _world = new SessionRoadWorld(s, rays, log);
    }

    /// <summary>A model over another world: a scene rebuilt from a log (RoadReplay), built by Build alone.</summary>
    internal RoadModel(IRoadWorld world) => _world = world;

    /// <summary>The last build's surfaces (a replay's report): each part whose top was some cell's floor, how many cells and
    /// how many of them on road land, its name's say, its texture, whether it was road and by what.</summary>
    internal IEnumerable<(ulong Region, uint Local, int Cells, int LandCells, bool? Says, string? Texture, bool Road, string Basis)> Surfaces() =>
        _surfaces.Where(s => s.Cells > 0).Select(s => (s.Region, s.Local, s.Cells, s.LandCells, s.Says, s.Texture, s.Road || s.Floor, s.Floor && !s.Road ? "floor" : s.Basis));

    /// <summary>The latest model (null when she isn't on anything it's made for, or it hasn't been made yet).</summary>
    public RoadSnapshot? Current => _current;
    volatile RoadSnapshot? _current;

    // --- when ------------------------------------------------------------------------------------------------------

    long _builtAt, _activeAt, _movedAt, _loggedAt;
    int _lines;
    bool _on, _capped;
    string _lastNotable = "";

    /// <summary>Each pass of the road log's loop (its thread).</summary>
    internal void Tick(long now)
    {
        var seen = _walk.Seated;
        var c = _s.Client;
        if (c?.Network.CurrentSim is not { } sim || seen is null || _log.OnRails(seen, now))
        {
            Off(now);
            return;
        }
        if (now - seen.At > 1500) return;   // the window's thread held: nothing new from it meanwhile
        var b = seen.Body;
        if (Speed(b) > 1f) _movedAt = now;
        if (!seen.Driving && now - _movedAt > ActiveAfterMoving)
        {
            Off(now);
            return;
        }
        _activeAt = now;
        // (just over a border, walk mode can have her in the new region before the session's current region is it, or
        // the other way: a raster then would sit a region off, and the last model stands till they agree)
        if (b.Region != sim.Handle) return;
        if (now - _builtAt < Every) return;
        _builtAt = now;
        RoadSnapshot? snap = null;
        try { snap = Build(b, sim.Handle, now); }
        catch (Exception x) when (x is not OutOfMemoryException) { Write($"(a build failed: {x.GetType().Name}: {x.Message})"); }
        _current = snap;
        if (snap != null)
        {
            if (!_on) { _on = true; Write($"on {b.SeatName ?? "a seat whose name hasn't come"}: rebuilt each second ({N} by {N} cells of {Cell} m)"); }
            string notable = Notable(snap);
            if (Speed(b) > 1f && now - _loggedAt >= LogEvery || notable != _lastNotable)
            {
                _loggedAt = now;
                _lastNotable = notable;
                Write(Line(snap, b.RegionName));
            }
        }
        // names for the surfaces whose names haven't come, nearest and ahead first
        _world.AskNames(_surfaces.Where(x => x.Cells > 0 && !x.Named && x.Known).OrderBy(x => x.Near + (x.Ahead ? 0 : 30)).Select(x => (x.Region, x.Local)), now);
    }

    void Off(long now)
    {
        if (_current == null && !_on) return;
        if (_activeAt != 0 && now - _activeAt < Idle) return;
        _current = null;
        if (_on) { _on = false; Write("off"); }
    }

    static float Speed(WalkMode.Body b) => new Vector2(b.Vel.X, b.Vel.Y).Length();

    void Write(string line)
    {
        if (_lines >= LineCap)
        {
            if (!_capped) { _capped = true; _s.Log.LogInformation("road: model: no more lines this session ({Cap} written)", LineCap); }
            return;
        }
        _lines++;
        _s.Log.LogInformation("road: model {Line}", line);
    }

    static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

    // --- the build's working arrays (reused: about 1.6 MB, made the first time) -----------------------------------------

    float[] _cand = [];
    int[] _candSurf = [];
    byte[] _count = [], _chosen = [], _land = [], _flags = [], _drv = [], _tmp = [];
    float[] _level = [];
    int[] _queue = [];
    byte[] _regionOf = [], _level2 = [];
    int[] _parcelOf = [];                   // each cell's parcel: the region's place in _regions, and its local id; -1 not known
    readonly List<Vector3> _tris = new();
    readonly List<uint> _ids = new();
    readonly List<(int From, ulong Region)> _holders = new();
    float _ox, _oy, _floor;

    const byte Reached = 1, Blocked = 2, Track = 4;   // Track: a cell of the floor she's on, taken as the road (TrackFloor)
    // a cell's land: not known, others', road, shut
    const byte LandUnknown = 0, LandOther = 1, LandRoad = 2, LandShut = 3;

    void Arrays()
    {
        if (_count.Length == N * N) return;
        _cand = new float[N * N * K];
        _candSurf = new int[N * N * K];
        _count = new byte[N * N];
        _chosen = new byte[N * N];
        _land = new byte[N * N];
        _flags = new byte[N * N];
        _drv = new byte[N * N];
        _tmp = new byte[N * N];
        _level = new float[N * N];
        _queue = new int[N * N];
        _regionOf = new byte[N * N];
        _level2 = new byte[N * N];
        _parcelOf = new int[N * N];
    }

    // the surfaces met this build (a prim whose top is some cell's floor), by region and local id
    sealed class Surface
    {
        public ulong Region;
        public uint Local;
        public bool Known;
        public int Cells, LandCells;
        public float Near = float.MaxValue;
        public bool Ahead;
        public bool? Says;
        public bool Named;
        public string? Texture;
        public bool Road, OnRoadLand;
        public bool Floor;   // some of it is the floor she's on, taken as the road (TrackFloor)
        public string Basis = "";
    }

    readonly List<Surface> _surfaces = new();
    readonly HashSet<int> _paved = new();
    readonly Dictionary<(ulong, uint), int> _surfaceIndex = new();
    // top textures of surfaces found road by their names or land this session (the texture signal), newest kept
    readonly LinkedList<string> _roadTextures = new();

    // the regions over the raster this build
    readonly List<RoadRegion> _regions = new();

    // --- building ----------------------------------------------------------------------------------------------------

    /// <summary>One build from where the car is (b, in the frame of her region, mine), or null when there's no floor under it
    /// or nothing can be said. The session's thread (Tick) or a replay's.</summary>
    internal RoadSnapshot? Build(WalkMode.Body b, ulong mine, long now)
    {
        long t0 = Stopwatch.GetTimestamp();
        Arrays();
        float speed = Speed(b);
        // (the way she's going; not rolling back, where the road traced would be the one behind her)
        bool ahead = b.Vel.X * MathF.Cos(b.Yaw) + b.Vel.Y * MathF.Sin(b.Yaw) > -0.3f * speed;
        float yaw = speed > 0.5f && ahead ? MathF.Atan2(b.Vel.Y, b.Vel.X) : b.Yaw;
        var heading = new Vector2(MathF.Cos(yaw), MathF.Sin(yaw));
        var car = new Vector2(b.Pos.X, b.Pos.Y);
        (_carForAsk, _headingForAsk) = (car, heading);

        // the regions over the raster: her region's first
        var regions = _world.Regions().ToList();

        // the floor under the car: a ray down from the seat (the vehicle itself left out), else the ground
        float? floor = _world.Down(b.Region, b.Pos, 8f, b.Linkset) is { } down ? b.Pos.Z - down : null;
        var here = regions.FirstOrDefault(r => r.Handle == b.Region);
        if (here?.Ground(b.Pos.X - here.Off.X, b.Pos.Y - here.Off.Y) is { } gz && (floor is not { } f0 || gz > f0) && b.Pos.Z - gz < 8f) floor = gz;
        if (floor is not { } fl) return null;   // in the air or nothing known under it
        _floor = fl;

        var mid = car + heading * Ahead;
        _ox = MathF.Floor((mid.X - Side / 2) / Cell) * Cell;
        _oy = MathF.Floor((mid.Y - Side / 2) / Cell) * Cell;

        // the ground's range over the raster (the box for the triangles)
        _regions.Clear();
        Array.Fill(_regionOf, (byte)255);
        float gLo = fl, gHi = fl;
        foreach (var w in regions)
        {
            var off = w.Off;
            float sx = w.Size.X, sy = w.Size.Y;
            if (off.X >= _ox + Side || off.Y >= _oy + Side || off.X + sx <= _ox || off.Y + sy <= _oy) continue;
            if (_regions.Count >= 254) break;
            _regions.Add(w);
            byte ri = (byte)(_regions.Count - 1);
            int i0 = Math.Max(0, (int)MathF.Ceiling((off.X - _ox) / Cell - 0.5f)), i1 = Math.Min(N - 1, (int)MathF.Floor((off.X + sx - _ox) / Cell - 0.5f));
            int j0 = Math.Max(0, (int)MathF.Ceiling((off.Y - _oy) / Cell - 0.5f)), j1 = Math.Min(N - 1, (int)MathF.Floor((off.Y + sy - _oy) / Cell - 0.5f));
            for (int j = j0; j <= j1; j++)
                for (int i = i0; i <= i1; i++) _regionOf[j * N + i] = ri;
            for (float y = MathF.Max(off.Y, _oy); y < MathF.Min(off.Y + sy, _oy + Side); y += 10)
                for (float x = MathF.Max(off.X, _ox); x < MathF.Min(off.X + sx, _ox + Side); x += 10)
                    if (w.Ground(x - off.X, y - off.Y) is { } g) { gLo = MathF.Min(gLo, g); gHi = MathF.Max(gHi, g); }
        }
        float zMin = MathF.Max(fl - 30, MathF.Min(fl, gLo) - 3), zMax = MathF.Min(fl + 30, MathF.Max(fl, gHi) + 4);
        if (!_world.Solids(new Vector3(_ox, _oy, zMin), new Vector3(_ox + Side, _oy + Side, zMax), b.Linkset, _tris, _ids, _holders))
            return null;

        Array.Clear(_count);
        Array.Clear(_flags);
        Array.Clear(_land);
        _surfaces.Clear();
        _surfaceIndex.Clear();

        // surfaces facing up: each cell's few
        int holder = 0;
        for (int t = 0; t * 3 + 2 < _tris.Count; t++)
        {
            while (holder + 1 < _holders.Count && _holders[holder + 1].From <= t) holder++;
            Vector3 a = _tris[t * 3], bb = _tris[t * 3 + 1], cc = _tris[t * 3 + 2];
            var n = Vector3.Cross(bb - a, cc - a);
            float len = n.Length();
            if (len < 1e-9f || n.Z < UpFacing * len) continue;
            ulong region = _holders.Count > 0 ? _holders[holder].Region : b.Region;
            int surf = SurfaceOf(region, _ids[t]);
            RasterUp(a, bb, cc, n, surf);
        }
        // the ground
        foreach (var w in _regions)
        {
            var off = w.Off;
            float sx = w.Size.X, sy = w.Size.Y;
            int i0 = Math.Max(0, (int)MathF.Ceiling((off.X - _ox) / Cell - 0.5f)), i1 = Math.Min(N - 1, (int)MathF.Floor((off.X + sx - _ox) / Cell - 0.5f));
            int j0 = Math.Max(0, (int)MathF.Ceiling((off.Y - _oy) / Cell - 0.5f)), j1 = Math.Min(N - 1, (int)MathF.Floor((off.Y + sy - _oy) / Cell - 0.5f));
            for (int j = j0; j <= j1; j++)
                for (int i = i0; i <= i1; i++)
                    if (w.Ground(_ox + (i + 0.5f) * Cell - off.X, _oy + (j + 0.5f) * Cell - off.Y) is { } g) Insert(j * N + i, g, -1);
        }

        // the floor followed out from the car's
        int start = CellOf(car);
        if (start < 0) return null;
        fl = _floor = Riding(start, b, fl);
        if (!Follow(start, fl)) return null;

        // what stands on the floor
        holder = 0;
        for (int t = 0; t * 3 + 2 < _tris.Count; t++)
        {
            Vector3 a = _tris[t * 3], bb = _tris[t * 3 + 1], cc = _tris[t * 3 + 2];
            var n = Vector3.Cross(bb - a, cc - a);
            float len = n.Length();
            if (len < 1e-9f || n.Z >= UpFacing * len) continue;
            RasterBlock(a, bb, cc);
        }

        // land, then each surface's signals, then each cell's label
        Land(mine, now);
        CountSurfaces(car, heading);
        var basis = Classify() + TrackFloor(start);
        NearRoadPieces();
        // the road parcels that carry road pieces: their bare ground is the verge, whatever its distance from the pieces
        _paved.Clear();
        for (int k = 0; k < N * N; k++)
            if ((_flags[k] & Reached) != 0 && _parcelOf[k] >= 0 && _candSurf[k * K + _chosen[k]] is var sf and >= 0 && _surfaces[sf].Road) _paved.Add(_parcelOf[k]);
        var labels = new byte[N * N];
        for (int k = 0; k < N * N; k++)
        {
            byte label = Nothing;
            bool road = false;
            if ((_flags[k] & Reached) != 0)
            {
                int surf = _candSurf[k * K + _chosen[k]];
                // (bare ground on road land only away from road pieces, and on a parcel without any: a road parcel is
                // wider than its pieces, up to 9 m beyond them on her road, and from ground 0.55 m under the road the
                // pieces weren't on her floor, so the verge's ground read as far from them, and as road)
                road = surf >= 0 ? _surfaces[surf].Road || (_flags[k] & Track) != 0 : _land[k] == LandRoad && _tmp[k] == 0 && !_paved.Contains(_parcelOf[k]);
                label = road ? Road : NotRoad;
                if (_regionOf[k] != 255 && _level[k] < _regions[_regionOf[k]].Water - 0.05f) { label = Water; road = false; }
                if ((_flags[k] & Blocked) != 0) label = InTheWay;
            }
            if (_land[k] == LandShut) { label = Shut; road = false; }
            labels[k] = label;
            // the road's shape counts what stands on it (a parked car, a kart left there) as road still: what's in the way
            // is the label's, and the obstacle warnings'
            _drv[k] = road ? (byte)1 : (byte)0;
        }
        int ground = 0;
        for (int k = 0; k < N * N; k++)
            if (labels[k] == Road && _candSurf[k * K + _chosen[k]] < 0) ground++;
        basis = basis.Replace("{0}", Inv($"{ground * Cell * Cell:0}"));
        // gaps between road pieces up to a metre closed (dilated, then eroded, a cell each way)
        Close(labels);
        var edge = _edge = EdgeCells();

        var (position, line, junctions, bends, known, ends) = Trace(car, heading);
        // (moving, she's going along the road, or nearly: by a notch in its edge on Route 6 the narrowest cut was across a
        // corner, 55 degrees from her way, and the road 2 m long)
        if (known < 15 && speed > 2 && junctions.Count == 0 && Trace(car, heading, 35) is { Known: var on } straight && on > known + 5)
            (position, line, junctions, bends, known, ends) = straight;
        float joins = 0;
        if (speed < AlongsideUnder && position is { On: true } && ShortHere(car, heading, known, ends)
            && Alongside(car, heading) is { } beside)
        {
            (line, junctions, bends, known, ends) = beside.Traced;
            joins = beside.Joins;
        }
        double ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        return new RoadSnapshot(b.Region, b.RegionName, new Vector2(_ox, _oy), labels, edge, now, car, heading, fl, speed, position, line,
            junctions, bends, known, ends, basis, ms, _tris.Count / 3) { Joins = joins };
    }

    // how high her seat rides over its floor (the car's own height, steady as it drives), and on which seat
    float _rides = float.NaN;
    string? _ridesOn;

    /// <summary>The floor under the car, from the ray down from the seat: one meeting something much nearer than the seat
    /// usually rides over its floor is what the car is against, not on (a parked car she drove into, 0.8 m under her seat
    /// where her motorbike rides 2.1 m over the road: the model took its roof for the floor and had no road within 10 m),
    /// and the surface under the car nearest the usual height is taken instead, when there's one.</summary>
    float Riding(int start, WalkMode.Body b, float fl)
    {
        if (b.SeatName != _ridesOn) (_rides, _ridesOn) = (float.NaN, b.SeatName);
        float over = b.Pos.Z - fl;
        if (!float.IsNaN(_rides) && over < _rides * 0.6f)
        {
            int best = -1;
            float bd = 0.5f;
            for (int i = 0; i < _count[start]; i++)
                if (MathF.Abs(b.Pos.Z - _cand[start * K + i] - _rides) is var d && d < bd) (best, bd) = (i, d);
            if (best >= 0) return _cand[start * K + best];
        }
        _rides = float.IsNaN(_rides) ? over : _rides * 0.8f + over * 0.2f;
        return fl;
    }

    int CellOf(Vector2 p)
    {
        int i = (int)MathF.Floor((p.X - _ox) / Cell), j = (int)MathF.Floor((p.Y - _oy) / Cell);
        return (uint)i < N && (uint)j < N ? j * N + i : -1;
    }

    int SurfaceOf(ulong region, uint local)
    {
        if (_surfaceIndex.TryGetValue((region, local), out var i)) return i;
        _surfaces.Add(new Surface { Region = region, Local = local });
        return _surfaceIndex[(region, local)] = _surfaces.Count - 1;
    }

    /// <summary>A surface facing up over the cells whose middles it covers, at its height there.</summary>
    void RasterUp(Vector3 a, Vector3 b, Vector3 c, Vector3 n, int surf)
    {
        float minX = MathF.Min(a.X, MathF.Min(b.X, c.X)), maxX = MathF.Max(a.X, MathF.Max(b.X, c.X));
        float minY = MathF.Min(a.Y, MathF.Min(b.Y, c.Y)), maxY = MathF.Max(a.Y, MathF.Max(b.Y, c.Y));
        int i0 = Math.Max(0, (int)MathF.Ceiling((minX - _ox) / Cell - 0.5f)), i1 = Math.Min(N - 1, (int)MathF.Floor((maxX - _ox) / Cell - 0.5f));
        int j0 = Math.Max(0, (int)MathF.Ceiling((minY - _oy) / Cell - 0.5f)), j1 = Math.Min(N - 1, (int)MathF.Floor((maxY - _oy) / Cell - 0.5f));
        if (i0 > i1 || j0 > j1) return;
        // barycentric over the triangle's flat shadow
        float d = (b.Y - c.Y) * (a.X - c.X) + (c.X - b.X) * (a.Y - c.Y);
        if (MathF.Abs(d) < 1e-9f) return;
        const float eps = -1e-4f;
        for (int j = j0; j <= j1; j++)
        {
            float py = _oy + (j + 0.5f) * Cell;
            for (int i = i0; i <= i1; i++)
            {
                float px = _ox + (i + 0.5f) * Cell;
                float l1 = ((b.Y - c.Y) * (px - c.X) + (c.X - b.X) * (py - c.Y)) / d;
                float l2 = ((c.Y - a.Y) * (px - c.X) + (a.X - c.X) * (py - c.Y)) / d;
                float l3 = 1 - l1 - l2;
                if (l1 < eps || l2 < eps || l3 < eps) continue;
                float z = a.Z - (n.X * (px - a.X) + n.Y * (py - a.Y)) / n.Z;
                Insert(j * N + i, z, surf);
            }
        }
    }

    void Insert(int cell, float z, int surf)
    {
        int n = _count[cell], at = cell * K;
        for (int i = 0; i < n; i++)
            if (MathF.Abs(_cand[at + i] - z) < Merge)
            {
                // (the higher kept, but never the ground over a part: the ground comes in last, and a part's top within
                // Merge of it is what's there to drive on; ground a few centimetres over a road's piece is still the road,
                // and taking it frayed the road's edges)
                if (z > _cand[at + i] && !(surf < 0 && _candSurf[at + i] >= 0)) { _cand[at + i] = z; _candSurf[at + i] = surf; }
                return;
            }
        if (n < K)
        {
            _cand[at + n] = z;
            _candSurf[at + n] = surf;
            _count[cell] = (byte)(n + 1);
            return;
        }
        // full: the one furthest from the car's floor makes room, if this is nearer
        int worst = 0;
        float far = -1;
        for (int i = 0; i < n; i++)
            if (MathF.Abs(_cand[at + i] - _floor) is var dz && dz > far) (worst, far) = (i, dz);
        if (MathF.Abs(z - _floor) < far) { _cand[at + worst] = z; _candSurf[at + worst] = surf; }
    }

    /// <summary>The floor followed out from the car's cell: to each next cell, its surface nearest the floor before it
    /// within a step. False when nothing's under the car in the raster.</summary>
    bool Follow(int start, float floor)
    {
        int best = -1;
        float bd = 1.2f;
        for (int i = 0; i < _count[start]; i++)
            if (MathF.Abs(_cand[start * K + i] - floor) is var dz && dz < bd) (best, bd) = (i, dz);
        if (best < 0) return false;
        int head = 0, tail = 0;
        _chosen[start] = (byte)best;
        _level[start] = _cand[start * K + best];
        _flags[start] |= Reached;
        _queue[tail++] = start;
        while (head < tail)
        {
            int cell = _queue[head++];
            int ci = cell % N, cj = cell / N;
            float lv = _level[cell];
            for (int dir = 0; dir < 4; dir++)
            {
                int ni = ci + (dir == 0 ? 1 : dir == 1 ? -1 : 0), nj = cj + (dir == 2 ? 1 : dir == 3 ? -1 : 0);
                if ((uint)ni >= N || (uint)nj >= N) continue;
                int nb = nj * N + ni;
                if ((_flags[nb] & Reached) != 0) continue;
                int pick = -1;
                float pd = Step;
                for (int k = 0; k < _count[nb]; k++)
                    if (MathF.Abs(_cand[nb * K + k] - lv) is var dz && dz <= pd) (pick, pd) = (k, dz);
                if (pick < 0) continue;
                _chosen[nb] = (byte)pick;
                _level[nb] = _cand[nb * K + pick];
                _flags[nb] |= Reached;
                _queue[tail++] = nb;
            }
        }
        return true;
    }

    /// <summary>A triangle that doesn't face up (a wall, a kerb's side, a ceiling) blocks the floor's cells where the part
    /// of it over the cell reaches from Clear to Body over that floor. Its part over each cell, not the whole triangle's
    /// heights: a tunnel's ceiling or a ramp's underside is two triangles the length of the ramp, and judged by all its
    /// heights a straight climbing 11 m in 64 m under a ceiling 3.7 m over it was in the way from end to end.</summary>
    void RasterBlock(Vector3 a, Vector3 b, Vector3 c)
    {
        float zLo = MathF.Min(a.Z, MathF.Min(b.Z, c.Z)), zHi = MathF.Max(a.Z, MathF.Max(b.Z, c.Z));
        float minX = MathF.Min(a.X, MathF.Min(b.X, c.X)), maxX = MathF.Max(a.X, MathF.Max(b.X, c.X));
        float minY = MathF.Min(a.Y, MathF.Min(b.Y, c.Y)), maxY = MathF.Max(a.Y, MathF.Max(b.Y, c.Y));
        int i0 = Math.Max(0, (int)MathF.Floor((minX - _ox) / Cell)), i1 = Math.Min(N - 1, (int)MathF.Floor((maxX - _ox) / Cell));
        int j0 = Math.Max(0, (int)MathF.Floor((minY - _oy) / Cell)), j1 = Math.Min(N - 1, (int)MathF.Floor((maxY - _oy) / Cell));
        if (i0 > i1 || j0 > j1) return;
        for (int j = j0; j <= j1; j++)
            for (int i = i0; i <= i1; i++)
            {
                int k = j * N + i;
                if ((_flags[k] & (Reached | Blocked)) != Reached) continue;
                float lv = _level[k];
                if (zLo >= lv + Body || zHi <= lv + Clear) continue;
                float x0 = _ox + i * Cell + 0.01f, y0 = _oy + j * Cell + 0.01f;
                if (Over(a, b, c, x0, y0, x0 + Cell - 0.02f, y0 + Cell - 0.02f) is var (lo, hi) && lo < lv + Body && hi > lv + Clear) _flags[k] |= Blocked;
            }
    }

    /// <summary>The heights the part of a triangle over a square (x0..x1, y0..y1) reaches: the triangle clipped by the
    /// square's four sides (Sutherland-Hodgman; an upright one too), or null when none of it is over the square.</summary>
    static (float Lo, float Hi)? Over(Vector3 a, Vector3 b, Vector3 c, float x0, float y0, float x1, float y1)
    {
        Span<Vector3> p = stackalloc Vector3[8], q = stackalloc Vector3[8];
        p[0] = a; p[1] = b; p[2] = c;
        int n = Clip(p, 3, q, true, x0, true);
        n = Clip(q, n, p, true, x1, false);
        n = Clip(p, n, q, false, y0, true);
        n = Clip(q, n, p, false, y1, false);
        if (n == 0) return null;
        float lo = p[0].Z, hi = lo;
        for (int i = 1; i < n; i++) { lo = MathF.Min(lo, p[i].Z); hi = MathF.Max(hi, p[i].Z); }
        return (lo, hi);
    }

    /// <summary>A polygon's part on one side of an upright plane (x = at, or y = at; above: the side past it), into another
    /// span; how many corners it has.</summary>
    static int Clip(Span<Vector3> from, int n, Span<Vector3> to, bool x, float at, bool above)
    {
        int m = 0;
        for (int i = 0; i < n; i++)
        {
            var s = from[i];
            var e = from[(i + 1) % n];
            float ds = (x ? s.X : s.Y) - at, de = (x ? e.X : e.Y) - at;
            if (!above) (ds, de) = (-ds, -de);
            if (ds >= 0) to[m++] = s;
            if (ds >= 0 != de >= 0) to[m++] = Vector3.Lerp(s, e, ds / (ds - de));
        }
        return m;
    }

    // --- land ----------------------------------------------------------------------------------------------------------

    // each parcel's class as last worked out, with the land's version then
    readonly Dictionary<(ulong, int), (int Version, byte Class, string Why)> _parcelClass = new();
    int _asksThisBuild;

    /// <summary>Each cell's land from the parcels the regions have described (the road log's knowledge, shared: a parcel is
    /// asked about once), and one more parcel asked about where the raster's land isn't known, nearest the car first.</summary>
    void Land(ulong mine, long now)
    {
        _asksThisBuild = 0;
        Array.Fill(_parcelOf, -1);
        for (int ri = 0; ri < _regions.Count; ri++)
        {
            var w = _regions[ri];
            var off = w.Off;
            if (_world.Land(w.Handle) is { } l)
            {
                for (int k = 0; k < N * N; k++)
                {
                    if (_regionOf[k] != ri) continue;
                    float x = _ox + (k % N + 0.5f) * Cell - off.X, y = _oy + (k / N + 0.5f) * Cell - off.Y;
                    int cx = Math.Clamp((int)(x / 4), 0, l.Per - 1), cy = Math.Clamp((int)(y / 4), 0, l.Per - 1);
                    int id = l.Cells[cy * l.Per + cx];
                    _land[k] = id == 0 ? LandUnknown : ClassOf(w.Handle, l, id);
                    _parcelOf[k] = id == 0 ? -1 : ri << 16 | id;
                }
            }
            // one ask a build across the regions, where the raster has land not known
            if (_asksThisBuild == 0)
            {
                var car = _carForAsk - off;
                var centre = new Vector2(_ox + Side / 2, _oy + Side / 2) - off;
                var size = w.Size;
                // (asked about from the car's place clamped into the region: its nearest land first)
                var at = Vector2.Clamp(car, Vector2.Zero, size - Vector2.One);
                float reach = Vector2.Distance(at, Vector2.Clamp(centre, Vector2.Zero, size)) + Side / 2;
                if (_world.AskLand(w.Handle, at, _headingForAsk, MathF.Min(reach, 70f), mine, now)) _asksThisBuild++;
            }
        }
    }

    Vector2 _carForAsk, _headingForAsk;

    /// <summary>The land's class at a point of a region (its frame): not known outside it or before its parcel's known.</summary>
    byte ClassAt(ulong region, Vector2 p)
    {
        if (_world.Land(region) is not { } l || p.X < 0 || p.Y < 0 || p.X >= l.Per * 4 || p.Y >= l.Per * 4) return LandUnknown;
        int id = l.Cells[(int)(p.Y / 4) * l.Per + (int)(p.X / 4)];
        return id == 0 ? LandUnknown : ClassOf(region, l, id);
    }

    byte ClassOf(ulong handle, RoadLand l, int id)
    {
        if (l.Shut.Contains(id)) return LandShut;
        if (_parcelClass.TryGetValue((handle, id), out var known) && known.Version == l.Version) return known.Class;
        if (_world.Parcel(handle, id) is not { } p) return LandUnknown;
        var whose = p.Whose;
        if (whose == null) return LandOther;   // (its owner's name on its way: worked out again next build)
        bool hers = whose == "hers";
        // only those on its list may enter, and she's not its owner: ban lines for her, most likely
        if (!hers && (p.Flags & ParcelFlags.UseAccessList) != 0)
        {
            _parcelClass[(handle, id)] = (l.Version, LandShut, "only its list may enter");
            return LandShut;
        }
        float score = 0;
        var why = new List<string>();
        if (whose == "the Lindens'") { score += LindensWeight; why.Add("the Lindens'"); }
        var says = SaysRoad(p.Name);
        if (says == true) { score += ParcelNameWeight; why.Add("named as a road"); }
        if (Narrow(l, id)) { score += NarrowWeight; why.Add("long and narrow"); }
        // (named as something else, it isn't a road's land whoever holds it: "Route 1 Rez Zone" beside her road, and on the
        // mainland abandoned land is the Lindens' and can be long and narrow)
        if (says == false) { score = 0; why.Add("named as something else"); }
        byte cls = score >= RoadLandAt ? LandRoad : LandOther;
        _parcelClass[(handle, id)] = (l.Version, cls, string.Join(", ", why));
        return cls;
    }

    /// <summary>A parcel no wider than about 28 m anywhere (no cell more than three cells from its edge) and at least 32 m
    /// long: a road's strip.</summary>
    static bool Narrow(RoadLand l, int id)
    {
        int per = l.Per;
        int minX = per, maxX = -1, minY = per, maxY = -1, cells = 0;
        for (int i = 0; i < l.Cells.Length; i++)
            if (l.Cells[i] == id)
            {
                int x = i % per, y = i / per;
                minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                cells++;
            }
        if (cells == 0 || Math.Max(maxX - minX, maxY - minY) + 1 < 8) return false;
        // how far in each cell is (chessboard steps to a cell not the parcel's, or the region's edge)
        var d = new byte[per * per];
        for (int i = 0; i < d.Length; i++) d[i] = l.Cells[i] == id ? (byte)255 : (byte)0;
        for (int pass = 0; pass < 2; pass++)
            for (int k = 0; k < d.Length; k++)
            {
                int i = pass == 0 ? k : d.Length - 1 - k;
                if (d[i] == 0) continue;
                int x = i % per, y = i / per;
                int best = 255;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dy == 0) continue;
                        int nx = x + dx, ny = y + dy;
                        int v = (uint)nx < per && (uint)ny < per ? d[ny * per + nx] : 0;
                        best = Math.Min(best, v + 1);
                    }
                d[i] = (byte)Math.Min(d[i], best);
            }
        int deepest = 0;
        foreach (var v in d) if (v != 255) deepest = Math.Max(deepest, v);
        return deepest <= 3;
    }

    // --- surfaces ------------------------------------------------------------------------------------------------------

    void CountSurfaces(Vector2 car, Vector2 heading)
    {
        for (int k = 0; k < N * N; k++)
        {
            if ((_flags[k] & Reached) == 0) continue;
            int surf = _candSurf[k * K + _chosen[k]];
            if (surf < 0) continue;
            var s = _surfaces[surf];
            s.Cells++;
            if (_land[k] == LandRoad) s.LandCells++;
            var p = new Vector2(_ox + (k % N + 0.5f) * Cell, _oy + (k / N + 0.5f) * Cell);
            float dd = Vector2.Distance(p, car);
            if (dd < s.Near) { s.Near = dd; s.Ahead = Vector2.Dot(p - car, heading) > -2f; }
        }
    }

    /// <summary>Each surface's signals and whether it's road; the counts by signal, for the log.</summary>
    string Classify()
    {
        int byName = 0, byLand = 0, byTexture = 0, unnamed = 0;
        foreach (var s in _surfaces)
        {
            if (s.Cells == 0) continue;
            var p = _world.Part(s.Region, s.Local);
            s.Known = p != null;
            if (p == null) continue;
            // (on road land by where it and its object stand, not by the share of its cells on it: a neighbour's paving
            // reaching over a road's parcel isn't the road's, and a big one only partly in the raster reads alike)
            s.OnRoadLand = ClassAt(s.Region, p.Middle) == LandRoad && ClassAt(s.Region, p.RootMiddle) == LandRoad;
            s.Named = p.Name != null && p.RootName != null;
            if (!s.Named) unnamed++;
            var own = SaysRoad(p.Name);
            var its = p.IsRoot ? null : SaysRoad(p.RootName);
            s.Says = own == false || its == false ? false : own == true || its == true ? true : null;
            s.Texture = p.Texture;
        }
        // names and land first, then textures shared with what those found
        foreach (var s in _surfaces)
        {
            if (s.Cells == 0 || !s.Known) continue;
            float score = 0;
            var why = new List<string>();
            if (s.Says == true) { score += NameWeight; why.Add("name"); }
            if (s.OnRoadLand && s.Says != false) { score += LandWeight; why.Add("land"); }
            s.Road = score >= RoadAt;
            s.Basis = string.Join("+", why);
            if (s.Road)
            {
                if (s.Says == true) byName++; else byLand++;
                // (learned from land too, which carries the first seconds before names come; on her first road land
                // judged by a part's cells took a neighbour's paving reaching over the road's parcel, and through its
                // texture all their paving: judged by where a part stands it doesn't)
                if (s.Texture is { } t && !t.StartsWith("no ", StringComparison.Ordinal)) Remember(t);
            }
        }
        foreach (var s in _surfaces)
        {
            if (s.Cells == 0 || !s.Known || s.Road || s.Says == false || s.Texture is not { } tex || !_roadTextures.Contains(tex)) continue;
            s.Road = TextureWeight >= RoadAt;
            s.Basis = "texture";
            if (s.Road) byTexture++;
        }
        return Inv($"road by name {byName}, by land {byLand}, by texture {byTexture}; ground on road land {{0}} square metres; {unnamed} surfaces' names not in yet");
    }

    // textures that say nothing about what a thing is: the default (plywood) of anything just made, blank (white),
    // transparent, media (a SIM CROSSING helper at a region's edge is blank, and so was a floor piano beside her road)
    static readonly string[] SayNothing =
        ["89556747-24cb-43ed-920b-47caed15465f", "5748decc-f629-461c-9a36-a35a221fe21f", "8dcd4a48-2d37-4909-9f78-f7a9eb4ef903", "8b5fec65-8d8d-9dc5-cda8-8fdf2716e361"];

    void Remember(string texture)
    {
        if (_roadTextures.Contains(texture) || SayNothing.Any(u => texture.EndsWith(u, StringComparison.Ordinal))) return;
        _roadTextures.AddFirst(texture);
        if (_roadTextures.Count > 64) _roadTextures.RemoveLast();
    }

    /// <summary>The texture's id from RoadLog.Texture's words ("top texture UUID" or "texture UUID"; one piece's top and
    /// another's main can be the same picture), or null when it has none or it's one that says nothing.</summary>
    static string? TextureId(string? words)
    {
        if (words == null || words.StartsWith("no ", StringComparison.Ordinal)) return null;
        string id = words[(words.LastIndexOf(' ') + 1)..];
        return SayNothing.Any(u => id.EndsWith(u, StringComparison.Ordinal)) ? null : id;
    }

    /// <summary>
    /// The floor she's on taken as the road where no signal makes it one (docs/access-roads.md > A track in the sky): a
    /// resident's racetrack in the sky is pieces named by number, one texture, on land that isn't a road's (Sanctuary
    /// Oasis's, the blind tester's hairpin of one day). Only where nothing in the model is road by name, land or texture
    /// and no road land is under it (beside her first road a resident's car park and a parked car were floors she drove
    /// onto), from the cell under the car, when its surface is a part (not the ground) that isn't named as something else:
    /// that part and those sharing its texture, followed out at its level as the floor is (a step of 0.45 m at most a cell),
    /// so a track of many pieces reads whole and the paving or platform it starts from doesn't. It's the road when its edges
    /// are mostly drops and walls (where a sky track's are; at most TrackOpenAtMost of them open to other ground or paving at
    /// its level, as a car park or a prim floor on the ground is all round), none of it lies more than TrackDeepAtMost from
    /// an edge (not a big platform) and it runs on TrackRunsOn from her at least. Its cells get Track; a clause for the log's
    /// basis, or "" when she isn't on such a part or something else is road.
    /// </summary>
    string TrackFloor(int start)
    {
        if (start < 0 || (_flags[start] & Reached) == 0) return "";
        int sf = _candSurf[start * K + _chosen[start]];
        if (sf < 0) return "";
        var s0 = _surfaces[sf];
        if (!s0.Known || s0.Road || s0.Says == false) return "";
        foreach (var x in _surfaces) if (x.Road) return "";
        for (int k = 0; k < N * N; k++) if (_land[k] == LandRoad && (_flags[k] & Reached) != 0) return "";
        string? tex = TextureId(s0.Texture);
        bool Same(int k)
        {
            if ((_flags[k] & Reached) == 0) return false;
            int s = _candSurf[k * K + _chosen[k]];
            if (s == sf) return true;
            if (s < 0 || tex == null) return false;
            var x = _surfaces[s];
            return x.Known && x.Says != false && TextureId(x.Texture) == tex;
        }
        int head = 0, tail = 0, far2 = 0, si = start % N, sj = start / N;
        _flags[start] |= Track;
        _queue[tail++] = start;
        while (head < tail)
        {
            int k = _queue[head++];
            int i = k % N, j = k / N;
            far2 = Math.Max(far2, (i - si) * (i - si) + (j - sj) * (j - sj));
            for (int dir = 0; dir < 4; dir++)
            {
                int ni = i + (dir == 0 ? 1 : dir == 1 ? -1 : 0), nj = j + (dir == 2 ? 1 : dir == 3 ? -1 : 0);
                if ((uint)ni >= N || (uint)nj >= N) continue;
                int nb = nj * N + ni;
                if ((_flags[nb] & Track) != 0 || !Same(nb) || MathF.Abs(_level[nb] - _level[k]) > Step) continue;
                _flags[nb] |= Track;
                _queue[tail++] = nb;
            }
        }
        float runs = MathF.Sqrt(far2) * Cell;
        // its edges: closed where something stands at them, the floor drops or steps away, there's water or a parcel she
        // may not enter; open where other ground or paving goes on at its level (the raster's edge not counted)
        int open = 0, closed = 0;
        for (int q = 0; q < tail; q++)
        {
            int k = _queue[q];
            int i = k % N, j = k / N;
            for (int dir = 0; dir < 4; dir++)
            {
                int ni = i + (dir == 0 ? 1 : dir == 1 ? -1 : 0), nj = j + (dir == 2 ? 1 : dir == 3 ? -1 : 0);
                if ((uint)ni >= N || (uint)nj >= N) continue;
                int nb = nj * N + ni;
                if ((_flags[nb] & Track) != 0) continue;
                bool shut = ((_flags[k] | _flags[nb]) & Blocked) != 0 || (_flags[nb] & Reached) == 0 || MathF.Abs(_level[nb] - _level[k]) > Step
                            || _land[nb] == LandShut || _regionOf[nb] != 255 && _level[nb] < _regions[_regionOf[nb]].Water - 0.05f;
                if (shut) closed++; else open++;
            }
        }
        // how far its middle is from an edge (a 3-4 chamfer in thirds of a cell, as EdgeCells), the raster's edge counted as
        // one: counted as floor going on, a straight the raster's edge ran along was 17 m from an edge where it's 10 wide,
        // and she's always 30 m or more inside it, so a platform she's on reads as one
        var d = _level2;
        for (int k = 0; k < N * N; k++) d[k] = (_flags[k] & Track) != 0 ? (byte)255 : (byte)0;
        int At(int i, int j) => (uint)i < N && (uint)j < N ? d[j * N + i] : 0;
        for (int j = 0; j < N; j++)
            for (int i = 0; i < N; i++)
                if (d[j * N + i] != 0)
                    d[j * N + i] = (byte)Math.Min(d[j * N + i], Math.Min(Math.Min(At(i - 1, j) + 3, At(i, j - 1) + 3), Math.Min(At(i - 1, j - 1) + 4, At(i + 1, j - 1) + 4)));
        int deepest = 0;
        for (int j = N - 1; j >= 0; j--)
            for (int i = N - 1; i >= 0; i--)
            {
                if (d[j * N + i] == 0) continue;
                int v = Math.Min(d[j * N + i], Math.Min(Math.Min(At(i + 1, j) + 3, At(i, j + 1) + 3), Math.Min(At(i + 1, j + 1) + 4, At(i - 1, j + 1) + 4)));
                d[j * N + i] = (byte)v;
                deepest = Math.Max(deepest, v);
            }
        float deep = deepest * (Cell / 3) - Cell / 2;
        bool track = open + closed > 0 && open <= TrackOpenAtMost * (open + closed) && deep <= TrackDeepAtMost && runs >= TrackRunsOn;
        int parts = 0;
        for (int q = 0; q < tail; q++)
        {
            int k = _queue[q];
            if (!track) { _flags[k] &= unchecked((byte)~Track); continue; }
            var s = _surfaces[_candSurf[k * K + _chosen[k]]];
            if (!s.Floor) { s.Floor = true; parts++; }
        }
        float closedShare = open + closed > 0 ? (float)closed / (open + closed) : 0;
        string far = deepest >= 255 ? "over 42" : Inv($"{deep:0}");
        return Inv($"; her floor {(track ? "a track" : "not a track")}: {(track ? $"{parts} {(parts == 1 ? "part" : "parts")}, " : "")}its edges {closedShare * 100:0}% drops or walls, {far} m from them at most, running {runs:0} m from her");
    }

    /// <summary>_tmp: 1 for cells within GroundAway of a road piece's cell (a breadth-first spread from them).</summary>
    void NearRoadPieces()
    {
        const int away = (int)(GroundAway / Cell);
        Array.Clear(_tmp);
        int head = 0, tail = 0;
        for (int k = 0; k < N * N; k++)
        {
            if ((_flags[k] & Reached) == 0) continue;
            int surf = _candSurf[k * K + _chosen[k]];
            if (surf < 0 || !_surfaces[surf].Road) continue;
            _tmp[k] = 1;
            _queue[tail++] = k;
            _level2[k] = 0;
        }
        while (head < tail)
        {
            int k = _queue[head++];
            int d = _level2[k];
            if (d >= away) continue;
            int i = k % N, j = k / N;
            for (int dir = 0; dir < 4; dir++)
            {
                int ni = i + (dir == 0 ? 1 : dir == 1 ? -1 : 0), nj = j + (dir == 2 ? 1 : dir == 3 ? -1 : 0);
                if ((uint)ni >= N || (uint)nj >= N) continue;
                int nb = nj * N + ni;
                if (_tmp[nb] != 0) continue;
                _tmp[nb] = 1;
                _level2[nb] = (byte)(d + 1);
                _queue[tail++] = nb;
            }
        }
    }

    // --- road cells ----------------------------------------------------------------------------------------------------

    /// <summary>Road cells with gaps up to a metre closed: dilated a cell, then eroded a cell (eight neighbours each), never
    /// into a shut cell, one in the way or water; labels updated for the cells it adds.</summary>
    void Close(byte[] labels)
    {
        for (int pass = 0; pass < 2; pass++)
        {
            var from = pass == 0 ? _drv : _tmp;
            var to = pass == 0 ? _tmp : _drv;
            for (int j = 0; j < N; j++)
                for (int i = 0; i < N; i++)
                {
                    int k = j * N + i;
                    bool any = false, all = true;
                    for (int dj = -1; dj <= 1; dj++)
                        for (int di = -1; di <= 1; di++)
                        {
                            int ni = i + di, nj = j + dj;
                            bool v = (uint)ni < N && (uint)nj < N ? from[nj * N + ni] != 0 : pass == 1 && from[k] != 0;
                            any |= v;
                            all &= v;
                        }
                    to[k] = (byte)((pass == 0 ? any : all) ? 1 : 0);
                }
        }
        for (int k = 0; k < N * N; k++)
        {
            if (_drv[k] == 0) continue;
            if (labels[k] is Shut or Water) { _drv[k] = 0; continue; }
            if (labels[k] is Nothing or NotRoad) labels[k] = Road;
        }
    }

    /// <summary>How far each road cell is from the nearest that isn't road, in thirds of a cell (a 3-4 chamfer, within 8%
    /// of the straight distance at any angle; at most 255, 42 m): RoadSnapshot.EdgeAt.</summary>
    byte[] EdgeCells()
    {
        var d = new byte[N * N];
        for (int k = 0; k < N * N; k++) d[k] = _drv[k] != 0 ? (byte)255 : (byte)0;
        // (past the raster's edge: not known, counted as road going on)
        int At(int i, int j) => (uint)i < N && (uint)j < N ? d[j * N + i] : 255;
        for (int j = 0; j < N; j++)
            for (int i = 0; i < N; i++)
            {
                int k = j * N + i;
                if (d[k] == 0) continue;
                int best = Math.Min(Math.Min(At(i - 1, j) + 3, At(i, j - 1) + 3), Math.Min(At(i - 1, j - 1) + 4, At(i + 1, j - 1) + 4));
                d[k] = (byte)Math.Min(d[k], best);
            }
        for (int j = N - 1; j >= 0; j--)
            for (int i = N - 1; i >= 0; i--)
            {
                int k = j * N + i;
                if (d[k] == 0) continue;
                int best = Math.Min(Math.Min(At(i + 1, j) + 3, At(i, j + 1) + 3), Math.Min(At(i + 1, j + 1) + 4, At(i - 1, j + 1) + 4));
                d[k] = (byte)Math.Min(d[k], best);
            }
        return d;
    }

    byte[] _edge = [];

    /// <summary>From a point on the road within 1.5 m of its edge, a point further in: up the distance from the edge
    /// (EdgeCells) a cell at a time, till 3 m from it, the middle of a narrower road, or 4 m gone. From near the edge the
    /// narrowest cut runs along the edge's steps: her motorbike carried to the outer edge of a sky track's hairpin had the
    /// road 1 m wide and ending there.</summary>
    Vector2 Inward(Vector2 p)
    {
        int k = CellOf(p), from = k;
        const int Near = (int)((1.5f + Cell / 2) / (Cell / 3)), Far = (int)((3f + Cell / 2) / (Cell / 3));
        if (k < 0 || _edge[k] >= Near) return p;
        for (int step = 0; step < 8 && _edge[k] < Far; step++)
        {
            int i = k % N, j = k / N, best = k;
            for (int dj = -1; dj <= 1; dj++)
                for (int di = -1; di <= 1; di++)
                    if ((uint)(i + di) < N && (uint)(j + dj) < N && _edge[(j + dj) * N + i + di] > _edge[best]) best = (j + dj) * N + i + di;
            if (best == k) break;
            k = best;
        }
        return k == from ? p : new Vector2(_ox + (k % N + 0.5f) * Cell, _oy + (k / N + 0.5f) * Cell);
    }

    bool D(Vector2 p)
    {
        int k = CellOf(p);
        return k >= 0 && _drv[k] != 0;
    }

    bool InRaster(Vector2 p) => CellOf(p) >= 0;

    /// <summary>How far the road runs from a point along a direction (in quarter metres), up to max.</summary>
    float Run(Vector2 from, Vector2 dir, float max)
    {
        float t = 0;
        while (t < max && D(from + dir * (t + 0.25f))) t += 0.25f;
        return t;
    }

    /// <summary>As Run, the road taken as going on past the model's edge, for which way it runs (Axis, Narrowest): cut there,
    /// runs slanting across the edge are longer than those straight at it, and the trace leant along the edge.</summary>
    float RunOn(Vector2 from, Vector2 dir, float max)
    {
        float t = 0;
        while (t < max && (D(from + dir * (t + 0.25f)) || !InRaster(from + dir * (t + 0.25f)))) t += 0.25f;
        return t;
    }

    static Vector2 Turned(Vector2 d, float degrees)
    {
        float a = degrees * MathF.PI / 180, cs = MathF.Cos(a), sn = MathF.Sin(a);
        return new Vector2(d.X * cs - d.Y * sn, d.X * sn + d.Y * cs);
    }

    /// <summary>The road's way at a point, within spread degrees of d: the middle of the directions whose runs come within
    /// a metre of the longest (on a straight road those either side of its axis alike).</summary>
    Vector2 Axis(Vector2 at, Vector2 d, int spread, float cap)
    {
        int m = spread / 5;
        Span<float> runs = stackalloc float[2 * m + 1];
        float best = 0;
        for (int k = -m; k <= m; k++) { runs[k + m] = RunOn(at, Turned(d, k * 5), cap); best = MathF.Max(best, runs[k + m]); }
        if (best < 1f) return d;
        // the longest run nearest straight on, and the plateau round it
        int bi = -1;
        for (int k = 0; k <= m; k++)
        {
            if (runs[m + k] >= best - 0.01f) { bi = m + k; break; }
            if (runs[m - k] >= best - 0.01f) { bi = m - k; break; }
        }
        int lo = bi, hi = bi;
        while (lo > 0 && runs[lo - 1] >= best - 1f) lo--;
        while (hi < 2 * m && runs[hi + 1] >= best - 1f) hi++;
        return Vector2.Normalize(Turned(d, ((lo + hi) / 2f - m) * 5));
    }

    /// <summary>The road's way at a point, within spread degrees of d: the middle of the directions across which the road is
    /// narrowest (within half a metre of it). Where she starts, at a junction's mouth: the longest run there can be along
    /// the road she's coming to rather than hers.</summary>
    Vector2 Narrowest(Vector2 at, Vector2 d, int spread)
    {
        if (!D(at)) return d;
        int m = spread / 5;
        Span<float> widths = stackalloc float[2 * m + 1];
        float best = float.MaxValue;
        for (int k = -m; k <= m; k++)
        {
            var dir = Turned(d, k * 5);
            var n = new Vector2(dir.Y, -dir.X);
            widths[k + m] = RunOn(at, n, MaxHalf) + RunOn(at, -n, MaxHalf);
            best = MathF.Min(best, widths[k + m]);
        }
        int bi = -1;
        for (int k = 0; k <= m; k++)
        {
            if (widths[m + k] <= best + 0.01f) { bi = m + k; break; }
            if (widths[m - k] <= best + 0.01f) { bi = m - k; break; }
        }
        int lo = bi, hi = bi;
        while (lo > 0 && widths[lo - 1] <= best + 0.5f) lo--;
        while (hi < 2 * m && widths[hi + 1] <= best + 0.5f) hi++;
        return Vector2.Normalize(Turned(d, ((lo + hi) / 2f - m) * 5));
    }

    /// <summary>Whether the road stops just ahead: from its middle nothing runs on as far as it's wide, ahead or to either
    /// side (at a bend it does, one way).</summary>
    bool DeadEnd(Vector2 at, Vector2 d, float width)
    {
        for (int k = -90; k <= 90; k += 10)
            if (RunOn(at, Turned(d, k), width) >= width - 0.3f) return false;
        return true;
    }

    (float L, float R)? Cross(Vector2 c, Vector2 d)
    {
        if (!D(c)) return null;
        var n = new Vector2(d.Y, -d.X);   // to the right of d
        return (Run(c, -n, MaxHalf), Run(c, n, MaxHalf));
    }

    static float Angle(Vector2 from, Vector2 to)
    {
        // degrees turned from one way to the other, right positive (clockwise, x east and y north)
        float cross = from.X * to.Y - from.Y * to.X, dot = Vector2.Dot(from, to);
        return -MathF.Atan2(cross, dot) * 180 / MathF.PI;
    }

    // --- the trace -----------------------------------------------------------------------------------------------------

    (RoadPosition? Position, List<RoadPoint> Line, List<RoadJunction> Junctions, List<RoadBend> Bends, float Known, string Ends) Trace(Vector2 car, Vector2 heading, int spread = 90)
    {
        var line = new List<RoadPoint>();
        var junctions = new List<RoadJunction>();
        var bends = new List<RoadBend>();
        RoadPosition? position = null;

        // where she is: on the road, or the nearest road within 10 m
        var start = car;
        if (!D(car))
        {
            float bestD = float.MaxValue;
            Vector2? nearest = null;
            int r = (int)(10 / Cell);
            int ci = (int)MathF.Floor((car.X - _ox) / Cell), cj = (int)MathF.Floor((car.Y - _oy) / Cell);
            for (int j = Math.Max(0, cj - r); j <= Math.Min(N - 1, cj + r); j++)
                for (int i = Math.Max(0, ci - r); i <= Math.Min(N - 1, ci + r); i++)
                {
                    if (_drv[j * N + i] == 0) continue;
                    var p = new Vector2(_ox + (i + 0.5f) * Cell, _oy + (j + 0.5f) * Cell);
                    float dd = Vector2.DistanceSquared(p, car);
                    if (dd < bestD) (bestD, nearest) = (dd, p);
                }
            if (nearest is not { } np) return (new RoadPosition(false, 0, 0, 0, 0, 0, null, null), line, junctions, bends, 0, "no road within 10 m");
            float side = Vector2.Dot(np - car, new Vector2(heading.Y, -heading.X));
            position = new RoadPosition(false, 0, 0, 0, 0, 0, MathF.Sqrt(bestD), side >= 0 ? "right" : "left");
            // (traced from the middle of the road's cross-section on the line from her to it, not from its edge: across an
            // edge cell the narrowest cut runs along the edge's steps, and the trace set off across the road)
            var into = Vector2.Distance(np, car) > 0.01f ? Vector2.Normalize(np - car) : heading;
            start = np + into * (Run(np, into, 2 * MaxHalf) / 2);
        }
        else start = Inward(car);

        // (the road's way across the whole half circle, then along it the way nearer her heading: within 60 degrees of it
        // only, sat across her road in a rez zone, 62 degrees from it, the trace went the other way along it)
        var d = Narrowest(start, heading, spread);
        if (Vector2.Dot(d, heading) < 0) d = -d;
        var c = start;
        float along = 0;
        var widths = new List<float>();
        string ends = "";
        bool dead = false;   // the road stops just ahead (DeadEnd)
        for (int guard = 0; guard < 80; guard++)
        {
            if (along > MaxAhead) { ends = "the trace's reach"; break; }
            if (!InRaster(c)) { ends = "the model's edge"; break; }
            var n = new Vector2(d.Y, -d.X);
            var cs = Cross(c, d);
            if (cs == null)
            {
                // a little to one side: the middle moved over a cell
                foreach (var off in (ReadOnlySpan<float>)[0.5f, -0.5f, 1f, -1f, 1.5f, -1.5f, 2f, -2f])
                    if (D(c + n * off)) { c += n * off; cs = Cross(c, d); break; }
                if (cs == null) { ends = Untold(c, d) ? NotToldYet : "the road known ends"; break; }
            }
            var (l, r) = cs.Value;
            float w = l + r;
            float wRef = widths.Count > 0 ? Median(widths) : w;
            bool wide = widths.Count >= 2 ? w > wRef * 1.6f + 1f && w > wRef + 4f || l >= MaxHalf - 0.3f || r >= MaxHalf - 0.3f
                : widths.Count == 0 && w > 2 * MaxHalf - 1f;
            if (position == null && widths.Count == 0)
            {
                // the car's own cross-section: where she is on the road
                float right = Run(car, n, MaxHalf), left = Run(car, -n, MaxHalf);
                float offset = (left - right) / 2;   // right of the middle positive
                position = new RoadPosition(true, offset, left + right, left, right, Angle(d, heading), null, null);
            }
            // (a dead end's last cells, its edge cut slantwise by the raster: part of the road's width, its middle to one side)
            if (dead && w < wRef * 0.7f) { ends = Untold(c, d) ? NotToldYet : "the road known ends"; break; }
            if (!wide)
            {
                var m = c + n * ((r - l) / 2);
                line.Add(new RoadPoint(m, d, w / 2, w / 2, along));
                widths.Add(w);
                if (widths.Count > 6) widths.RemoveAt(0);
                // (with the road ending within the look ahead, the longest runs lean into its corners: across, it's narrowest
                // along its way)
                // (and in its last few metres straight on: across a corner of a dead end is narrower than across the road, and from
                // over half the places on the test road's arm the last middles went into it, up to 3 m aside, and the lane with them)
                bool far = RunOn(m, d, 16) >= 15;
                dead = !far && DeadEnd(m, d, MathF.Min(w, wRef));   // (the road's width, not a T's top's)
                d = far ? Axis(m, d, 40, 16) : dead ? d : Narrowest(m, d, 40);
                c = m + d * TraceStep;
                along += TraceStep;
                continue;
            }

            // a junction, or a bend that widens: on through it along the way she comes while it stays wide
            var stem = new List<Vector2> { c };
            var p0 = c;
            float through = 0;
            while (through < OpenAfter + TraceStep)
            {
                var q = p0 + d * TraceStep;
                if (Cross(q, d) is not { } cq || cq.L + cq.R <= wRef * 1.3f + 1f) break;
                p0 = q;
                through += TraceStep;
                stem.Add(q);
            }
            var j = stem.Aggregate(Vector2.Zero, (a, v) => a + v) / stem.Count;
            float jAlong = along + through / 2;
            if (through >= OpenAfter)
            {
                junctions.Add(new RoadJunction(j, jAlong, Array.Empty<RoadWay>(), true));
                ends = "an open area";
                break;
            }
            float reach = MathF.Max(4f, wRef * 0.75f + 2f);
            var ways = Ways(ref j, d, reach, line.Count > 0 ? line[^1].At : c);
            if (ways.Count == 0) { ends = "the road known ends at a wide place"; break; }
            if (ways.Count == 1)
            {
                // one way on: a bend
                bends.Add(new RoadBend(c, along, ways[0].Turn, MathF.Max(TraceStep, Vector2.Distance(c, j) * 2)));
                d = ways[0].Dir;
                c = j + d * reach;
                along = jAlong + reach;
                widths.Clear();
                continue;
            }
            junctions.Add(new RoadJunction(j, jAlong, ways, false));
            var on = ways.MinBy(x => MathF.Abs(x.Turn));
            if (MathF.Abs(on.Turn) > 30) { ends = "a junction with no way straight on"; break; }
            d = on.Dir;
            c = j + d * reach;
            along = jAlong + reach;
            widths.Clear();
        }
        if (ends == "") ends = "the trace's reach";
        // (where the trace stops at a junction, the road's end or the model's edge, the last points can lean toward where it
        // widens or ends, or along the model's edge, where runs slanting across it are longer than those straight on: a bend
        // that runs into them isn't one, and a real one is read as she comes nearer; one cut off by the trace's reach is.
        // Coming out of a sky track's hairpin the trace heads back toward the model's edge 30 m behind her, and leant into a
        // bend right of 40 degrees on a straight)
        BendsFromLine(line, bends, unsureAtEnd: ends is NotToldYet or "a junction with no way straight on" or "the road known ends" or "the road known ends at a wide place" or "the model's edge");
        float known = line.Count > 0 ? line[^1].Along : 0;
        if (junctions.Count > 0) known = MathF.Max(known, junctions[^1].Along);
        return (position, line, junctions, bends, known, ends);
    }

    /// <summary>Where a trace ends at paving whose name hasn't come: it may well be the road going on.</summary>
    internal const string NotToldYet = "something not named yet";

    /// <summary>Whether the floor goes on ahead of a point, within 3 m, on a part that isn't road only for want of its name.</summary>
    bool Untold(Vector2 at, Vector2 d)
    {
        for (float s = 0; s <= 3; s += Cell)
        {
            int k = CellOf(at + d * s);
            if (k < 0 || (_flags[k] & Reached) == 0 || (_flags[k] & Blocked) != 0) continue;
            int surf = _candSurf[k * K + _chosen[k]];
            if (surf >= 0 && _surfaces[surf] is { Road: false } x && (!x.Known || !x.Named && x.Says != false)) return true;
        }
        return false;
    }

    static float Median(List<float> xs)
    {
        Span<float> s = stackalloc float[xs.Count];
        for (int i = 0; i < xs.Count; i++) s[i] = xs[i];
        s.Sort();
        return s[s.Length / 2];
    }

    /// <summary>A way out of a point, before it's known which is the way she comes: its direction along the road, the middle
    /// of its cross-section a little way out, its width and how far it was seen to run.</summary>
    readonly record struct RawWay(Vector2 Dir, Vector2 Raw, Vector2 Mid, float Width, float Length);

    /// <summary>The ways out of a junction's middle: runs every 5 degrees, those reaching WayRun (and past the junction's own
    /// reach) grouped by the directions next to each other, each 3.5 m wide or more a little way out. The way she comes is
    /// the one pointing back toward the last middle traced (within 45 degrees): coming in at a slant, back along her way
    /// can be nearer one of the T's arms than her own stem. The middle is moved to where the other ways' middle lines meet
    /// (least squares), or for a T (the others one line) to the foot of that line from the last middle traced before it
    /// (last), and the ways are read again from there: where the cross-section first widened, coming in at a slant, can be
    /// metres from it (the test road's T comes 6 m after a bend, and its stem is too short to be a way of its own). The
    /// turns are from the way she comes in, not from d, which can be the bend's.</summary>
    List<RoadWay> Ways(ref Vector2 j, Vector2 d, float reach, Vector2 last)
    {
        var raw = RawWays(j, reach);
        int back = Back(raw, j, last, d);
        // (nor any other pointing back within 30 degrees of the way she comes: a short stem with a bend behind it can come out
        // as two, a run up its corner just reaching WayRun beside the one up the road before the bend, and the second, taken
        // for a way out, drew the middle 5 m along the T's top, its ways "bearing left and sharp right")
        var toward = Toward(j, last, d);
        var others = raw.Where((w, i) => i != back && Vector2.Dot(w.Raw, toward) < 0.87f).ToList();
        Vector2? moved = null;
        // (a T's arms: one line within 30 degrees, running opposite ways)
        if (others.Count >= 2 && others.All(w => MathF.Abs(Cross2(w.Dir, others[0].Dir)) <= 0.5f) && others.Any(w => Vector2.Dot(w.Dir, others[0].Dir) < 0))
        {
            // its foot from the last middle, on the line through the arms' middles a little way out, not along either's own way,
            // which leans near an arm's end (17 to 20 degrees: where two such lines met was 7 m along the T's top)
            var far = others.MaxBy(w => Vector2.DistanceSquared(w.Mid, others[0].Mid));
            var top = Vector2.Distance(far.Mid, others[0].Mid) > 1f ? Vector2.Normalize(far.Mid - others[0].Mid) : far.Dir;
            moved = far.Mid + top * Vector2.Dot(last - far.Mid, top);
        }
        else if (others.Count >= 2 && others.Any(w => MathF.Abs(Cross2(w.Dir, others[0].Dir)) > 0.3f)) moved = Meet(others);
        else if (others.Count >= 1)
        {
            // one line (a bend's one way): its foot from the last middle, or with the way she comes, where they meet
            var w = others[0];
            if (others.Count == 1 && back >= 0) moved = Meet([raw[back] with { Mid = last }, w]);
            moved ??= w.Mid + w.Dir * Vector2.Dot(last - w.Mid, w.Dir);
        }
        if (moved is { } m && Vector2.Distance(m, j) <= reach * 2f && D(m))
        {
            j = m;
            raw = RawWays(j, reach);
            back = Back(raw, j, last, d);
        }
        // (turns from the ways' directions out of the middle: further out a short stem's way already follows the bend before it)
        // (from the last middle traced, when it's near: the way back's own direction out of the middle can lean toward a bend
        // just behind a short stem)
        float fromLast = Vector2.Distance(j, last);
        var comes = fromLast > 1f && fromLast < reach * 3 ? Vector2.Normalize(j - last) : back >= 0 ? -raw[back].Raw : d;
        var ways = new List<RoadWay>();
        for (int i = 0; i < raw.Count; i++)
            if (i != back && Vector2.Dot(raw[i].Raw, comes) > -0.87f)   // (none back the way she comes)
                ways.Add(new RoadWay(raw[i].Dir, Angle(comes, raw[i].Raw), raw[i].Width, raw[i].Length));
        return ways;
    }

    /// <summary>The way pointing back toward the last middle traced (back along d when that's under a metre off), within 45
    /// degrees, or -1.</summary>
    static int Back(List<RawWay> raw, Vector2 j, Vector2 last, Vector2 d)
    {
        var toward = Toward(j, last, d);
        int back = -1;
        float best = MathF.Cos(MathF.PI / 4);
        for (int i = 0; i < raw.Count; i++)
            if (Vector2.Dot(raw[i].Raw, toward) is var dot && dot > best) (back, best) = (i, dot);
        return back;
    }

    /// <summary>The way back to the last middle traced; back along d when that's under a metre off.</summary>
    static Vector2 Toward(Vector2 j, Vector2 last, Vector2 d) => Vector2.Distance(last, j) > 1f ? Vector2.Normalize(last - j) : -d;

    static float Cross2(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    List<RawWay> RawWays(Vector2 j, float reach)
    {
        const int steps = 72;
        Span<float> runs = stackalloc float[steps];
        var east = Vector2.UnitX;
        for (int k = 0; k < steps; k++) runs[k] = Run(j, Turned(east, k * 5), 70);
        float need = MathF.Max(WayRun, reach + 5);
        var ways = new List<RawWay>();
        // start the circle at a direction that doesn't go, so no group is split across 0
        int first = -1;
        for (int k = 0; k < steps; k++) if (runs[k] < need) { first = k; break; }
        if (first < 0) return ways;   // every way goes: an open area
        for (int s = 1; s <= steps; s++)
        {
            int k = (first + s) % steps;
            if (runs[k] < need) continue;
            int lo = s;
            while (s + 1 <= steps && runs[(first + s + 1) % steps] >= need) s++;
            int hi = s;
            var dir = Turned(east, (first + (lo + hi) / 2f) * 5);
            float len = 0;
            for (int t = lo; t <= hi; t++) len = MathF.Max(len, runs[(first + t) % steps]);
            // refined along the road a little way out, and its width and middle there
            var outAt = j + dir * (reach + 4);
            var axis = D(outAt) ? Axis(outAt, dir, 25, 12) : dir;
            if (Cross(outAt, axis) is not { } cw || cw.L + cw.R < WayMin) continue;
            var n = new Vector2(axis.Y, -axis.X);
            ways.Add(new RawWay(axis, dir, outAt + n * ((cw.R - cw.L) / 2), cw.L + cw.R, len));
        }
        return ways;
    }

    /// <summary>Where the ways' middle lines come nearest together (least squares), or null when they're all about parallel.</summary>
    static Vector2? Meet(List<RawWay> ways)
    {
        if (ways.Count < 2) return null;
        float a = 0, b = 0, c = 0, bx = 0, by = 0;
        foreach (var w in ways)
        {
            // (I - u u^T) summed, and applied to each line's point
            float ux = w.Dir.X, uy = w.Dir.Y;
            float m00 = 1 - ux * ux, m01 = -ux * uy, m11 = 1 - uy * uy;
            a += m00; b += m01; c += m11;
            bx += m00 * w.Mid.X + m01 * w.Mid.Y;
            by += m01 * w.Mid.X + m11 * w.Mid.Y;
        }
        float det = a * c - b * b;
        if (MathF.Abs(det) < 0.05f * ways.Count) return null;
        return new Vector2((c * bx - b * by) / det, (a * by - b * bx) / det);
    }

    /// <summary>Bends from the traced middle: where the way turns 20 degrees or more within 30 m, from where the turning starts
    /// to where it stops (under 3 degrees a step).</summary>
    static void BendsFromLine(List<RoadPoint> line, List<RoadBend> bends, bool unsureAtEnd)
    {
        int i = 1;
        while (i < line.Count)
        {
            float step = Angle(line[i - 1].Dir, line[i].Dir);
            if (MathF.Abs(step) < 3) { i++; continue; }
            int s = i - 1;
            float turn = 0;
            int e = i;
            while (e < line.Count && line[e].Along - line[s].Along <= 30)
            {
                float st = Angle(line[e - 1].Dir, line[e].Dir);
                if (MathF.Abs(st) < 3 || MathF.Sign(st) != MathF.Sign(step)) break;
                turn += st;
                e++;
            }
            bool toEnd = e >= line.Count;
            if (MathF.Abs(turn) >= 20 && !(toEnd && unsureAtEnd) && !bends.Any(b => MathF.Abs(b.Along - line[s].Along) < 6))
                bends.Add(new RoadBend(line[s].At, line[s].Along, turn, line[Math.Min(e, line.Count - 1)].Along - line[s].Along));
            i = Math.Max(e, i + 1);
        }
        bends.Sort((a, b) => a.Along.CompareTo(b.Along));
        // one bend the same way straight after another is the same bend: a sky track's hairpin read as 138 degrees through
        // its wide part, then 35 more from the middle traced after it, two calls where one is wanted
        for (int k = bends.Count - 1; k > 0; k--)
        {
            var (a, b) = (bends[k - 1], bends[k]);
            if (MathF.Sign(a.Turn) != MathF.Sign(b.Turn) || b.Along > a.Along + a.Length + BendsJoin) continue;
            bends[k - 1] = a with { Turn = a.Turn + b.Turn, Length = MathF.Max(a.Along + a.Length, b.Along + b.Length) - a.Along };
            bends.RemoveAt(k);
        }
    }

    const float BendsJoin = 10f;   // the most between one bend's end and the next's start for the two to be one

    // --- the log's line ------------------------------------------------------------------------------------------------

    // (a line as soon as she comes onto the road or off it, or a junction comes into the model or leaves it)
    static string Notable(RoadSnapshot s) => (s.Position is { On: true } ? "on" : "off") + "|" + s.Junctions.Count;

    static string SideOf(float turn) => turn >= 0 ? "right" : "left";

    /// <summary>`road: model ...`, one line: where, where she is on the road, the middle ahead every 4 m, bends and junctions
    /// ahead, how far it's known and why no further, what made the road road, how long it took.</summary>
    internal static string Line(RoadSnapshot s, string region)
    {
        var sb = new StringBuilder();
        sb.Append(Inv($"in {region} at {s.Car.X:0.0},{s.Car.Y:0.0} heading {Bearings.Norm(90 - MathF.Atan2(s.Heading.Y, s.Heading.X) * 180 / MathF.PI):0}, {s.Speed:0.0} m/s: "));
        if (s.Position is { On: true } p)
            sb.Append(Inv($"on the road, {MathF.Abs(p.Offset):0.0} m {(p.Offset >= 0 ? "right" : "left")} of its middle, {p.Width:0.0} m wide, turned {p.Turned:0} from it"));
        else if (s.Position is { OffBy: { } by } q) sb.Append(Inv($"off the road, the nearest {by:0.0} m to her {q.OffSide}"));
        else sb.Append("no road within 10 m");
        if (s.Line.Count > 0)
        {
            sb.Append("; middle");
            for (int i = 0; i < s.Line.Count; i += 2) sb.Append(Inv($" {s.Line[i].At.X:0.0},{s.Line[i].At.Y:0.0}"));
            sb.Append(Inv($" (widths {s.Line.Min(x => x.Left + x.Right):0.0}-{s.Line.Max(x => x.Left + x.Right):0.0})"));
        }
        foreach (var b in s.Bends) sb.Append(Inv($"; bend {SideOf(b.Turn)} {MathF.Abs(b.Turn):0} degrees in {b.Along:0} m"));
        foreach (var j in s.Junctions)
        {
            if (j.Open) { sb.Append(Inv($"; an open area in {j.Along:0} m at {j.At.X:0.0},{j.At.Y:0.0}")); continue; }
            sb.Append(Inv($"; junction in {j.Along:0} m at {j.At.X:0.0},{j.At.Y:0.0}: "));
            sb.Append(string.Join(", ", j.Ways.Select(w => Inv($"{WayWord(w.Turn)} {w.Width:0} m wide, {w.Length:0} m seen"))));
        }
        if (s.Joins > 0) sb.Append(Inv($"; she's beside this road, on it in {s.Joins:0} m"));
        sb.Append(Inv($"; known {s.Known:0} m, then {s.Ends}; {s.Basis}; {s.Ms:0} ms, {s.Triangles} triangles"));
        return sb.ToString();
    }

    /// <summary>A way's turn in words: straight on within 30 degrees, bearing left or right to 60, left or right to 120, sharp
    /// left or right beyond.</summary>
    public static string WayWord(float turn)
    {
        float a = MathF.Abs(turn);
        string side = SideOf(turn);
        return a < 30 ? "straight on" : a < 60 ? $"bearing {side}" : a <= 120 ? side : $"sharp {side}";
    }
}
