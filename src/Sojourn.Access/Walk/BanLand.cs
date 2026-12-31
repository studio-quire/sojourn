using System.Globalization;
using System.Runtime.CompilerServices;
using LibreMetaverse;
using Sojourn.Core.Agents;
using Sojourn.Render.World;
using Vector2 = System.Numerics.Vector2;

namespace Sojourn.Access.Walk;

/// <summary>
/// Land she may not enter, as the session has learned it (docs/access-app.md > Walk mode > Ban lines): every parcel any
/// region has described (its ParcelProperties, whatever asked for it: the road log's asks, ours, the region's own news
/// of the parcel she's on), with its cells, kept for the session per region, so land over a border that a region told
/// of before is known as she comes at it from the next region. Who may enter, as it bears on her:
/// - the region's own word (ParcelProperties with a collision sequence id, from which the viewer draws ban lines:
///   llparcel.h), sent as she comes within some 4 to 15 m of it in the region she's in (the tester's logs: 288 lines,
///   median 7.6 m, never from a neighbour): banned, not on its allowed list, not in its group. Certain.
/// - else its flags (the same parcel, described for any ask, a neighbour's too: neighbours answered for 1246 of 1768 of
///   the road log's regions in her logs): public access off (UseAccessList) and she isn't its owner, nor in its group where
///   it lets its group in (UseAccessGroup), which her groups tell. Flags can't say whether she's on its allowed list, which
///   lets people in beside its group (a group's land closed to the public has both flags: Neon's audit), so
///   it's said so, warned of and stopped before when the app drives, but not refused or planned round. In her logs every
///   parcel the region said shut had these flags (268 not in its group with both, 20 not on its list with the list's alone).
/// - a ban list alone says nothing about her (only the owner sees it): open, till the region says.
/// - land she's stood in for 3 s, under its reach, is open to her whatever its flags or the region said before (she's on
///   its list, or it's been opened); the region's word again closes it. The region's word on a list or a group is let go
///   of where a description since has public access back on; a ban stays till she's stood in it.
/// How high it reaches (the SL wiki's Banlist: over the terrain where she'd be): 50 m for a list's or a group's, 5000 m
/// for a ban, or for anyone's where the region blocks flying over parcels (REGION_FLAGS_BLOCK_FLYOVER, as the viewer
/// draws its ban lines: ParcelLines).
/// Land not yet described is asked about ahead of her (Ask): a ParcelPropertiesRequest to the region it's in, hers or a
/// neighbour's, at most one out a region at a time, by the viewer's sequence id for a hover tip as the road log asks.
/// Thread-safe: the regions' news come on network threads, the lookups from the window's and the planner's.
/// Claude Opus 5.5, after the blind tester rode a horse over a border into a group's land and was put off it.
/// </summary>
public sealed class BanLand
{
    /// <summary>Who may enter, as it bears on her: open to her; only its group; only those on its list; she's banned.</summary>
    public enum Who { Open, Group, List, Banned }

    /// <summary>Land closed to her: which region and parcel, what it's called, who may enter and whether that's the
    /// region's own word (else its flags), whether it sells passes, and the height over the ground it reaches.</summary>
    public sealed record Closed(ulong Region, string RegionName, int Id, string Name, Who Kind, bool RegionSaid, bool Passes, float Reach)
    {
        /// <summary>Its name, or "land" where it has none.</summary>
        public string Called => Name.Length > 0 ? Name : "land with no name";

        /// <summary>Certain enough for a //go to be refused, walks to go round it and the app's walk to stop before it: the
        /// region said. By its flags alone she may be on its allowed list (a group's land lets that list in too).</summary>
        public bool Sure => RegionSaid;

        /// <summary>Who may enter, in her words: "only its group may enter", "you're banned from it".</summary>
        public string WhoMay => (Kind switch
        {
            Who.Banned => "you're banned from it",
            Who.Group => RegionSaid ? "only its group may enter" : "only its group and those on its list may enter, and I can't tell whether you're on it",
            _ => RegionSaid ? "only those on its list may enter" : "only those on its list may enter, and I can't tell whether you're on it",
        }) + (Passes && Kind != Who.Banned ? !RegionSaid ? "; it sells passes" : ", or anyone with a pass" : "");

