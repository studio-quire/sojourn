using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using LibreMetaverse;
using LibreMetaverse.Messages.Linden;
using LibreMetaverse.Packets;
using LibreMetaverse.StructuredData;
using Microsoft.Extensions.Logging;

namespace Sojourn.Core.Agents;

/// <summary>
/// Makes region crossings hold, around what LibreMetaverse gets wrong when the agent moves into a region it already has
/// a (child) circuit to, which is every walk, flight or ride across a border.
///
/// Sessions run with LibreMetaverse 3.5.0's AgentSettings.FastRegionCrossing (AgentSession.NewClient): a crossing into
/// a neighbour whose circuit is up and has shaken hands goes straight to CompleteAgentMovement, keeps the region's
/// capabilities and event queue when the crossing brings the seed it already had, and keeps the appearance state, as
/// the viewer's process_crossed_region does (NetworkManager.ReuseCircuitForMoveIn, Simulator.SetSeedCaps). Until 3.5.0
/// every crossing went what's called the slow way below: UseCircuitCode again on the circuit it already had (3), the
/// handshake flag cleared (2), the region's capabilities and event queue started again, and a fresh appearance pass
/// (which Look turns off anyway). None of that was why a region let go of the blind tester's train at some borders and
/// its script ran its sit handling again: on 1275 all 82 crossings of her ride went the viewer's way and 3 still did
/// (2026-11-28). Each crossing logs which way it went (<see cref="SaidWay"/>) and its moments (<see cref="TimingsAsync"/>).
/// A crossing that keeps the capabilities asks the seed for them again, as the viewer does (<see cref="SecondGrantAsync"/>).
///
/// 1. Its crossing state machine (AgentManager.RegionCrossing.cs) calls Network.Connect, which sends
///    CompleteAgentMovement, makes the region current and only then waits for the reply. Up to 3.2.0 a region that
///    answered quickly (always on a local grid, possible on the main grid) had its AgentMovementComplete dropped, the
///    machine "recovered" into the old region 30 s on and the session was lost. The guard took the missed step itself
///    until 3.5.0, which records the early reply and completes on it (upstream 8c357619, EarlyMovementComplete); taking
///    the step here as well would be a second Completed, refused by the machine as an invalid transition, so it's left
///    to LibreMetaverse.
/// 2. The slow way clears the circuit's handshake flag and waits for a RegionHandshake that the region sent once, when
///    the circuit opened, and doesn't send again. Until the flag is back, LibreMetaverse sends no AgentUpdate at all
///    (SendManualUpdate), so the region keeps the last controls (a flight carries on over the water) and the session's
///    watchdog, which wants a handshaken region, logs in afresh after 30 s. Once the region has answered the
///    CompleteAgentMovement, the guard restores the flag for a circuit that did complete its handshake. Fast crossings
///    never clear it, so this is only for a crossing that goes the slow way: into a circuit whose flag was already
///    down, which fast crossing won't reuse (a teleport into a neighbour already connected clears it too).
/// 3. The slow way also sends UseCircuitCode again on the circuit it already has and blocks, for up to 60 s (the login
///    timeout), until the region acknowledges it; only then does CompleteAgentMovement go out. The viewer never sends
///    UseCircuitCode on a crossing (process_crossed_region sends CompleteAgentMovement and nothing else). On the main
///    grid, 2026-11-01, a region didn't acknowledge it (nor LibreMetaverse's three resends) while the blind tester rode
///    a train over its border: the crossing waited the whole minute, the region never got the agent, the train's
///    script stopped with "Driver missing!" and the session lost its region and logged in again. So for a region whose
///    circuit is already up, the guard lets the wait go at once (the acknowledgement's own event, by reflection), and
///    CompleteAgentMovement follows within milliseconds, as from the viewer. A fast crossing sends no UseCircuitCode,
///    so it's left alone; a teleport's TeleportFinish into a neighbour already connected still goes through the same
///    Connect and wait (3.5.0 leaves teleports as they were). Recheck on an upgrade.
/// 4. A crossing that arrives while the machine is still busy with the last one (a vehicle over a corner, two
///    borders seconds apart, the first region's reply slow) is ignored by it, so the agent never moves into the
///    region the vehicle carried it to. The guard ends the stale crossing and lets the new one begin, as the viewer
///    simply answers the newest CrossedRegion. The stale region's reply may still come after that: the new crossing
///    started from that region, so LibreMetaverse took it for the old region refusing the agent, "recovered" into it
///    and dropped the new region's circuit, and the session lost its region 30 s on (staged on the local grid,
///    tools/crossing.py --corner). So for 30 s, or until the agent crosses or teleports into it again, a reply from a
///    superseded crossing's region is dropped before LibreMetaverse sees it (<see cref="LateReply"/>, called by
///    TeleportWatch's handler for the reply). 3.5.0's machine still refuses a crossing while one is under way (only a
///    Recovering one is cancelled, BeginRegionCrossing) and still reads a reply from the region a crossing started
///    from as that region refusing the agent (NotifyMovementComplete), so this stays.
/// A crossing that fails anyway (no answer for 30 s) is logged and told to the person, with what usually follows; if the
/// region left current doesn't take the agent back, the session's watchdog logs in again (<see cref="Lost"/>).
/// For testing: SOJOURN_CROSSING_GUARD=0 turns 3 and 4 off; with it off, SOJOURN_CROSSING_NOACK=MS holds each crossing MS
/// ms before it connects, as the unacknowledged wait did, so what that does to a seated crossing shows on a local grid.
/// SOJOURN_ARRIVAL_DELAY_MS (TeleportWatch) holds every reply, heard late here too, so a second crossing can come while
/// the first waits (4). SOJOURN_FAST_CROSSING=0 (AgentSession) has every crossing go the slow way, as up to 3.2.0.
/// SOJOURN_TEST_CHILD_CAPS=A,B takes those out of a kept grant as a crossing moves in, as Second Life's neighbour grant
/// lacks some (OpenSim grants the same either way), so the second grant has to bring them back (SecondGrantAsync); "!A"
/// keeps A out of every second grant too, as a capability some regions grant and others don't.
/// Written by Claude Opus 5.5 (1 and 2 2026-10-21; 3 and 4 2026-11-01; for 3.5.0's fast crossing 2026-11-28).
/// </summary>
public sealed class CrossingGuard
{
    readonly GridClient _c;
    readonly ILogger _log;
    readonly ConcurrentDictionary<Simulator, long> _completeAt = new();
    readonly ConcurrentDictionary<Simulator, bool> _handshaken = new();
    readonly ConcurrentDictionary<Simulator, bool> _up = new();   // Connect returned for it: a circuit that's up
    readonly Action<string>? _tell;
    volatile Target? _target;                                     // the newest crossing the grid asked for
    readonly ConcurrentDictionary<IPEndPoint, long> _superseded = new();   // regions whose crossing a newer one ended, when
    static readonly ConditionalWeakTable<GridClient, CrossingGuard> Guards = new();

