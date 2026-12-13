using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Runtime;
using Sojourn.Core;
using Sojourn.Core.Agents;

namespace Sojourn.Access;

/// <summary>
/// What the thread pool's threads were doing when work queued to it waited half a second: <see cref="PoolLag"/> (Core,
/// ten samples a second) raises <see cref="PoolLag.Stalled"/>, and this reads the process's threads from a snapshot of
/// it (<see cref="ThreadStacks"/>) on a thread of its own and logs one line. LibreMetaverse hands every event-queue
/// message to the pool, a crossing's CrossedRegion among them, so a pool held up at a border holds the crossing up: one
/// of 118 crossings on the blind tester's ride of 2026-12-10 waited 1012 ms there (22 threads, 57 items waiting, no
/// paging) as her train's script started over, and nothing said what held the threads.
///
/// The line: how long the work had waited and the pool as it was queued; around it, how many items the pool ran a
/// second, the runtime's collections' pauses, and this app's page faults and memory in RAM; then the pool's worker
/// threads as read, idle ones counted, busy ones grouped by stack (ours and LibreMetaverse's frames, with the runtime's
/// innermost few and its plumbing left out), each group with what Windows' scheduler had its threads doing (running,
/// ready for a processor, or waiting and why); and the locks threads were waiting for, with the stack of the thread
/// holding each. At most one read every two minutes and 15 a session, and besides those, a stall during a crossing (one
/// line a crossing, 30 a session; <see cref="Run"/>), the line saying which. docs/performance.md > Threads > The pool's
/// threads when work waits.
///
/// Without room for the snapshot (the blind tester's PC, always), the line says what Windows' scheduler had the pool's
/// workers doing instead, from two reads 200 ms apart (<see cref="Scheduled"/>); SOJOURN_TEST_NO_SNAPSHOT=1 refuses
/// every snapshot, to see it here.
///
/// SOJOURN_TEST_HOLD_POOL=AT,ITEMS,MS[,EVERY] stages a stall: AT seconds after the app starts (and every EVERY seconds
/// after), work items on the pool, ITEMS more than it has threads, the first holding a lock MS ms and the rest waiting
/// for it.
/// Claude Opus 5.5, 2026-12-10 (without the snapshot, and during crossings, 2026-12-12).
/// </summary>
sealed class PoolWatch
{
    const long ApartMs = 120_000;
    const int AtMost = 15, GroupsAtMost = 10, LocksAtMost = 3, AgainMs = 200, OthersAtMost = 6;
    // stalls during a crossing: read whatever ApartMs says, one line a crossing and 30 a session; a read not yet known to
    // be one at least 2 s after the last read began, and the line kept only if it turns out one
    const int CrossingAtMost = 30, CrossingEveryMs = 2000;
    const int CrossingAfterMs = 5000, CrossingClearedMs = 1000, RanWithinMs = 15_000;
    const string WorkerName = ".NET TP Worker";   // (PortableThreadPool's, as .NET 10 names them; Windows has it too)
    const string WorkerFrame = "System.Threading.PortableThreadPool+WorkerThread.", DispatchFrame = "System.Threading.ThreadPoolWorkQueue.Dispatch";

    readonly Action<string> _log;
    readonly AutoResetEvent _due = new(false);
    (PoolLag.Stall Stall, bool Ordinary) _job;
    int _busy;               // a read under way (its line not yet logged or dropped)
    long _notBefore, _lastRead;
    int _reads, _crossingLines;
    long _crossingSaid;      // the crossing (its HeardTs) the last line was during: one line a crossing

    public PoolWatch(Action<string> log)
    {
        _log = log;
        // (a thread made now and waiting, not one made at the stall: whatever holds the pool's threads may hold a new
        // thread's start too)
        new Thread(() =>
        {
            while (true)
            {
                _due.WaitOne();
                Run(_job);   // (set before the event, which orders it)
            }
        }) { IsBackground = true, Name = "pool watch", Priority = ThreadPriority.AboveNormal }.Start();
        PoolLag.Stalled += OnStalled;
        Stage();
    }

