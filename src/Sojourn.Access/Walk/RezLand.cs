using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using LibreMetaverse;
using Sojourn.Core.Agents;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

namespace Sojourn.Access.Walk;

/// <summary>
/// Land where she may rez (docs/access-app.md > Walk mode > Land where you can rez): the parcel she's on as the region
/// last described it, whether all her region lets her rez, and the region's parcels asked for when she wants the list
/// (`//rezzones`). What's known is LibreMetaverse's (every ParcelProperties a region sends, whatever asked for it: the
/// region's own news of the parcel she walks onto, the road log's and the ban lines' asks, ours), with when each came,
/// kept here. The region's parcel overlay (sent as she arrives, a byte per 4 m cell with its property lines) says how
/// its land is divided without asking, so the list asks once per parcel not described in the last 10 minutes, by a point
/// inside it, six at a time (RezRights.Pieces), rather than every 4 m cell in turn as LibreMetaverse's
/// RequestAllSimParcels does. Thread-safe: the regions' news come on network threads. Claude Opus 5.5, for
/// the blind tester, who drove a long road wondering which regions she could rez in, to map their hubs for a game.
/// </summary>
public sealed class RezLand
{
    public const int Per = 64;                  // a 256 m region's 4 m cells a side (the overlay's and the bitmaps')
    const long Fresh = 10 * 60_000;             // a description this recent isn't asked for again
    internal const int InFlight = 6;            // asks out at once
    const long AskWait = 5000, Longest = 60_000;
    const int AskSeq = -50000;                  // llparcel.h HOVERED_PARCEL_SEQ_ID, as the road log and ban lines ask

    readonly AgentSession _s;
    readonly Action<string> _note;
    readonly ConcurrentDictionary<(ulong Region, int Id), long> _described = new();
    readonly ConditionalWeakTable<GridClient, object> _hooked = new();
    readonly SemaphoreSlim _surveying = new(1, 1);

    public RezLand(AgentSession s, Action<string> note)
    {
        _s = s;
        _note = note;
        lock (AgentSession.ClientHooks) AgentSession.ClientHooks.Add(Hook);
        if (_s.Client is { } c) Hook(c);
    }

    void Hook(GridClient c)
    {
        lock (_hooked)
        {
            if (_hooked.TryGetValue(c, out _)) return;
            _hooked.Add(c, new object());
        }
        // (LibreMetaverse keeps the parcel in the region's Parcels before raising this)
        c.Parcels.ParcelProperties += (_, e) =>
        {
            if (e.Parcel is not { LocalID: not 0 } p || e.Simulator is not { } sim) return;
            long now = Environment.TickCount64;
            _described[(sim.Handle, p.LocalID)] = now;
            if (_described.Count > 3000)
                foreach (var old in _described.Where(kv => now - kv.Value > Fresh).Select(kv => kv.Key).ToList()) _described.TryRemove(old, out long _);
        };
    }

    /// <summary>No description counted as recent (the scripted test's //rezforget: so its list asks the region).</summary>
    public void Forget() => _described.Clear();

    /// <summary>When a region last described the parcel (Environment.TickCount64), or 0.</summary>
    public long DescribedAt(ulong region, int id) => _described.TryGetValue((region, id), out var at) ? at : 0;

    /// <summary>Her right on a parcel, as the viewer decides it.</summary>
    public RezRights.Right RightOn(GridClient c, Parcel p) => RezRights.Of(p, c.Self.AgentID, c.Self.ActiveGroup, _s.State.Groups);

    /// <summary>The parcel at a point of a region (its metres) as last described: the one whose cells have it, the most
    /// recently described where two do (a parcel divided since the first was). Null where none is known, or past a
    /// 256 m region's first 256 m (OpenSim's larger regions: the overlay and bitmaps cover only those).</summary>
    public Parcel? At(Simulator sim, float x, float y)
    {
        if (x < 0 || y < 0 || x >= 256 || y >= 256) return null;
        int id = 0;
        try { id = sim.ParcelMap[Math.Clamp((int)(y / 4), 0, Per - 1), Math.Clamp((int)(x / 4), 0, Per - 1)]; } catch (Exception) { }
        Parcel? best = null;
        long bestAt = -1;
        if (id != 0 && sim.Parcels.TryGetValue(id, out var mapped) && RezRights.Has(mapped.Bitmap, x, y)) (best, bestAt) = (mapped, DescribedAt(sim.Handle, id));
        foreach (var p in sim.Parcels.Values)
        {
            if (p.LocalID == id || !RezRights.Has(p.Bitmap, x, y)) continue;
            long at = DescribedAt(sim.Handle, p.LocalID);
            if (at > bestAt) (best, bestAt) = (p, at);
        }
        return best;
    }

