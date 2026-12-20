using System.Reflection;
using System.Runtime.CompilerServices;
using LibreMetaverse;
using Microsoft.Extensions.Logging;

namespace Sojourn.Core.Agents;

/// <summary>
/// Closes the region circuits LibreMetaverse lets go of without closing, so nothing of a region (its capabilities and
/// event queue, its timers, its socket) outlives the session's use of it, or the GridClient a session has given up on.
///
/// LibreMetaverse 3.5.0's Simulator.ConnectAsync, when a region's handshake hasn't come within its login timeout (60 s,
/// after up to 60 s more for UseCircuitCode's acknowledgement), takes the Simulator out of Network.Simulators but leaves
/// it connected, starts its timers and returns true: NetworkManager.Connect hands it back as connected (raising
/// SimConnected), and ChildCapsGuard then set its seed, which started its capabilities and event queue. Out of the list,
/// nothing closes it: not a DisableSimulator, not the network's timeout, not a logout or Shutdown, which close only the
/// listed regions and the current one. It polls the region's event queue through the client's HttpCapsClient, its
/// timers run, it holds its region's shared world (WorldHub keeps a region while a Simulator is attached) and with it
/// the whole GridClient, for as long as the process lives. The blind tester's day of one day (0.1.0.1567): two
/// circuits to Region 13 (a neighbour connected about 09:17 and the guard's reconnect at 09:19:02, neither of which ever
/// shook hands; the crossing into Region 13 at 09:20 made a third, which did) stayed open all day, unseen until the session
/// logged in again at 16:50 and the old client's HttpCapsClient was disposed; from then each of the two event queues
/// failed on it about once a second ("Unable to parse response from ((an address):13015) event queue: Cannot access a
/// disposed object", 23,111 lines in the six hours to the log's end). A region that never answers at all goes the same
/// way (two circuits to Region 24's old host that morning: "Failed to get ACK for UseCircuitCode packet"), without an
/// event queue when it never sent a seed.
///
/// So every Simulator the client makes is noted (weakly: one closed and let go of goes with the garbage), and ChildCapsGuard
/// no longer seeds a circuit its connect returns out of the list. While the session is in a region, a circuit that has
/// been out of LibreMetaverse's list for longer than its login timeout and 10 s more, isn't the current region, never
/// shook hands and is still open (connected, with capabilities, or its timers running) is closed: Disconnect
/// (CloseCircuit to the region; its timers, capabilities and event queue; its socket), or Dispose for timers or
/// capabilities started after a disconnect, and out of the shared world. The wait and the rest are for what out of the
/// list doesn't settle (a review): a crossing or teleport into a neighbour still waiting for its handshake
/// reuses that circuit, and when its own wait runs out LibreMetaverse takes it out of the list though it's current, or
/// about to be once the move's own UseCircuitCode wait (up to the login timeout) is over; a login, crossing or teleport
/// whose handshake times out makes its region current just after taking it out; and LibreMetaverse removes from its
/// list by endpoint, so an older circuit's removal can take out a newer one to the same region that works. No sweep
/// while a crossing is under way. When the session gives a client up (AgentSession.DisposeClientAsync), after the
/// network's shutdown and before the client's disposal (which takes the HttpCapsClient), every circuit still open is
/// closed, whatever it is, and again once any connect still waiting then has run out (twice the login timeout), since
/// a connect that gives up starts its timers only then.
/// Reads Simulator's private _timerCts for "its timers running": recheck on an upgrade (it warns once if it's gone).
/// Written by Claude Opus 5.5.
/// </summary>
public sealed class RegionTeardown
{
    static readonly ConditionalWeakTable<GridClient, RegionTeardown> For = new();
    static readonly FieldInfo? TimersField = typeof(Simulator).GetField("_timerCts", BindingFlags.Instance | BindingFlags.NonPublic);
    static int _warned;

    const int Closing = 1, Closed = 2;   // (0: never closed)

    sealed class Circuit
    {
        public int State;
        public long OutSince;   // Environment.TickCount64 when a sweep first found it out of the list, not current; 0 if not
    }

    readonly ILogger _log;
    readonly Action<Simulator>? _leftWorld;
    readonly long _graceMs;
    // every Simulator LibreMetaverse made for the client, by reference (Simulator's Equals is its endpoint's)
    readonly ConditionalWeakTable<Simulator, Circuit> _made = new();

    RegionTeardown(ILogger log, Action<Simulator>? leftWorld, long graceMs)
    {
        _log = log;
        _leftWorld = leftWorld;
        _graceMs = graceMs;
    }

    /// <param name="leftWorld">takes a closed circuit out of the shared world (WorldHub.Drop)</param>
    public static void Attach(GridClient c, ILogger log, Action<Simulator>? leftWorld = null)
    {
        var t = new RegionTeardown(log, leftWorld, c.Settings.Timing.LoginTimeout + 10_000L);
        For.AddOrUpdate(c, t);
        // raised for every Simulator NetworkManager.Connect makes (the only place LibreMetaverse makes one), once it's listed
        c.Network.SimConnecting += (_, e) => { if (e.Simulator is { } sim) t._made.TryAdd(sim, new Circuit()); };
        if (TimersField == null && Interlocked.Exchange(ref _warned, 1) == 0)
            log.LogWarning("region teardown: LibreMetaverse's Simulator has no _timerCts; timers a circuit starts after it's closed go unseen");
    }

    static bool TimersRunning(Simulator sim) => TimersField?.GetValue(sim) != null;

    static bool Open(Simulator sim) => sim.Connected || sim.Caps != null || TimersRunning(sim);