        /// <summary>For the log: the parcel, why, and on whose word.</summary>
        public string Log => string.Create(CultureInfo.InvariantCulture,
            $"{(Name.Length > 0 ? Name : "unnamed")} ({Id}) in {RegionName}: {Kind switch { Who.Banned => "banned", Who.Group => "not in its group", _ => "not on its list" }}"
            + $" ({(RegionSaid ? "the region's word" : "by its flags")}{(Passes ? ", passes sold" : "")}), up to {Reach:0} m over the ground");
    }

    const int AskSeq = -50000;   // llparcel.h HOVERED_PARCEL_SEQ_ID (a reply echoes it)
    const long AskWait = 5000, AskAgain = 60_000, AskSilent = 30_000, InFor = 3000, StaleAfter = 5 * 60_000;
    const float ListReach = 50f, BanReach = 5000f;
    const ulong BlockFlyover = 1UL << 27;   // REGION_FLAGS_BLOCK_FLYOVER (LibreMetaverse names it AbuseEmailToEstateOwner)

    sealed class Known
    {
        public int Id;
        public string Name = "";
        public ParcelFlags Flags;
        public UUID Group, Owner;
        public bool GroupOwned;
        public int Said;              // the region's collision sequence id for her, 0 none
        public long SaidAt;
        public bool Entered;          // she's stood in it under its reach: open to her
        public bool LetThrough;       // she drove on into it, by its list (WalkMode.BanLines.cs)
        public long InSince;          // in it since, under its reach (0: not)
        public long DescribedAt;      // when a region last described it (0: since its overlay changed)
    }

    sealed class Land
    {
        public ulong Handle;
        public string Name = "";
        public int Per = 64;
        public int[] Cells = new int[64 * 64];   // each 4 m cell's parcel, 0 not known
        public readonly Dictionary<int, Known> Parcels = new();
        public ulong RegionFlags;
        public int AskCell = -1, Silences;
        public long AskedAt;
        public readonly Dictionary<int, long> Asked = new();
        public long AnsweredAt, SilentSaidAt;
        public int Overlay;           // a hash of the region's parcel overlay as it stood (0: not yet)
        public int OverlayNew;        // ... one seen since, and since when, taken once it's stood 3 s (an overlay comes in pieces)
        public long OverlayNewAt;
    }

    readonly AgentSession _s;
    readonly Action<string> _note;
    readonly object _lock = new();
    readonly Dictionary<ulong, Land> _land = new();
    readonly ConditionalWeakTable<GridClient, object> _hooked = new();
    int _version;

    /// <param name="note">A line for the session log.</param>
    public BanLand(AgentSession s, Action<string> note)
    {
        _s = s;
        _note = note;
        lock (AgentSession.ClientHooks) AgentSession.ClientHooks.Add(Hook);
        if (_s.Client is { } c) Hook(c);
    }

    /// <summary>Changes each time anything known changes (a parcel described, the region's word, one entered).</summary>
    public int Version => Volatile.Read(ref _version);

    void Hook(GridClient c)
    {
        lock (_hooked)
        {
            if (_hooked.TryGetValue(c, out _)) return;
            _hooked.Add(c, new object());
        }
        c.Parcels.ParcelProperties += (_, e) =>
        {
            if (e.Parcel is not { } p || e.Simulator is not { } sim || p.LocalID == 0) return;
            try { Took(c, sim, p, e.SequenceID); }
            catch (Exception x) when (x is not OutOfMemoryException) { _note($"ban lines: a parcel's news not taken: {x.GetType().Name}: {x.Message}"); }
        };
    }