    /// <summary>Every parcel of the region known, fitting its land as the overlay draws it now, and each giving her the same
    /// right as <paramref name="right"/> (or one parcel covering the whole region): all of it is land she may rez on.</summary>
    public bool Whole(GridClient c, Simulator sim, Parcel here, RezRights.Right right)
    {
        if (sim.SizeX > 256 || sim.SizeY > 256) return false;
        if (here.Bitmap is { Length: >= Per * Per / 8 } bm && bm.AsSpan(0, Per * Per / 8).IndexOfAnyExcept((byte)0xff) < 0) return true;
        if (RezRights.Pieces(sim.ParcelOverlay, Per, out int n) is not { } pieces) return false;
        var sizes = Sizes(pieces, n);
        var covered = new bool[n];
        var covers = new HashSet<int>();
        foreach (var p in sim.Parcels.Values)
        {
            if (!RezRights.Fits(p.Bitmap, pieces, sizes, covers)) continue;
            if (!RezRights.Same(RightOn(c, p), right)) return false;
            foreach (var k in covers) covered[k] = true;
        }
        return Array.TrueForAll(covered, x => x);
    }

    static int[] Sizes(int[] pieces, int n)
    {
        var sizes = new int[n];
        foreach (var k in pieces) sizes[k]++;
        return sizes;
    }

    // --- the region's parcels, asked for ----------------------------------------------------------------------------------

    /// <summary>What a look at the region's parcels found: every parcel described (the region's own), how many pieces its
    /// overlay has (else it hadn't come, and cells were asked in turn), how many asks went out, how much of its land
    /// nothing answered for (square metres), how long it took, and why it stopped short, if it did (Stop).</summary>
    public sealed record Survey(ulong Region, string RegionName, List<Parcel> Parcels, int Pieces, bool ByOverlay, int Asked, int UnknownArea, int UnknownPieces, long Ms, string? Stopped = null);

    /// <summary>The region whose parcels are being asked for now, or null (//threads, //kill).</summary>
    public string? Surveying => _surveyingName;
    volatile string? _surveyingName;

    /// <summary>The region's parcels: those described in the last 10 minutes that fit its land as the overlay draws it
    /// now, and the rest asked for, the nearest to <paramref name="from"/> first, six out at a time, each once more if it
    /// went unanswered for 5 s, a minute at most; stopped short by <paramref name="ct"/> (//kill) or once she's left the
    /// region. <paramref name="asking"/>: called once, with how many it's asking about, if it's still asking after a
    /// second and a half. Null while another is under way.</summary>
    public async Task<Survey?> SurveyAsync(GridClient c, Simulator sim, Vector2 from, Action<int>? asking, CancellationToken ct)
    {
        if (!await _surveying.WaitAsync(0, ct)) return null;
        _surveyingName = sim.Name;
        try { return await SurveyNowAsync(c, sim, from, asking, ct); }
        finally
        {
            _surveyingName = null;
            _surveying.Release();
        }
    }

    /// <summary>Why a survey stops short: asked to (//kill), or she's left its region (a crossing, a teleport, logged out);
    /// null while it goes on. Until Neon's audit, it asked on for up to a minute after she'd left, and the
    /// list in the region she'd come to waited for it.</summary>
    static string? Stop(GridClient c, Simulator sim, CancellationToken ct) =>
        ct.IsCancellationRequested ? "asked to" : !sim.Connected || c.Network.CurrentSim?.Handle != sim.Handle ? "she left the region" : null;

