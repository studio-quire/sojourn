using LibreMetaverse;
using Microsoft.Extensions.Logging;
using Sojourn.Core.World;

namespace Sojourn.Core.Agents;

/// <summary>
/// Looks once a second whether what I sit on is whole in our world model: the prim my avatar is parented to in the
/// current region and the prims up to its root, each there, with its own id, and found by it. When it isn't for two
/// looks running, says so in the log and asks the region for it again (and for the parts it last had here), a few times
/// with some space between, then says whether it came back. Without it the seat has no name and can't be touched or
/// found for as long as I ride through that region.
///
/// Whether I sit at all is only the region's word on my avatar (its ParentID there): 0 means I stood up or was unseated,
/// and nothing is mended.
///
/// After the blind tester's horse was lost on one crossing of many: its movement had come before its full
/// update, which <see cref="RegionWorld.MapById"/> now puts right as the full update comes. This is for whatever else
/// can lose a seat, and its lines say which it was: "its movement came before its full update" is that case, put right;
/// "took away" is the region's own kill. SOJOURN_TEST_SEAT_LOSS=REGION:gone,unmapped stages losses in that region, one
/// each time the seat has been whole for 6 s (tools/crossing.py --lose-seat). Claude Opus 5.6.
/// </summary>
public sealed class SeatWatch(AgentSession s)
{
    const int ArrivalMs = 3000;   // a crossing's seat often comes 1 to 2.5 s after my avatar: not missing yet
    static readonly int[] AskAgainMs = [2000, 4000, 8000, 15000];   // after each asking but the last

    /// <summary>The seat as it last was whole in the current region: its root, name, and every prim's local id.</summary>
    sealed record Whole(string Name, List<uint> Locals, long At);
    /// <summary>A region's kill that took what I sat on, held until the next look says what became of me. Named: how many
    /// things the kill named.</summary>
    sealed record Kill(ulong Region, long At, uint Root, string Name, List<uint> Locals, int Named, bool Said = false);

    (ulong Region, uint Seat) _on;
    Whole? _whole;
    volatile Kill? _kill;
    /// <summary>The last seat seen whole, kept after standing: OpenSim stands the rider up before it sends the kill.</summary>
    volatile Kill? _last;
    long _lookedAt, _arrivedAt, _wholeSince, _badSince, _askedAt;
    int _bad, _asked;

    /// <summary>Called once per login's GridClient (AgentSession.WireEvents).</summary>
    public void Wire(GridClient c)
    {
        // raised before LibreMetaverse takes the prims out, so the linkset can still be read
        c.Objects.KillObjects += (_, e) => s.Guard("seat watch kill", () =>
        {
            if (s.World.Region(s.GridKey, e.Simulator.Handle) is not { } w || w.AvatarById(c.Self.AgentID) is not { } me) return;
            bool Taken(uint local) => Array.IndexOf(e.ObjectLocalIDs, local) >= 0;
            if (me.ParentID == 0)
            {
                long at = Environment.TickCount64;
                if (_last is { } l && l.Region == w.Handle && at - l.At < 5000 && Taken(l.Root)) _kill = l with { At = at, Named = e.ObjectLocalIDs.Length };
                return;
            }
            var chain = Chain(w, me.ParentID);
            if (!chain.Any(Taken)) return;
            w.Prims.TryGetValue(chain[^1], out var root);
            _kill = new Kill(w.Handle, Environment.TickCount64, chain[^1], root?.Properties?.Name ?? "", Locals(w, chain), e.ObjectLocalIDs.Length);
        });
    }

    /// <summary>On the session's clock (10 Hz).</summary>
    public void Tick(GridClient c)
    {
        long now = Environment.TickCount64;
        if (now - _lookedAt < 1000) return;
        _lookedAt = now;
        // mid-crossing the region still current may be the one being left
        if (c.Self.IsCrossing() || s.Region is not { } w || w.AvatarById(c.Self.AgentID) is not { } me) return;
        SayKill(w, me, now);
        if (_on != (w.Handle, me.ParentID))
        {
            if (_asked > 0 && _on.Region == w.Handle)
                s.Log.LogInformation("the seat: {Now} while local {Seat} was missing; not looked for any more", me.ParentID == 0 ? "off it" : "on another", _on.Seat);
            if (_on.Region != w.Handle) _arrivedAt = now;
            _on = (w.Handle, me.ParentID);
            _whole = null;
            Reset();
        }
        if (me.ParentID == 0) return;

        var chain = Chain(w, me.ParentID);
        string? wrong = Wrong(w, chain);
        if (wrong == null) { Good(w, chain, now); return; }
        _wholeSince = 0;
        if (_bad++ == 0) { _badSince = now; return; }   // (one just sat on may still be on its way)
        if (now - _arrivedAt < ArrivalMs) return;
        if (_asked > AskAgainMs.Length || _asked > 0 && now - _askedAt < AskAgainMs[_asked - 1]) return;
        Ask(c, w, chain, wrong, now);
    }

    void Reset() => (_bad, _asked, _badSince, _wholeSince) = (0, 0, 0, 0);

    /// <summary>The local ids from what I sit on up to its root, the last perhaps not there.</summary>
    static List<uint> Chain(RegionWorld w, uint seat)
    {
        var chain = new List<uint> { seat };
        while (chain.Count < 8 && w.Prims.TryGetValue(chain[^1], out var p) && p.ParentID != 0 && !w.Avatars.ContainsKey(p.ParentID)) chain.Add(p.ParentID);
        return chain;
    }

