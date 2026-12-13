using System.Diagnostics;

namespace Sojourn.Core;

/// <summary>How long work queued to .NET's thread pool waits before it runs, sampled ten times a second from a thread
/// of its own (a pool thread's timer would wait in the same queue). LibreMetaverse hands every event-queue message to
/// the pool (EventDictionary.BeginRaiseEvent's Task.Run), a crossing's CrossedRegion included, so on a busy PC a
/// crossing's CompleteAgentMovement waits as long as the pool does; CrossingGuard says the longest wait around each
/// crossing, with the pool's threads and queue then. Started by the first caller; costs a sleeping thread and ten tiny
/// work items a second. A sample still waiting after <see cref="StallMs"/> raises <see cref="Stalled"/> (Access reads
/// what the pool's threads are doing then, 2026-12-10).
/// Claude Opus 5.5, 2026-11-29.</summary>
public static class PoolLag
{
    const int PeriodMs = 100, Kept = 64;   // 6.4 s of samples
    static readonly long[] At = new long[Kept], Waited = new long[Kept];   // Stopwatch ticks queued, ms waited
    static readonly int[] Threads = new int[Kept];                          // the pool's threads as each was queued
    static readonly long[] Pending = new long[Kept];                        // and the work waiting then
    static readonly long[] Completed = new long[Kept];                      // and the items it had run by then
    static readonly long[] Paused = new long[Kept];                         // and the collections' pauses so far (TimeSpan ticks)
    static int _next, _started;
    static long _stallRaised;

    /// <summary>Half a second: the crossings where her train's script started over had the pool waiting 0.97-1.6 s, the
    /// other crossings of those rides 0-1 ms; early enough to read the threads while they're still held.</summary>
    public const int StallMs = 500;

    /// <param name="Since">Stopwatch timestamp the waiting work was queued</param>
    /// <param name="WaitedMs">how long it has waited so far</param>
    /// <param name="Threads">the pool's threads as it was queued</param>
    /// <param name="Pending">and the work waiting then</param>
    /// <param name="PausedMs">the runtime's collections' pauses since (every thread held: the wait's then the runtime's)</param>
    public readonly record struct Stall(long Since, long WaitedMs, int Threads, long Pending, long PausedMs);

    /// <summary>Work queued to the pool still waiting after <see cref="StallMs"/>: raised from PoolLag's thread once for
    /// the work queued up to then (again only if work queued after that waits as long). Handlers return at once.</summary>
    public static event Action<Stall>? Stalled;

    /// <summary>The pool's floor of threads made at once on demand (beyond it .NET adds about one every half second
    /// while work waits): raised to twice the processor's threads, at least 16. On the blind tester's 4-core PC a
    /// crossing's pool wait was 0.7 to 1 s at four crossings of 2026-11-29, one of them where her train greeted her
    /// again as if she'd just boarded; the heavy work here runs on threads of its own, so what waits in the pool is
    /// mostly event handlers and network continuations, which more threads let through.</summary>
    public static (int Before, int Now) RaiseFloor()
    {
        ThreadPool.GetMinThreads(out int workers, out int io);
        int want = Math.Max(16, 2 * Environment.ProcessorCount);
        if (workers < want) ThreadPool.SetMinThreads(want, Math.Max(io, want));
        ThreadPool.GetMinThreads(out int now, out _);
        return (workers, now);
    }

