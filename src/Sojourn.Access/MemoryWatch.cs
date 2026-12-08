using System.Globalization;
using System.Runtime.InteropServices;
using Sojourn.Core;

namespace Sojourn.Access;

/// <summary>
/// The app's memory and the PC's, a line a minute in the session's log, for a PC short of memory (the blind tester's:
/// 6.3 GB, usually under 1 GB free in world; twice her train's script started over at a border while the app's threads
/// stood waiting with almost no processor time). What it holds: committed (private bytes) and in RAM (the working set,
/// and the private part of it), split into the managed heap, the view's drawing memory when it draws on the processor
/// (lavapipe's device memory, our allocator's), and the rest (the runtime, the software driver's own, native libraries);
/// the hard faults over the minute (pages read back from disk: what a held thread with no processor time of its own
/// waits for); the programs it started (the assistant's Python and Claude Code); and the PC's free memory, commit and
/// hard faults. Read with <see cref="Paging"/>. Claude Opus 5.5, 2026-12-04.
/// </summary>
sealed class MemoryWatch
{
    const int EveryMs = 60_000;
    readonly Action<string> _log;
    readonly Func<Sojourn.Session.SessionHost?> _host;

    /// <param name="log">into the session's log; nothing is logged until <paramref name="host"/> has a session</param>
    public MemoryWatch(Action<string> log, Func<Sojourn.Session.SessionHost?> host)
    {
        (_log, _host) = (log, host);
        Paging.Start();
        new Thread(Run) { IsBackground = true, Name = "memory watch", Priority = ThreadPriority.BelowNormal }.Start();
    }

    void Run()
    {
        Paging.Snapshot? last = null;
        while (true)
        {
            Thread.Sleep(EveryMs);
            try
            {
                if (_host()?.Session == null || Paging.Read() is not { } now) continue;
                _log(Line(last, now));
                last = now;
            }
            catch (Exception e) { _log($"memory: couldn't be read ({e.GetType().Name}: {e.Message})"); }
        }
    }

    string Line(Paging.Snapshot? last, Paging.Snapshot p)
    {
        static string Gb(long b) => (b / 1e9).ToString("0.00", CultureInfo.InvariantCulture);
        static string N(long n) => Math.Max(0, n).ToString("N0", CultureInfo.InvariantCulture);
        long heap = GC.GetGCMemoryInfo(GCKind.Any).TotalCommittedBytes;
        var view = _host()?.Offscreen;
        long device = view is { Software: true } ? (long)view.DeviceAllocated : 0;
        var parts = new List<string>
        {
            $"memory: this app {Gb(p.Committed)} GB committed (the managed heap {Gb(heap)}" +
            (device > 0 ? $", the view's drawing memory on the processor {Gb(device)}" : "") +
            $", the rest {Gb(Math.Max(0, p.Committed - heap - device))}" +
            // (each pipeline's shaders are the software driver's own memory, so in the rest; made as first needed there)
            (view?.Pipelines is { Unmade: > 0 } pl ? $", the view's pipelines among it, {pl.Made} made, {pl.Unmade} not needed yet" : "") +
            $"), {Gb(p.Ws)} GB in RAM ({Gb(p.PrivateWs)} of it its own)",
        };
        double secs = last is { } l ? (p.At - l.At) / (double)System.Diagnostics.Stopwatch.Frequency : 0;
        if (last is { } a)
            parts.Add($"{N(p.HardFaults - a.HardFaults)} hard faults (pages read back from disk) in the last {secs:0} s");
        if (p.Children > 0)
            parts.Add($"{(p.Children == 1 ? "the program" : $"the {p.Children} programs")} it started (the assistant's) {Gb(p.ChildCommitted)} GB committed, " +
                      $"{Gb(p.ChildWs)} GB in RAM" + (last is { } b && b.Children == p.Children ? $", {N(p.ChildHardFaults - b.ChildHardFaults)} hard faults" : ""));
        var m = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (GlobalMemoryStatusEx(ref m))
            parts.Add($"the PC {Gb((long)m.AvailPhys)} GB free of {Gb((long)m.TotalPhys)}, {Gb((long)(m.TotalPageFile - m.AvailPageFile))} GB committed of {Gb((long)m.TotalPageFile)}" +
                      (last is { } c ? $", its programs' hard faults {N(p.PcHardFaults - c.PcHardFaults)}" : ""));
        // what of the world it holds, and how far the region is asked to send it: a reach of 512 m at a fair had it
        // holding 31,000 prims of six regions at 2.8 GB (the blind tester's log of 2026-12-07), and nothing in the log
        // said what her reach was
        if (_host()?.Session is { } session)
        {
            var regions = session.VisibleRegions().ToList();
            parts.Add($"{regions.Count} region{(regions.Count == 1 ? "" : "s")} with {N(regions.Sum(r => (long)r.Prims.Count))} prims known, "
                      + $"the region sending what's within {session.Camera.FarClip:0} m");
        }
        return string.Join("; ", parts);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatus { public uint Length, Load; public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual; }

    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
