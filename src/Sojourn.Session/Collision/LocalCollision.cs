using LibreMetaverse;
using Sojourn.Core.Agents;
using Sojourn.Render.Collision;
using Sojourn.Render.World;
using Sojourn.Session.Control;
using Vector3 = System.Numerics.Vector3;

namespace Sojourn.Session.Collision;

/// <summary>What a batch of collision rays met, in order (null: nothing within its reach), in the frame of the region
/// they were cast in.</summary>
public readonly record struct RayBatch(CollideHit?[] Hits, ulong Region);

/// <summary>Solid triangles (three points each) and each one's prim, in the frame of the region asked about; Holders: from
/// which triangle on the prims' local ids are which region's (near a border, a neighbour's prims reach in).</summary>
public readonly record struct Solids(List<Vector3> Triangles, List<uint> Prims, ulong Region, List<(int From, ulong Region)> Holders);

/// <summary>
/// The local collision model for an app that may have no usable GPU (Sojourn Access: walk mode's rays, paths, placing
/// by words; docs/access-app.md > Walk mode > The collision model): Sojourn.Render's <see cref="CollisionWorld"/> over
/// the session's world, with the region's physics shape types (<see cref="PhysicsShapes"/>, shared with the renderer
/// out of sight when that runs too) and phantom and flexible prims passable. A background loop keeps the shapes around
/// the person ready (within their draw distance, at least 64 m) and the types asked for. Rays run off the caller's
/// thread. Needs nothing from the GPU, so it answers the same on any PC. Claude Opus 5.5, 2026-10-30.
/// </summary>
public sealed class LocalCollision : IDisposable
{
    readonly AgentSession _s;
    readonly CollisionWorld _world;
    readonly Action<string> _log;
    volatile bool _stop;

    /// <summary>The region's physics shape types for the prims around the person.</summary>
    public PhysicsShapes Physics { get; }

    public LocalCollision(AgentSession session, Action<string> log)
    {
        _s = session;
        _log = log;
        Physics = new PhysicsShapes(session) { Say = log };
        // a quarter of the cores for building and decoding shapes, one or two (a 4-core PC keeps three for the rest)
        _world = new CollisionWorld(session.World, log, threads: Math.Clamp(Environment.ProcessorCount / 4, 1, 2));
        _world.Work.Post(Loop);   // (its threads, not the shared pool: a pass builds every prim's shape that's new around her)
        log("the collision model is up (no GPU needed): rays, paths and placing answer from the world's prims and their physics shapes");
    }

    /// <summary>Rays can be asked: the session is in a region.</summary>
    public bool Ready => _s.Client is { Network.CurrentSim: not null };

    /// <summary>How far around the person shapes are kept ready: their draw distance, 64 to 256 m.</summary>
    public float Reach => Math.Clamp(_s.Camera.FarClip, 64f, 256f);

    /// <summary>Riding something moving, its velocity: shapes are kept ready only 64 m around where it'll be in two seconds.
    /// Rays then look at most 60 m ahead, and building the whole draw distance was most of what a train ride allocated (the
    /// blind tester's log of 2026-11-04: 20-30 MB/s, a quarter of it float and vertex arrays).</summary>
    public Vector3? Riding { get; set; }

    Func<Primitive, CollideAs> Solid(IReadOnlySet<uint>? passable) => passable is { Count: > 0 }
        ? p => passable.Contains(p.LocalID) || passable.Contains(p.ParentID) ? CollideAs.Passable : Physics.Collide(p)
        : Physics.Collide;

