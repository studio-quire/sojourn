using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Globalization;
using System.Runtime;
using System.Runtime.InteropServices;
using Sojourn.Core;

namespace Sojourn.Access;

/// <summary>
/// The whole app standing still, for the log. The blind tester's drives of one day to one day stopped deciding for
/// 4.7 to 8.4 s six times with the convoy's own 5 ms thread, WindowWatch's, Paging's and PoolLag's as late as the window's
/// and not a line logged meanwhile, while the sound (a native thread) never ran dry, Windows took her keys at their times
/// and few pages were read back from disk. The collections' pauses, which count the wait for threads to stop, grew no
/// more than usual. So every managed thread was held, and not by a collection; by what, the log couldn't say, and
/// WindowWatch leaves out any hold that its own thread was in.
///
/// Two things tell. A thread of its own at the highest priority, which takes no lock and allocates nothing (so neither a
/// lock of ours nor the heap's can hold it), looks ten times a second: a look a second or more late is a stop. And the
/// runtime's own events say each time it suspends its threads: when it asked, when they had stopped, when they ran again,
/// and what for (a collection or not), timed as they happen rather than as they reach us. A stop with no suspension in it
/// is Windows not running the app's threads: then how busy the PC was is what matters.
/// docs/access-app.md > How it fits > The whole app standing still. Claude Opus 5.6.
/// </summary>
sealed class AppStops : EventListener
{
    const int LookMs = 100, StopMs = 1000, AtMost = 60;
    /// <summary>How long after a stop its line waits for the runtime's events of it, which reach us by a thread of the runtime's.</summary>
    const int EventsMs = 2000;

    /// <param name="Asked">when the runtime began to suspend its threads (UTC, as are the others)</param>
    /// <param name="Stopped">when the last of them had stopped</param>
    /// <param name="Resumed">when they were let run again</param>
    /// <param name="Reason">the runtime's: 1 a collection, 6 a background collection's pauses, 0 something else</param>
    readonly record struct Suspension(DateTime Asked, DateTime Stopped, DateTime Resumed, uint Reason);

    // (fields of the listener are static: the base constructor starts the events before an instance's would be set)
    static readonly Suspension[] Suspensions = new Suspension[256];   // about a minute of a busy ride's collections
    static int _nextSuspension;
    static DateTime _asked, _stopped;   // (the events' thread alone)
    static uint _reason;

    readonly Action<string> _log;
    int _logged;

    public AppStops(Action<string> log)
    {
        _log = log;
        Paging.Start();
        new Thread(Run) { IsBackground = true, Name = "app stops", Priority = ThreadPriority.Highest }.Start();
    }

    protected override void OnEventSourceCreated(EventSource source)
    {
        // the collector's keyword at Informational: each collection's few events, a fraction of what AllocProfile has on
        if (source.Name == "Microsoft-Windows-DotNETRuntime") EnableEvents(source, EventLevel.Informational, (EventKeywords)0x1);
    }

    protected override void OnEventWritten(EventWrittenEventArgs e)
    {
        if (e.EventName is not { } name) return;
        if (name.StartsWith("GCSuspendEEBegin", StringComparison.Ordinal))
        {
            (_asked, _stopped) = (e.TimeStamp, default);
            _reason = e.Payload is { Count: > 0 } p && e.PayloadNames?.IndexOf("Reason") is int i and >= 0 && p[i] is uint r ? r : uint.MaxValue;
        }
        else if (name.StartsWith("GCSuspendEEEnd", StringComparison.Ordinal)) _stopped = e.TimeStamp;
        else if (name.StartsWith("GCRestartEEEnd", StringComparison.Ordinal) && _asked != default)
        {
            lock (Suspensions) Suspensions[_nextSuspension++ % Suspensions.Length] = new(_asked, _stopped == default ? e.TimeStamp : _stopped, e.TimeStamp, _reason);
            _asked = default;
        }
    }

    /// <summary>The times at one look. Awake leaves out the PC asleep, which At counts (both ms).</summary>
    readonly record struct Look(long At, long Awake, long Ts, DateTime Utc, long Mine, long Idle, long All, long PausedTicks, int Heaps);

    static Look Now()
    {
        long mine = GetProcessTimes(-1, out _, out _, out var kernel, out var user) ? kernel + user : 0;
        if (!GetSystemTimes(out var idle, out var sysKernel, out var sysUser)) idle = sysKernel = sysUser = 0;
        QueryUnbiasedInterruptTime(out var awake);
        return new(Environment.TickCount64, awake / 10_000, Stopwatch.GetTimestamp(), DateTime.UtcNow, mine, idle, sysKernel + sysUser,
            GC.GetTotalPauseDuration().Ticks, HeapReturn.Holds);
    }

    void Run()
    {
        var last = Now();
        while (true)
        {
            Thread.Sleep(LookMs);
            var now = Now();
            if (now.Awake - last.Awake >= StopMs && now.Heaps == last.Heaps && !HeapReturn.Holding && _logged < AtMost)
            {
                _logged++;
                Tell(last, now);
            }
            last = now;
        }
    }