    void Took(GridClient c, Simulator sim, Parcel p, int seq)
    {
        string? said = null;
        lock (_lock)
        {
            var l = LandOf(sim.Handle, sim.Name, sim.SizeX);
            l.RegionFlags = (ulong)sim.Flags;
            if (!l.Parcels.TryGetValue(p.LocalID, out var k)) l.Parcels[p.LocalID] = k = new Known { Id = p.LocalID };
            k.Name = string.IsNullOrWhiteSpace(p.Name) ? "" : p.Name.Trim();
            k.DescribedAt = Environment.TickCount64;
            // (the region's word on a list or a group, where public access has come back on since: opened to all. Only from
            // the flags it was said with, as other denials, a parcel's payment or age rules, could come without the list's)
            if (k.Said is ParcelLines.CollisionNotOnList or ParcelLines.CollisionNotInGroup && (k.Flags & ParcelFlags.UseAccessList) != 0
                && (p.Flags & ParcelFlags.UseAccessList) == 0)
            {
                said = $"ban lines: {(k.Name.Length > 0 ? k.Name : "unnamed")} ({k.Id}) in {sim.Name} is open to the public now: the region's word that she may not enter let go of";
                k.Said = 0;
            }
            k.Flags = p.Flags;
            (k.Group, k.Owner, k.GroupOwned) = (p.GroupID, p.OwnerID, p.IsGroupOwned);
            if (seq is ParcelLines.CollisionBanned or ParcelLines.CollisionNotOnList or ParcelLines.CollisionNotInGroup)
            {
                // (the region's word: certain, and what she drove on into by its list is so no longer)
                if (k.Said != seq) said = $"ban lines: the region says {(k.Name.Length > 0 ? k.Name : "unnamed")} ({k.Id}) in {sim.Name} is closed to her: "
                    + (seq == ParcelLines.CollisionBanned ? "banned" : seq == ParcelLines.CollisionNotInGroup ? "not in its group" : "not on its list")
                    + (k.LetThrough ? "; no longer let through" : "") + (k.Entered ? "; she'd been in it" : "");
                (k.Said, k.SaidAt, k.LetThrough, k.Entered) = (seq, Environment.TickCount64, false, false);
            }
            if (p.Bitmap is { Length: > 0 } bm)
            {
                int cells = Math.Min(l.Cells.Length, bm.Length * 8);
                for (int i = 0; i < cells; i++)
                {
                    bool its = (bm[i >> 3] & (1 << (i & 7))) != 0;
                    if (its) l.Cells[i] = p.LocalID;
                    else if (l.Cells[i] == p.LocalID) l.Cells[i] = 0;
                }
            }
            if (seq == AskSeq) { l.AskCell = -1; l.Silences = 0; l.AnsweredAt = Environment.TickCount64; }
            _version++;
        }
        if (said != null) _note(said);
    }

    Land LandOf(ulong handle, string name, uint size)
    {
        int per = Math.Max(1, (int)((size == 0 ? 256 : size) / 4));
        if (!_land.TryGetValue(handle, out var l) || l.Per != per)
        {
            _land[handle] = l = new Land { Handle = handle, Per = per, Cells = new int[per * per] };
            _large = _land.Values.Count(x => x.Per * 4 > 256);
        }
        if (name.Length > 0) l.Name = name;
        return l;
    }

    // --- what's there ----------------------------------------------------------------------------------------------

    /// <summary>The region a point of the grid is in among those known (its handle, and the point in its frame), or null:
    /// by the grid's 256 m layout first (looked up a few hundred times a tick, so never by walking every region described
    /// in a long session), then among the larger regions known.</summary>
    (ulong Handle, Vector2 Local)? RegionOf(Vector2 global)
    {
        if (global.X < 0 || global.Y < 0) return null;
        uint hx = (uint)(Math.Floor(global.X / 256) * 256), hy = (uint)(Math.Floor(global.Y / 256) * 256);
        ulong h = Utils.UIntsToLong(hx, hy);
        lock (_lock)
        {
            if (_land.ContainsKey(h) || _large == 0) return (h, new Vector2(global.X - hx, global.Y - hy));
            foreach (var l in _land.Values)
            {
                if (l.Per * 4 <= 256) continue;
                Utils.LongToUInts(l.Handle, out var rx, out var ry);
                float x = global.X - rx, y = global.Y - ry, size = l.Per * 4;
                if (x >= 0 && y >= 0 && x < size && y < size) return (l.Handle, new Vector2(x, y));
            }
        }
        return (h, new Vector2(global.X - hx, global.Y - hy));
    }

    int _large;   // regions known larger than 256 m (OpenSim's var regions)