    /// <summary>Whether LibreMetaverse lists the circuit: read by FindSimulator under its lock and in a copy taken without
    /// it, both by reference. Out only when both miss it: a copy taken during a removal can leave out the last one
    /// listed, and FindSimulator finds only the first circuit to an endpoint.</summary>
    static bool Listed(NetworkManager n, Simulator[] copy, Simulator sim)
    {
        if (ReferenceEquals(n.FindSimulator(sim.IPEndPoint), sim)) return true;
        foreach (var s in copy)
            if (ReferenceEquals(s, sim)) return true;
        return false;
    }

    /// <summary>While the session is in a region: closes, off the caller's thread, every circuit LibreMetaverse has let go
    /// of (the class's notes say which). AgentSession's watchdog calls it every 2 s; it never throws, as the watchdog
    /// ending means logging in again.</summary>
    public static void Sweep(GridClient c)
    {
        try
        {
            if (!For.TryGetValue(c, out var t)) return;
            var n = c.Network;
            if (!n.Connected || n.CurrentSim is not { } current || c.Self.IsCrossing()) return;
            var copy = n.Simulators.ToArray();
            // out of the list while current: a shutdown under way (it empties the list first), or a region that never
            // shook hands, which the watchdog logs in again from
            if (!Listed(n, copy, current)) return;
            long now = Environment.TickCount64;
            foreach (var (sim, circuit) in t._made)
            {
                if (ReferenceEquals(sim, current) || Listed(n, copy, sim))
                {
                    circuit.OutSince = 0;
                    continue;
                }
                if (circuit.OutSince == 0) circuit.OutSince = now;
                if (now - circuit.OutSince > t._graceMs && !sim.HandshakeComplete && circuit.State != Closing && Open(sim))
                    _ = Task.Run(() => CloseOne(sim, circuit, "out of LibreMetaverse's list", t._log, t._leftWorld));
            }
        }
        catch (Exception e) { (For.TryGetValue(c, out var t) ? t._log : null)?.LogDebug(e, "region teardown sweep"); }
    }

    /// <summary>The session has given the client up and its network is shut down: every circuit still open is closed
    /// before the client's disposal, and again once a connect still waiting now has run out. (The second look holds the
    /// circuits only weakly, not the client: one still connecting holds that itself.)</summary>
    public static async Task CloseAllAsync(GridClient c)
    {
        if (!For.TryGetValue(c, out var t)) return;
        var (made, log) = (t._made, t._log);
        await CloseOpenAsync(made, TimeSpan.FromSeconds(5), "as the session gave the client up", log, t._leftWorld).ConfigureAwait(false);
        var later = TimeSpan.FromMilliseconds(2.0 * c.Settings.Timing.LoginTimeout) + TimeSpan.FromSeconds(10);
        _ = Task.Delay(later).ContinueWith(_ => CloseOpenAsync(made, TimeSpan.FromSeconds(10), "after the session gave the client up", log, null),
            TaskScheduler.Default);
    }

    static async Task CloseOpenAsync(ConditionalWeakTable<Simulator, Circuit> made, TimeSpan bound, string why, ILogger log,
        Action<Simulator>? leftWorld)
    {
        var open = new List<Task>();
        foreach (var (sim, circuit) in made)
            if (circuit.State != Closing && Open(sim))
                open.Add(Task.Run(() => CloseOne(sim, circuit, why, log, leftWorld)));
        if (open.Count > 0) await Task.WhenAny(Task.WhenAll(open), Task.Delay(bound)).ConfigureAwait(false);
    }

    /// <summary>Closes one circuit (blocking: its event queue and timers are each given up to 2 s to stop). Dispose only
    /// for one not connected (its timers started, or its capabilities set, after a disconnect: its connect is over),
    /// since it takes the handshake's event, which a connect waits on.</summary>
    static void CloseOne(Simulator sim, Circuit circuit, string why, ILogger log, Action<Simulator>? leftWorld)
    {
        int was = Interlocked.Exchange(ref circuit.State, Closing);
        if (was == Closing) return;
        try
        {
            var caps = sim.Caps;
            var what = new List<string>();
            if (sim.Connected) what.Add("connected");
            if (caps?.IsEventQueueRunning == true) what.Add("its event queue polling");
            else if (caps != null) what.Add("its capabilities");
            if (TimersRunning(sim)) what.Add("its timers running");
            if (sim.Connected) sim.Disconnect(true);   // CloseCircuit; its timers, capabilities and event queue; its socket
            else sim.Dispose();                        // its timers and capabilities
            sim.Caps = null;
            leftWorld?.Invoke(sim);
            if (caps != null) _ = RecheckAsync(caps);
            string where = (sim.Name is { Length: > 0 } n ? n + " " : "") + $"({sim.IPEndPoint})" +
                           (sim.Handle != 0 ? $" at {sim.Handle >> 40},{(sim.Handle & 0xffffffff) >> 8}" : "");
            log.LogInformation("region circuit {Where} left open {Why}{Shake}: {What}; closed{Again}",
                where, why, sim.HandshakeComplete ? "" : " (it never shook hands)",
                what.Count > 0 ? string.Join(", ", what) : "nothing running", was == Closed ? " again" : "");
        }
        catch (Exception e) { log.LogDebug(e, "region teardown"); }
        finally { Volatile.Write(ref circuit.State, Closed); }
    }

    /// <summary>A seed answer already on its way as the capabilities closed still starts their event queue (Caps doesn't
    /// look), on a circuit no longer connected, where LibreMetaverse polls again at once after every answer.</summary>
    static async Task RecheckAsync(Caps caps)
    {
        await Task.Delay(10_000).ConfigureAwait(false);
        try { if (caps.IsEventQueueRunning) caps.Disconnect(true); }
        catch { }
    }
}