    /// <summary>Many rays at once, each the nearest solid surface along it in the agent's region frame, met from outside;
    /// prims whose local ids are in <paramref name="passable"/> (or whose root's are) don't count (the vehicle one sits
    /// on), nor does the own avatar. Null when it can't be asked (not in a region).</summary>
    public Task<RayBatch?> CollideManyAsync(IReadOnlyList<(Vector3 From, Vector3 Dir, float Max)> rays, IReadOnlySet<uint>? passable = null,
        CancellationToken ct = default) => Task.Run(() =>
        {
            if (_s.Client is not { Network.CurrentSim: { } sim } c) return (RayBatch?)null;
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            var hits = _world.CollideMany(sim.Handle, rays, c.Self.LocalID, Solid(passable));
            Took(rays.Count, System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
            return new RayBatch(hits, sim.Handle);
        }, ct);

    /// <summary>The last batch of rays: how many and how long it took (ms), and the slowest lately.</summary>
    public (int Rays, double Ms, double SlowestMs) LastBatch => (_lastRays, _lastMs, _slowestMs);
    volatile int _lastRays;
    double _lastMs, _slowestMs;
    long _slowestAt;

    void Took(int rays, double ms)
    {
        (_lastRays, _lastMs) = (rays, ms);
        long now = Environment.TickCount64;
        if (ms >= _slowestMs || now - _slowestAt > 60_000) (_slowestMs, _slowestAt) = (ms, now);
        if (ms > 100) _log($"collision: a slow batch, {rays} rays in {ms:0} ms");
    }

    /// <summary>One ray (<see cref="CollideManyAsync"/>); Asked false when it couldn't be asked.</summary>
    public async Task<(CollideHit? Hit, bool Asked)> CollideAsync(Vector3 from, Vector3 dir, float max, CancellationToken ct = default) =>
        await CollideManyAsync([(from, dir, max)], null, ct) is { } b ? (b.Hits[0], true) : (null, false);

    /// <summary>The solid triangles in a box (the agent's region frame), for planning walks; prims in
    /// <paramref name="passable"/> left out. Null when it can't be asked.</summary>
    public Task<Solids?> SolidsAsync(Vector3 min, Vector3 max, IReadOnlySet<uint>? passable = null, CancellationToken ct = default) =>
        Task.Run(() =>
        {
            if (_s.Client is not { Network.CurrentSim: { } sim }) return (Solids?)null;
            var tris = new List<Vector3>();
            var ids = new List<uint>();
            var holders = new List<(int From, ulong Region)>();
            _world.SolidTriangles(sim.Handle, min, max, Solid(passable), tris, ids, holders);
            return new Solids(tris, ids, sim.Handle, holders);
        }, ct);

    /// <summary>As <see cref="SolidsAsync"/>, on the caller's thread and into the caller's lists (cleared first), for one
    /// that asks every second and keeps its lists (Sojourn Access's road model). False when it can't be asked.</summary>
    public bool SolidsInto(Vector3 min, Vector3 max, IReadOnlySet<uint>? passable, List<Vector3> into, List<uint> ids, List<(int From, ulong Region)> holders)
    {
        into.Clear();
        ids.Clear();
        holders.Clear();
        if (_s.Client is not { Network.CurrentSim: { } sim }) return false;
        _world.SolidTriangles(sim.Handle, min, max, Solid(passable), into, ids, holders);
        return true;
    }

    public (int Regions, int Prims, int Placed, int Shapes, int Ready, int Waiting, int Fetching, int Failed, long Bytes) Status() => _world.Status();

    /// <summary>What near a point (the agent's region frame) doesn't count yet or ever: sculpts and meshes whose shapes
    /// are still downloading or were given up on (CollisionWorld.Missing), with the region each is in. Empty when not in a region.</summary>
    public List<(float D, Primitive Prim, ShapeKind Kind, bool Failed, ulong Region)> Missing(Vector3 at, float reach) =>
        _s.Client is { Network.CurrentSim: { } sim } ? _world.Missing(sim.Handle, at, reach) : new();

    /// <summary>Every part whose box comes within <paramref name="reach"/> of a point (the agent's region frame) as the
    /// model holds it, and how many of her region's parts it can't place (CollisionWorld.Near). Empty when not in a
    /// region. Any thread but the window's: a mesh's triangles are each measured.</summary>
    public (List<PartNear> Parts, int Unplaced, int UnplacedObjects) Near(Vector3 at, float reach) =>
        _s.Client is { Network.CurrentSim: { } sim } ? _world.Near(sim.Handle, at, reach, Physics.Collide) : (new(), 0, 0);

    async Task Loop()
    {
        long nextAround = 0, nextReport = Environment.TickCount64 + 60_000;
        string? reported = null;
        while (!_stop)
        {
            try
            {
                await _world.Work.Delay(500);
                if (_s.Client is not { Network: { Connected: true, CurrentSim: { } sim } } c) continue;
                var me = c.Self.SimPosition;
                var at = new Vector3(me.X, me.Y, me.Z);
                Physics.Around(sim.Handle, at);
                long now = Environment.TickCount64;
                if (now < nextAround) continue;
                nextAround = now + 1000;
                if (Riding is { } v) _world.Around(sim.Handle, at + v * 2f, Math.Min(Reach, 64f));
                else _world.Around(sim.Handle, at, Reach);
                if (now >= nextReport)
                {
                    // what it holds, for a tester's log (a long ride's memory): every five minutes if it changed
                    nextReport = now + 300_000;
                    var st = _world.Status();
                    var line = $"collision: {st.Regions} regions, {st.Prims} prims, {st.Shapes} shapes ({st.Bytes >> 20} MB: {_world.ShapeBreakdown()}), {Physics.Known} physics types known";
                    if (line != reported) _log(reported = line);
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                _log($"collision: {e.GetType().Name}: {e.Message}");
                await _world.Work.Delay(2000);
            }
        }
    }

    public void Dispose()
    {
        _stop = true;
        _world.Dispose();
    }
}
