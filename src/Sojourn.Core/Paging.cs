using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Sojourn.Core;

/// <summary>
/// What memory costs this process on a PC short of it, read from Windows' list of processes
/// (NtQuerySystemInformation, SystemProcessInformation): hard faults (pages read back from disk, the thread that
/// touched one waiting for the disk, where a soft fault finds the page still in memory), the working set and its
/// private part, what's committed; the same for the programs this one started (the assistant's Python and its Claude
/// Code sessions); and the hard faults of every program on the PC added up. For the blind tester's PC (6.3 GB, usually
/// under 1 GB free once she's in world), where the window's thread was held seconds with almost no processor time of
/// its own and a crossing's work waited a second in the thread pool as her train's script lost her: whether
/// that was paging is read from these counts rather than guessed (Access's WindowWatch and memory line, CrossingGuard).
/// <see cref="Start"/> reads it once a second on a thread of its own (a read lists every process and thread on the PC:
/// about a millisecond), keeping the last two minutes for <see cref="Between"/>. The same list has each thread's state
/// and what it waits for (<see cref="Threads"/>, for Access's PoolWatch). Windows only; null elsewhere or if the
/// list can't be read. Claude Opus 5.5.
/// </summary>
public static class Paging
{
    /// <param name="At">Stopwatch timestamp of the read</param>
    /// <param name="HardFaults">this process's, since it started</param>
    /// <param name="PcHardFaults">every program's on the PC since the first read</param>
    /// <param name="Committed">this process's private bytes</param>
    /// <param name="Ws">its working set (what's in RAM, shared pages of programs' files included)</param>
    /// <param name="PrivateWs">the private part of the working set</param>
    /// <param name="Children">programs this one started and theirs, still running</param>
    /// <param name="ChildCommitted">their private bytes</param>
    /// <param name="ChildWs">their working sets</param>
    /// <param name="ChildHardFaults">their hard faults since they started</param>
    /// <param name="Faults">this process's page faults of every kind since it started, hard ones among them (the rest
    /// find the page still in memory: put back from the lists a trimmed working set goes to, or new)</param>
    public readonly record struct Snapshot(long At, long HardFaults, long PcHardFaults, long Committed, long Ws, long PrivateWs,
        int Children, long ChildCommitted, long ChildWs, long ChildHardFaults, long Faults = 0);

    /// <summary>A thread of this process as Windows' scheduler had it at a read: <paramref name="State"/> (KTHREAD_STATE:
    /// 1 ready, 2 running, 5 waiting...) and, waiting, <paramref name="WaitReason"/> (KWAIT_REASON); its processor time
    /// so far in 100 ns units, in the kernel and in user mode (counted at the clock's ticks, 15.6 ms apart); and how many
    /// times it has been switched to.</summary>
    public readonly record struct OsThread(int State, int WaitReason, long Kernel, long User, long Switches);

    static readonly object Gate = new();
    static nint _buf;
    static int _size;
    static bool _broken;
    static int _started;
    const int Kept = 128;
    static readonly Snapshot[] Ring = new Snapshot[Kept];
    static int _next;
    static readonly Dictionary<long, (long Created, long Faults)> _seen = new();   // each program at the last read (Gate)
    static long _pcFaults;

    // SYSTEM_PROCESS_INFORMATION (x64), as phnt has it, and the SYSTEM_THREAD_INFORMATION entries after it
    const int OffNext = 0x00, OffThreads = 0x04, OffPrivateWs = 0x08, OffHardFaults = 0x10, OffCreate = 0x20, OffPid = 0x50,
        OffParent = 0x58, OffFaults = 0x80, OffWs = 0x90, OffCommit = 0xB8, ProcessSize = 0x100;
    const int ThreadSize = 0x50, OffKernel = 0x00, OffUser = 0x08, OffTid = 0x30, OffSwitches = 0x40, OffState = 0x44, OffWaitReason = 0x48;
    const int SystemProcessInformation = 5;
    const uint StatusInfoLengthMismatch = 0xC0000004;

    /// <summary>Reads once a second from now on (the first caller starts it).</summary>
    public static void Start()
    {
        if (!OperatingSystem.IsWindows() || Interlocked.Exchange(ref _started, 1) == 1) return;
        new Thread(() =>
        {
            while (!_broken)
            {
                lock (Gate)
                {
                    if (Read() is { } s)
                    {
                        lock (Ring) Ring[_next++ % Kept] = s;
                        (_threadsBefore, _threadsLast) = (_threadsLast, new(OwnThreads(), s.At));   // (the same list, still in the buffer)
                    }
                }
                Thread.Sleep(1000);
            }
        }) { IsBackground = true, Name = "paging" }.Start();
    }

