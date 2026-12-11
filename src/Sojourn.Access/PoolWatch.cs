using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Runtime;
using Sojourn.Core;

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
/// holding each. At most one read every two minutes and 15 a session. docs/performance.md > Threads > The pool's
/// threads when work waits.
///
/// SOJOURN_TEST_HOLD_POOL=AT,ITEMS,MS[,EVERY] stages a stall: AT seconds after the app starts (and every EVERY seconds
/// after), work items on the pool, ITEMS more than it has threads, the first holding a lock MS ms and the rest waiting
/// for it.
/// Claude Opus 5.5, 2026-12-10.
/// </summary>
sealed class PoolWatch
{
    const long ApartMs = 120_000;
    const int AtMost = 15, GroupsAtMost = 10, LocksAtMost = 3;
    const string WorkerFrame = "System.Threading.PortableThreadPool+WorkerThread.", DispatchFrame = "System.Threading.ThreadPoolWorkQueue.Dispatch";

    readonly Action<string> _log;
    readonly AutoResetEvent _due = new(false);
    PoolLag.Stall _stall;
    long _notBefore;
    int _reads;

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
                Read(_stall);   // (set before the event, which orders it)
            }
        }) { IsBackground = true, Name = "pool watch", Priority = ThreadPriority.AboveNormal }.Start();
        PoolLag.Stalled += OnStalled;
        Stage();
    }

    void OnStalled(PoolLag.Stall s)   // (PoolLag's thread: back at once)
    {
        long now = Environment.TickCount64;
        if (Debugger.IsAttached || now < _notBefore || _reads >= AtMost) return;
        _notBefore = now + ApartMs;
        _reads++;
        _stall = s;
        _due.Set();
    }

    readonly record struct Frame(string Name, string Full);
    readonly record struct Worker(ClrThread Thread, List<Frame> Frames, bool Busy);

    void Read(PoolLag.Stall s)
    {
        var head = $"pool: work waited {s.WaitedMs} ms so far ({s.Threads} threads, {s.Pending} items waiting as it was queued)";
        // every thread held by the runtime's collections for most of it: the stacks would show only the backlog after
        if (s.PausedMs * 2 >= s.WaitedMs)
        {
            _log($"{head}; the runtime's collections held every thread {s.PausedMs} ms of it; its threads not read");
            return;
        }
        try
        {
            var took = Stopwatch.StartNew();
            long readAt = Stopwatch.GetTimestamp();
            // (before the snapshot, a copy of the process sharing its pages: after it, writes fault)
            var around = Around(s, readAt);
            var os = Paging.Threads();   // (as close to the snapshot as can be)
            using var snapshot = ThreadStacks.Take(0, out var whyNot);
            if (snapshot == null)
            {
                _log($"{head}; {around}; its threads not read: {whyNot}");
                return;
            }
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
            _log($"{head}; {around}; the pool's threads read {(readAt - s.Since) * 1000 / Stopwatch.Frequency} ms in "
                + $"(in {took.ElapsedMilliseconds} ms{cpu}): {workers.Count} workers, {workers.Count - busy.Count} idle, {busy.Count} busy"
                + (shown.Count > 0 ? ": " + string.Join("; ", shown) : "")
                + (locks.Count > 0 ? "; locks waited for: " + string.Join("; ", locks) : ""));
        }
        catch (Exception e) { _log($"{head}; its threads couldn't be read ({e.GetType().Name}: {e.Message})"); }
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
    static string Tally(IEnumerable<ClrThread> threads, Dictionary<int, Paging.OsThread>? os)
    {
        if (os == null) return "";
        var words = threads.Select(t => os.TryGetValue((int)t.OSThreadId, out var o) ? Scheduler(o) : "ended").ToList();
        var counts = words.GroupBy(w => w).OrderByDescending(g => g.Count()).ToList();
        return counts.Count == 1 ? $" ({counts[0].Key})" : $" ({string.Join(", ", counts.Select(g => $"{g.Key} {g.Count()}"))})";
    }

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
}
