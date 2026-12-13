using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Diagnostics.Runtime;

namespace Sojourn.Access;

/// <summary>
/// This process's own threads read from a snapshot of it (ClrMD), for <see cref="WindowWatch"/> (the window's thread
/// held) and <see cref="PoolWatch"/> (work waiting in the thread pool): one read at a time, none unless Windows has room
/// for the copy, and frames named shortly. Claude Opus 5.5 (in WindowWatch from 2026-11-10; shared 2026-12-10).
/// </summary>
static class ThreadStacks
{
    static readonly SemaphoreSlim One = new(1, 1);
    static int _reading;
    /// <summary>SOJOURN_TEST_NO_SNAPSHOT=1: every read refused as on a PC short of memory.</summary>
    static readonly bool NoSnapshot = Environment.GetEnvironmentVariable("SOJOURN_TEST_NO_SNAPSHOT") == "1";

    /// <summary>A read under way: a copy of the process, so what's written meanwhile is copied page by page, and a
    /// compaction takes 2.5-4.5 times as long.</summary>
    public static bool Reading => Volatile.Read(ref _reading) > 0;

    public sealed class Snapshot : IDisposable
    {
        readonly DataTarget _target;
        public ClrRuntime Runtime { get; }
        /// <summary>How long it waited for another read to end first.</summary>
        public long WaitedMs { get; }

        internal Snapshot(DataTarget target, ClrRuntime runtime, long waited) => (_target, Runtime, WaitedMs) = (target, runtime, waited);

        public void Dispose()
        {
            Runtime.Dispose();
            _target.Dispose();
            Interlocked.Decrement(ref _reading);
            One.Release();
        }
    }

    /// <summary>A snapshot of this process now, waiting up to <paramref name="waitMs"/> for another read to end; or null
    /// and why not, a few words for a log line. Throws what ClrMD throws.</summary>
    public static Snapshot? Take(int waitMs, out string whyNot)
    {
        whyNot = "";
        var waited = Stopwatch.StartNew();
        if (!One.Wait(waitMs))
        {
            whyNot = "another read of the app's threads was under way";
            return null;
        }
        Interlocked.Increment(ref _reading);
        bool given = false;
        try
        {
            long waitedMs = waited.ElapsedMilliseconds;
            // the runtime's reader of its state: the package's own copy beside the exe (a single file leaves it out); from
            // source, the installed runtime's. Never fetched from Microsoft's symbol server, ClrMD's last resort
            var dac = Path.Combine(AppContext.BaseDirectory, "mscordaccore.dll");
            bool single = string.IsNullOrEmpty(typeof(ThreadStacks).Assembly.Location);
            if (single && !File.Exists(dac))
            {
                whyNot = "no mscordaccore.dll beside the app";
                return null;
            }
            // the snapshot is a copy of the process that Windows charges as if all of it could be written: on a PC near
            // its commit limit it fails (the blind tester's, 2026-11-18: "Error 1455", the app at 2.1 GB), and where it
            // just fits it takes what other programs, NVDA among them, would need meanwhile. Skipped unless there's room
            var m = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            long mine;
            try { using var p = Process.GetCurrentProcess(); mine = p.PrivateMemorySize64; }
            catch (Exception) { mine = Environment.WorkingSet; }
            if (GlobalMemoryStatusEx(ref m) && (long)m.AvailPageFile < mine + (1L << 30))
            {
                whyNot = $"a copy of the app ({mine / 1e9:0.0} GB) would take most of the {m.AvailPageFile / 1e9:0.0} GB Windows has left to give";
                return null;
            }
            if (NoSnapshot)
            {
                whyNot = "no copy of the app made, for a test (SOJOURN_TEST_NO_SNAPSHOT)";
                return null;
            }
            var target = DataTarget.CreateSnapshotAndAttach(Environment.ProcessId);
            try
            {
                var runtime = File.Exists(dac) ? target.ClrVersions[0].CreateRuntime(dac) : target.ClrVersions[0].CreateRuntime();
                given = true;
                return new Snapshot(target, runtime, waitedMs);
            }
            finally { if (!given) target.Dispose(); }
        }
        finally
        {
            if (!given)
            {
                Interlocked.Decrement(ref _reading);
                One.Release();
            }
        }
    }

    /// <summary>A thread's frames, innermost first, a frame repeated at once (recursion, an async method's two
    /// MoveNexts) said once; the runtime's own frames as "[name]".</summary>
    public static List<string> Names(ClrThread thread)
    {
        var frames = new List<string>();
        foreach (var f in thread.EnumerateStackTrace())
            if (Name(f) is { } name && (frames.Count == 0 || frames[^1] != name)) frames.Add(name);
        return frames;
    }

    /// <summary>"Commands+&lt;RunAsync&gt;.MoveNext" for Sojourn.Access.Commands+&lt;RunAsync&gt;d__10's: namespaces and
    /// generic arguments left out, an async method's or lambda's own name kept; a runtime frame as "[name]"; null if
    /// neither.</summary>
    public static string? Name(ClrStackFrame f)
    {
        if (f.Method is { } m) return $"{ShortType(m.Type?.Name)}.{NoGenerics(m.Name)}";
        return f.FrameName is { Length: > 0 } n ? $"[{n}]" : null;
    }

    /// <summary>The frame's type with its namespace and the method, generic arguments left out
    /// ("System.Threading.Monitor.Enter"), for telling the runtime's frames from the app's; null for a runtime frame.</summary>
    public static string? Full(ClrStackFrame f) => f.Method is { } m ? $"{NoGenerics(m.Type?.Name)}.{NoGenerics(m.Name)}" : null;

    /// <summary>"Commands+&lt;RunAsync&gt;" for "Sojourn.Access.Commands+&lt;RunAsync&gt;d__10".</summary>
    public static string ShortType(string? type)
    {
        if (type == null) return "?";
        var t = NoGenerics(type);
        int plus = t.IndexOf('+');
        var outer = plus < 0 ? t : t[..plus];
        var sb = new StringBuilder(outer[(outer.LastIndexOf('.') + 1)..]);
        if (plus >= 0)
            foreach (var nested in t[(plus + 1)..].Split('+'))
                sb.Append('+').Append(nested.StartsWith('<') && nested.IndexOf('>') is var end and > 0 ? nested[..(end + 1)] : nested);
        return sb.ToString();
    }

    /// <summary>Generic arguments left out: they follow a name's own letters ("ConcurrentDictionary&lt;System.Type,
    /// System.__Canon&gt;", "List`1[[System.Int32]]"), where a compiler's names begin with "&lt;" after a dot or a plus
    /// ("+&lt;RunAsync&gt;d__10", "&lt;Main&gt;b__0_0").</summary>
    static string NoGenerics(string? name)
    {
        if (name == null) return "?";
        var sb = new StringBuilder(name.Length);
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (c == '`')
            {
                while (i + 1 < name.Length && char.IsDigit(name[i + 1])) i++;
                continue;
            }
            if ((c == '<' || c == '[') && i > 0 && (char.IsLetterOrDigit(name[i - 1]) || name[i - 1] == '_'))
            {
                char close = c == '<' ? '>' : ']';
                for (int depth = 0; i < name.Length; i++)
                    if (name[i] == c) depth++;
                    else if (name[i] == close && --depth == 0) break;
                continue;
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatus { public uint Length, Load; public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual; }

    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