    sealed record ThreadsAt(Dictionary<int, OsThread>? Threads, long At);
    static volatile ThreadsAt? _threadsLast, _threadsBefore;

    /// <summary>This process's threads as the later of the last two once-a-second reads that was before <paramref name="ts"/>
    /// had them, and its Stopwatch timestamp: what each had used before something that held the app (Access's AppStops),
    /// the last read being perhaps the first thing to run after it.</summary>
    public static (Dictionary<int, OsThread>? Threads, long At) ThreadsBefore(long ts)
    {
        foreach (var t in new[] { _threadsLast, _threadsBefore })
            if (t != null && t.At <= ts) return (t.Threads, t.At);
        return (null, 0);
    }

    /// <summary>This process's hard faults and the PC's from the last read at or before <paramref name="from"/> to the
    /// first at or after <paramref name="to"/> (Stopwatch timestamps; a read is taken now if none is that late yet), and
    /// the span they cover in seconds; null without reads around both.</summary>
    public static (long Mine, long Pc, double Seconds)? Between(long from, long to)
    {
        if (Around(from, to) is not var (x, y)) return null;
        return (Math.Max(0, y.HardFaults - x.HardFaults), Math.Max(0, y.PcHardFaults - x.PcHardFaults), (y.At - x.At) / (double)Stopwatch.Frequency);
    }

    /// <summary>The last read at or before <paramref name="from"/> and the first at or after <paramref name="to"/>
    /// (Stopwatch timestamps; a read is taken now if none is that late yet); null without reads around both.</summary>
    public static (Snapshot Before, Snapshot After)? Around(long from, long to)
    {
        Snapshot? a = null, b = null;
        lock (Ring)
            foreach (var s in Ring)
            {
                if (s.At == 0) continue;
                if (s.At <= from && (a == null || s.At > a.Value.At)) a = s;
                if (s.At >= to && (b == null || s.At < b.Value.At)) b = s;
            }
        b ??= Stopwatch.GetTimestamp() >= to ? Read() : null;
        return a is { } x && b is { } y ? (x, y) : null;
    }

    /// <summary>This process's threads by their Windows ids, as the scheduler has them now; null on another OS or if the
    /// list can't be read.</summary>
    public static Dictionary<int, OsThread>? Threads()
    {
        if (!OperatingSystem.IsWindows() || IntPtr.Size != 8 || _broken) return null;
        lock (Gate)
        {
            try
            {
                return Query() ? OwnThreads() : null;
            }
            catch (Exception) { return null; }
        }
    }

    /// <summary><see cref="Threads"/> from the list in the buffer (under Gate).</summary>
    static Dictionary<int, OsThread>? OwnThreads()
    {
        long me = Environment.ProcessId;
        for (int off = 0; off < _size;)
        {
            nint e = _buf + off;
            if (Marshal.ReadIntPtr(e, OffPid) == me)
            {
                int n = Marshal.ReadInt32(e, OffThreads);
                var threads = new Dictionary<int, OsThread>(n);
                for (int i = 0; i < n; i++)
                {
                    nint t = e + ProcessSize + i * ThreadSize;
                    threads[(int)Marshal.ReadIntPtr(t, OffTid)] = new OsThread(Marshal.ReadInt32(t, OffState),
                        Marshal.ReadInt32(t, OffWaitReason), Marshal.ReadInt64(t, OffKernel), Marshal.ReadInt64(t, OffUser),
                        (uint)Marshal.ReadInt32(t, OffSwitches));
                }
                // (a layout that doesn't fit wouldn't have this thread, running as it reads)
                return threads.TryGetValue(GetCurrentThreadId(), out var self) && self.State == 2 ? threads : null;
            }
            int next = Marshal.ReadInt32(e, OffNext);
            if (next <= 0) break;
            off += next;
        }
        return null;
    }

    /// <summary>"this app 1,234 hard faults (pages read back from disk), the PC's programs 5,678, over 3.1 s" over
    /// <see cref="Between"/>'s span, or null.</summary>
    public static string? FaultsLine(long from, long to) =>
        Between(from, to) is { } r
            ? string.Create(CultureInfo.InvariantCulture, $"this app {r.Mine:N0} hard faults (pages read back from disk), the PC's programs {r.Pc:N0}, over {r.Seconds:0.0} s")
            : null;

