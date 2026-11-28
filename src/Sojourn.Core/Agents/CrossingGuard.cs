using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using LibreMetaverse;
using LibreMetaverse.Messages.Linden;
using LibreMetaverse.Packets;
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
/// (which Look turns off anyway). Whether any of that is why a region let go of the blind tester's train at 3 of 53
/// crossings and its script ran its sit handling again (2026-11-28) only her rides can show; each crossing logs which
/// way it went (<see cref="SaidWay"/>), so her logs tell a slow or rebuilt one from the viewer's.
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
    sealed record Target(IPEndPoint Ep, ulong Handle, Simulator? Circuit, Caps? CapsThen, string? SlowWhy)
    {
        public volatile string? Name;   // once its circuit is known: a failed crossing has dropped it by the time it's said
        public int Said;                // its way logged (SaidWay), once
    }

    static readonly bool On = Environment.GetEnvironmentVariable("SOJOURN_CROSSING_GUARD") != "0";
    static readonly int NoAckMs = int.TryParse(Environment.GetEnvironmentVariable("SOJOURN_CROSSING_NOACK"), out var ms) ? ms : 0;

    static readonly FieldInfo? Current = typeof(AgentManager).GetField("_currentCrossing", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo? Handshake = typeof(Simulator).GetField("handshakeComplete", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo? AckField = typeof(Simulator).GetField("GotUseCircuitCodeAck", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo? StateLock = typeof(AgentManager).GetField("_stateLock", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly MethodInfo? LmvCrossed = typeof(AgentManager).GetMethod("CrossedRegionEventHandler", BindingFlags.Instance | BindingFlags.NonPublic);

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
        // a teleport into a neighbour already connected meets the same wait (3); the catch-all handler runs on its own
        // task beside LibreMetaverse's, which is blocked in Connect meanwhile
        c.Network.RegisterEventCallback("", (name, msg, _) =>
        {
            if (name != "TeleportFinish" || msg is not TeleportFinishMessage tf) return;
            g._superseded.Clear();   // (a teleport's reply is never a stale crossing's)
            g.Release(new IPEndPoint(tf.IP, tf.Port), "teleport");
        });
        c.Network.SimConnected += (_, e) => { if (e.Simulator != null) g._up[e.Simulator] = true; };
        c.Self.RegionCrossed += (_, e) => { if (e.NewSimulator == null) g.Failed(); };
        c.Objects.AvatarUpdate += (_, e) => g.AvatarSent(e.Simulator, e.Avatar.ID);
        c.Network.RegisterCallback(PacketType.AgentMovementComplete, (_, e) =>
        {
            if (e.Simulator is not { } sim) return;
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
                if (sim.Name is { Length: > 0 } n) t.Name = n;
                g.SaidWay(t, sim);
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
            try
            {
                if (msg is CrossedRegionMessage m)
                {
                    var ep = new IPEndPoint(m.IP, m.Port);
                    var circuit = _c.Network.FindSimulator(ep);
                    var slowWhy = SlowWhy(circuit);
                    _target = new Target(ep, m.RegionHandle, circuit, circuit?.Caps, slowWhy) { Name = circuit?.Name is { Length: > 0 } n ? n : null };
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
        string caps = t.CapsThen == null ? "capabilities fetched (it had none yet)"
            : ReferenceEquals(sim.Caps, t.CapsThen) ? "capabilities kept"
            : _c.Settings.Agent.FastRegionCrossing ? "capabilities started again (the crossing brought another seed)"
            : "capabilities started again";
        _log.LogInformation("crossing into {Region}: {Way}; {Caps}", sim.Name is { Length: > 0 } n ? n : t.Ep.ToString(), way, caps);
    }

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