    /// <param name="Circuit">the region's Simulator as the crossing began (null: no circuit there yet), with its
    /// capabilities then and why LibreMetaverse will move in on it the slow way (null: the fast way)</param>
    sealed record Target(IPEndPoint Ep, ulong Handle, Simulator? Circuit, Caps? CapsThen, string? SlowWhy, long HeardTs)
    {
        public volatile string? Name;   // once its circuit is known: a failed crossing has dropped it by the time it's said
        public int Said;                // its way logged (SaidWay), once
        public long MovedTs, ReplyTs;   // Stopwatch timestamps: made current (CompleteAgentMovement just sent), its reply
    }

    static readonly ConcurrentQueue<Target> Heard = new();   // the last few crossings, as their CrossedRegion reached us

    /// <summary>The crossing whose CrossedRegion reached us between <paramref name="from"/> and <paramref name="to"/>
    /// (Stopwatch timestamps) nearest <paramref name="near"/>, any session's: its region and when; null if none. For
    /// Access's PoolWatch, which reads a pool stall during a crossing whatever its spacing: CrossedRegion goes through the
    /// pool, so one held by a stall reaches us only as the stall clears.</summary>
    public static (string Region, long HeardTs)? HeardBetween(long from, long to, long near)
    {
        (string, long)? found = null;
        foreach (var t in Heard)
            if (t.HeardTs >= from && t.HeardTs <= to && (found is not { } f || Math.Abs(t.HeardTs - near) < Math.Abs(f.Item2 - near)))
                found = (t.Name ?? (t.Circuit?.Name is { Length: > 0 } n ? n : t.Ep.ToString()), t.HeardTs);
        return found;
    }

