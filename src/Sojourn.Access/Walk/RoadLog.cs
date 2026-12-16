using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using LibreMetaverse;
using Microsoft.Extensions.Logging;
using Sojourn.Core.Agents;
using Sojourn.Core.World;
using Sojourn.Render.World;
using Sojourn.Session.Collision;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

namespace Sojourn.Access.Walk;

/// <summary>
/// The road under and around a vehicle, in the session log a tester sends (`road:` lines; docs/access-app.md > Walk mode >
/// The road in the log): for driving along roads (docs/access-gaps.md 26), where nobody here can drive Second Life's
/// mainland, so what the app gets there has to come from her drives. Seated on anything moving that doesn't run on rails
/// (her own car, or riding in someone's), from 4 s of moving until 5 s still: where the seat is and what's under it, the
/// cross-section of what's beneath the way, the parts at the road's level beside it with their names and whose they are,
/// the parcels within reach (asked of the regions around, once a parcel) and each region's parcel overlay. On a thread of
/// its own below normal priority, never the window's: rays in a batch a second at most, names asked only while the
/// session's asks have room (ObjectViews.Spare), cells compressed. Whose a thing is goes in as a word (the Lindens', hers,
/// a group's, a resident's), never a name or key, as Send a log replaces people's names and keys, and a name's first word
/// standing alone ("Linden's" would go wherever someone in the log shows as "Linden ..."; nobody is called "Lindens").
/// Claude Opus 5.5, 2026-12-13.
/// </summary>
public sealed class RoadLog
{
    // how much, how often (an hour's drive should come to 600-750 KB)
    const int Cap = 6000, PrimCap = 2500;
    const long PassEvery = 250, LookEvery = 1000, AtEvery = 3000, ScanEvery = 2000, AcrossApart = 2000;
    const long StartAfter = 4000, StillFor = 5000, RailsFor = 5000, AgainAfter = 60_000, UnseatedFor = 3000;
    const float Moving = 1f, AcrossEvery = 25f;
    const int AcrossHalf = 12;                       // rays 1 m apart, 12 m each side of the seat
    const float AcrossUp = 2f, AcrossDown = 3f;      // from 2 m over the floor to 3 m under it
    const float UnderMax = 6f;
    const float PrimReach = 25f, Level = 1.5f, PrimSize = 2f;
    const int NewPrimsPerScan = 12, AskPerScan = 6, SpareUnder = 8, HitsPerLook = 10, Waiting = 80;
    const long NameWait = 8000, OwnerWait = 4000;
    const float ParcelReach = 30f;
    const long AskWait = 5000, AskAgain = 60_000, AskSilent = 30_000;
    const int AsksPerScan = 2;
    // the viewer's sequence id for a parcel asked about from afar (llparcel.h HOVERED_PARCEL_SEQ_ID: the hover tip asks
    // the region the land is in, a neighbour's too); a reply echoes it
    const int AskSeq = -50000;
    // the region's parcels she'd collide with (llparcel.h's collision sequence ids: ParcelLines)
    internal static string? Refused(int seq) => seq switch
    {
        ParcelLines.CollisionBanned => "banned", ParcelLines.CollisionNotOnList => "not on its allowed list",
        ParcelLines.CollisionNotInGroup => "not in its group", _ => null,
    };
    static readonly UUID GovernorLinden = new("3d6181b0-6a4b-97ef-18d8-722652995cf1");

    readonly AgentSession _s;
    readonly WalkMode _walk;
    readonly LocalCollision _rays;
    int _lines, _prims, _errors, _modelErrors;
    bool _capped;

    /// <summary>The road model (RoadModel.cs), made on this log's thread from what it knows of the land.</summary>
    public RoadModel Model { get; }

