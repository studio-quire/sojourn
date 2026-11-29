using System.Diagnostics;

namespace Sojourn.Core;

/// <summary>How long work queued to .NET's thread pool waits before it runs, sampled ten times a second from a thread
/// of its own (a pool thread's timer would wait in the same queue). LibreMetaverse hands every event-queue message to
/// the pool (EventDictionary.BeginRaiseEvent's Task.Run), a crossing's CrossedRegion included, so on a busy PC a
/// crossing's CompleteAgentMovement waits as long as the pool does; CrossingGuard says the longest wait around each
/// crossing. Started by the first caller; costs a sleeping thread and ten tiny work items a second.
/// Claude Opus 5.5, 2026-11-29.</summary>
public static class PoolLag
{
    const int PeriodMs = 100, Kept = 64;   // 6.4 s of samples
    static readonly long[] At = new long[Kept], Waited = new long[Kept];   // Stopwatch ticks queued, ms waited
    static int _next, _started;

    public static void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1) return;
        new Thread(Run) { IsBackground = true, Name = "pool lag", Priority = ThreadPriority.AboveNormal }.Start();
    }

    static void Run()
    {
        while (true)
        {
            long queued = Stopwatch.GetTimestamp();
            int slot = _next++ % Kept;
            Volatile.Write(ref Waited[slot], -1);   // still waiting
            Volatile.Write(ref At[slot], queued);
            ThreadPool.UnsafeQueueUserWorkItem(_ =>
            {
                long w = (long)Stopwatch.GetElapsedTime(queued).TotalMilliseconds;
                if (Volatile.Read(ref At[slot]) == queued) Volatile.Write(ref Waited[slot], w);   // (not if the slot went round meanwhile)
            }, null);
            Thread.Sleep(PeriodMs);
        }
    }

    /// <summary>The longest wait of work queued between <paramref name="from"/> and <paramref name="to"/> (Stopwatch
    /// timestamps), one still waiting counted as waiting so far; null if nothing was sampled then.</summary>
    public static long? LongestMs(long from, long to)
    {
        long? most = null;
        long now = Stopwatch.GetTimestamp();
        for (int i = 0; i < Kept; i++)
        {
            long at = Volatile.Read(ref At[i]);
            if (at == 0 || at < from || at > to) continue;
            long w = Volatile.Read(ref Waited[i]);
            if (w < 0) w = (long)Stopwatch.GetElapsedTime(at, now).TotalMilliseconds;
            if (most is not { } m || w > m) most = w;
        }
        return most;
    }
}