    /// <summary>A stall is read if the last ordinary read was two minutes ago (15 a session), or else as one that may be
    /// during a crossing: a crossing's CrossedRegion waits in the pool like any other work, so a stall holding one is
    /// raised before the crossing is known, and only as the stall clears does it turn out to have been during one.</summary>
    void OnStalled(PoolLag.Stall s)   // (PoolLag's thread: back at once)
    {
        long now = Environment.TickCount64;
        if (Debugger.IsAttached || Volatile.Read(ref _busy) != 0) return;
        bool ordinary = now >= _notBefore && _reads < AtMost;
        if (!ordinary && (Volatile.Read(ref _crossingLines) >= CrossingAtMost || now < _lastRead + CrossingEveryMs)) return;
        if (ordinary)
        {
            _notBefore = now + ApartMs;
            _reads++;
        }
        _lastRead = now;
        Volatile.Write(ref _busy, 1);
        _job = (s, ordinary);
        _due.Set();
    }

    readonly record struct Frame(string Name, string Full);
    readonly record struct Worker(ClrThread Thread, List<Frame> Frames, bool Busy);

    /// <summary>A stall read, then held until its work has run (a second more, for a CrossedRegion it held to reach us),
    /// and logged with the crossing it came during, if any: a crossing heard from 5 s before the work was queued to a
    /// second after it ran. A read that wasn't an ordinary one is logged only for a crossing not yet given a line, and
    /// copies the app only if that crossing was known as it was read (a copy for every stall that might be one would be
    /// the costly part).</summary>
    void Run((PoolLag.Stall Stall, bool Ordinary) job)
    {
        try
        {
            var (s, ordinary) = job;
            long f = Stopwatch.Frequency, from = s.Since - CrossingAfterMs * f / 1000;
            var known = CrossingGuard.HeardBetween(from, Stopwatch.GetTimestamp(), s.Since);
            if (!ordinary && known is { } k && k.HeardTs == _crossingSaid) return;
            string body = Read(s, ordinary || known != null);
            long cleared = Ran(s, out string ran) + CrossingClearedMs * f / 1000;
            long rest = (cleared - Stopwatch.GetTimestamp()) * 1000 / f;
            if (rest > 0) Thread.Sleep((int)rest);
            var crossing = CrossingGuard.HeardBetween(from, cleared, s.Since);
            if (!ordinary)
            {
                if (crossing is not { } c || c.HeardTs == _crossingSaid || _crossingLines >= CrossingAtMost) return;
                Interlocked.Increment(ref _crossingLines);
            }
            string during = "";
            if (crossing is { } x)
            {
                _crossingSaid = x.HeardTs;
                long ms = (x.HeardTs - s.Since) * 1000 / f;
                during = $", during the crossing into {x.Region} (its CrossedRegion reached us {Math.Abs(ms)} ms {(ms >= 0 ? "after" : "before")} this work was queued)";
            }
            _log($"pool: work waited {s.WaitedMs} ms so far ({s.Threads} threads, {s.Pending} items waiting as it was queued){during}{body}{ran}");
        }
        catch (Exception e) { _log($"pool: a stall's read failed ({e.GetType().Name}: {e.Message})"); }
        finally { Volatile.Write(ref _busy, 0); }
    }

    /// <summary>Waits until the stall's work has run, up to 15 s from when it was queued: when it ran (or now), and "; it
    /// ran N ms after it was queued" or that it was still waiting.</summary>
    static long Ran(PoolLag.Stall s, out string said)
    {
        long f = Stopwatch.Frequency;
        while (true)
        {
            var w = PoolLag.WaitOf(s.Since);
            if (w is { Ran: true } r)
            {
                said = $"; it ran {r.Ms} ms after it was queued";
                return s.Since + r.Ms * f / 1000;
            }
            if (w == null || Stopwatch.GetElapsedTime(s.Since).TotalMilliseconds >= RanWithinMs)
            {
                said = w is { } still ? $"; still waiting {still.Ms} ms after it was queued" : "";
                return Stopwatch.GetTimestamp();
            }
            Thread.Sleep(100);
        }
    }