    public RoadLog(AgentSession session, WalkMode walk, LocalCollision rays)
    {
        _s = session;
        _walk = walk;
        _rays = rays;
        Model = new RoadModel(session, walk, rays, this);
        lock (AgentSession.ClientHooks) AgentSession.ClientHooks.Add(Hook);
        if (_s.Client is { } c) Hook(c);
        new Thread(Loop) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "road log" }.Start();
    }

    // --- parcels as the regions send them (network threads: queued, read on the road log's thread) -----------------

    readonly ConditionalWeakTable<GridClient, object> _hooked = new();
    readonly ConcurrentQueue<(ulong Handle, string Region, uint Size, Parcel P, int Seq, long At)> _parcelNews = new();

    void Hook(GridClient c)
    {
        lock (_hooked)
        {
            if (_hooked.TryGetValue(c, out _)) return;
            _hooked.Add(c, new object());
        }
        c.Parcels.ParcelProperties += (_, e) =>
        {
            if (e.Parcel is { } p && e.Simulator is { } sim && _parcelNews.Count < 500)
                _parcelNews.Enqueue((sim.Handle, sim.Name, sim.SizeX, p, e.SequenceID, Environment.TickCount64));
        };
    }

    // --- the loop ----------------------------------------------------------------------------------------------------

    void Loop()
    {
        while (true)
        {
            Thread.Sleep((int)PassEvery);
            try { Pass(); }
            catch (Exception x)
            {
                if (_errors++ < 3) Write($"(a pass failed: {x.GetType().Name}: {x.Message})");
            }
            try { Model.Tick(Environment.TickCount64); }
            catch (Exception x) when (x is not OutOfMemoryException)
            {
                if (_modelErrors++ < 3) Write($"(the road model's pass failed: {x.GetType().Name}: {x.Message})");
            }
        }
    }

    // whether it's logging, since when the seat has moved, when it last moved, when it was last on rails
    bool _active;
    readonly HashSet<string> _trains = new();
    long _movingSince, _movedAt, _railsAt = long.MinValue / 2, _endedAt = long.MinValue / 2, _unseatedSince;
    uint _seatRoot;
    ulong _seatRegion;
    long _lookAt, _atAt, _scanAt, _acrossAt;
    (double X, double Y)? _acrossFrom;
    // what the last look found under the seat
    float _floor = float.NaN, _seatOver = 1f;
    bool _onSurface;
    string _under = "";

    void Pass()
    {
        long now = Environment.TickCount64;
        Drain(now);
        var seen = _walk.Seated;
        var c = _s.Client;
        if (c?.Network.CurrentSim is not { } sim || seen is null)
        {
            // (a seated crossing can read as standing for a moment till the new region sends the seat)
            if (_unseatedSince == 0) _unseatedSince = now;
            else if (now - _unseatedSince > UnseatedFor) { Stop(now, "off the seat"); _movingSince = 0; }
            return;
        }
        _unseatedSince = 0;
        if (now - seen.At > 1500) return;   // the window's thread held: nothing new from it meanwhile
        var b = seen.Body;
        // a seat seen on rails or showing a throttle (a train) is left alone for the session: its track is found a few
        // seconds after it sets off, and can drop out for a moment on the way
        if (seen.Rails) { _railsAt = now; if (b.SeatName is { } train) _trains.Add(train); }
        if (b.SeatName is { } name && _trains.Contains(name)) { Stop(now, "on rails"); return; }
        if (Speed(b) > Moving)
        {
            if (_movingSince == 0 || now - _movedAt > StillFor) _movingSince = now;
            _movedAt = now;
        }
        if (now - _railsAt < RailsFor) { Stop(now, "on rails"); return; }
        if (now - _movedAt > StillFor || _movingSince == 0) { Stop(now, "stopped"); return; }
        if (!_active && now - _movingSince < StartAfter) return;
        if (_lines >= Cap) { if (!_capped) { _capped = true; Write($"no more road lines this session ({Cap} written)"); } return; }
        uint root = b.Linkset is { Count: > 0 } set ? RootOf(set) : 0;
        if (!_active)
        {
            _active = true;
            // the seat on a line of its own: Send a log leaves out a line repeating someone's words, and a vehicle's
            // name often is (her scooter's took every line naming it on 2026-11-08)
            if (root != _seatRoot || b.Region != _seatRegion || now - _endedAt > AgainAfter)
                Write($"on {b.SeatName ?? "a seat whose name hasn't come"}, {(seen.Driving ? "driving" : "riding")}");
            else Write("on again");
            _acrossFrom = null;
            _lookAt = _scanAt = 0;
        }
        (_seatRoot, _seatRegion) = (root, b.Region);
        if (now - _lookAt >= LookEvery) { _lookAt = now; Look(c, sim, seen, now); }
        if (_onSurface && now - _scanAt >= ScanEvery) { _scanAt = now; Scan(c, sim, b, now); }
        WriteWaiting(c, now);
    }

    /// <summary>Whether the seat runs on rails or shows a throttle (a train), now or as seen this session (the road model
    /// leaves those alone as the log does).</summary>
    internal bool OnRails(WalkMode.SeatSeen seen, long now) =>
        seen.Rails || seen.Body.SeatName is { } name && _trains.Contains(name) || now - _railsAt < RailsFor;

    static uint RootOf(IReadOnlySet<uint> linkset) { foreach (var id in linkset) return id; return 0; }

    void Stop(long now, string why)
    {
        if (!_active) return;
        _active = false;
        _endedAt = now;
        _movingSince = 0;
        Write($"off: {why}");
    }

    static float Speed(WalkMode.Body b) => new Vector2(b.Vel.X, b.Vel.Y).Length();

    static float YawOf(WalkMode.Body b) => Speed(b) > 0.5f ? MathF.Atan2(b.Vel.Y, b.Vel.X) : b.Yaw;

    static double Compass(float yaw) => Bearings.Norm(90 - yaw * 180 / Math.PI);

    void Write(string line)
    {
        _lines++;
        _s.Log.LogInformation("road: {Line}", line);
    }

    static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

    // --- each second: what's under the seat, and the cross-section every 25 m ------------------------------------------

    void Look(GridClient c, Simulator sim, WalkMode.SeatSeen seen, long now)
    {
        var b = seen.Body;
        float yaw = YawOf(b);
        var left = new Vector3(-MathF.Sin(yaw), MathF.Cos(yaw), 0);
        var g = Global(b.Region, b.Pos);
        // (the first look's too, its rays placed by a guess of the seat a metre over the floor: waiting for a look that knew
        // the floor put the first cross-section a second or more into a drive)
        bool across = now - _acrossAt >= AcrossApart
            && (_acrossFrom is not { } f || Math.Sqrt((g.X - f.X) * (g.X - f.X) + (g.Y - f.Y) * (g.Y - f.Y)) >= AcrossEvery);
        var rays = new List<(Vector3, Vector3, float)> { (b.Pos, -Vector3.UnitZ, UnderMax) };
        // (placed by the last look's floor: the seat rides about as high over it from one second to the next)
        float floorGuess = b.Pos.Z - _seatOver;
        if (across)
            for (int k = AcrossHalf; k >= -AcrossHalf; k--)
            {
                var o = b.Pos + left * k;
                o.Z = floorGuess + AcrossUp;
                rays.Add((o, -Vector3.UnitZ, AcrossUp + AcrossDown));
            }
        var t = _rays.CollideManyAsync(rays, b.Linkset);
        if (!t.Wait(3000) || t.Result is not { } batch || batch.Region != b.Region) return;
        var hits = batch.Hits;

        // the floor: the higher of the prim the ray met and the ground
        var w = _s.World.Region(_s.GridKey, b.Region);
        float? ground = w?.TerrainHeight(b.Pos.X, b.Pos.Y);
        float? primTop = hits[0] is { } u ? b.Pos.Z - u.Distance : null;
        bool onPrim = primTop is { } pt && (ground is not { } gz0 || pt >= gz0 - 0.05f);
        float? floor = onPrim ? primTop : ground is { } gz && b.Pos.Z - gz <= UnderMax ? gz : null;
        // on water (a boat) or in the air (flying, or nothing known under it): nothing logged till it's back on something
        _onSurface = floor is { } fl && !(sim.WaterHeight > fl + 0.1f);
        if (!_onSurface) return;
        _floor = floor!.Value;
        _seatOver = Math.Clamp(b.Pos.Z - _floor, 0f, 4f);
        _under = onPrim && hits[0] is { } uh ? PrimToken(uh, b.Region) : "ground";
        if (onPrim && hits[0] is { } uh2) WaitFor(uh2.Region == 0 ? b.Region : uh2.Region, uh2.LocalId, "under her", now);

        if (now - _atAt >= AtEvery)
        {
            _atAt = now;
            var (parcel, kind) = ParcelAt(b.Region, b.Pos.X, b.Pos.Y);
            Write(Inv($"at {b.RegionName} {b.Pos.X:0.0},{b.Pos.Y:0.0},{b.Pos.Z:0.0} heading {Compass(yaw):0}, {Speed(b):0.0} m/s; under: {(onPrim ? "prim " : "")}{_under} {b.Pos.Z - _floor:0.0} m below the seat; parcel {parcel} ({kind})"));
        }
        if (across && hits.Length == 1 + 2 * AcrossHalf + 1)
        {
            _acrossAt = now;
            _acrossFrom = g;
            var tokens = new List<string>();
            int added = 0;
            for (int i = 0; i <= 2 * AcrossHalf; i++)
            {
                var o = rays[i + 1].Item1;
                float top = o.Z;
                float? terrain = TerrainAt(b.Region, o.X, o.Y);
                float? hitZ = hits[i + 1] is { } h ? top - h.Distance : null;
                float low = _floor - AcrossDown, high = _floor + AcrossUp;
                if (hitZ is { } hz && (terrain is not { } tz || hz >= tz - 0.05f))
                {
                    var hh = hits[i + 1]!.Value;
                    if (sim.WaterHeight > hz + 0.05f) tokens.Add("w");
                    else tokens.Add($"{PrimToken(hh, b.Region)}:{Dm(hz - _floor)}");
                    if (added < HitsPerLook && WaitFor(hh.Region == 0 ? b.Region : hh.Region, hh.LocalId, "across", now)) added++;
                }
                else if (terrain is { } tz2 && tz2 >= low && tz2 <= high)
                    tokens.Add(sim.WaterHeight > tz2 + 0.05f ? "w" : $"g{Dm(tz2 - _floor)}");
                else tokens.Add("-");
            }
            Write(Inv($"across {b.RegionName} {b.Pos.X:0.0},{b.Pos.Y:0.0} heading {Compass(yaw):0} floor {_floor:0.00}: {Runs(tokens)}"));
        }
    }

    static int Dm(float metres) => (int)MathF.Round(metres * 10);

    /// <summary>Repeats as "token*N", so a road's width of one prim is one token.</summary>
    static string Runs(List<string> tokens)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < tokens.Count;)
        {
            int j = i;
            while (j + 1 < tokens.Count && tokens[j + 1] == tokens[i]) j++;
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(tokens[i]);
            if (j > i) sb.Append('*').Append(j - i + 1);
            i = j + 1;
        }
        return sb.ToString();
    }

    /// <summary>A part a ray met: its local id, with "^E" (the compass way to its region) when it's a neighbour's.</summary>
    static string PrimToken(CollideHit h, ulong mine)
    {
        if (h.Region == 0 || h.Region == mine) return h.LocalId.ToString(CultureInfo.InvariantCulture);
        Utils.LongToUInts(h.Region, out var hx, out var hy);
        Utils.LongToUInts(mine, out var mx, out var my);
        int dx = Math.Sign((long)hx - mx), dy = Math.Sign((long)hy - my);
        string way = (dy > 0 ? "N" : dy < 0 ? "S" : "") + (dx > 0 ? "E" : dx < 0 ? "W" : "");
        return $"{h.LocalId}^{way}";
    }

    static (double X, double Y) Global(ulong region, Vector3 p)
    {
        Utils.LongToUInts(region, out var x, out var y);
        return (x + (double)p.X, y + (double)p.Y);
    }

    /// <summary>The ground at a place in her region's frame, from whichever region it's in (a neighbour's past a border).</summary>
    float? TerrainAt(ulong mine, float x, float y)
    {
        var (gx, gy) = Global(mine, new Vector3(x, y, 0));
        foreach (var w in _s.VisibleRegions())
        {
            Utils.LongToUInts(w.Handle, out var rx, out var ry);
            double lx = gx - rx, ly = gy - ry;
            if (lx >= 0 && ly >= 0 && lx < w.SizeX && ly < w.SizeY) return w.TerrainHeight((float)lx, (float)ly);
        }
        return null;
    }

    // --- every 2 s: regions, overlays, parcels and the parts at the road's level ----------------------------------------

    readonly HashSet<ulong> _regionsSaid = new();

    void Scan(GridClient c, Simulator sim, WalkMode.Body b, long now)
    {
        _asked = 0;
        var sims = c.Network.Simulators.ToArray().Where(x => x.Connected).ToList();
        foreach (var w in _s.VisibleRegions().ToList())
        {
            var s = sims.FirstOrDefault(x => x.Handle == w.Handle);
            if (s == null) continue;
            if (_regionsSaid.Add(w.Handle))
            {
                Utils.LongToUInts(w.Handle, out var rx, out var ry);
                Write(Inv($"region {w.Name} at {rx / 256},{ry / 256} (the grid's regions), {w.SizeX} m"));
            }
            Overlay(s, sim.Handle, now);
            var off = _s.FrameOffset(w);
            var me = new Vector3(b.Pos.X - off.X, b.Pos.Y - off.Y, b.Pos.Z);   // the seat in this region's frame
            // how far she is outside this region (0 inside it): a neighbour's land and parts only when she's near it
            float outside = new Vector2(MathF.Max(0, MathF.Max(-me.X, me.X - w.SizeX)), MathF.Max(0, MathF.Max(-me.Y, me.Y - w.SizeY))).Length();
            if (outside <= ParcelReach) Parcels(c, s, me, sim.Handle, now);
            if (outside <= PrimReach) Parts(w, me, b, w.Handle == b.Region, now);
        }
        AskNames(now);
    }

    // overlays: when each region came into view, the last one seen (to tell when it has stopped changing), the last written
    readonly Dictionary<ulong, (long Seen, int Last, int Logged, bool NoneSaid)> _overlays = new();

    /// <summary>The region's parcel overlay once it has come and stood a scan unchanged. LibreMetaverse's count of its
    /// packets read 0 on the local grid with the overlay there, so it goes by what's in it: all zeros is none yet (or all
    /// public land without an edge).</summary>
    void Overlay(Simulator s, ulong mine, long now)
    {
        if (!_overlays.TryGetValue(s.Handle, out var o)) _overlays[s.Handle] = o = (now, 0, 0, false);
        var bytes = s.ParcelOverlay;
        string whose = s.Handle == mine ? "the region she's in" : "a neighbour";
        if (!Has(bytes))
        {
            if (!o.NoneSaid && now - o.Seen > 20_000)
            {
                _overlays[s.Handle] = o with { NoneSaid = true };
                Write($"overlay {s.Name} ({whose}): none yet, 20 s after it came into view");
            }
            return;
        }
        int hash = Hash(bytes);
        bool steady = hash == o.Last;
        _overlays[s.Handle] = o with { Last = hash };
        if (!steady || hash == o.Logged) return;
        _overlays[s.Handle] = o with { Last = hash, Logged = hash };
        var kinds = new int[8];
        int edges = 0;
        foreach (var x in bytes) { kinds[x & 7]++; if ((x & 0xC0) != 0) edges++; }
        Write($"overlay {s.Name} ({whose}): {Kind(0)} {kinds[0]}, {Kind(1)} {kinds[1]}, {Kind(2)} {kinds[2]}, "
            + $"{Kind(3)} {kinds[3]}, {Kind(4)} {kinds[4]}, {Kind(5)} {kinds[5]}{(kinds[6] + kinds[7] > 0 ? $", other {kinds[6] + kinds[7]}" : "")}; "
            + $"{edges} cells with a west or south edge; zlib base32: {Packed(bytes)}");
    }

    static bool Has(byte[]? overlay)
    {
        if (overlay is not { Length: > 0 }) return false;
        foreach (var x in overlay) if (x != 0) return true;
        return false;
    }

    static int Hash(byte[] bytes)
    {
        unchecked
        {
            int h = (int)2166136261;
            foreach (var x in bytes) h = (h ^ x) * 16777619;
            return h;
        }
    }

    /// <summary>A cell's ownership as the overlay gives it (llparcel.h PARCEL_PUBLIC to PARCEL_AUCTION; "hers" and "her
    /// group's" are as the region sees her).</summary>
    static string Kind(int k) => k switch
    {
        0 => "public", 1 => "others'", 2 => "her group's", 3 => "hers", 4 => "for sale", 5 => "auction", _ => $"kind {k}",
    };

    /// <summary>Bytes compressed (zlib) and written in base32's lower-case letters and digits, one word: Send a log replaces
    /// people's names where they stand as words, and base64's + and / would split it into words a short name could match.</summary>
    static string Packed(byte[] bytes)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.SmallestSize, leaveOpen: true)) z.Write(bytes);
        return Base32(ms.ToArray());
    }

    static string Base32(byte[] data)
    {
        const string alphabet = "abcdefghijklmnopqrstuvwxyz234567";
        var sb = new StringBuilder((data.Length * 8 + 4) / 5);
        int buffer = 0, bits = 0;
        foreach (var x in data)
        {
            buffer = buffer << 8 | x;
            bits += 8;
            while (bits >= 5) { sb.Append(alphabet[buffer >> (bits - 5) & 31]); bits -= 5; }
        }
        if (bits > 0) sb.Append(alphabet[buffer << (5 - bits) & 31]);
        return sb.ToString();
    }

    // --- parcels -------------------------------------------------------------------------------------------------------

    internal sealed class Land
    {
        public string Name = "";
        public int Per;
        public int[] Cells = [];                 // each cell's parcel (local id) as answers have given it; 0 not known
        public readonly Dictionary<int, (Parcel P, int Seq)> Parcels = new();
        public readonly HashSet<int> Logged = new();
        public readonly Dictionary<int, long> Asked = new();   // cell -> when asked
        public int AskCell = -1;
        public long AskedAt;
        public int Silences;                     // asks it left unanswered
        public bool AnswerSaid, NoAnswerSaid;
        public readonly HashSet<int> Shut = new();   // parcels the region said she may not enter (ban lines)
        public int Version;                      // counts answers, for those who cache what they made of them
    }

    /// <summary>What's known of a region's parcels (the road log's thread only: the road model reads it there).</summary>
    internal bool TryLand(ulong handle, out Land land) => _land.TryGetValue(handle, out land!);

    readonly Dictionary<ulong, Land> _land = new();
    readonly List<(ulong Handle, int Local, long Since)> _parcelsWaiting = new();

    Land LandOf(ulong handle, string name, uint size)
    {
        int per = Math.Max(1, (int)((size == 0 ? 256 : size) / 4));
        if (!_land.TryGetValue(handle, out var l) || l.Per != per) _land[handle] = l = new Land { Per = per, Cells = new int[per * per] };
        if (name.Length > 0) l.Name = name;
        return l;
    }

    /// <summary>The parcels the regions sent (asked or not): each cell's parcel from its bitmap; a parcel she may not
    /// enter, sent as she nears it, written while logging.</summary>
    void Drain(long now)
    {
        int n = 0;
        while (n++ < 100 && _parcelNews.TryDequeue(out var news))
        {
            var l = LandOf(news.Handle, news.Region, news.Size);
            var p = news.P;
            int id = p.LocalID;
            if (id == 0) continue;
            l.Parcels[id] = (p, news.Seq);
            l.Version++;
            if (Refused(news.Seq) != null) l.Shut.Add(id);
            if (p.Bitmap is { Length: > 0 } bm)
            {
                int cells = Math.Min(l.Cells.Length, bm.Length * 8);
                for (int i = 0; i < cells; i++)
                {
                    bool mine = (bm[i >> 3] & (1 << (i & 7))) != 0;
                    if (mine) l.Cells[i] = id;
                    else if (l.Cells[i] == id) l.Cells[i] = 0;
                }
            }
            if (l.AskCell >= 0 && l.Cells[l.AskCell] != 0 && news.At >= l.AskedAt)
            {
                if (!l.AnswerSaid && _active)
                {
                    l.AnswerSaid = true;
                    Write(Inv($"parcel asked of {l.Name} ({(news.Handle == _seatRegion ? "the region she's in" : "a neighbour")}): answered in {(news.At - l.AskedAt) / 1000.0:0.0} s"));
                }
                l.AskCell = -1;
            }
            if (_active && Refused(news.Seq) != null && !l.Logged.Contains(id) && !_parcelsWaiting.Any(x => x.Handle == news.Handle && x.Local == id))
                _parcelsWaiting.Add((news.Handle, id, now));
        }
    }

    /// <summary>An ask the region hasn't answered in AskWait given up on (the first silence of each region written).</summary>
    void Expire(Land l, Simulator s, ulong mine, long now)
    {
        if (l.AskCell < 0 || now - l.AskedAt <= AskWait) return;
        if (!l.NoAnswerSaid)
        {
            l.NoAnswerSaid = true;
            Write(Inv($"parcel asked of {l.Name} ({(s.Handle == mine ? "the region she's in" : "a neighbour")}) at {l.AskCell % l.Per * 4 + 2},{l.AskCell / l.Per * 4 + 2}: no answer in {AskWait / 1000} s"));
        }
        l.AskCell = -1;
        l.Silences++;
    }

    // (a region that has left one unanswered is asked once in 30 s at most: it may not answer from afar at all)
    static bool MayAsk(Land l, long now) => l.AskCell < 0 && (l.Silences == 0 || now - l.AskedAt > AskSilent);

    void Ask(GridClient c, Simulator s, Land l, int cell, long now)
    {
        l.AskCell = cell;
        l.AskedAt = now;
        l.Asked[cell] = now;
        float px = cell % l.Per * 4 + 2, py = cell / l.Per * 4 + 2;
        try { c.Parcels.RequestParcelProperties(s, py + 1, px + 1, py - 1, px - 1, AskSeq, false); } catch (Exception) { }
    }

    /// <summary>For the road model: the nearest cell of the region not known yet within reach of a point (the region's own
    /// frame), what's behind counted 30 m further, asked about when the region has no ask out. True if one was sent.</summary>
    internal bool AskLand(GridClient c, Simulator s, Vector2 at, Vector2 ahead, float reach, ulong mine, long now)
    {
        var l = LandOf(s.Handle, s.Name, s.SizeX);
        Expire(l, s, mine, now);
        if (!MayAsk(l, now)) return false;
        int r = (int)MathF.Ceiling(reach / 4) + 1;
        int cx = (int)MathF.Floor(at.X / 4), cy = (int)MathF.Floor(at.Y / 4);
        int ask = -1;
        float best = float.MaxValue;
        for (int y = Math.Max(0, cy - r); y <= Math.Min(l.Per - 1, cy + r); y++)
            for (int x = Math.Max(0, cx - r); x <= Math.Min(l.Per - 1, cx + r); x++)
            {
                int i = y * l.Per + x;
                if (l.Cells[i] != 0 || l.Asked.TryGetValue(i, out var was) && now - was < AskAgain) continue;
                var d = new Vector2(x * 4 + 2, y * 4 + 2) - at;
                float len = d.Length();
                if (len > reach + 2) continue;
                float score = len + (Vector2.Dot(d, ahead) < 0 ? 30 : 0);
                if (score < best) (ask, best) = (i, score);
            }
        if (ask < 0) return false;
        Ask(c, s, l, ask, now);
        return true;
    }

    void Parcels(GridClient c, Simulator s, Vector3 me, ulong mine, long now)
    {
        var l = LandOf(s.Handle, s.Name, s.SizeX);
        Expire(l, s, mine, now);
        // the cells within reach of the seat: their parcels written once each, the nearest unknown one asked about
        int r = (int)MathF.Ceiling(ParcelReach / 4) + 1;
        int cx = (int)MathF.Floor(me.X / 4), cy = (int)MathF.Floor(me.Y / 4);
        int ask = -1;
        float askD = float.MaxValue;
        for (int y = Math.Max(0, cy - r); y <= Math.Min(l.Per - 1, cy + r); y++)
            for (int x = Math.Max(0, cx - r); x <= Math.Min(l.Per - 1, cx + r); x++)
            {
                float d = Vector2.Distance(new Vector2(x * 4 + 2, y * 4 + 2), new Vector2(me.X, me.Y));
                if (d > ParcelReach + 2) continue;
                int i = y * l.Per + x;
                int id = l.Cells[i];
                if (id != 0)
                {
                    if (!l.Logged.Contains(id) && !_parcelsWaiting.Any(w => w.Handle == s.Handle && w.Local == id)) _parcelsWaiting.Add((s.Handle, id, now));
                }
                else if (d < askD && !(l.Asked.TryGetValue(i, out var at) && now - at < AskAgain)) (ask, askD) = (i, d);
            }
        if (ask >= 0 && _asked < AsksPerScan && MayAsk(l, now))
        {
            Ask(c, s, l, ask, now);
            _asked++;
        }
    }

    int _asked;   // parcels asked about this scan

    /// <summary>A parcel's local id and its overlay kind at a place in a region's frame ("?" where neither is known yet).</summary>
    (string Parcel, string Kind) ParcelAt(ulong handle, float x, float y)
    {
        string parcel = "?", kind = "kind not known";
        if (_land.TryGetValue(handle, out var l))
        {
            int cx = Math.Clamp((int)(x / 4), 0, l.Per - 1), cy = Math.Clamp((int)(y / 4), 0, l.Per - 1);
            if (l.Cells[cy * l.Per + cx] is var id and not 0) parcel = id.ToString(CultureInfo.InvariantCulture);
        }
        if (_s.World.Region(_s.GridKey, handle)?.Simulator is { ParcelOverlay: { Length: > 0 } ov } && Has(ov))
        {
            int per = (int)Math.Sqrt(ov.Length);
            int cx = Math.Clamp((int)(x / 4), 0, per - 1), cy = Math.Clamp((int)(y / 4), 0, per - 1);
            kind = Kind(ov[cy * per + cx] & 7);
        }
        return (parcel, kind);
    }

    void WriteParcels(GridClient c, long now)
    {
        for (int k = _parcelsWaiting.Count - 1; k >= 0; k--)
        {
            var (handle, id, _) = _parcelsWaiting[k];
            if (!_land.TryGetValue(handle, out var l) || !l.Parcels.TryGetValue(id, out var known)) { _parcelsWaiting.RemoveAt(k); continue; }
            var p = known.P;
            if (OwnerClass(c, p.OwnerID, p.GroupID, p.IsGroupOwned, now) is not { } whose) continue;
            _parcelsWaiting.RemoveAt(k);
            l.Logged.Add(id);
            int cells = 0, first = -1;
            for (int i = 0; i < l.Cells.Length; i++) if (l.Cells[i] == id) { cells++; if (first < 0) first = i; }
            string kind = first >= 0 ? ParcelAt(handle, first % l.Per * 4 + 2, first / l.Per * 4 + 2).Kind : "kind not known";
            var name = string.IsNullOrWhiteSpace(p.Name) ? "" : p.Name.Trim().Replace('"', '\'');
            var bits = p.Bitmap is { Length: > 0 } bm ? $"; {cells} cells, zlib base32: {Packed(bm)}" : "; no cells sent";
            Write(Inv($"parcel {l.Name} {id} \"{name}\": {whose}, category {p.Category}, area {p.Area} square metres, auto-return {(p.OtherCleanTime > 0 ? $"{p.OtherCleanTime} min" : "off")}, ")
                + Inv($"flags 0x{(uint)p.Flags:x8}, status {p.Status}{((p.Flags & ParcelFlags.ForSale) != 0 ? $", for sale at L${p.SalePrice}" : "")}")
                + Inv($"{(Refused(known.Seq) is { } why ? $", she may not enter it: {why}" : "")}, overlay {kind}{bits}"));
        }
    }

    // --- whose a thing is, as a word --------------------------------------------------------------------------------

    readonly Dictionary<UUID, long> _resolving = new();   // owners whose names were asked for, and when

    /// <summary>The Lindens' (Linden Lab's own land and things: Governor Linden or any Linden), hers, a group's, a resident's;
    /// null while the owner's name is being looked up (up to OwnerWait).</summary>
    internal string? OwnerClass(GridClient c, UUID owner, UUID group, bool groupOwned, long now)
    {
        if (groupOwned || owner != UUID.Zero && owner == group) return "a group's";
        if (owner == UUID.Zero) return "whose not known";
        if (owner == c.Self.AgentID) return "hers";
        if (owner == GovernorLinden) return "the Lindens'";
        if (_s.Names.Legacy(owner) is { Length: > 0 } legacy)
            return legacy.EndsWith(" Linden", StringComparison.OrdinalIgnoreCase) || legacy.EndsWith(".linden", StringComparison.OrdinalIgnoreCase) ? "the Lindens'" : "a resident's";
        if (!_resolving.TryGetValue(owner, out var since))
        {
            _resolving[owner] = since = now;
            _ = Task.Run(async () =>
            {
                try { await _s.Names.ResolveAsync(c, [owner], TimeSpan.FromSeconds(3)); } catch (Exception) { }
            });
        }
        return now - since > OwnerWait ? "a resident's or a group's (no name came for its owner)" : null;
    }

    // --- the parts at the road's level ---------------------------------------------------------------------------------

    sealed class PartWait
    {
        public ulong Handle;
        public uint Local;
        public long Since;
        public string Why = "";
        public bool Asked;
    }

    readonly HashSet<(ulong, uint)> _partsLogged = new();
    readonly Dictionary<(ulong, uint), PartWait> _partsWaiting = new();

    /// <summary>Waits for a part's names to write its line; false when it's written or waiting already, or the cap's met.</summary>
    bool WaitFor(ulong handle, uint local, string why, long now)
    {
        var key = (handle, local);
        if (_prims + _partsWaiting.Count >= PrimCap || _partsWaiting.Count >= Waiting || _partsLogged.Contains(key) || _partsWaiting.ContainsKey(key)) return false;
        _partsWaiting[key] = new PartWait { Handle = handle, Local = local, Since = now, Why = why };
        return true;
    }

    /// <summary>The parts within 25 m whose top is within 1.5 m of the floor and that are 2 m or more across: the road's
    /// pieces, kerbs, fences, lawns, drives; nearest first, things ahead before those behind, a few new ones a scan.</summary>
    void Parts(RegionWorld w, Vector3 me, WalkMode.Body b, bool hers, long now)
    {
        if (_prims + _partsWaiting.Count >= PrimCap) return;
        float yaw = YawOf(b);
        var ahead = new Vector2(MathF.Cos(yaw), MathF.Sin(yaw));
        var found = new List<(float Score, uint Local)>();
        foreach (var (id, p) in w.Prims)
        {
            if (p.PrimData.PCode != PCode.Prim || p.IsAttachment) continue;
            // a root's place bounds its parts' (a linkset spans 64 m at most): far ones skipped before any sums
            var rootPos = p.ParentID == 0 ? p.Position : w.Prims.TryGetValue(p.ParentID, out var parent) ? parent.Position : p.Position;
            if (MathF.Abs(rootPos.X - me.X) > PrimReach + 64 || MathF.Abs(rootPos.Y - me.Y) > PrimReach + 64) continue;
            if (p.ParentID != 0 && w.Avatars.ContainsKey(p.ParentID)) continue;
            if (hers && b.Linkset is { } set && set.Contains(id)) continue;
            if (_partsLogged.Contains((w.Handle, id)) || _partsWaiting.ContainsKey((w.Handle, id))) continue;
            if (!w.TryRegionPosition(p, out var pos)) continue;
            var ext = Extent(w.RegionRotation(p), p.Scale);
            if (MathF.Max(ext.X, ext.Y) * 2 < PrimSize) continue;
            float top = pos.Z + ext.Z;
            if (MathF.Abs(top - _floor) > Level) continue;
            float dx = MathF.Max(0, MathF.Abs(pos.X - me.X) - ext.X), dy = MathF.Max(0, MathF.Abs(pos.Y - me.Y) - ext.Y);
            float d = MathF.Sqrt(dx * dx + dy * dy);
            if (d > PrimReach) continue;
            bool behind = Vector2.Dot(new Vector2(pos.X - me.X, pos.Y - me.Y), ahead) < -ext.X - ext.Y;
            found.Add((d + (behind ? 30 : 0), id));
        }
        foreach (var (_, id) in found.OrderBy(f => f.Score).Take(NewPrimsPerScan))
            if (!WaitFor(w.Handle, id, "", now)) break;
    }

    /// <summary>Half a box's size along the region's axes once turned.</summary>
    static Vector3 Extent(LibreMetaverse.Quaternion rot, LibreMetaverse.Vector3 scale)
    {
        var ax = LibreMetaverse.Vector3.UnitX * rot;
        var ay = LibreMetaverse.Vector3.UnitY * rot;
        var az = LibreMetaverse.Vector3.UnitZ * rot;
        float hx = scale.X / 2, hy = scale.Y / 2, hz = scale.Z / 2;
        return new Vector3(
            MathF.Abs(ax.X) * hx + MathF.Abs(ay.X) * hy + MathF.Abs(az.X) * hz,
            MathF.Abs(ax.Y) * hx + MathF.Abs(ay.Y) * hy + MathF.Abs(az.Y) * hz,
            MathF.Abs(ax.Z) * hx + MathF.Abs(ay.Z) * hy + MathF.Abs(az.Z) * hz);
    }

    /// <summary>Names asked for the parts waiting (each and its object's root), only while the session's asks have room,
    /// a few a scan, the oldest first; FetchAsync itself skips what was asked within 5 s.</summary>
    void AskNames(long now)
    {
        int asked = 0;
        foreach (var wait in _partsWaiting.Values.OrderBy(x => x.Since))
        {
            if (asked >= AskPerScan || !_s.Objects.Spare(SpareUnder)) break;
            if (wait.Asked && now - wait.Since < 5000) continue;
            if (_s.World.Region(_s.GridKey, wait.Handle) is not { } w || !w.Prims.TryGetValue(wait.Local, out var p)) continue;
            var root = _s.Objects.RootOf(w, p);
            var both = new List<Primitive>();
            if (!Named(p)) both.Add(p);
            if (root.LocalID != p.LocalID && !Named(root)) both.Add(root);
            if (both.Count == 0) continue;
            wait.Asked = true;
            asked += both.Count;
            var sim = w.Simulator;
            _ = Task.Run(async () =>
            {
                try { await _s.Objects.FetchAsync(w, both, TimeSpan.Zero, CancellationToken.None, sim: sim); } catch (Exception) { }
            });
        }
    }

    static bool Named(Primitive p) => p.Properties is { } props && props.ObjectID == p.ID;

    void WriteWaiting(GridClient c, long now)
    {
        WriteParcels(c, now);
        if (_partsWaiting.Count == 0) return;
        foreach (var key in _partsWaiting.Keys.ToList())
        {
            var wait = _partsWaiting[key];
            if (_s.World.Region(_s.GridKey, wait.Handle) is not { } w || !w.Prims.TryGetValue(wait.Local, out var p)) { _partsWaiting.Remove(key); continue; }
            var root = _s.Objects.RootOf(w, p);
            bool named = Named(p) && Named(root);
            bool late = now - wait.Since > NameWait;
            if (!named && !late) continue;
            string? whose = Named(p) ? OwnerClass(c, p.Properties!.OwnerID, p.Properties.GroupID, false, now) : "whose not known (no name came)";
            if (whose == null && !late) continue;
            _partsWaiting.Remove(key);
            _partsLogged.Add(key);
            _prims++;
            Write(PartLine(w, p, root, whose ?? "whose not known", wait.Why));
        }
    }

    string PartLine(RegionWorld w, Primitive p, Primitive root, string whose, string why)
    {
        static string Name(Primitive x) => Named(x) && x.Properties!.Name is { } n ? $"\"{n.Trim().Replace('"', '\'')}\"" : "(no name came)";
        w.TryRegionPosition(p, out var pos);
        var rot = w.RegionRotation(p);
        var ext = Extent(rot, p.Scale);
        int parts = 1;
        foreach (var x in w.Prims.Values) if (x.ParentID == root.LocalID) parts++;
        string linkset = root.LocalID == p.LocalID ? $"a root, {parts} {(parts == 1 ? "part" : "parts")}" : $"root {root.LocalID} {Name(root)}, {parts} parts";
        var physics = _rays.Physics.Collide(p) switch
        {
            CollideAs.Prim => "physics prim", CollideAs.ConvexHull => "physics convex hull", CollideAs.None => "physics none",
            CollideAs.Passable => "passable", _ => "physics not known yet",
        };
        bool phantom = (_s.State.PrimFlagsOf(p) & PrimFlags.Phantom) != 0;
        return Inv($"prim {w.Name} {p.LocalID} {Name(p)} ({linkset}) {whose}: {ObjectViews.ShapeName(p)} {p.Scale.X:0.00} x {p.Scale.Y:0.00} x {p.Scale.Z:0.00} ")
            + Inv($"at {pos.X:0.00},{pos.Y:0.00},{pos.Z:0.00} rot {rot.X:0.000},{rot.Y:0.000},{rot.Z:0.000},{rot.W:0.000}, top {pos.Z + ext.Z:0.00} (floor {_floor:0.00}), ")
            + Inv($"{Texture(p, rot)}, {physics}{(phantom ? ", phantom" : "")}{Volume(p)}{(why.Length > 0 ? $", {why}" : "")}");
    }

    /// <summary>", volume N N ...": a prim's shape as the region sends it (ObjectUpdate's 18 numbers, in the order of
    /// VolumeParams.FromWire: path curve, begin, end, scale x and y, shear x and y, twist, twist begin, radius offset, taper x
    /// and y, revolutions, skew; profile curve with its hole, begin, end, hollow), so a replay builds the shape the collision
    /// model does (tools/roadreplay.py): a hollowed, cut or bent prim's box says little of where its surfaces are (a sky
    /// track's hairpin is a tube, its straights hollowed boxes). Nothing for a mesh or sculpt, nor a plain box, cylinder or
    /// prism (a straight path, nothing cut, hollowed, sheared, twisted or tapered).</summary>
    internal static string Volume(Primitive p)
    {
        if (p.Sculpt is { } sc && sc.SculptTexture != UUID.Zero) return "";
        var c = p.PrimData;
        byte path = (byte)c.PathCurve, profile = (byte)((byte)c.ProfileCurve | (byte)c.ProfileHole);
        ushort pb = Primitive.PackBeginCut(c.PathBegin), pe = Primitive.PackEndCut(c.PathEnd);
        byte sx = Primitive.PackPathScale(c.PathScaleX), sy = Primitive.PackPathScale(c.PathScaleY);
        sbyte hx = Primitive.PackPathShear(c.PathShearX), hy = Primitive.PackPathShear(c.PathShearY);
        sbyte tw = Primitive.PackPathTwist(c.PathTwist), tb = Primitive.PackPathTwist(c.PathTwistBegin), ro = Primitive.PackPathTwist(c.PathRadiusOffset);
        sbyte tx = Primitive.PackPathTaper(c.PathTaperX), ty = Primitive.PackPathTaper(c.PathTaperY);
        byte rev = Primitive.PackPathRevolutions(c.PathRevolutions);
        sbyte sk = Primitive.PackPathTwist(c.PathSkew);
        ushort fb = Primitive.PackBeginCut(c.ProfileBegin), fe = Primitive.PackEndCut(c.ProfileEnd), fh = Primitive.PackProfileHollow(c.ProfileHollow);
        bool plain = path == 0x10 && pb == 0 && pe == 0 && sx == 100 && sy == 100 && hx == 0 && hy == 0 && tw == 0 && tb == 0 && ro == 0 && tx == 0 && ty == 0
                     && sk == 0 && (profile & 0x0f) is 0 or 1 or 3 && fb == 0 && fe == 0 && fh == 0;
        return plain ? "" : $", volume {path} {pb} {pe} {sx} {sy} {hx} {hy} {tw} {tb} {ro} {tx} {ty} {rev} {sk} {profile} {fb} {fe} {fh}";
    }

    /// <summary>The texture of the face that looks up, for a box with nothing cut or hollowed whose top or bottom does
    /// (faces 0 and 5); else its main texture.</summary>
    internal static string Texture(Primitive p, LibreMetaverse.Quaternion rot)
    {
        if (p.Textures is not { } te) return "no textures sent";
        var d = p.PrimData;
        bool plainBox = ObjectViews.ShapeName(p) == "box" && d.ProfileHollow == 0 && d.ProfileBegin == 0 && d.ProfileEnd == 1 && d.PathBegin == 0 && d.PathEnd == 1;
        if (plainBox)
        {
            float up = (LibreMetaverse.Vector3.UnitZ * rot).Z;
            int face = up > 0.7f ? 0 : up < -0.7f ? 5 : -1;
            if (face >= 0)
            {
                var f = face < te.FaceTextures.Length ? te.FaceTextures[face] : null;
                if ((f ?? te.DefaultTexture) is { } top) return $"top texture {top.TextureID}";
            }
        }
        return te.DefaultTexture is { } main ? $"texture {main.TextureID}" : "no texture sent";
    }
}