    public static Snapshot? Read()
    {
        if (!OperatingSystem.IsWindows() || IntPtr.Size != 8 || _broken) return null;
        lock (Gate)
        {
            try
            {
                return Query() ? Walk(Stopwatch.GetTimestamp()) : null;
            }
            catch (Exception)
            {
                _broken = true;   // (an entry point missing or a layout that doesn't fit: not tried again)
                return null;
            }
        }
    }

    /// <summary>Windows' list of processes and their threads into the buffer (under Gate).</summary>
    static bool Query()
    {
        for (int tries = 0; ; tries++)
        {
            if (_buf == 0)
            {
                _size = Math.Max(_size, 1 << 20);
                _buf = Marshal.AllocHGlobal(_size);
            }
            uint status = NtQuerySystemInformation(SystemProcessInformation, _buf, _size, out int needed);
            if (status == 0) return true;
            if (status != StatusInfoLengthMismatch || tries >= 3) return false;
            Marshal.FreeHGlobal(_buf);
            _buf = 0;
            _size = Math.Max(needed, _size) + (256 << 10);
        }
    }

    static Snapshot? Walk(long at)
    {
        long me = Environment.ProcessId;
        var all = new Dictionary<long, (long Parent, long Created, long HardFaults, long Commit, long Ws)>();
        Snapshot? mine = null;
        for (int off = 0; off < _size;)
        {
            nint e = _buf + off;
            long pid = Marshal.ReadIntPtr(e, OffPid);
            long faults = (uint)Marshal.ReadInt32(e, OffHardFaults);
            long ws = Marshal.ReadIntPtr(e, OffWs), commit = Marshal.ReadIntPtr(e, OffCommit);
            if (pid != 0) all[pid] = (Marshal.ReadIntPtr(e, OffParent), Marshal.ReadInt64(e, OffCreate), faults, commit, ws);
            if (pid == me) mine = new Snapshot(at, faults, 0, commit, ws, Marshal.ReadInt64(e, OffPrivateWs), 0, 0, 0, 0, (uint)Marshal.ReadInt32(e, OffFaults));
            int next = Marshal.ReadInt32(e, OffNext);
            if (next <= 0) break;
            off += next;
        }
        // (a layout that doesn't fit would put this process's working set far from what .NET reads for it)
        long ownWs = Environment.WorkingSet;
        if (mine is not { } m || m.Ws <= 0 || Math.Abs(m.Ws - ownWs) > Math.Max(64L << 20, ownWs / 4))
        {
            _broken = true;
            return null;
        }
        // the PC's: each program's since the last read, added up (a sum of the totals would drop as programs end); one
        // started since counts whole, the first read only sets where each starts from
        bool first = _seen.Count == 0;
        foreach (var (pid, p) in all)
            if (!first) _pcFaults += _seen.TryGetValue(pid, out var was) && was.Created == p.Created ? Math.Max(0, p.HardFaults - was.Faults) : p.HardFaults;
        _seen.Clear();
        foreach (var (pid, p) in all) _seen[pid] = (p.Created, p.HardFaults);
        long pcFaults = _pcFaults;
        // the programs this one started, and theirs (a parent's id counts only for a program started after it: ids are
        // reused)
        var ours = new HashSet<long> { me };
        int n = 0;
        long cc = 0, cw = 0, cf = 0;
        for (bool added = true; added;)
        {
            added = false;
            foreach (var (pid, p) in all)
                if (!ours.Contains(pid) && ours.Contains(p.Parent) && all.TryGetValue(p.Parent, out var pp) && p.Created >= pp.Created)
                {
                    ours.Add(pid);
                    (n, cc, cw, cf) = (n + 1, cc + p.Commit, cw + p.Ws, cf + p.HardFaults);
                    added = true;
                }
        }
        return m with { PcHardFaults = pcFaults, Children = n, ChildCommitted = cc, ChildWs = cw, ChildHardFaults = cf };
    }

    [DllImport("ntdll.dll")]
    static extern uint NtQuerySystemInformation(int infoClass, nint info, int length, out int returnLength);
    [DllImport("kernel32.dll")]
    static extern int GetCurrentThreadId();
}