    /// <summary>The line after its head: "; " and what was read. <paramref name="copy"/>: the snapshot may be taken.</summary>
    string Read(PoolLag.Stall s, bool copy)
    {
        // every thread held by the runtime's collections for most of it: the stacks would show only the backlog after
        if (s.PausedMs * 2 >= s.WaitedMs)
            return $"; the runtime's collections held every thread {s.PausedMs} ms of it; its threads not read";
        try
        {
            var took = Stopwatch.StartNew();
            long readAt = Stopwatch.GetTimestamp();
            // (before the snapshot, a copy of the process sharing its pages: after it, writes fault)
            var around = Around(s, readAt);
            var os = Paging.Threads();   // (as close to the snapshot as can be)
            long osAt = Stopwatch.GetTimestamp();
            var cpuAt = SystemTimes();
            string whyNot = "a copy is made only every two minutes or for a crossing already under way";
            using var snapshot = copy ? ThreadStacks.Take(0, out whyNot) : null;
            if (snapshot == null)
                return $"; {around}; their stacks not read ({whyNot}); {Scheduled(s, os, osAt, cpuAt)}";
            var rt = snapshot.Runtime;
            var threads = rt.Threads.Where(t => t.IsAlive && t.OSThreadId != 0).ToList();
            var workers = new List<Worker>();
            foreach (var t in threads)
            {
                var frames = Frames(t);
                if (frames.Any(f => f.Full.StartsWith(WorkerFrame, StringComparison.Ordinal)))
                    workers.Add(new Worker(t, frames, frames.Any(f => f.Full == DispatchFrame)));
            }
            var busy = workers.Where(w => w.Busy).ToList();
            var groups = busy.GroupBy(w => Meaningful(w.Frames)).OrderByDescending(g => g.Count()).ToList();
            var shown = groups.Take(GroupsAtMost).Select(g => $"{g.Count()} in {g.Key}{Tally(g.Select(w => w.Thread), os)}").ToList();
            if (groups.Count > GroupsAtMost)
                shown.Add($"{groups.Skip(GroupsAtMost).Sum(g => g.Count())} more in {groups.Count - GroupsAtMost} other places");
            var locks = Locks(rt, threads, workers);
            string cpu = rt.ThreadPool is { } pool ? $"; the processors {pool.CpuUtilization}% busy by its count" : "";
            return $"; {around}; the pool's threads read {(readAt - s.Since) * 1000 / Stopwatch.Frequency} ms in "
                + $"(in {took.ElapsedMilliseconds} ms{cpu}): {workers.Count} workers, {workers.Count - busy.Count} idle, {busy.Count} busy"
                + (shown.Count > 0 ? ": " + string.Join("; ", shown) : "")
                + (locks.Count > 0 ? "; locks waited for: " + string.Join("; ", locks) : "");
        }
        catch (Exception e) { return $"; its threads couldn't be read ({e.GetType().Name}: {e.Message})"; }
    }

    /// <summary>Around the wait: the items the pool ran a second since the work was queued (few: its threads held; many: a
    /// backlog of quick work), the collections' pauses, and over the Paging reads around it this app's page faults (hard
    /// ones read back from disk; the rest found in memory, as after Windows trims a working set) and its working set. Not
    /// the private part of it: a snapshot shares the process's pages with its copy, and they read as shared until written
    /// again (0.16 GB to 0.03 here after one).</summary>
    static string Around(PoolLag.Stall s, long to)
    {
        var parts = new List<string>();
        if (PoolLag.DoneASecond(s.Since, to) is { } rate) parts.Add($"{rate:0} items run a second since");
        parts.Add($"collections paused every thread {s.PausedMs} ms of it");
        if (Paging.Around(s.Since - Stopwatch.Frequency, to) is var (a, b))
            parts.Add(string.Create(CultureInfo.InvariantCulture,
                $"from a second before, this app {Math.Max(0, b.Faults - a.Faults):N0} page faults ({Math.Max(0, b.HardFaults - a.HardFaults):N0} hard), "
                + $"in RAM {a.Ws / 1e9:0.00} -> {b.Ws / 1e9:0.00} GB, over {(b.At - a.At) / (double)Stopwatch.Frequency:0.0} s"));
        return string.Join("; ", parts);
    }

    /// <summary>Innermost first, the runtime's own frames left out, a frame repeated at once said once.</summary>
    static List<Frame> Frames(ClrThread t)
    {
        var frames = new List<Frame>();
        foreach (var f in t.EnumerateStackTrace())
            if (ThreadStacks.Full(f) is { } full && ThreadStacks.Name(f) is { } name && (frames.Count == 0 || frames[^1].Name != name))
                frames.Add(new Frame(name, full));
        return frames;
    }

