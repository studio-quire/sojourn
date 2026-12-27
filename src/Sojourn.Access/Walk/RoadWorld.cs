using LibreMetaverse;
using Sojourn.Core.Agents;
using Sojourn.Session.Collision;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

namespace Sojourn.Access.Walk;

/// <summary>A region over the road model's raster: its place in the frame of the region she's in, its size, its water and
/// its ground (the region's own frame; null where not known).</summary>
internal sealed record RoadRegion(ulong Handle, Vector2 Off, Vector2 Size, float Water, Func<float, float, float?> Ground);

/// <summary>A region's parcels as far as they're known: each 4 m cell's parcel (local id; 0 not known), Per cells a side,
/// Version counting the answers (what's made of them is kept till it changes), and the parcels she may not enter.</summary>
internal sealed record RoadLand(int Per, int[] Cells, int Version, IReadOnlySet<int> Shut);

/// <summary>A parcel's facts the road model reads: its name, whose it is as a word (RoadLog.OwnerClass; null while its
/// owner's name is on its way) and its flags.</summary>
internal sealed record RoadParcel(string Name, string? Whose, ParcelFlags Flags);

/// <summary>A part's facts the road model reads: its name and its object's root's (null while not in; the root's is its own
/// for a root), its top texture (RoadLog.Texture's words), and where its middle and its root's are (its region's frame).</summary>
internal sealed record RoadPart(string? Name, string? RootName, bool IsRoot, string? Texture, Vector2 Middle, Vector2 RootMiddle);

/// <summary>
/// What a build of the road model reads of the world (RoadModel.Build): the session's (SessionRoadWorld), or a scene
/// rebuilt from a log's road lines offline (RoadReplay), so a build can be run again on what her drive met. Asks for what
/// isn't known yet go through it too, and the replay's do nothing. Claude Opus 5.5.
/// </summary>
internal interface IRoadWorld
{
    /// <summary>How far down from a point a ray first meets a solid, within max (the car's own parts left out), or null.</summary>
    float? Down(ulong region, Vector3 from, float max, IReadOnlySet<uint>? car);
    /// <summary>The regions in view, hers first.</summary>
    IEnumerable<RoadRegion> Regions();
    /// <summary>The solid triangles in a box of her region's frame (the car's left out), each triangle's part, and from
    /// which triangle on they're each region's (holders). False when nothing can be said.</summary>
    bool Solids(Vector3 lo, Vector3 hi, IReadOnlySet<uint>? car, List<Vector3> tris, List<uint> ids, List<(int From, ulong Region)> holders);
    RoadLand? Land(ulong region);
    RoadParcel? Parcel(ulong region, int id);
    RoadPart? Part(ulong region, uint local);
    /// <summary>Asks about the land not known yet nearest a point of a region (its frame), within reach; true if asked.</summary>
    bool AskLand(ulong region, Vector2 at, Vector2 ahead, float reach, ulong mine, long now);
    /// <summary>Asks for the names of these parts (and their objects'), a few a build, while the session's asks have room.</summary>
    void AskNames(IEnumerable<(ulong Region, uint Local)> parts, long now);
}

/// <summary>The road model's world in the session: the collision model, the regions and their objects, the road log's
/// parcels.</summary>
internal sealed class SessionRoadWorld(AgentSession s, LocalCollision rays, RoadLog log) : IRoadWorld
{
    const int NameAsks = 4, SpareUnder = 8;
    readonly Dictionary<(ulong, uint), long> _askedAt = new();
    // names heard, by the part's id: a region that sends a part afresh sends it without its name, and a piece of road ahead
    // stopped being one for the seconds till it was asked for again (our test drive on a mainland road: "the road ends here")
    readonly Dictionary<UUID, string> _named = new();

    public float? Down(ulong region, Vector3 from, float max, IReadOnlySet<uint>? car)
    {
        var ray = rays.CollideManyAsync([(from, -Vector3.UnitZ, max)], car);
        return ray.Wait(2000) && ray.Result is { } got && got.Region == region && got.Hits[0] is { } hit ? hit.Distance : null;
    }