    /// <summary>The ground's height at a point of the grid, where its region's terrain has come.</summary>
    public float? GroundAt(Vector2 global)
    {
        if (RegionOf(global) is not var (h, p)) return null;
        var g = _s.World.Region(_s.GridKey, h)?.TerrainHeight(Math.Clamp(p.X, 0, 255.9f), Math.Clamp(p.Y, 0, 255.9f));
        return g is { } v && !float.IsNaN(v) ? v : null;
    }

    /// <summary>Whether a point of the grid has a parcel described in the last 5 minutes, and since its region's parcels
    /// last changed (else it's asked about again when it's ahead).</summary>
    public bool KnownAt(Vector2 global)
    {
        if (RegionOf(global) is not var (h, p)) return true;
        lock (_lock)
        {
            if (!_land.TryGetValue(h, out var l)) return false;
            int cx = (int)(p.X / 4), cy = (int)(p.Y / 4);
            return cx < 0 || cy < 0 || cx >= l.Per || cy >= l.Per || Fresh(l, cy * l.Per + cx, Environment.TickCount64);
        }
    }

    static bool Fresh(Land l, int cell, long now) =>
        l.Cells[cell] is var id and not 0 && l.Parcels.TryGetValue(id, out var k) && k.DescribedAt != 0 && now - k.DescribedAt < StaleAfter;

    /// <summary>Each region's parcel overlay, looked at now and then (the window's tick, once a second): where it has
    /// changed since it was last seen (a parcel divided, joined, sold), every parcel of it counts as not described, to
    /// be asked about again as it comes ahead. The region's word on one isn't let go of here (a divided parcel keeps its
    /// access): its description again does that where it's open now, or is hers (Took, ClosedOf).</summary>
    public void Watch(GridClient c, long now)
    {
        List<Simulator> sims;
        lock (c.Network.Simulators) sims = c.Network.Simulators.Where(x => x.Connected).ToList();
        foreach (var sim in sims)
        {
            if (sim.ParcelOverlay is not { Length: > 0 } ov) continue;
            int hash = 17;
            bool any = false;
            foreach (var b in ov) { hash = hash * 31 + b; any |= b != 0; }
            if (!any) continue;
            string? changed = null;
            lock (_lock)
            {
                if (!_land.TryGetValue(sim.Handle, out var l)) continue;
                if (hash != l.OverlayNew) (l.OverlayNew, l.OverlayNewAt) = (hash, now);
                if (hash == l.Overlay || now - l.OverlayNewAt < 3000) continue;
                if (l.Overlay != 0 && l.Parcels.Count > 0)
                {
                    foreach (var k in l.Parcels.Values) k.DescribedAt = 0;
                    l.Asked.Clear();
                    changed = $"ban lines: {sim.Name}'s parcels changed (its overlay): asked about again as they come ahead";
                }
                l.Overlay = hash;
            }
            if (changed != null) _note(changed);
        }
    }

    /// <summary>The land closed to her at a point of the grid at a height (null: open, or not known), its reach counted
    /// over the ground there where the region's terrain is known (else as if on it). <paramref name="except"/>: parcels
    /// to take as open (those she's in now).</summary>
    public Closed? At(Vector2 global, float z, IReadOnlySet<(ulong, int)>? except = null)
    {
        if (RegionOf(global) is not var (h, p)) return null;
        return AtLocal(h, p, z, except);
    }

    /// <summary>As <see cref="At"/>, for a point in a region's own frame.</summary>
    public Closed? AtLocal(ulong region, Vector2 p, float z, IReadOnlySet<(ulong, int)>? except = null)
    {
        Closed? closed;
        lock (_lock)
        {
            if (!_land.TryGetValue(region, out var l)) return null;
            int cx = (int)MathF.Floor(p.X / 4), cy = (int)MathF.Floor(p.Y / 4);
            if (cx < 0 || cy < 0 || cx >= l.Per || cy >= l.Per) return null;
            int id = l.Cells[cy * l.Per + cx];
            if (id == 0 || !l.Parcels.TryGetValue(id, out var k) || except?.Contains((region, id)) == true) return null;
            closed = ClosedOf(l, k);
        }
        if (closed == null) return null;
        // (how high it reaches, over the ground there)
        float? ground = _s.World.Region(_s.GridKey, region)?.TerrainHeight(Math.Clamp(p.X, 0, 255.9f), Math.Clamp(p.Y, 0, 255.9f));
        if (ground is { } g && !float.IsNaN(g) && z > g + closed.Reach + 1) return null;
        return closed;
    }

