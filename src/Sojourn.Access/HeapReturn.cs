using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Runtime.InteropServices;
using Sojourn.Core;

namespace Sojourn.Access;

/// <summary>
/// Gives the managed heap's free space back to Windows on a PC short of memory, at a moment when holding every thread
/// for about a second costs the person nothing. The runtime's background collections free objects without moving the
/// rest together, so after an hour's train rides the blind tester's heap held 1.28 GB committed with 700 MB of it free,
/// for the hour she then sat still, her PC at about 1.25 GB free (her log of 2026-12-06). One compacting collection
/// (GCCollectionMode.Aggressive, the large object heap too) moves what's live together and gives the rest back at once.
///
/// When: the free space is worth it (<see cref="WorthBytes"/>) and the PC short (<see cref="ShortBytes"/>), and it's
/// quiet: no key or mouse anywhere on the PC for a while, and nothing under way by <see cref="MainForm"/>'s word. What's
/// paged out of the heap is read back first on this thread, the app running on, so the collection doesn't meet the disk
/// with every thread waiting; if it's mostly out already (then there's little RAM to win), a key is pressed or it
/// takes too long, it's left for later. Nothing is said and there's no setting. The log has a line each time, one when
/// it was left for later, and now and then one when it has been worth it without a quiet moment, with what was in the way.
/// SOJOURN_COMPACT_HEAP=0 turns it off; =test does it every quiet minute on any PC, its keys not counted.
/// docs/performance.md > Sojourn Access on a small PC > Giving the free space back. Claude Opus 5.5, 2026-12-06.
/// </summary>
sealed class HeapReturn
{
    static readonly string? Mode = Environment.GetEnvironmentVariable("SOJOURN_COMPACT_HEAP");
    static readonly bool Test = Mode == "test";
    static readonly long WorthBytes = Test ? 0 : 400L << 20, ShortBytes = Test ? long.MaxValue : 2_000_000_000;
    const int EveryMs = 5_000, KeysMs = 20_000, ReadBackMs = 15_000;
    static readonly int TellAfterMs = Test ? 20_000 : 10 * 60_000;
    static readonly long ApartMs = Test ? 60_000 : 10 * 60_000, ApartMostMs = 80 * 60_000;
    /// <summary>Paged out still after reading back: a few hundred reads at most, a couple of seconds on a spinning disk.</summary>
    const long StillOutBytes = 1L << 20;

    /// <summary>For <see cref="WindowWatch"/>, whose thread is held with the rest and would take it for the window's: true
    /// from before the collection until <see cref="Holds"/> has counted it.</summary>
    public static volatile bool Holding;
    public static volatile int Holds;

    readonly Action<string> _log;
    readonly Func<string?> _busy;
    long _apart = ApartMs, _notBefore;

    HeapReturn(Action<string> log, Func<string?> busy)
    {
        (_log, _busy) = (log, busy);
        new Thread(Run) { IsBackground = true, Name = "heap return", Priority = ThreadPriority.BelowNormal }.Start();
    }

    /// <param name="busy">what's under way that a held second would disturb, in a few words for the log, or null; asked
    /// every 5 s whether or not there's anything to give back (it watches for movement)</param>
    public static HeapReturn? Start(Action<string> log, Func<string?> busy) => Mode == "0" ? null : new HeapReturn(log, busy);

    void Run()
    {
        try { _log($"heap: Windows' page file is on {HeapPages.PageFileDisks()}"); }
        catch (Exception e) { _log($"heap: the page file's disk couldn't be read ({e.GetType().Name}: {e.Message})"); }
        // while it's worth it: since when (or the last line about it), and what was in the way at each look
        long since = 0, tellAfter = TellAfterMs;
        var inTheWay = new Dictionary<string, int>();
        while (true)
        {
            Thread.Sleep(EveryMs);
            try
            {
                var busy = _busy();
                if (KeysLately()) busy = "keys or the mouse";
                long now = Environment.TickCount64;
                if (now < _notBefore || Free() < WorthBytes || PcFree() >= ShortBytes)
                {
                    since = 0;
                    inTheWay.Clear();
                    continue;
                }
                if (busy == null)
                {
                    since = 0;
                    inTheWay.Clear();
                    GiveBack();
                    _notBefore = Environment.TickCount64 + _apart;
                    continue;
                }
                if (since == 0) since = now;
                inTheWay[busy] = inTheWay.GetValueOrDefault(busy) + 1;
                if (now - since < tellAfter) continue;
                int looks = inTheWay.Values.Sum();
                _log($"heap: {Mb(Free())} MB free in it and the PC at {Gb(PcFree())} GB, but no quiet moment to give it back in {(now - since) / 60_000.0:0.#} minutes of looking every 5 s; in the way: " +
                     string.Join(", ", inTheWay.OrderByDescending(x => x.Value).Select(x => $"{x.Key} {100 * x.Value / looks}%")));
                (since, tellAfter) = (now, tellAfter * 3);
                inTheWay.Clear();
            }
            catch (Exception e)
            {
                _log($"heap: giving its free space back failed, not tried again ({e.GetType().Name}: {e.Message})");
                return;
            }
        }
    }