    readonly ConcurrentQueue<(long Ts, bool Take)> _keyChanges = new();   // ScriptControlChanges as they came (Stopwatch)
    static readonly FieldInfo? LastCamera = typeof(AgentManager.AgentMovement).GetField("LastCameraCenter", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo? DupCount = typeof(AgentManager.AgentMovement).GetField("duplicateCount", BindingFlags.Instance | BindingFlags.NonPublic);

    static readonly bool On = Environment.GetEnvironmentVariable("SOJOURN_CROSSING_GUARD") != "0";
    static readonly int NoAckMs = int.TryParse(Environment.GetEnvironmentVariable("SOJOURN_CROSSING_NOACK"), out var ms) ? ms : 0;

    static readonly FieldInfo? Current = typeof(AgentManager).GetField("_currentCrossing", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo? Handshake = typeof(Simulator).GetField("handshakeComplete", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo? AckField = typeof(Simulator).GetField("GotUseCircuitCodeAck", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo? StateLock = typeof(AgentManager).GetField("_stateLock", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly MethodInfo? LmvCrossed = typeof(AgentManager).GetMethod("CrossedRegionEventHandler", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo? UdpThrottleField = typeof(NetworkManager).GetField("_udpThrottle", BindingFlags.Instance | BindingFlags.NonPublic);

    static int _floorRaised;

    CrossingGuard(GridClient c, ILogger log, Action<string>? tell)
    {
        _c = c;
        _log = log;
        _tell = tell;
    }

    /// <summary><paramref name="tell"/>: the person's notice, for a crossing that failed.</summary>
    public static void Attach(GridClient c, ILogger log, Action<string>? tell = null)
    {
        var g = new CrossingGuard(c, log, tell);
        Guards.AddOrUpdate(c, g);
        g.WrapCrossedRegion();
        g.UnthrottleEventQueues();
        if (Interlocked.Exchange(ref _floorRaised, 1) == 0 && PoolLag.RaiseFloor() is var (before, now) && now != before)
            log.LogInformation("region crossing guard: the thread pool's floor raised from {Before} threads to {Now}, so a crossing's work doesn't wait for more", before, now);
        PoolLag.Start();
        Paging.Start();
        if (CapsMap == null) log.LogWarning("region crossing guard: LibreMetaverse's Caps has no _Caps; a crossing that keeps a neighbour's capabilities can't take the region's second grant");
        // a teleport into a neighbour already connected meets the same wait (3); the catch-all handler runs on its own
        // task beside LibreMetaverse's, which is blocked in Connect meanwhile
        c.Network.RegisterEventCallback("", (name, msg, _) =>
        {
            if (name != "TeleportFinish" || msg is not TeleportFinishMessage tf) return;
            g.NoteGrant(c.Network.CurrentSim);
            g._superseded.Clear();   // (a teleport's reply is never a stale crossing's)
            g.Release(new IPEndPoint(tf.IP, tf.Port), "teleport");
        });
        c.Network.SimConnected += (_, e) =>
        {
            if (e.Simulator != null) g._up[e.Simulator] = true;
            g.UnthrottleOutgoing();   // (made at the session's first circuit, again after a login afresh)
        };
        c.Self.RegionCrossed += (_, e) => { if (e.NewSimulator == null) g.Failed(); };
        c.Objects.AvatarUpdate += (_, e) =>
        {
            g.AvatarSent(e.Simulator, e.Avatar.ID);
            if (e.Avatar.ID == c.Self.AgentID && e.Simulator != null) g.SeatFrom(e.Simulator, e.Avatar);
        };
        c.Objects.ObjectUpdate += (_, e) => g.SeatSeen(e.Simulator, e.Prim);
        c.Objects.TerseObjectUpdate += (_, e) => g.SeatSeen(e.Simulator, e.Prim);
        c.Network.RegisterCallback(PacketType.ScriptControlChange, (_, e) =>
        {
            if (e.Packet is not ScriptControlChangePacket p) return;
            long now = Stopwatch.GetTimestamp();
            foreach (var d in p.Data)
            {
                g._keyChanges.Enqueue((now, d.TakeControls));
                while (g._keyChanges.Count > 16) g._keyChanges.TryDequeue(out (long, bool) _);
            }
        }, false);
        c.Network.RegisterCallback(PacketType.AgentMovementComplete, (_, e) =>
        {
            if (e.Simulator is not { } sim) return;
            if (g._target is { ReplyTs: 0 } t && t.Ep.Equals(sim.IPEndPoint)) t.ReplyTs = Stopwatch.GetTimestamp();
            // (test) a reply held back is heard late here too, as LibreMetaverse hears it (TeleportWatch.WireReply)
            if (TeleportWatch.ArrivalDelayMs > 0)
                _ = Task.Delay(TeleportWatch.ArrivalDelayMs).ContinueWith(_ => g._completeAt[sim] = Environment.TickCount64);
            else g._completeAt[sim] = Environment.TickCount64;
        }, false);
        c.Network.RegisterCallback(PacketType.RegionHandshake, (_, e) =>
        {
            if (e.Simulator != null) g._handshaken[e.Simulator] = true;
        }, false);
        c.Network.SimChanged += (_, _) =>
        {
            // SimChanged fires inside Network.Connect: a crossing is still Connecting then (a login or teleport isn't)
            if (c.Network.CurrentSim is not { } sim || !c.Self.IsCrossing()) return;
            if (g._target is { } t && t.Ep.Equals(sim.IPEndPoint))
            {
                if (t.MovedTs == 0) t.MovedTs = Stopwatch.GetTimestamp();
                if (sim.Name is { Length: > 0 } n) t.Name = n;
                g.SaidWay(t, sim);
                _ = g.TimingsAsync(t);
            }
            _ = g.WatchAsync(sim, Environment.TickCount64);
        };
        c.Network.SimDisconnected += (_, e) =>
        {
            g._completeAt.TryRemove(e.Simulator, out long _);
            g._handshaken.TryRemove(e.Simulator, out bool _);
            g._up.TryRemove(e.Simulator, out bool _);
            g._avatarAt.TryRemove(e.Simulator.Handle, out long _);
        };
    }

    // ---------- 3 and 4: a crossing's start ----------

    /// <summary>LibreMetaverse's own CrossedRegion handler, called by ours once the guard has looked (4 has to come
    /// before the machine refuses the crossing as busy).</summary>
    void WrapCrossedRegion()
    {
        if (LmvCrossed == null)
        {
            _log.LogWarning("region crossing guard: LibreMetaverse has no CrossedRegionEventHandler; crossings start unguarded");
            return;
        }
        Caps.EventQueueCallback lmv;
        try { lmv = (Caps.EventQueueCallback)Delegate.CreateDelegate(typeof(Caps.EventQueueCallback), _c.Self, LmvCrossed); }
        catch (ArgumentException e) { _log.LogWarning("region crossing guard: {Msg}", e.Message); return; }
        _c.Network.UnregisterEventCallback("CrossedRegion", lmv);
        _c.Network.RegisterEventCallback("CrossedRegion", (name, msg, sim) =>
        {
            long heard = Stopwatch.GetTimestamp();
            try
            {
                if (msg is CrossedRegionMessage m)
                {
                    NoteGrant(_c.Network.CurrentSim);   // (the region she's leaving, granted to her as its agent)
                    var ep = new IPEndPoint(m.IP, m.Port);
                    var circuit = _c.Network.FindSimulator(ep);
                    var slowWhy = SlowWhy(circuit);
                    _target = new Target(ep, m.RegionHandle, circuit, circuit?.Caps, slowWhy, heard) { Name = circuit?.Name is { Length: > 0 } n ? n : null };
                    Heard.Enqueue(_target);
                    while (Heard.Count > 8) Heard.TryDequeue(out _);
                    _superseded.TryRemove(ep, out long _);   // back into it: its reply is wanted again
                    if (On) Supersede(ep);
                    if (slowWhy != null) Release(ep, "crossing");   // (the fast way sends no UseCircuitCode, so nothing waits)
                }
            }
            catch (Exception e) { _log.LogWarning("region crossing guard: {Msg}", e.Message); }
            if (!On && NoAckMs > 0)
            {
                // (test) as LibreMetaverse's own wait did when the region didn't acknowledge: nothing goes out till then
                _log.LogWarning("crossing: held {Ms} ms before connecting (SOJOURN_CROSSING_NOACK)", NoAckMs);
                Thread.Sleep(NoAckMs);
            }
            lmv(name, msg, sim);
        });
    }

    /// <summary>4: a crossing still under way into another region than this one ends, so the machine takes this one.</summary>
    void Supersede(IPEndPoint ep)
    {
        if (!_c.Self.IsCrossing() || Current?.GetValue(_c.Self) is not { } crossing || StateLock?.GetValue(_c.Self) is not SemaphoreSlim gate) return;
        var t = crossing.GetType();
        if (t.GetField("EndPoint")?.GetValue(crossing) is IPEndPoint was && was.Equals(ep)) return;   // the same one again
        if (t.GetField("State") is not { } stateField || !gate.Wait(1000)) return;
        try
        {
            if (!_c.Self.IsCrossing()) return;
            var state = stateField.GetValue(crossing);
            stateField.SetValue(crossing, AgentManager.CrossingState.Failed);
            (t.GetField("WorkCts")?.GetValue(crossing) as CancellationTokenSource)?.Cancel();
            if (t.GetField("EndPoint")?.GetValue(crossing) is IPEndPoint stale) _superseded[stale] = Environment.TickCount64;
            _log.LogInformation("crossing into {Ep} while the last one was still {State}: that one ended, this one begins", ep, state);
        }
        finally { gate.Release(); }
    }

    /// <summary>4: an arrival reply (AgentMovementComplete) from a region whose crossing a newer one ended, come after
    /// that: true (logged) when it's to be dropped, as the agent has moved on. Not once the region is current again.</summary>
    public static bool LateReply(GridClient c, Simulator? sim)
    {
        if (sim == null || !Guards.TryGetValue(c, out var g) || !g._superseded.TryGetValue(sim.IPEndPoint, out long at)) return false;
        if (Environment.TickCount64 - at > 30_000 || ReferenceEquals(c.Network.CurrentSim, sim))
        {
            g._superseded.TryRemove(sim.IPEndPoint, out long _);
            return false;
        }
        g._log.LogInformation("crossing: {Region}'s arrival reply came after the crossing into it was ended by a newer one; dropped",
            sim.Name is { Length: > 0 } n ? n : sim.IPEndPoint.ToString());
        return true;
    }

    /// <summary>Why a crossing into <paramref name="circuit"/> will go the slow way, or null for the fast way: what
    /// NetworkManager.ReuseCircuitForMoveIn (internal) asks once the crossing machine connects, a moment after
    /// CrossedRegion.</summary>
    string? SlowWhy(Simulator? circuit) =>
        circuit == null ? "no circuit there yet"
        : !_c.Settings.Agent.FastRegionCrossing ? "fast crossing off"
        : !circuit.Connected ? "its circuit wasn't up"
        : !circuit.HandshakeComplete ? "its circuit hadn't shaken hands"
        : null;

    /// <summary>Which way a crossing went, once, as the region becomes current inside Network.Connect (its
    /// capabilities are settled by then: SetCurrentSim sets the seed before SimChanged): on the circuit as it was, as the
    /// viewer does, or the slow way; and whether its capabilities and event queue were kept. For reading the main
    /// grid's logs, where nothing else shows it.</summary>
    void SaidWay(Target t, Simulator sim)
    {
        if (Interlocked.Exchange(ref t.Said, 1) == 1) return;
        string way = t.Circuit == null || !ReferenceEquals(t.Circuit, sim) ? "on a new circuit (none there as it began)"
            : t.SlowWhy is { } why ? $"the slow way ({why})"
            : "on its circuit as it was, as the viewer does";
        bool kept = t.CapsThen != null && ReferenceEquals(sim.Caps, t.CapsThen);
        string caps = t.CapsThen == null ? "capabilities fetched (it had none yet)"
            : kept ? "capabilities kept"
            : _c.Settings.Agent.FastRegionCrossing ? "capabilities started again (the crossing brought another seed)"
            : "capabilities started again";
        string name = sim.Name is { Length: > 0 } n ? n : t.Ep.ToString();
        _log.LogInformation("crossing into {Region}: {Way}; {Caps}", name, way, caps);
        if (kept) _ = SecondGrantAsync(sim, t.CapsThen!, name, t);
    }

    // ---------- the event queues' polls, and the seat's arrival ----------

    /// <summary>Every region's event queue polls with LibreMetaverse 3.5.0's rate limit for them opened wide (CapsRateLimiter's
    /// EventQueue bucket: 3 at once, 2 a second more, shared by all of them; now 20 and 20), as the viewer's LLEventPoll isn't limited.
    /// A crossing's CrossedRegion comes on the old region's poll, and approaching a border that poll returns with the
    /// next neighbours' events while the new neighbours start theirs, so its next poll could wait its turn and the
    /// crossing with it: on the blind tester's ride of 2026-11-29 the train was in Immidae 2 s before her CrossedRegion
    /// reached us, and its script started over there as at a sit (at Perizoma just before, the same second, and no
    /// restart). Whether that wait was the bucket isn't known; the seat's line in each crossing's timing says how far
    /// behind its seat she was.</summary>
    void UnthrottleEventQueues()
    {
        try
        {
            if (typeof(CapsRateLimiter).GetField("_limiters", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(_c.CapsRateLimiter)
                is not Dictionary<CapsCategory, System.Threading.RateLimiting.RateLimiter> all || !all.TryGetValue(CapsCategory.EventQueue, out var was))
            {
                _log.LogWarning("region crossing guard: LibreMetaverse's caps rate limiter has no EventQueue bucket to open; event queues stay limited");
                return;
            }
            all[CapsCategory.EventQueue] = new System.Threading.RateLimiting.TokenBucketRateLimiter(new System.Threading.RateLimiting.TokenBucketRateLimiterOptions
            {
                // (still a bound on a region whose queue answers at once over and over, far above a ride's bursts)
                TokenLimit = 20, TokensPerPeriod = 20, ReplenishmentPeriod = TimeSpan.FromSeconds(1), QueueLimit = 20,
                QueueProcessingOrder = System.Threading.RateLimiting.QueueProcessingOrder.OldestFirst, AutoReplenishment = true,
            });
            was.Dispose();
        }
        catch (Exception e) { _log.LogWarning("region crossing guard: the event queues' rate limit couldn't be opened ({Msg})", e.Message); }
    }

    int _outgoingSaid;

    /// <summary>LibreMetaverse's own limit on the UDP it sends (UdpThrottle, its token buckets at the rates the agent
    /// asks regions to send at) taken away, as the viewer sends unlimited. Every AgentThrottle.Set, one each time a region
    /// connects, has it make new buckets and dispose the old, and its one sending loop, when it was waiting on an old
    /// bucket for tokens just then, ends on the ObjectDisposedException ("OutgoingPacketHandler fatal exception"): nothing
    /// is sent after that, acks and pings included, so the next crossing times out and the region lets go of her. The
    /// blind tester's train, 2026-12-18 (0.1.0.1567): the loop ended 11 s before a border, the crossing failed 30 s on,
    /// and the session logged in again at home; the only one in her logs since 2026-10-30. The loop reads the field for
    /// each packet, so null takes it out; the old one is disposed once nothing can be waiting on it.</summary>
    void UnthrottleOutgoing()
    {
        if (UdpThrottleField == null)
        {
            if (Interlocked.Exchange(ref _outgoingSaid, 1) == 0)
                _log.LogWarning("region crossing guard: LibreMetaverse's NetworkManager has no _udpThrottle; its sending loop can still end when a region connects");
            return;
        }
        if (UdpThrottleField.GetValue(_c.Network) is not IDisposable was) return;
        UdpThrottleField.SetValue(_c.Network, null);
        if (Interlocked.Exchange(ref _outgoingSaid, 1) == 0)
            _log.LogInformation("region crossing guard: LibreMetaverse's limit on the UDP it sends taken away (the viewer has none; replacing it as each region connects could end its sending loop)");
        _ = Task.Delay(TimeSpan.FromSeconds(30)).ContinueWith(_ => was.Dispose(), TaskScheduler.Default);
    }

    UUID _seatRoot;                                                // the seat's root while seated (read racily: a miss is one update)
    readonly ConcurrentDictionary<ulong, long> _seatSeen = new();  // region -> when it first sent that seat (Stopwatch)

    void SeatFrom(Simulator sim, Avatar av)
    {
        if (av.ParentID == 0 || !sim.ObjectsPrimitives.TryGetValue(av.ParentID, out var seat)) return;
        var root = seat.ParentID != 0 && sim.ObjectsPrimitives.TryGetValue(seat.ParentID, out var r) ? r : seat;
        lock (_seatSeen)
        {
            if (_seatRoot == root.ID) return;
            _seatRoot = root.ID;
            _seatSeen.Clear();
            _seatSeen[sim.Handle] = Stopwatch.GetTimestamp();
        }
    }

    void SeatSeen(Simulator? sim, Primitive? p)
    {
        if (sim == null || p == null || p.ParentID != 0 || p.ID != _seatRoot || _seatRoot == UUID.Zero) return;
        _seatSeen.TryAdd(sim.Handle, Stopwatch.GetTimestamp());
    }

    /// <summary>A crossing's moments in milliseconds from its CrossedRegion reaching us, logged a few seconds after it
    /// moved in: when the region first sent her seat, CompleteAgentMovement sent, the region's reply, every take and
    /// release of keys by a script (any seat's, from half a second before to 5 s after), the thread pool's longest wait
    /// from a second before to the reply, the last AgentUpdate's camera, and how many regions and event queues there are
    /// (<see cref="PoolLag"/>: LibreMetaverse hands CrossedRegion to the pool, so a busy pool holds the crossing back).
    /// For the blind tester's train, whose script starts over as if just sat on at some borders (8 of about 200 by
    /// 2026-11-28, Torva both times she crossed it): whether those crossings were slow here, or the regions slow.</summary>
    async Task TimingsAsync(Target t)
    {
        try
        {
            for (int i = 0; i < 40 && t.ReplyTs == 0; i++) await Task.Delay(100).ConfigureAwait(false);
            await Task.Delay(2500).ConfigureAwait(false);   // a script's take comes about a second after its release
            long f = Stopwatch.Frequency;
            string Ms(long ts) => $"{(ts - t.HeardTs) * 1000 / f:+0;-0} ms";
            bool Near(long ts) => ts != 0 && ts > t.HeardTs - f / 2 && ts < t.HeardTs + 5 * f;
            var parts = new List<string> { $"CompleteAgentMovement sent {Ms(t.MovedTs)}",
                t.ReplyTs != 0 ? $"the region's reply {Ms(t.ReplyTs)}" : "no reply from the region within 4 s" };
            // (before: the region had her seat that long before it told us to move in with it)
            // (a region passed before keeps its sighting from then: only one within 10 s before counts, and it's
            // cleared once said, as a ride of 2026-11-29 back into Sweetbay had "-23008 ms")
            if (_seatSeen.TryRemove(t.Handle, out long seen) && seen > t.HeardTs - 10 * f)
                parts.Insert(0, $"the seat first sent by the region {Ms(seen)}");
            // every take and release in the window, in order (a start-over is a release as the seat sees its engineer
            // gone, then a take as it finds them again: the first is the moment that matters)
            var keys = _keyChanges.Where(k => Near(k.Ts)).Select(k => $"{(k.Take ? "took" : "let go of")} keys {Ms(k.Ts)}").ToList();
            if (keys.Count > 0) parts.Add("a script " + string.Join(", ", keys));
            // (with its threads and queue then, and how many items it got through a second meanwhile: few, its threads
            // held, blocked or waiting on the disk; many, a backlog of quick work)
            long from = t.HeardTs - f, to = Math.Max(t.ReplyTs, t.MovedTs);
            parts.Add(PoolLag.Longest(from, to) is { } pool
                ? $"the thread pool's longest wait from a second before to then {pool.Ms} ms" + (pool.Ms >= 100
                    ? $" ({pool.Threads} threads, {pool.Pending} items waiting" + (PoolLag.DoneASecond(from, to) is { } rate ? $", {rate:0} run a second" : "") + ")" : "")
                : "the thread pool not sampled");
            // the work that waited in the pool before 2026-12-04 and now has threads of its own (the view's loading, the
            // collision model's: WorkerSet), what each held meanwhile: a crossing during a description waits here, not there
            foreach (var set in WorkerSet.All)
                if (set.HeldLine(from, to) is { } held) parts.Add(held);
            // the last AgentUpdate LibreMetaverse sent (its camera; it stops sending after 10 the same): the viewer sends
            // one every frame, its camera following the vehicle (her partner's trains never start over in his, 2026-11-29)
            if (LastCamera?.GetValue(_c.Self.Movement) is Vector3 lc && DupCount?.GetValue(_c.Self.Movement) is int dup)
                parts.Add($"the last AgentUpdate's camera at {lc.X:0},{lc.Y:0},{lc.Z:0} in {(_c.Network.CurrentSim?.Name ?? "?")}" + (dup >= 10 ? ", updates held back as unchanged" : ""));
            // (her partner: the errors come more often the longer a run is, 2026-11-29; whether anything here grows)
            List<Simulator> sims;
            try { sims = _c.Network.Simulators.ToList(); }   // (its lock is LibreMetaverse's own; a change meanwhile throws)
            catch (InvalidOperationException) { sims = new(); }
            parts.Add($"{sims.Count} regions connected, {sims.Count(x => x.Caps?.IsEventQueueRunning == true)} event queues running");
            // (paging: a pool held up with its threads waiting on the disk, as twice at a start-over on the blind tester's
            // PC short of memory; Paging reads once a second, so the span is a little wider than from a second before)
            if (Paging.FaultsLine(t.HeardTs - f, Stopwatch.GetTimestamp()) is { } faults) parts.Add("from a second before to now " + faults);
            _log.LogInformation("crossing into {Region}, timed from its CrossedRegion reaching us: {Parts}", t.Name ?? t.Ep.ToString(), string.Join("; ", parts));
        }
        catch (Exception e) { _log.LogDebug(e, "crossing timings"); }
    }

    static readonly FieldInfo? CapsMap = typeof(Caps).GetField("_Caps", BindingFlags.Instance | BindingFlags.NonPublic);
    string? _lastAdded;
    static readonly string[] TestChildCaps = (Environment.GetEnvironmentVariable("SOJOURN_TEST_CHILD_CAPS") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    // (test) "!A": A never in a second grant either, as a capability some regions grant and others don't
    static readonly string[] TestChildLacks = TestChildCaps.Select(k => k.TrimStart('!')).ToArray();
    static readonly string[] TestNeverGranted = TestChildCaps.Where(k => k.StartsWith('!')).Select(k => k[1..]).ToArray();

    // capabilities regions have granted her as their agent this session (each noted as she leaves it), so a kept
    // neighbour's grant that lacks some is known to be short
    readonly ConcurrentDictionary<string, byte> _granted = new();
    // of those, ones a region's grant still lacked after all its asks: granted by some regions and not others, as Second
    // Life's CreateTaskInventoryItem was on the blind tester's ride of 2026-12-12 (65 crossings asked three times for it),
    // so not waited for at later crossings; still asked for when needed (AskAgainForAsync)
    readonly ConcurrentDictionary<string, byte> _notExpected = new();

    void NoteGrant(Simulator? sim)
    {
        if (CapsMap == null || sim?.Caps is not { } caps || CapsMap.GetValue(caps) is not Dictionary<string, Uri> map) return;
        try { foreach (var k in map.Keys.ToArray()) _granted.TryAdd(k, 0); }
        catch (InvalidOperationException) { }   // (being filled as its seed answers)
    }

    /// <summary>What <paramref name="caps"/> lacks of what regions have granted her as their agent this session, but for
    /// what a region has been seen not to grant.</summary>
    List<string> Lacking(Caps caps)
    {
        if (CapsMap?.GetValue(caps) is not Dictionary<string, Uri> had) return [];
        return _granted.Keys.Where(k => !had.ContainsKey(k) && !_notExpected.ContainsKey(k)).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>A crossing that kept the region's capabilities asks its seed for them again and takes the second grant
    /// if it's bigger, as the viewer's setSeedCapability does on a duplicate seed (requestBaseCapabilitiesCompleteCoro,
    /// "most likely content": Second Life grants an agent in a neighbour fewer, the inventory service among them, SH-3895).
    /// Without it, from the first crossing on 1275 the region said it had no inventory service and Access's favourites
    /// told the blind tester the grid didn't have them (2026-11-28). It waits for the region's reply to the crossing
    /// (up to 4 s) and asks again 2 and 6 s on while the grant lacks what regions granted her as their agent: asked at
    /// once, beside CompleteAgentMovement, it could reach the region before it had taken her in and get the neighbour's
    /// grant again (the viewer sends CompleteAgentMovement first), and on 1432 Favorites said "aren't on this grid" in
    /// Tuliptree after a crossing whose second grant had added nothing (the blind tester, 2026-12-10). A capability still
    /// lacking after those asks isn't waited for again at later crossings (_notExpected): some regions grant one that
    /// others don't, and on 1449 65 of her crossings asked three times for Second Life's CreateTaskInventoryItem.</summary>
    async Task SecondGrantAsync(Simulator sim, Caps caps, string name, Target t)
    {
        if (CapsMap == null || caps.SeedCapsURI is null) return;
        try
        {
            for (int i = 0; i < 40 && t.ReplyTs == 0; i++) await Task.Delay(100).ConfigureAwait(false);
            if (TestChildCaps.Length > 0 && CapsMap.GetValue(caps) is Dictionary<string, Uri> full)
            {
                // (test) a neighbour's grant as Second Life's, short of these; and the first answer short of them too, as
                // one that reaches the region before it has taken her in
                foreach (var k in full.Keys) _granted.TryAdd(k, 0);
                CapsMap.SetValue(caps, full.Where(kv => !TestChildLacks.Contains(kv.Key)).ToDictionary());
            }
            int[] waits = [0, 2000, 4000];
            for (int round = 0; round < waits.Length; round++)
            {
                if (!ReferenceEquals(sim.Caps, caps)) return;
                if (round > 0 && Lacking(caps).Count == 0) return;
                await Task.Delay(waits[round]).ConfigureAwait(false);
                var answer = await AskSeedAsync(sim, caps, name, round == 0 && TestChildCaps.Length > 0).ConfigureAwait(false);
                if (answer is { Added.Count: > 0 } a)
                {
                    // on Second Life every crossing does this: said whole when what it adds changes, else only in debug
                    string what = string.Join(", ", a.Added);
                    var level = round > 0 || Interlocked.Exchange(ref _lastAdded, what) != what ? LogLevel.Information : LogLevel.Debug;
                    _log.Log(level, "crossing into {Region}: its second grant has {Got} capabilities where the neighbour's had {Had}, taken as the viewer does (added {Added}){Try}",
                        name, a.Got, a.Had, what, round > 0 ? $"; asked {round + 1} times" : "");
                }
                else if (answer is null) return;
            }
            if (ReferenceEquals(sim.Caps, caps) && Lacking(caps) is { Count: > 0 } still)
            {
                foreach (var k in still) _notExpected.TryAdd(k, 0);
                _log.LogInformation("crossing into {Region}: asked its seed 3 times and its grant still lacks {Lacking}; "
                    + "not waited for at later crossings (a region granted {Them} before; this one hasn't)", name, string.Join(", ", still), still.Count == 1 ? "it" : "them");
            }
        }
        catch (Exception e) { _log.LogInformation("crossing into {Region}: its seed asked again failed ({Msg}); capabilities as they were", name, e.Message); }
    }

    /// <summary>The region's seed asked for its capabilities again, the grant taken if it's bigger (swapped in whole, so a
    /// reader on another thread keeps the one it had). Null when the seed didn't answer.</summary>
    async Task<(int Got, int Had, List<string> Added)?> AskSeedAsync(Simulator sim, Caps caps, string name, bool testShort = false)
    {
        if (CapsMap == null || caps.SeedCapsURI is not { } seed) return null;
        var (resp, data) = await _c.HttpCapsClient.PostAsync(seed, OSDFormat.Xml, Caps.AllCapabilities, CancellationToken.None).ConfigureAwait(false);
        if (resp is not { IsSuccessStatusCode: true } || data is not { Length: > 0 } || OSDParser.Deserialize(data) is not OSDMap m)
        {
            _log.LogInformation("{Region}: its seed asked again answered {Status}; capabilities as they were",
                name, resp == null ? "nothing" : (int)resp.StatusCode);
            return null;
        }
        if (!ReferenceEquals(sim.Caps, caps) || CapsMap.GetValue(caps) is not Dictionary<string, Uri> had) return null;
        var got = new Dictionary<string, Uri>();
        foreach (var k in m.Keys)
            if (m[k]?.AsUri() is { } u && !(testShort && TestChildLacks.Contains(k)) && !TestNeverGranted.Contains(k)) got[k] = u;
        if (got.Count <= had.Count)
        {
            _log.LogDebug("{Region}: the second grant has {Got} capabilities, as many as before or fewer; kept", name, got.Count);
            return (got.Count, had.Count, []);
        }
        var added = got.Keys.Where(k => !had.ContainsKey(k)).Order(StringComparer.Ordinal).ToList();
        foreach (var k in added) _c.CapsRateLimiter.RegisterCapUri(k, got[k]);
        CapsMap.SetValue(caps, got);
        return (got.Count, had.Count, added);
    }

    /// <summary>For a capability needed now (the inventory service, say) that the region she's in hasn't granted though
    /// one before it did: its seed asked again, as after a crossing (<see cref="SecondGrantAsync"/>), for when those
    /// tries all came too soon. True when the region has it now.</summary>
    public static async Task<bool> AskAgainForAsync(GridClient c, string capability)
    {
        if (c.Network.CurrentSim is not { Caps: { } caps } sim) return false;
        if (caps.CapabilityURI(capability) != null) return true;
        if (!Guards.TryGetValue(c, out var g) || !g._granted.ContainsKey(capability)) return false;
        string name = sim.Name is { Length: > 0 } n ? n : sim.IPEndPoint.ToString();
        try
        {
            var answer = await g.AskSeedAsync(sim, caps, name).ConfigureAwait(false);
            bool has = caps.CapabilityURI(capability) != null;
            g._log.LogInformation("{Region}: {Capability} wanted and not granted; its seed asked again: {Outcome}", name, capability,
                has ? $"granted ({answer?.Added.Count ?? 0} added)" : "still not granted");
            return has;
        }
        catch (Exception e)
        {
            g._log.LogInformation("{Region}: {Capability} wanted and not granted; its seed asked again failed ({Msg})", name, capability, e.Message);
            return false;
        }
    }

    /// <summary>Whether a region has granted her <paramref name="capability"/> as its agent this session (the grid has
    /// it, whatever the region she's in has granted so far).</summary>
    public static bool GrantedBefore(GridClient c, string capability) => Guards.TryGetValue(c, out var g) && g._granted.ContainsKey(capability);

    /// <summary>3: while Network.Connect waits for UseCircuitCode's acknowledgement on a circuit already up to the
    /// region at <paramref name="ep"/> (a teleport into a neighbour, or a crossing the slow way), the wait is let go
    /// (CompleteAgentMovement goes out next). Ends once the region is current (Connect has returned) or after 10 s.</summary>
    void Release(IPEndPoint ep, string why)
    {
        if (!On) return;
        if (AckField == null || _c.Network.FindSimulator(ep) is not { } sim || AckField.GetValue(sim) is not ManualResetEventSlim ack) return;
        // up already: Connect returned for it once, or its region shook hands (a Simulator made for this crossing can't
        // have; its UseCircuitCode opens the circuit, and CircuitGuard sees to that one)
        if (!_up.ContainsKey(sim) && !_handshaken.ContainsKey(sim)) return;
        _ = Task.Run(async () =>
        {
            try
            {
                long start = Environment.TickCount64;
                bool released = false;
                while (Environment.TickCount64 - start < 10_000 && _c.Network.Connected && !ReferenceEquals(_c.Network.CurrentSim, sim))
                {
                    if (!ack.IsSet)
                    {
                        ack.Set();
                        released = true;
                    }
                    await Task.Delay(5).ConfigureAwait(false);
                }
                if (released)
                    _log.LogInformation("{Why} into {Region}: didn't wait for the region to acknowledge UseCircuitCode again",
                        why, sim.Name is { Length: > 0 } n ? n : ep.ToString());
            }
            catch (Exception e) { _log.LogDebug(e, "crossing release"); }
        });
    }

    /// <summary>The machine gave up (30 s without the region taking the agent in): logged, and said with what tends to
    /// follow.</summary>
    void Failed()
    {
        string where = _target is not { } t ? "the next region"
            : _c.Network.FindSimulator(t.Ep) is { Name.Length: > 0 } s ? s.Name : t.Name ?? "the next region";
        _log.LogWarning("the crossing into {Region} failed: {Details}", where, Details());
        lock (_lostLock) (_failedAt, _failedInto, _failedIn) = (Environment.TickCount64, where, 0);
        _tell?.Invoke($"The crossing into {where} didn't go through: the region there didn't take you in. If you were riding " +
                      "something, it may have gone on without you. If the region you're in doesn't take you back either, you'll be logged in again.");
    }

    // ---------- after a failed crossing: taken back, or lost between regions ----------

    readonly object _lostLock = new();
    long _failedAt;               // the last failure (TickCount64), 0 once something took the agent in or moved it on
    string _failedInto = "";
    ulong _failedIn;              // the region current at the first look after it
    readonly ConcurrentDictionary<ulong, long> _avatarAt = new();   // a full update of the agent's own avatar, by region

    void AvatarSent(Simulator? sim, UUID id)
    {
        if (sim != null && id == _c.Self.AgentID) _avatarAt[sim.Handle] = Environment.TickCount64;
    }

    /// <summary>A crossing failed over <paramref name="afterMs"/> ago and the region the agent was left in (LibreMetaverse
    /// "recovers" into the old one) hasn't sent the agent's own avatar since: it holds the circuit but not the agent, so
    /// nothing moves, a teleport gets no answer, and the watchdog, which wants only a handshaken region, waits for ever
    /// (the blind tester's train, 2026-11-16: Webworm never took her in and Dubia never took her back; her home
    /// teleport went unanswered and she closed the app). The region's name and the crossing's, once; else null. A full
    /// update of the avatar from the region it's in (the region taking it back) or another region becoming current (a
    /// teleport or crossing, which have their own watches) ends the wait. Not a copy of the avatar already held: the old
    /// region's from before the crossing stays when the new one never sent its own (WorldHub.SelfIn).</summary>
    public static (string Here, string Into)? Lost(GridClient c, long afterMs) =>
        Guards.TryGetValue(c, out var g) ? g.LostNow(afterMs) : null;

    (string Here, string Into)? LostNow(long afterMs)
    {
        lock (_lostLock)
        {
            if (_failedAt == 0 || _c.Network.CurrentSim is not { } sim) return null;
            if (_c.Self.IsCrossing()) return null;
            if (_avatarAt.TryGetValue(sim.Handle, out long sent) && sent >= _failedAt)
            {
                _log.LogInformation("after the failed crossing into {Into}, {Here} sent my avatar: taken back", _failedInto, sim.Name);
                _failedAt = 0;
                return null;
            }
            if (_failedIn == 0) _failedIn = sim.Handle;
            else if (_failedIn != sim.Handle) { _failedAt = 0; return null; }
            if (Environment.TickCount64 - _failedAt < afterMs) return null;
            _failedAt = 0;
            return (string.IsNullOrEmpty(sim.Name) ? "this region" : sim.Name, _failedInto);
        }
    }

    string Details()
    {
        try { return _c.Self.GetCrossingDetails(); } catch (Exception e) { return e.Message; }
    }

    bool Answered(Simulator sim, long since) => _completeAt.TryGetValue(sim, out long at) && at >= since - 5_000;

    /// <summary>2: a crossing that went the slow way gets its circuit's handshake flag back once the region has taken
    /// the agent in. (An arrival reply that comes before the machine waits for it is LibreMetaverse's own since 3.5.0:
    /// 1.)</summary>
    async Task WatchAsync(Simulator sim, long changedAt)
    {
        try
        {
            long until = changedAt + 25_000;
            while (_c.Network.CurrentSim == sim && !sim.HandshakeComplete && Environment.TickCount64 < until)
            {
                if (Answered(sim, changedAt) && _handshaken.ContainsKey(sim) && Handshake != null)
                {
                    await Task.Delay(250).ConfigureAwait(false);   // in case the region does send a fresh one
                    if (sim.HandshakeComplete) break;
                    Handshake.SetValue(sim, true);
                    _log.LogInformation("crossing into {Region}: the circuit's handshake is long done; agent updates resume", sim.Name);
                    break;
                }
                await Task.Delay(20).ConfigureAwait(false);
            }
        }
        catch (Exception e)
        {
            _log.LogWarning("region crossing guard: {Msg}", e.Message);
        }
    }
}