    /// <summary>A busy worker's stack as the line shows it: inside the pool's dispatch, the runtime's innermost frames
    /// (what it's in: a lock, a wait, a read; the first and the last two, which our code called), then ours and the
    /// libraries' (LibreMetaverse's), the innermost six and outermost two of more.</summary>
    static string Meaningful(List<Frame> frames)
    {
        int dispatch = frames.FindIndex(f => f.Full == DispatchFrame);
        var inner = dispatch < 0 ? frames : frames.GetRange(0, dispatch);
        int firstApp = inner.FindIndex(f => !Runtime(f.Full));
        var shown = (firstApp < 0 ? inner : inner.GetRange(0, firstApp)).Where(f => !Plumbing(f.Full)).Select(f => f.Name).ToList();
        int keep = firstApp < 0 ? 4 : 3;
        if (shown.Count > keep) shown = [shown[0], "..", .. shown[^(keep - 1)..]];
        if (firstApp >= 0)
        {
            var app = new List<string>();
            foreach (var f in inner.Skip(firstApp))
                if (!Runtime(f.Full) && (app.Count == 0 || app[^1] != f.Name)) app.Add(f.Name);
            shown.AddRange(app.Count > 8 ? [.. app.Take(6), "..", .. app[^2..]] : app);
        }
        if (shown.Count == 0) shown.Add(dispatch >= 0 ? frames[dispatch].Name : frames.Count > 0 ? frames[0].Name : "?");
        return string.Join(" < ", shown);
    }

    static bool Runtime(string full) =>
        full.StartsWith("System.", StringComparison.Ordinal) || full.StartsWith("Microsoft.", StringComparison.Ordinal)
        || full.StartsWith("Internal.", StringComparison.Ordinal) || full.StartsWith("Interop", StringComparison.Ordinal)
        || full.StartsWith("Windows.", StringComparison.Ordinal) || full.StartsWith("(dynamicClass)", StringComparison.Ordinal)
        || full.StartsWith("ILStubClass", StringComparison.Ordinal);

    /// <summary>How work gets run: what calls a work item, an await's continuation or a timer's callback.</summary>
    static readonly string[] PlumbingPrefixes =
    {
        "System.Threading.ExecutionContext.", "System.Threading.ThreadPoolWorkQueue", "System.Threading.PortableThreadPool",
        "System.Threading.QueueUserWorkItemCallback", "System.Threading.TimerQueue", "System.Threading.Thread.StartCallback",
        "System.Threading.Tasks.Task.Execute", "System.Threading.Tasks.Task.InnerInvoke", "System.Threading.Tasks.Task.RunContinuations",
        "System.Threading.Tasks.Task.FinishContinuations", "System.Threading.Tasks.Task.TrySetResult", "System.Threading.Tasks.AwaitTaskContinuation",
        "System.Threading.Tasks.Continuation", "System.Threading.Tasks.ThreadPoolTaskScheduler", "System.Threading.Tasks.TaskScheduler.TryRunInline",
        "System.Threading.Tasks.TaskScheduler.TryExecuteTask", "System.Runtime.CompilerServices.Async", "System.Runtime.CompilerServices.PoolingAsync",
        "System.Runtime.CompilerServices.TaskAwaiter", "System.Runtime.CompilerServices.ValueTaskAwaiter", "System.Runtime.CompilerServices.Configured",
        "System.Runtime.CompilerServices.YieldAwaitable", "(dynamicClass)", "ILStubClass",
    };

    static bool Plumbing(string full) => PlumbingPrefixes.Any(p => full.StartsWith(p, StringComparison.Ordinal));

    /// <summary>" (waiting UserRequest)" for a group whose threads Windows had all alike, " (running 2, ready 1)" otherwise;
    /// "" without the list.</summary>
    static string Tally(IEnumerable<ClrThread> threads, Dictionary<int, Paging.OsThread>? os) =>
        os == null ? "" : $" ({Counted(threads.Select(t => os.TryGetValue((int)t.OSThreadId, out var o) ? Scheduler(o) : "ended"))})";