    void GiveBack()
    {
        var found = HeapPages.Read();
        if (found == null) { Later("where its pages are couldn't be read"); return; }
        var where = $"of its {Mb(found.Committed)} MB {Mb(found.In)} in the working set, {Mb(found.Near)} out of it but not on disk, {Mb(found.Out)} paged out";
        if (found.Out > Free() / 2) { Later($"most of that is out of RAM already ({where})"); return; }
        var left = found;
        if (found.Out > 0)
        {
            var t = Stopwatch.GetTimestamp();
            HeapPages.ReadBack(found, () => Stopwatch.GetElapsedTime(t).TotalMilliseconds < ReadBackMs && !KeysLately());
            double ms = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
            left = HeapPages.Read() ?? found;
            where += $", read back first in {ms / 1000:0.0} s, {Mb(left.Out)} MB left out";
        }
        if (KeysLately() || _busy() != null) { Later($"no longer quiet ({where})", sooner: true); return; }
        if (left.Out > StillOutBytes) { Later(where); return; }

        var was = LastFull();
        long committed = GC.GetGCMemoryInfo(GCKind.Any).TotalCommittedBytes, pcFree = PcFree();
        var before = Paging.Read();
        var paused = GC.GetTotalPauseDuration();
        var t0 = Stopwatch.GetTimestamp();
        // (a blocking collection runs on the thread that asks: not behind whatever else the PC is doing)
        Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;
        Holding = true;
        try
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        }
        finally
        {
            Holds++;
            Holding = false;
            Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
        }
        double all = Stopwatch.GetElapsedTime(t0).TotalMilliseconds, held = (GC.GetTotalPauseDuration() - paused).TotalMilliseconds;
        var after = Paging.Read();
        var now = LastFull();
        long gave = committed - now.TotalCommittedBytes;
        _apart = gave >= WorthBytes / 2 ? ApartMs : Math.Min(_apart * 2, ApartMostMs);
        _log($"heap: free space given back at a quiet moment, every thread held {held:0} ms ({all:0} ms in all)" +
             (before is { } b && after is { } a ? $", {a.HardFaults - b.HardFaults:N0} hard faults meanwhile; this app {Gb(b.Committed)} -> {Gb(a.Committed)} GB committed, its own in RAM {Gb(b.PrivateWs)} -> {Gb(a.PrivateWs)}" : "") +
             $"; the PC {Gb(pcFree)} -> {Gb(PcFree())} GB free; the heap {Mb(committed)} -> {Mb(now.TotalCommittedBytes)} MB committed ({Parts(was)} -> {Parts(now)}); before, {where}");
    }

    void Later(string why, bool sooner = false)
    {
        if (!sooner) _apart = Math.Min(_apart * 2, ApartMostMs);
        _log($"heap: {Mb(Free())} MB free in it and the PC at {Gb(PcFree())} GB, not given back: {why}; looked at again in {_apart / 60_000} minutes");
    }

    /// <summary>The free space between live objects: the last full collection's word, or the last collection's of any
    /// kind where that's less (it fills again in between).</summary>
    static long Free()
    {
        var g = LastFull().GenerationInfo;
        return g.Length < 4 ? 0 : Math.Min(g[2].FragmentationAfterBytes + g[3].FragmentationAfterBytes, GC.GetGCMemoryInfo(GCKind.Any).FragmentedBytes);
    }

    static GCMemoryInfo LastFull()
    {
        GCMemoryInfo bg = GC.GetGCMemoryInfo(GCKind.Background), fb = GC.GetGCMemoryInfo(GCKind.FullBlocking);
        return bg.Index > fb.Index ? bg : fb;
    }

    static string Parts(GCMemoryInfo i) =>
        $"gen2 {Mb(i.GenerationInfo[2].SizeAfterBytes)} ({Mb(i.GenerationInfo[2].FragmentationAfterBytes)} free), large {Mb(i.GenerationInfo[3].SizeAfterBytes)} ({Mb(i.GenerationInfo[3].FragmentationAfterBytes)} free)";

    static string Mb(long b) => (b >> 20).ToString("N0", CultureInfo.InvariantCulture);
    static string Gb(long b) => (b / 1e9).ToString("0.00", CultureInfo.InvariantCulture);

    static bool KeysLately()
    {
        if (Test) return false;
        var i = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        return !GetLastInputInfo(ref i) || unchecked((uint)Environment.TickCount - i.Time) < KeysMs;
    }

    static long PcFree()
    {
        var m = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref m) ? (long)m.AvailPhys : long.MaxValue;
    }

    [StructLayout(LayoutKind.Sequential)] struct LastInput { public uint Size, Time; }
    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatus { public uint Length, Load; public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual; }

    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput info);
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