    async Task<Survey> SurveyNowAsync(GridClient c, Simulator sim, Vector2 from, Action<int>? asking, CancellationToken ct)
    {
        long t0 = Environment.TickCount64;
        int[]? pieces = null;
        int n = 0;
        string? stopped = null;
        // (the overlay comes as she arrives: a moment more where it hasn't yet. The waits here look at Stop rather than
        // take the token, so a stop ends it with what it has, not an exception)
        for (int i = 0; i < 30 && (stopped = Stop(c, sim, ct)) == null && (pieces = RezRights.Pieces(sim.ParcelOverlay, Per, out n)) == null; i++) await Task.Delay(100);
        bool byOverlay = pieces != null;
        if (pieces == null)
        {
            // (no overlay: each cell a piece of its own, asked in turn, nearest first; each answer covers its parcel's cells)
            pieces = Enumerable.Range(0, Per * Per).ToArray();
            n = Per * Per;
        }
        var sizes = Sizes(pieces, n);
        var plan = new Plan(pieces, n, from);
        var got = new Dictionary<int, Parcel>();
        var covers = new HashSet<int>();
        var gate = new object();
        void Take(Parcel p)
        {
            got[p.LocalID] = p;
            if (p.Bitmap is not { Length: > 0 } bm) return;
            for (int i = 0; i < pieces.Length && i / 8 < bm.Length; i++)
                if ((bm[i / 8] & (1 << (i % 8))) != 0) plan.Covered[pieces[i]] = true;
        }
        long now0 = Environment.TickCount64;
        int known = 0;
        lock (gate)
            foreach (var p in sim.Parcels.Values)
                if (now0 - DescribedAt(sim.Handle, p.LocalID) < Fresh && (!byOverlay || RezRights.Fits(p.Bitmap, pieces, sizes, covers)))
                {
                    Take(p);
                    known++;
                }
        var news = new SemaphoreSlim(0);
        void On(object? _, ParcelPropertiesEventArgs e)
        {
            if (e.Simulator != sim || e.Parcel is not { LocalID: not 0 } p) return;
            lock (gate) Take(p);
            news.Release();
        }
        c.Parcels.ParcelProperties += On;
        int asked = 0;
        bool told = false;
        try
        {
            while (stopped == null && (stopped = Stop(c, sim, ct)) == null)
            {
                long now = Environment.TickCount64;
                List<int> ask;
                lock (gate) ask = plan.Next(now, InFlight, AskWait);
                if (ask.Count == 0 && plan.Waiting(now, AskWait) == 0) break;   // all described, or given up on the rest
                foreach (var k in ask)
                {
                    var (x, y) = plan.Cell(k);
                    // (a 2 m square inside the cell, all one parcel's: ParcelOps.ParcelAsync's way)
                    c.Parcels.RequestParcelProperties(sim, y * 4 + 3, x * 4 + 3, y * 4 + 1, x * 4 + 1, AskSeq, false);
                    asked++;
                }
                if (!told && now - t0 > 1500)
                {
                    told = true;
                    int left;
                    lock (gate) left = plan.Left;
                    asking?.Invoke(byOverlay ? left : 0);
                }
                if (now - t0 > Longest) break;
                await news.WaitAsync(100);
            }
        }
        finally { c.Parcels.ParcelProperties -= On; }
        List<Parcel> parcels;
        int unknownArea, unknownPieces;
        lock (gate)
        {
            parcels = got.Values.ToList();
            unknownPieces = Enumerable.Range(0, n).Count(k => !plan.Covered[k]);
            unknownArea = Enumerable.Range(0, n).Where(k => !plan.Covered[k]).Sum(k => sizes[k]) * 16;
        }
        var survey = new Survey(sim.Handle, sim.Name, parcels, byOverlay ? n : 0, byOverlay, asked, unknownArea, byOverlay ? unknownPieces : 0, Environment.TickCount64 - t0, stopped);
        _note(string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"rez zones: {sim.Name}: {parcels.Count} parcels, {(byOverlay ? $"{n} pieces by its overlay" : "no overlay: cells asked in turn")}; {known} known already, {asked} asked, "
            + $"{(unknownArea > 0 ? $"{unknownArea} square metres not described" : "all described")}, in {survey.Ms / 1000.0:0.0} s{(stopped != null ? $"; stopped short: {stopped}" : "")}"));
        return survey;
    }

    /// <summary>Which pieces to ask about, and when: the nearest first, each at most twice (again once its first ask has gone
    /// unanswered for the wait), a few out at a time. Apart from the region, for the offline check.</summary>
    internal sealed class Plan
    {
        readonly int[] _pieces;
        readonly (int X, int Y)[] _cell;   // each piece's cell to ask by: the one nearest the middle of its cells
        readonly int[] _order, _tries;
        readonly long[] _askedAt;
        public readonly bool[] Covered;

        public Plan(int[] pieces, int n, Vector2 from)
        {
            _pieces = pieces;
            _cell = new (int, int)[n];
            _tries = new int[n];
            _askedAt = new long[n];
            Covered = new bool[n];
            var sum = new Vector2[n];
            var count = new int[n];
            var nearest = new float[n];
            Array.Fill(nearest, float.MaxValue);
            for (int i = 0; i < pieces.Length; i++)
            {
                var mid = new Vector2(i % Per * 4 + 2, i / Per * 4 + 2);
                sum[pieces[i]] += mid;
                count[pieces[i]]++;
                nearest[pieces[i]] = MathF.Min(nearest[pieces[i]], Vector2.Distance(mid, from));
            }
            var best = new float[n];
            Array.Fill(best, float.MaxValue);
            for (int i = 0; i < pieces.Length; i++)
            {
                int k = pieces[i];
                var mid = new Vector2(i % Per * 4 + 2, i / Per * 4 + 2);
                float d = Vector2.DistanceSquared(mid, sum[k] / count[k]);
                if (d < best[k]) { best[k] = d; _cell[k] = (i % Per, i / Per); }
            }
            _order = Enumerable.Range(0, n).OrderBy(k => nearest[k]).ToArray();
        }

        /// <summary>The pieces to ask about now, up to <paramref name="most"/> out at once.</summary>
        public List<int> Next(long now, int most, long wait)
        {
            int out_ = Waiting(now, wait);
            var ask = new List<int>();
            foreach (var k in _order)
            {
                if (out_ + ask.Count >= most) break;
                if (Covered[k] || _tries[k] >= 2 || _tries[k] > 0 && now - _askedAt[k] < wait) continue;
                _tries[k]++;
                _askedAt[k] = now;
                ask.Add(k);
            }
            return ask;
        }

        /// <summary>Asks out and not yet answered nor given up on.</summary>
        public int Waiting(long now, long wait) => _order.Count(k => !Covered[k] && _tries[k] > 0 && now - _askedAt[k] < wait);

        /// <summary>Pieces not described yet.</summary>
        public int Left => Covered.Count(x => !x);

        public (int X, int Y) Cell(int k) => _cell[k];
    }

    // --- the places where she may rez ---------------------------------------------------------------------------------------

    /// <summary>A parcel where she may rez: its id, name, her right, how soon others' objects go back (minutes, 0 never),
    /// its area; the middle of its cell nearest her (to walk to), how far its nearest edge is and the point of it that's
    /// nearest (for which way), and a place in it for an SLurl or a teleport: its landing point where it has one inside
    /// it, else the middle of its cell nearest the middle of its land (the height there unknown: NaN).</summary>
    public sealed record Zone(int Id, string Name, RezRights.Right Right, int ReturnMinutes, int Area, Vector2 Walk, float Distance, Vector2 Toward, Vector3 Place);

    /// <summary>The parcels where she may rez, nearest first (hers last among those at the same distance).</summary>
    public static List<Zone> Zones(IEnumerable<Parcel> parcels, Func<Parcel, RezRights.Right> right, Vector2 from)
    {
        var zones = new List<Zone>();
        foreach (var p in parcels)
        {
            var r = right(p);
            if (!r.May || p.Bitmap is not { Length: > 0 } bm) continue;
            float best = float.MaxValue;
            Vector2 walk = default, toward = default, sum = default;
            int cells = 0;
            for (int i = 0; i < Per * Per && i / 8 < bm.Length; i++)
            {
                if ((bm[i / 8] & (1 << (i % 8))) == 0) continue;
                cells++;
                var min = new Vector2(i % Per * 4, i / Per * 4);
                sum += min + new Vector2(2, 2);
                var near = Vector2.Clamp(from, min, min + new Vector2(4, 4));
                float d = Vector2.Distance(near, from);
                if (d < best) (best, walk, toward) = (d, min + new Vector2(2, 2), near);
            }
            if (cells == 0) continue;
            var middle = sum / cells;
            Vector2 place = walk;
            float placeBest = float.MaxValue;
            for (int i = 0; i < Per * Per && i / 8 < bm.Length; i++)
            {
                if ((bm[i / 8] & (1 << (i % 8))) == 0) continue;
                var mid = new Vector2(i % Per * 4 + 2, i / Per * 4 + 2);
                float d = Vector2.DistanceSquared(mid, middle);
                if (d < placeBest) (placeBest, place) = (d, mid);
            }
            var landing = p.UserLocation;
            var at = p.Landing == LandingType.LandingPoint && landing != LibreMetaverse.Vector3.Zero && RezRights.Has(bm, landing.X, landing.Y)
                ? new Vector3(landing.X, landing.Y, landing.Z) : new Vector3(place, float.NaN);
            zones.Add(new Zone(p.LocalID, (p.Name ?? "").Trim(), r, Math.Max(0, p.OtherCleanTime), p.Area, walk, best, toward, at));
        }
        return zones.OrderBy(z => MathF.Round(z.Distance)).ThenBy(z => z.Right.Who == RezRights.Who.Owner).ThenBy(z => z.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