    /// <summary>"waiting UserRequest" for words all alike, "waiting UserRequest 18, ready 2" otherwise, most first.</summary>
    static string Counted(IEnumerable<string> words)
    {
        var counts = words.GroupBy(w => w).OrderByDescending(g => g.Count()).ToList();
        return counts.Count == 1 ? counts[0].Key : string.Join(", ", counts.Select(g => $"{g.Key} {g.Count()}"));
    }

    /// <summary>For a stall whose stacks can't be read (no room for the snapshot, as always on the blind tester's PC, 6.3
    /// GB and under 1 GB free: 15 stalls of 0.52-0.56 s on 2026-12-12, nothing said of them): what Windows' scheduler
    /// had the pool's workers doing at the read before the snapshot was refused (<paramref name="first"/>), found by the
    /// name .NET gives them, the idle ones (waiting on the pool's completion port) counted and the busy ones tallied; then
    /// a second read <see cref="AgainMs"/> after it: the busy ones' processor time meanwhile, the kernel's part of it, how
    /// often they were switched to and how many were still as they were, the rest of the app's processor time, the PC's
    /// processors, and whether the work had run; and the app's other threads at work at the first read (running, ready,
    /// or in a wait of the kernel's own), by name. So threads waiting on a lock of ours (waiting UserRequest or
    /// WrAlertByThreadId, running little, switched to seldom) are told from threads in the kernel (PageIn, WrPushLock,
    /// WrGuardedMutex..., or running on kernel time) and from threads ready but given no processor. Costs two reads of the
    /// PC's list of threads (about a millisecond each, into Paging's buffer) and a name a thread: nothing like the copy's
    /// memory.</summary>
    static string Scheduled(PoolLag.Stall s, Dictionary<int, Paging.OsThread>? first, long firstAt, (long Idle, long All)? cpuAt)
    {
        if (first == null) return "nor Windows' list of its threads";
        int rest = AgainMs - (int)Stopwatch.GetElapsedTime(firstAt).TotalMilliseconds;
        if (rest > 0) Thread.Sleep(rest);
        var second = Paging.Threads();
        long secondAt = Stopwatch.GetTimestamp();
        var cpuThen = SystemTimes();
        var wait = PoolLag.WaitOf(s.Since);
        int me = GetCurrentThreadId();
        var names = first.Keys.Where(id => id != me).ToDictionary(id => id, id => Name((uint)id));
        var workers = names.Where(n => n.Value == WorkerName).Select(n => n.Key).ToHashSet();
        var busy = workers.Where(id => !Idle(first[id])).ToList();
        var parts = new List<string>();
        string at = $"as Windows' scheduler had them {(firstAt - s.Since) * 1000 / Stopwatch.Frequency} ms in";
        parts.Add(workers.Count == 0
            ? $"{at}: no thread named as the pool's workers (\"{WorkerName}\"), the app's {names.Count} threads {Counted(names.Keys.Select(id => Scheduler(first[id])))}"
            : $"{at}: {workers.Count} pool workers, {workers.Count - busy.Count} idle, {busy.Count} busy" + (busy.Count > 0 ? $" ({Counted(busy.Select(id => Scheduler(first[id])))})" : ""));
        if (second != null)
        {
            long kernel = 0, user = 0, switches = 0, otherKernel = 0, otherUser = 0;
            int same = 0;
            foreach (var (id, a) in first)
            {
                if (id == me || !second.TryGetValue(id, out var b)) continue;
                if (!workers.Contains(id)) (otherKernel, otherUser) = (otherKernel + b.Kernel - a.Kernel, otherUser + b.User - a.User);
                else if (!Idle(a))
                {
                    (kernel, user, switches) = (kernel + b.Kernel - a.Kernel, user + b.User - a.User, switches + b.Switches - a.Switches);
                    if (b.State == a.State && (a.State != 5 || b.WaitReason == a.WaitReason)) same++;
                }
            }
            var gap = new List<string>();
            if (busy.Count > 0)
                gap.Add($"the busy ones ran {Ms(kernel + user)} ms between them ({Ms(kernel)} in the kernel), were switched to {switches} times, {same} of {busy.Count} as they were");
            gap.Add($"the app's other threads ran {Ms(otherKernel + otherUser)} ms ({Ms(otherKernel)} in the kernel)");
            if (cpuAt is { } c0 && cpuThen is { } c1 && c1.All > c0.All)
                gap.Add($"the PC's processors {100 - 100.0 * (c1.Idle - c0.Idle) / (c1.All - c0.All):0}% busy");
            if (wait is { } w)
                gap.Add(w.Ran ? $"the work ran {w.Ms} ms after it was queued" : $"the work still waiting then, {w.Ms} ms");
            parts.Add($"over the next {(secondAt - firstAt) * 1000 / Stopwatch.Frequency} ms {string.Join(", ", gap)}");
        }
        // the rest of the app at work: whatever holds the pool's threads may be one of these (a lock's holder, say)
        var others = names.Where(n => !workers.Contains(n.Key) && AtWork(first[n.Key]))
            .GroupBy(n => (Name: n.Value, What: Scheduler(first[n.Key])))
            .OrderByDescending(g => g.Count()).ToList();
        if (others.Count > 0)
        {
            var said = others.Take(OthersAtMost).Select(g => g.Key.Name is { } n
                ? (g.Count() == 1 ? $"\"{n}\" {g.Key.What}" : $"{g.Count()} \"{n}\" {g.Key.What}")
                : $"{g.Count()} unnamed {g.Key.What}").ToList();
            if (others.Count > OthersAtMost) said.Add($"{others.Skip(OthersAtMost).Sum(g => g.Count())} more");
            parts.Add($"the app's other threads at work as first read: {string.Join(", ", said)}");
        }
        return string.Join("; ", parts);
    }