    Closed? ClosedOf(Land l, Known k)
    {
        bool blockFly = (l.RegionFlags & BlockFlyover) != 0;
        // (hers, bought since the region said: open)
        var me = _s.Client?.Self.AgentID ?? UUID.Zero;
        if (k.Owner == me && me != UUID.Zero) return null;
        if (k.Said != 0)
        {
            var kind = k.Said == ParcelLines.CollisionBanned ? Who.Banned : k.Said == ParcelLines.CollisionNotInGroup ? Who.Group : Who.List;
            // (not in its group, and in it now: joined since)
            if (kind == Who.Group && k.Group != UUID.Zero && _s.State.Groups.ContainsKey(k.Group)) return null;
            return new Closed(l.Handle, l.Name, k.Id, k.Name, kind, true, (k.Flags & ParcelFlags.UsePassList) != 0,
                kind == Who.Banned || blockFly ? BanReach : ListReach);
        }
        if (k.Entered || k.LetThrough || (k.Flags & ParcelFlags.UseAccessList) == 0) return null;
        bool inGroup = k.Group != UUID.Zero && _s.State.Groups.ContainsKey(k.Group);
        if (inGroup && ((k.Flags & ParcelFlags.UseAccessGroup) != 0 || k.GroupOwned)) return null;
        var who = (k.Flags & ParcelFlags.UseAccessGroup) != 0 ? Who.Group : Who.List;
        return new Closed(l.Handle, l.Name, k.Id, k.Name, who, false, (k.Flags & ParcelFlags.UsePassList) != 0, blockFly ? BanReach : ListReach);
    }

    /// <summary>The parcels she's in now (by her place in the grid and height), each closed to her taken as open once
    /// she's been in it 3 s under its reach (logged): by its flags, she's on its list; by the region's word (the ground
    /// there known), it's been opened to her since. The window's tick, a few times a second.</summary>
    public HashSet<(ulong, int)> Inside(Vector2 global, float z, long now)
    {
        var inside = new HashSet<(ulong, int)>();
        if (RegionOf(global) is not var (h, p)) return inside;
        float? ground = _s.World.Region(_s.GridKey, h)?.TerrainHeight(Math.Clamp(p.X, 0, 255.9f), Math.Clamp(p.Y, 0, 255.9f));
        string? opened = null;
        lock (_lock)
        {
            if (!_land.TryGetValue(h, out var l)) return inside;
            int cx = (int)MathF.Floor(p.X / 4), cy = (int)MathF.Floor(p.Y / 4);
            if (cx < 0 || cy < 0 || cx >= l.Per || cy >= l.Per) return inside;
            int id = l.Cells[cy * l.Per + cx];
            foreach (var k in l.Parcels.Values) if (k.Id != id) k.InSince = 0;
            if (id == 0 || !l.Parcels.TryGetValue(id, out var here)) return inside;
            inside.Add((h, id));
            var closed = ClosedOf(l, here);
            // (the region's word let go of only where the ground's known: over ground not come yet she may be above its reach)
            bool under = ground is { } g && !float.IsNaN(g) ? z <= g + (closed?.Reach ?? ListReach) : closed is { RegionSaid: false };
            if (closed != null && under)
            {
                if (here.InSince == 0) here.InSince = now;
                else if (now - here.InSince >= InFor)
                {
                    (here.Entered, here.Said) = (true, 0);
                    _version++;
                    opened = string.Create(CultureInfo.InvariantCulture,
                        $"ban lines: she's been in {closed.Log} for {InFor / 1000} s, at {p.X:0.0},{p.Y:0.0},{z:0.0}: open to her");
                }
            }
            else here.InSince = 0;
        }
        if (opened != null) _note(opened);
        return inside;
    }

    /// <summary>Land only its list may enter, by its flags, that she drove on into: open to her for the session, unless
    /// the region says otherwise.</summary>
    public void LetThrough(ulong region, int id)
    {
        lock (_lock)
            if (_land.TryGetValue(region, out var l) && l.Parcels.TryGetValue(id, out var k)) { k.LetThrough = true; _version++; }
    }