    public static void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1) return;
        new Thread(Run) { IsBackground = true, Name = "pool lag", Priority = ThreadPriority.AboveNormal }.Start();
    }

    static void Run()
    {
        while (true)
        {
            Watch();
            long queued = Stopwatch.GetTimestamp();
            int slot = _next++ % Kept;
            Volatile.Write(ref Waited[slot], -1);   // still waiting
            Threads[slot] = ThreadPool.ThreadCount;
            Pending[slot] = ThreadPool.PendingWorkItemCount;
            Completed[slot] = ThreadPool.CompletedWorkItemCount;
            Paused[slot] = GC.GetTotalPauseDuration().Ticks;
            Volatile.Write(ref At[slot], queued);
            foreach (var set in WorkerSet.All) set.Sample(queued);   // (the view's loading and the collision model's: WorkerSet)
            ThreadPool.UnsafeQueueUserWorkItem(_ =>
            {
                long w = (long)Stopwatch.GetElapsedTime(queued).TotalMilliseconds;
                if (Volatile.Read(ref At[slot]) == queued) Volatile.Write(ref Waited[slot], w);   // (not if the slot went round meanwhile)
            }, null);
            Thread.Sleep(PeriodMs);
        }
    }

    /// <summary>On PoolLag's thread, before each sample: the oldest sample still waiting, queued since the last stall
    /// raised, raises <see cref="Stalled"/> once it has waited <see cref="StallMs"/>.</summary>
    static void Watch()
    {
        if (Stalled == null) return;
        int oldest = -1;
        long oldestAt = long.MaxValue;
        for (int i = 0; i < Kept; i++)
        {
            long at = At[i];   // (written only on this thread)
            if (at == 0 || at <= _stallRaised || Volatile.Read(ref Waited[i]) >= 0) continue;
            if (at < oldestAt) (oldest, oldestAt) = (i, at);
        }
        if (oldest < 0) return;
        long now = Stopwatch.GetTimestamp(), waited = (long)Stopwatch.GetElapsedTime(oldestAt, now).TotalMilliseconds;
        if (waited < StallMs) return;
        _stallRaised = now;
        long paused = (long)TimeSpan.FromTicks(GC.GetTotalPauseDuration().Ticks - Paused[oldest]).TotalMilliseconds;
        try { Stalled?.Invoke(new Stall(oldestAt, waited, Threads[oldest], Pending[oldest], paused)); }
        catch (Exception) { }   // (a handler's fault mustn't end the sampling)
    }

    /// <summary>The longest wait of work queued between <paramref name="from"/> and <paramref name="to"/> (Stopwatch
    /// timestamps), one still waiting counted as waiting so far, with the pool's threads and waiting work as it was
    /// queued; null if nothing was sampled then.</summary>
    public static (long Ms, int Threads, long Pending)? Longest(long from, long to)
    {
        (long Ms, int Threads, long Pending)? most = null;
        long now = Stopwatch.GetTimestamp();
        for (int i = 0; i < Kept; i++)
        {
            long at = Volatile.Read(ref At[i]);
            if (at == 0 || at < from || at > to) continue;
            long w = Volatile.Read(ref Waited[i]);
            if (w < 0) w = (long)Stopwatch.GetElapsedTime(at, now).TotalMilliseconds;
            if (most is not { } m || w > m.Ms) most = (w, Threads[i], Pending[i]);
        }
        return most;
    }

    public static long? LongestMs(long from, long to) => Longest(from, to)?.Ms;

    /// <summary>How long the sample queued at <paramref name="since"/> (a <see cref="Stall.Since"/>) waited, and whether
    /// it has run (if not, how long so far); null once its slot has gone round.</summary>
    public static (long Ms, bool Ran)? WaitOf(long since)
    {
        for (int i = 0; i < Kept; i++)
        {
            if (Volatile.Read(ref At[i]) != since) continue;
            long w = Volatile.Read(ref Waited[i]);
            return w >= 0 ? (w, true) : ((long)Stopwatch.GetElapsedTime(since).TotalMilliseconds, false);
        }
        return null;
    }

    /// <summary>Items the pool ran a second, between the first and last samples from <paramref name="from"/> to
    /// <paramref name="to"/>: with a long wait, few means its threads were held (blocked, or waiting on the disk), many a
    /// backlog of quick work. Null with fewer than two samples then.</summary>
    public static double? DoneASecond(long from, long to)
    {
        long first = long.MaxValue, last = long.MinValue, firstDone = 0, lastDone = 0;
        for (int i = 0; i < Kept; i++)
        {
            long at = Volatile.Read(ref At[i]);
            if (at == 0 || at < from || at > to) continue;
            if (at < first) (first, firstDone) = (at, Completed[i]);
            if (at > last) (last, lastDone) = (at, Completed[i]);
        }
        if (last <= first) return null;
        return (lastDone - firstDone) / ((last - first) / (double)Stopwatch.Frequency);
    }
}