    static string Ms(long hundredNs) => (hundredNs / 10_000).ToString(CultureInfo.InvariantCulture);

    /// <summary>A pool worker with nothing to do: waiting on the pool's completion port (its LowLevelLifoSemaphore on
    /// Windows).</summary>
    static bool Idle(Paging.OsThread t) => t.State == 5 && t.WaitReason == 15;

    /// <summary>Running, ready, its kernel stack paged out, or waiting in a wait of the kernel's own (a page read, a lock of
    /// the memory manager's, a file's I/O): not on something the program asked to wait for (a handle, a sleep, a completion
    /// port, a slim lock, a message).</summary>
    static bool AtWork(Paging.OsThread t) => t.State switch
    {
        1 or 2 or 3 or 6 or 7 => true,
        5 => t.WaitReason is not (4 or 5 or 6 or 11 or 12 or 13 or 15 or 16 or 17 or 21 or 37),
        _ => false,
    };

    /// <summary>The PC's idle and whole processor time so far (100 ns units; the kernel's time includes idle time).</summary>
    static (long Idle, long All)? SystemTimes() =>
        GetSystemTimes(out var idle, out var kernel, out var user) ? (idle, kernel + user) : null;

    /// <summary>Running; ready (wanting a processor: one starved by others' work); waiting, with KWAIT_REASON's name
    /// (UserRequest: on a handle, a contended lock's or an event; DelayExecution: asleep; WrQueue: a completion port, an
    /// idle pool thread's; WrPushLock, WrResource, WrGuardedMutex: a lock in the kernel, the memory manager's among them;
    /// PageIn, WrPageIn: a page read back from disk; WrAlertByThreadId: a slim reader/writer lock or WaitOnAddress).</summary>
    static string Scheduler(Paging.OsThread t) => t.State switch
    {
        2 => "running",
        1 or 3 or 7 => "ready",   // (ready, standby, deferred ready)
        5 => "waiting " + (t.WaitReason >= 0 && t.WaitReason < WaitReasons.Length ? WaitReasons[t.WaitReason] : $"reason {t.WaitReason}"),
        6 => "kernel stack paged out",   // (transition)
        _ => $"state {t.State}",
    };

    static readonly string[] WaitReasons =
    {
        "Executive", "FreePage", "PageIn", "PoolAllocation", "DelayExecution", "Suspended", "UserRequest", "WrExecutive", "WrFreePage",
        "WrPageIn", "WrPoolAllocation", "WrDelayExecution", "WrSuspended", "WrUserRequest", "WrSpare0", "WrQueue", "WrLpcReceive",
        "WrLpcReply", "WrVirtualMemory", "WrPageOut", "WrRendezvous", "WrKeyedEvent", "WrTerminated", "WrProcessInSwap",
        "WrCpuRateControl", "WrCalloutStack", "WrKernel", "WrResource", "WrPushLock", "WrMutex", "WrQuantumEnd", "WrDispatchInt",
        "WrPreempted", "WrYieldExecution", "WrFastMutex", "WrGuardedMutex", "WrRundown", "WrAlertByThreadId", "WrDeferredPreempt",
        "WrPhysicalFault", "WrIoRing", "WrMdlCache", "WrRcu",
    };