    void Tell(Look from, Look to)
    {
        var (before, beforeAt) = Paging.ThreadsBefore(from.Ts);   // (now: the reads go on)
        new Thread(() =>
        {
            try
            {
                var after = Paging.Threads();
                Thread.Sleep(EventsMs);
                _log(Line(from, to, Busiest(before, beforeAt, after)));
            }
            catch (Exception e) { _log($"app: stood still {Secs(to.Awake - from.Awake)} s; no more read of it ({e.GetType().Name}: {e.Message})"); }
        }) { IsBackground = true, Name = "app stops line" }.Start();
    }

    static string Line(Look from, Look to, string? busiest)
    {
        long ms = to.Awake - from.Awake;
        var parts = new List<string> { $"its processor time {Secs((to.Mine - from.Mine) / 10_000)} s over it" };
        long all = to.All - from.All;
        if (all > 0) parts.Add($"the PC's processors {100 - 100.0 * (to.Idle - from.Idle) / all:0}% busy");
        if (Paging.FaultsLine(from.Ts, to.Ts) is { } faults) parts.Add(faults);
        parts.Add($"the collections' pauses {(to.PausedTicks - from.PausedTicks) / TimeSpan.TicksPerMillisecond} ms");
        if (busiest != null) parts.Add(busiest);
        return $"app: stood still {Secs(ms)} s, until {to.Utc.ToLocalTime():HH:mm:ss.fff}: none of its threads ran; {Suspended(from.Utc, to.Utc)} ({string.Join("; ", parts)})";
    }

    /// <summary>What the runtime's events say of the time between: the longest suspension in it, or that there was none.</summary>
    static string Suspended(DateTime from, DateTime to)
    {
        Suspension? most = null;
        long mostMs = 0;
        int n = 0;
        lock (Suspensions)
            foreach (var s in Suspensions)
            {
                long ms = (long)((s.Resumed < to ? s.Resumed : to) - (s.Asked > from ? s.Asked : from)).TotalMilliseconds;
                if (s.Asked == default || ms < 0) continue;
                n++;
                if (most == null || ms > mostMs) (most, mostMs) = (s, ms);
            }
        if (most is not { } m) return "the runtime hadn't suspended them";
        var why = m.Reason switch { 1 => "for a collection", 6 => "for a background collection", _ => "not for a collection" };
        return $"the runtime suspended them {(n > 1 ? $"{n} times, the longest " : "")}for {Ms(m.Asked, m.Resumed)} ms from {m.Asked.ToLocalTime():HH:mm:ss.fff}, {why} (reason {m.Reason}), "
            + $"{Ms(m.Asked, m.Stopped)} ms of it waiting for the last to stop";
    }

    /// <summary>The app's threads that used the most processor time over the stop, by name, from Paging's last read before it
    /// (up to a second earlier) to one just after; null if none used any.</summary>
    static string? Busiest(Dictionary<int, Paging.OsThread>? before, long beforeAt, Dictionary<int, Paging.OsThread>? after)
    {
        if (before == null || after == null) return null;
        var top = after.Select(t => (Id: t.Key, Used: t.Value.Kernel + t.Value.User - (before.TryGetValue(t.Key, out var b) ? b.Kernel + b.User : 0)))
            .Where(t => t.Used >= 300_000).OrderByDescending(t => t.Used).Take(4).ToList();   // (30 ms: two of the clock's ticks)
        if (top.Count == 0) return null;
        return $"the busiest over {Secs((long)Stopwatch.GetElapsedTime(beforeAt).TotalMilliseconds - EventsMs)} s around it "
            + string.Join(", ", top.Select(t => $"{Name(t.Id)} {Secs(t.Used / 10_000)} s"));
    }

    static string Name(int id)
    {
        nint h = OpenThread(0x0800 /* THREAD_QUERY_LIMITED_INFORMATION */, false, id);
        if (h == 0) return $"thread {id}";
        try
        {
            if (GetThreadDescription(h, out var p) < 0 || p == 0) return $"thread {id}";
            try { return Marshal.PtrToStringUni(p) is { Length: > 0 } s ? $"\"{s}\"" : $"thread {id}"; }
            finally { LocalFree(p); }
        }
        finally { CloseHandle(h); }
    }

    /// <summary>For the scripted test (//holdapp): every managed thread held as on the tester's PC, by the runtime and not for
    /// a collection. One thread sleeps where the runtime can't stop it, and the exact count of bytes allocated, which
    /// suspends the rest, waits for it.</summary>
    public static void TestHold(int ms)
    {
        new Thread(() => SleepUnstopped(ms)) { IsBackground = true, Name = "app stops test" }.Start();
        Thread.Sleep(50);
        new Thread(() => GC.GetTotalAllocatedBytes(precise: true)) { IsBackground = true, Name = "app stops test's asker" }.Start();
    }

    static long Ms(DateTime a, DateTime b) => (long)(b - a).TotalMilliseconds;
    static string Secs(long ms) => (ms / 1000.0).ToString("0.0", CultureInfo.InvariantCulture);

    [DllImport("kernel32.dll", EntryPoint = "Sleep"), SuppressGCTransition] static extern void SleepUnstopped(int ms);
    [DllImport("kernel32.dll")] static extern bool GetProcessTimes(nint process, out long creation, out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("kernel32.dll")] static extern bool QueryUnbiasedInterruptTime(out long time);
    [DllImport("kernel32.dll")] static extern nint OpenThread(int access, bool inherit, int id);
    [DllImport("kernel32.dll")] static extern int GetThreadDescription(nint thread, out nint description);
    [DllImport("kernel32.dll")] static extern nint LocalFree(nint p);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint h);
}