    /// <summary>What's wrong with the first of them that isn't whole, in the log's words; null when all are.</summary>
    static string? Wrong(RegionWorld w, List<uint> chain)
    {
        foreach (var local in chain)
        {
            string which = local == chain[0] ? "it" : $"its root, local {local},";
            if (!w.Prims.TryGetValue(local, out var p)) return $"{which} isn't here";
            if (p.ID == UUID.Zero) return $"{which} is here without its id (only its movement has come)";
            if (w.PrimById(p.ID) != p) return $"{which} can't be found by its id";
        }
        return null;
    }

    static List<uint> Locals(RegionWorld w, List<uint> chain)
    {
        var all = new HashSet<uint>(chain);
        foreach (var (local, p) in w.Prims) if (p.ParentID == chain[^1]) all.Add(local);
        return all.ToList();
    }

    static string Named(string name, int parts) => $"{(name.Length > 0 ? $"\"{name}\"" : "unnamed")}, {parts} part{(parts == 1 ? "" : "s")}";

    void SayKill(RegionWorld w, Avatar me, long now)
    {
        // (the region left behind takes a ride away at every crossing: only the current one's kill is worth a line)
        if (_kill is not { Said: false } k || k.Region != w.Handle || now - k.At > 10_000) return;
        _kill = k with { Said = true };
        s.Log.LogInformation("the seat: {Region} took away what I sat on {Ago} ms ago: root local {Root}, {What}, in a kill of {Named}; now {Now}",
            w.Name, now - k.At, k.Root, Named(k.Name, k.Locals.Count), k.Named, me.ParentID == 0 ? "off it" : $"still seated, on local {me.ParentID}");
    }

    void Good(RegionWorld w, List<uint> chain, long now)
    {
        var root = w.Prims.GetValueOrDefault(chain[^1]);
        if (root == null) return;
        if (_asked > 0)
        {
            // its other parts may come a moment later
            int here = _whole?.Locals.Count(w.Prims.ContainsKey) ?? 0, had = _whole?.Locals.Count ?? 0;
            if (here < had && now - _askedAt < 3000) return;
            s.Log.LogInformation("the seat: back after {Ms} ms, asked for {Times}: local {Seat} in {Region}{Parts}", now - _badSince,
                _asked == 1 ? "once" : $"{_asked} times", _on.Seat, w.Name, had > 0 ? $", {here} of its {had} parts" : "");
            // made anew, it has no name until its properties are asked again
            _ = s.Objects.FetchAsync(w, [root], TimeSpan.FromSeconds(5), CancellationToken.None);
        }
        else if (_whole == null && w.CameLate(root))
            s.Log.LogInformation("the seat: in {Region} its movement came before its full update; found by its id again since that came", w.Name);
        if (_wholeSince == 0) { Reset(); _wholeSince = now; }
        if (_whole == null || now - _whole.At > 10_000 || _whole.Name.Length == 0)
            _whole = new Whole(root.Properties?.Name ?? "", Locals(w, chain), now);
        _last = new Kill(w.Handle, now, root.LocalID, _whole.Name, _whole.Locals, 0);
        if (_losses.Count > 0 && now - _wholeSince > 6000 && w.Name == TestRegion) Lose(w, chain, _losses.Dequeue());
    }

    void Ask(GridClient c, RegionWorld w, List<uint> chain, string wrong, long now)
    {
        _askedAt = now;
        _asked++;
        // what isn't found by its id only needs putting in the map; asked for all the same, in case that isn't all
        foreach (var local in chain) if (w.Prims.TryGetValue(local, out var p)) w.MapById(p);
        var kill = _kill is { } k && k.Region == w.Handle && now - k.At < 60_000 ? k : null;
        _whole ??= kill is { } had ? new Whole(had.Name, had.Locals, had.At) : null;
        var ask = chain.Concat(_whole?.Locals ?? []).Distinct().Take(255).ToList();   // (a packet's block count is a byte)
        if (_asked == 1)
            s.Log.LogInformation("the seat: seated on local {Seat} in {Region}, but {Wrong}; {Kill}; {Whole}; asked for again, {Count} prims",
                _on.Seat, w.Name, wrong, kill != null ? $"the region took it away {now - kill.At} ms ago" : "no kill for it seen",
                _whole is { } was ? $"last whole {(now - was.At) / 1000} s ago, {Named(was.Name, was.Locals.Count)}" : "never whole here", ask.Count);
        else
            s.Log.LogInformation("the seat: still, {Wrong}; asked again ({N} of {Most}{Last})", wrong, _asked, AskAgainMs.Length + 1,
                _asked > AskAgainMs.Length ? ", the last time" : "");
        if (w.Simulators.FirstOrDefault(x => ReferenceEquals(x.Client, c)) is { Connected: true } sim) c.Objects.RequestObjects(sim, ask);
    }

    // --- staged losses, for tests ---

    static readonly string[] Test = (Environment.GetEnvironmentVariable("SOJOURN_TEST_SEAT_LOSS") ?? "").Split(':');
    static string TestRegion => Test[0];
    readonly Queue<string> _losses = new(Test.Length > 1 ? Test[1].Split(',') : []);

    void Lose(RegionWorld w, List<uint> chain, string how)
    {
        s.Log.LogInformation("the seat: lost for a test ({How})", how);
        if (how == "gone") w.RemoveObject(chain[^1]);
        else foreach (var local in chain) if (w.Prims.TryGetValue(local, out var p)) w.GlobalToLocal.TryRemove(p.ID, out _);
    }
}