    /// <summary>The monitors (lock statements) threads were waiting for, most waited first: what's locked, how many wait,
    /// and the thread holding it with its stack.</summary>
    static List<string> Locks(ClrRuntime rt, List<ClrThread> threads, List<Worker> workers)
    {
        var said = new List<string>();
        foreach (var sb in rt.Heap.EnumerateSyncBlocks().Where(b => b.IsMonitorHeld && b.WaitingThreadCount > 0)
                     .OrderByDescending(b => b.WaitingThreadCount).Take(LocksAtMost))
        {
            var what = rt.Heap.GetObject(sb.Object).Type?.Name is { } type ? ThreadStacks.ShortType(type) : "?";
            var holder = threads.FirstOrDefault(t => t.Address == sb.HoldingThreadAddress);
            string by = holder == null ? "a thread not found"
                : workers.FirstOrDefault(w => w.Thread.Address == holder.Address) is { Thread: not null } w ? $"a pool worker in {Meaningful(w.Frames)}"
                : $"{(Name(holder.OSThreadId) is { } n ? $"the thread \"{n}\"" : "a thread")} in {Meaningful(Frames(holder))}";
            said.Add($"a {what} ({sb.WaitingThreadCount} waiting) held by {by}");
        }
        return said;
    }

    /// <summary>A thread's name as Windows has it (.NET gives it the managed thread's).</summary>
    static string? Name(uint osThreadId)
    {
        nint h = OpenThread(THREAD_QUERY_LIMITED_INFORMATION, false, osThreadId);
        if (h == 0) return null;
        try
        {
            if (GetThreadDescription(h, out var text) < 0 || text == 0) return null;
            try { return Marshal.PtrToStringUni(text) is { Length: > 0 } s ? s : null; }
            finally { LocalFree(text); }
        }
        finally { CloseHandle(h); }
    }

    // --- staging a stall (SOJOURN_TEST_HOLD_POOL) --------------------------------------------------------------------------

    sealed class TestGate;

    void Stage()
    {
        if (Environment.GetEnvironmentVariable("SOJOURN_TEST_HOLD_POOL")?.Split(',') is not { Length: >= 3 } v
            || !double.TryParse(v[0], CultureInfo.InvariantCulture, out var at) || !int.TryParse(v[1], out var items)
            || !int.TryParse(v[2], out var ms)) return;
        double every = v.Length > 3 && double.TryParse(v[3], CultureInfo.InvariantCulture, out var e) ? e : 0;
        new Thread(() =>
        {
            Thread.Sleep(TimeSpan.FromSeconds(at));
            PoolLag.Start();
            while (true)
            {
                // (more than its threads, which it keeps a while after a stall has grown it)
                int n = ThreadPool.ThreadCount + items;
                _log($"pool: (a test) {n} items queued, the first holding a lock {ms} ms and the rest waiting for it");
                var gate = new TestGate();
                ThreadPool.UnsafeQueueUserWorkItem(_ => HoldTheGate(gate, ms), null);
                for (int i = 1; i < n; i++) ThreadPool.UnsafeQueueUserWorkItem(_ => PassTheGate(gate), null);
                if (every <= 0) return;
                Thread.Sleep(TimeSpan.FromSeconds(every));
            }
        }) { IsBackground = true, Name = "pool watch test" }.Start();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void HoldTheGate(TestGate gate, int ms) { lock (gate) Thread.Sleep(ms); }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void PassTheGate(TestGate gate) { lock (gate) { } }

    const int THREAD_QUERY_LIMITED_INFORMATION = 0x0800;
    [DllImport("kernel32.dll")] static extern nint OpenThread(int access, bool inherit, uint id);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll")] static extern int GetThreadDescription(nint thread, out nint description);
    [DllImport("kernel32.dll")] static extern nint LocalFree(nint mem);
    [DllImport("kernel32.dll")] static extern int GetCurrentThreadId();
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
}