    public IEnumerable<RoadRegion> Regions()
    {
        foreach (var w in s.VisibleRegions().ToList())
        {
            var off = s.FrameOffset(w);
            yield return new RoadRegion(w.Handle, new Vector2(off.X, off.Y), new Vector2(w.SizeX == 0 ? 256 : w.SizeX, w.SizeY == 0 ? 256 : w.SizeY),
                w.Simulator?.WaterHeight ?? 20f, w.TerrainHeight);
        }
    }

    public bool Solids(Vector3 lo, Vector3 hi, IReadOnlySet<uint>? car, List<Vector3> tris, List<uint> ids, List<(int From, ulong Region)> holders) =>
        rays.SolidsInto(lo, hi, car, tris, ids, holders);

    public RoadLand? Land(ulong region) => log.TryLand(region, out var l) ? new RoadLand(l.Per, l.Cells, l.Version, l.Shut) : null;

    public RoadParcel? Parcel(ulong region, int id)
    {
        if (s.Client is not { } c || !log.TryLand(region, out var l) || !l.Parcels.TryGetValue(id, out var pp)) return null;
        var p = pp.P;
        return new RoadParcel(p.Name ?? "", log.OwnerClass(c, p.OwnerID, p.GroupID, p.IsGroupOwned, Environment.TickCount64), p.Flags);
    }

    public RoadPart? Part(ulong region, uint local)
    {
        if (s.World.Region(s.GridKey, region) is not { } w || !w.Prims.TryGetValue(local, out var p)) return null;
        var root = s.Objects.RootOf(w, p);
        string? own = NameOf(p), its = NameOf(root);
        w.TryRegionPosition(p, out var at);
        w.TryRegionPosition(root, out var rootAt);
        return new RoadPart(own, its, root.LocalID == p.LocalID, RoadLog.Texture(p, w.RegionRotation(p)), new Vector2(at.X, at.Y), new Vector2(rootAt.X, rootAt.Y));
    }

    public bool AskLand(ulong region, Vector2 at, Vector2 ahead, float reach, ulong mine, long now) =>
        s.Client is { } c && c.Network.Simulators.ToArray().FirstOrDefault(x => x.Handle == region && x.Connected) is { } sim
        && log.AskLand(c, sim, at, ahead, reach, mine, now);

    /// <summary>FetchAsync skips what was asked within 5 s; each part here once in 6 s at most.</summary>
    public void AskNames(IEnumerable<(ulong Region, uint Local)> parts, long now)
    {
        int asked = 0;
        foreach (var (region, local) in parts)
        {
            if (asked >= NameAsks || !s.Objects.Spare(SpareUnder)) break;
            if (s.World.Region(s.GridKey, region) is not { } w || !w.Prims.TryGetValue(local, out var p)) continue;
            if (_askedAt.TryGetValue((region, local), out var at) && now - at < 6000) continue;
            _askedAt[(region, local)] = now;
            var root = s.Objects.RootOf(w, p);
            var both = new List<Primitive>();
            if (!Named(p)) both.Add(p);
            if (root.LocalID != p.LocalID && !Named(root)) both.Add(root);
            if (both.Count == 0) continue;
            asked += both.Count;
            var sim = w.Simulator;
            _ = Task.Run(async () =>
            {
                try { await s.Objects.FetchAsync(w, both, TimeSpan.Zero, CancellationToken.None, sim: sim); } catch (Exception) { }
            });
        }
        if (_askedAt.Count > 4000) _askedAt.Clear();
    }

    string? NameOf(Primitive p)
    {
        if (!Named(p)) return _named.GetValueOrDefault(p.ID);
        if (_named.Count > 20_000) _named.Clear();
        return _named[p.ID] = p.Properties!.Name ?? "";
    }

    static bool Named(Primitive p) => p.Properties is { } props && props.ObjectID == p.ID;
}