    /// <summary>For the walk planner (PathPlanner.BanLines): the land closed to her for certain (Closed.Sure) in a region,
    /// as a test of a point of its frame at a floor's height, taken once for a plan; null where none is known there.</summary>
    public Func<Vector2, float, bool>? SureIn(ulong region, IReadOnlySet<(ulong, int)>? except = null)
    {
        int per;
        int[] cells;
        var shut = new Dictionary<int, float>();
        lock (_lock)
        {
            if (!_land.TryGetValue(region, out var l)) return null;
            foreach (var k in l.Parcels.Values)
                if (except?.Contains((region, k.Id)) != true && ClosedOf(l, k) is { Sure: true } c) shut[k.Id] = c.Reach;
            if (shut.Count == 0) return null;
            (per, cells) = (l.Per, (int[])l.Cells.Clone());
        }
        var world = _s.World.Region(_s.GridKey, region);
        return (p, z) =>
        {
            int cx = (int)MathF.Floor(p.X / 4), cy = (int)MathF.Floor(p.Y / 4);
            if (cx < 0 || cy < 0 || cx >= per || cy >= per || !shut.TryGetValue(cells[cy * per + cx], out var reach)) return false;
            float? g = world?.TerrainHeight(Math.Clamp(p.X, 0, 255.9f), Math.Clamp(p.Y, 0, 255.9f));
            return g is not { } gg || float.IsNaN(gg) || z <= gg + reach + 1;
        };
    }

    // --- asking --------------------------------------------------------------------------------------------------------

    /// <summary>Asks the region a point of the grid is in about the parcel there, where it's not known yet, that region
    /// has a circuit and no ask out, and that cell wasn't asked about in the last minute. A region that let one go
    /// unanswered for 5 s is asked once in 30 s at most (written once a region). True if one was sent.</summary>
    public bool Ask(GridClient c, Vector2 global, long now)
    {
        if (RegionOf(global) is not var (h, p)) return false;
        Simulator? sim;
        lock (c.Network.Simulators) sim = c.Network.Simulators.FirstOrDefault(s => s.Handle == h && s.Connected);
        if (sim == null) return false;
        string? silent = null;
        int cell, per;
        lock (_lock)
        {
            var l = LandOf(h, sim.Name, sim.SizeX);
            per = l.Per;
            int cx = (int)MathF.Floor(p.X / 4), cy = (int)MathF.Floor(p.Y / 4);
            if (cx < 0 || cy < 0 || cx >= l.Per || cy >= l.Per) return false;
            cell = cy * l.Per + cx;
            if (Fresh(l, cell, now)) return false;
            if (l.AskCell >= 0)
            {
                if (now - l.AskedAt <= AskWait) return false;
                l.AskCell = -1;
                l.Silences++;
                if (now - l.SilentSaidAt > 10 * 60_000)
                {
                    l.SilentSaidAt = now;
                    silent = $"ban lines: {sim.Name} ({(sim == c.Network.CurrentSim ? "the region she's in" : "a neighbour")}) didn't answer an ask about its land in {AskWait / 1000} s ({l.Silences} so far)";
                }
            }
            if (l.Silences > 0 && now - l.AskedAt < AskSilent) return false;
            if (l.Asked.TryGetValue(cell, out var was) && now - was < AskAgain) return false;
            (l.AskCell, l.AskedAt) = (cell, now);
            l.Asked[cell] = now;
        }
        if (silent != null) _note(silent);
        float px = cell % per * 4 + 2, py = cell / per * 4 + 2;
        try { c.Parcels.RequestParcelProperties(sim, py + 1, px + 1, py - 1, px - 1, AskSeq, false); }
        catch (Exception) { return false; }
        return true;
    }

    /// <summary>For the agent API and the log: the regions known, their parcels described, and those closed to her.</summary>
    public (int Regions, int Parcels, List<Closed> Shut) Summary()
    {
        lock (_lock)
        {
            var shut = new List<Closed>();
            int parcels = 0;
            foreach (var l in _land.Values)
                foreach (var k in l.Parcels.Values)
                {
                    parcels++;
                    if (ClosedOf(l, k) is { } c) shut.Add(c);
                }
            return (_land.Count, parcels, shut);
        }
    }
}
