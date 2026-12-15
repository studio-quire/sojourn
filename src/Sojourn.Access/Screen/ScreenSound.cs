using System.Runtime.InteropServices;
using Sojourn.Render.Media;
using Sojourn.Session.Media;

namespace Sojourn.Access.Screen;

/// <summary>
/// A screen played here, its sound (docs/access-app.md > Screens and web pages > Its sound): what WebView2's processes
/// play, taken by Windows' process loopback capture into world audio's mix as a media stream, placed at the screen and
/// rolled off with distance like the VR client's faces, and so heard by voice's echo canceller.
///
/// The capture is taken after the page's audio session's own volume (measured 2026-12-14: a session muted, at 0 or with
/// its channels at 0 captures silence), so the page can't simply be silenced. Instead its session's channels are held at
/// <see cref="Quiet"/> (-80 dB: under hearing, and masked by the placed copy) and the capture multiplied back up, which
/// is exact in Windows' float mix (a tone came back to the last bit). Windows keeps an audio session's volumes for the
/// next session of the same program, and every app's WebView2 is the one program (msedgewebview2.exe: a second host app
/// with its own data folder started quiet too), so the channels are put back to full before our session ends: at Stop,
/// at quit, and after a crash by the watcher process (ScreenRestore.cs), which a marker file tells. Another app's
/// session started while ours is held starts at full (measured).
///
/// Where the capture can't start (Windows 10 before 2004, or no world audio in this session) it falls back to the
/// page's own output, its channels set for a pan toward the screen and the roll-off: no echo cancelling, no head model.
///
/// Every Core Audio call is on this class's own MTA thread; the window's thread only sets fields.
/// Claude Opus 5.5, 2026-12-14.
/// </summary>
sealed class ScreenSound : IDisposable
{
    /// <summary>The page's channels while its sound comes through our mix.</summary>
    public const float Quiet = 1e-4f;
    const int Rate = 48000;

    readonly Action<string> _log;
    readonly string _marker;
    readonly bool _mixer;
    readonly int _stream;
    readonly Thread _thread;
    readonly ManualResetEventSlim _stop = new();
    readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    volatile uint _pid;
    volatile HashSet<uint> _tree = new();
    readonly object _lock = new();
    readonly List<Held> _held = new();
    readonly System.Collections.Concurrent.ConcurrentQueue<IAudioSessionControl2> _created = new();

    sealed record Held(IAudioSessionControl2 Session, uint Pid, uint Channels);

    // the window's thread's word, read each 100 ms: loudness (0.3 x the media volume x the roll-off), where from (global
    // metres: the screen's two sides), and for the fallback a pan (-1 left to 1 right) and the overall volume
    volatile float _gain, _pan;
    volatile bool _placed;
    (double X, double Y, double Z) _left, _right;
    volatile float _overall = 1;

    /// <summary>captured (through our mix), panned (the page's own output), or starting.</summary>
    public string Mode { get; private set; } = "starting";
    public string? Why { get; private set; }
    public int SessionsHeld { get { lock (_lock) return _held.Count; } }
    /// <summary>The captured sound's level over the last half second, dBFS after making up the quiet (-200: silence).</summary>
    public double LevelDb => _levelDb;
    volatile float _levelDb = -200;
    public long FramesCaptured => Interlocked.Read(ref _frames);
    long _frames;

    public ScreenSound(uint browserPid, bool mixer, string baseDir, Action<string> log)
    {
        _pid = browserPid;
        _mixer = mixer;
        _log = log;
        _marker = MarkerIn(baseDir, Environment.ProcessId);
        _stream = MediaNative.Streams - 1;   // (Access's MediaManager only looks, so it never attaches one)
        _thread = new Thread(Run) { Name = "screen sound", IsBackground = true };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    /// <summary>The marker of this app's sessions held quiet: the watcher puts WebView2's back to full if the app ends with
    /// it there (ScreenRestore.cs).</summary>
    public static string MarkerIn(string baseDir, int pid) => Path.Combine(baseDir, $"screen-sound-held-{pid}");

    public void Set(float gain, bool placed, (double, double, double) left, (double, double, double) right, float pan, float overall)
    {
        lock (_lock) { _left = left; _right = right; }
        _placed = placed;
        _pan = Math.Clamp(pan, -1, 1);
        _overall = overall;
        _gain = Math.Max(0, gain);
    }

    /// <summary>Puts the page's sessions back to full, ends the capture and the stream. Before the page's processes end
    /// (they'd keep the quiet for the next WebView2 anywhere on the PC).</summary>
    public Task StopAsync()
    {
        _stop.Set();
        return _ended.Task;
    }

    public void Dispose()
    {
        _stop.Set();
        _ended.Task.Wait(2000);
    }

    // ---- the thread ------------------------------------------------------------------------------------------------------

    sealed class Notified(ScreenSound s) : IAudioSessionNotification
    {
        public int OnSessionCreated(IAudioSessionControl2 session)
        {
            // held at once where it's the page's: before its first sound reaches the speakers at full
            try
            {
                if (session.GetProcessId(out uint pid) >= 0 && (s._tree.Contains(pid) || s.TreeNow().Contains(pid))) s.Hold(session, pid);
                else s._created.Enqueue(session);
            }
            catch (Exception) { }
            return 0;
        }
    }

    void Run()
    {
        var managers = new List<IAudioSessionManager2>();
        var notified = new Notified(this);
        IAudioClient? client = null;
        IAudioCaptureClient? capture = null;
        MediaSection? section = null;
        IntPtr format = IntPtr.Zero;
        bool attached = false;
        try
        {
            _tree = TreeNow();
            try
            {
                foreach (var m in Wasapi.SessionManagers())
                {
                    m.GetSessionEnumerator(out _);   // (notifications start only after a first enumeration)
                    m.RegisterSessionNotification(notified);
                    managers.Add(m);
                }
            }
            catch (Exception e) { _log($"media: the page's sound: sessions not watched ({e.GetType().Name} 0x{e.HResult:X8})"); }
            long lastScan = 0, lastSet = 0, lastLevel = Environment.TickCount64, captureTried = 0;
            double sq = 0;
            long sqN = 0;
            float[] buf = new float[Rate];
            while (!_stop.IsSet)
            {
                long now = Environment.TickCount64;
                if (now - lastScan >= 250)
                {
                    lastScan = now;
                    _tree = TreeNow();
                    HoldNew(managers);
                }
                // the capture, once the page's audio session is held: what it took before would be the page at full (and
                // dropped as too loud below anyway)
                if (client == null && Mode == "starting" && SessionsHeld > 0 && now - captureTried > 2000)
                {
                    captureTried = now;
                    if (!_mixer) Fallback("world audio isn't running in this session");
                    else
                    {
                        try
                        {
                            var c = Wasapi.ProcessLoopback(_pid);
                            format = Wasapi.FloatStereo(Rate);
                            c.Initialize(0, Wasapi.StreamLoopback | Wasapi.StreamAutoConvertPcm | Wasapi.StreamSrcDefaultQuality, 2_000_000, 0, format, IntPtr.Zero);
                            var iid = Wasapi.CaptureClient;
                            c.GetService(ref iid, out var co);
                            capture = (IAudioCaptureClient)co;
                            section = new MediaSection($"sojourn-access-screen-{Environment.ProcessId}-{_pid}", 1, 1, Rate);
                            unsafe { attached = MediaNative.sv_media_attach(_stream, section.Base) == 0; }
                            if (!attached) throw new InvalidOperationException("world audio refused the stream");
                            c.Start();
                            client = c;
                            Mode = "captured";
                            _log("media: the page's sound captured into world audio, placed at the screen (its own output held at -80 dB)");
                        }
                        catch (Exception e)
                        {
                            capture = null;
                            if (attached) MediaNative.sv_media_detach(_stream);
                            attached = false;
                            section?.Dispose();
                            section = null;
                            Fallback($"Windows' capture of a program's sound refused ({e.GetType().Name} 0x{e.HResult:X8}, Windows {Environment.OSVersion.Version})");
                        }
                    }
                }
                if (capture != null && section != null)
                {
                    while (capture.GetNextPacketSize(out uint next) >= 0 && next > 0)
                    {
                        if (capture.GetBuffer(out var data, out uint frames, out uint flags, out _, out _) < 0) break;
                        int n = (int)Math.Min(frames, (uint)(buf.Length / 2));
                        bool loud = false;
                        if ((flags & Wasapi.BufferSilent) != 0) Array.Clear(buf, 0, n * 2);
                        else
                        {
                            Marshal.Copy(data, buf, 0, n * 2);
                            for (int i = 0; i < n * 2; i++)
                            {
                                float x = buf[i] / Quiet;
                                if (!float.IsFinite(x) || MathF.Abs(x) > 2) loud = true;
                                buf[i] = x;
                                sq += (double)x * x;
                            }
                            sqN += n * 2;
                        }
                        // a packet too loud to be the held-quiet page is a session not held yet (it played at full for
                        // that moment): silence in our mix, rather than it made up 80 dB
                        if (loud) Array.Clear(buf, 0, n * 2);
                        capture.ReleaseBuffer(frames);
                        section.WriteSound(buf.AsSpan(0, n * 2), Rate);
                        Interlocked.Add(ref _frames, n);
                    }
                    if (now - lastLevel >= 500)
                    {
                        _levelDb = sqN > 0 && sq > 0 ? (float)(10 * Math.Log10(sq / sqN) + 3.01) : -200;
                        sq = 0; sqN = 0; lastLevel = now;
                    }
                }
                if (now - lastSet >= 100)
                {
                    lastSet = now;
                    Apply(attached);
                }
                _stop.Wait(10);
            }
        }
        catch (Exception e) { _log($"media: the page's sound stopped ({e.GetType().Name}: {e.Message})"); }
        finally
        {
            try { client?.Stop(); } catch (Exception) { }
            if (attached) MediaNative.sv_media_detach(_stream);
            section?.Dispose();
            if (format != IntPtr.Zero) Marshal.FreeHGlobal(format);
            foreach (var m in managers) try { m.UnregisterSessionNotification(notified); } catch (Exception) { }
            Restore();
            _ended.TrySetResult();
        }
    }

    void Fallback(string why)
    {
        Mode = "panned";
        Why = why;
        _log($"media: the page's sound from its own output, panned toward the screen and rolled off by its volume ({why})");
    }

    /// <summary>Gain and placing: through our mix (the page's own output held quiet), or the page's own channels.</summary>
    void Apply(bool attached)
    {
        float gain = _gain;
        if (attached)
        {
            (double, double, double) l, r;
            lock (_lock) { l = _left; r = _right; }
            if (_placed) MediaNative.sv_media_set(_stream, gain, 1, l.Item1, l.Item2, l.Item3, r.Item1, r.Item2, r.Item3);
            else MediaNative.sv_media_set(_stream, gain, 0, 0, 0, 0, 0, 0, 0);
            return;
        }
        if (Mode != "panned") return;
        // constant power across the two: full on both straight ahead, the far side silent at the side
        float g = Math.Clamp(gain / 0.3f * _overall, 0, 1), a = (_pan + 1) * MathF.PI / 4;
        float left = Math.Min(1, g * MathF.Cos(a) * MathF.Sqrt(2)), right = Math.Min(1, g * MathF.Sin(a) * MathF.Sqrt(2));
        if (!_placed) left = right = g;
        lock (_lock)
            foreach (var h in _held)
                try
                {
                    var levels = new float[h.Channels];
                    // FL, FR, FC, LFE, BL, BR, SL, SR: lefts even, rights odd, the centre and LFE between
                    for (int c = 0; c < levels.Length; c++) levels[c] = c is 2 or 3 ? (left + right) / 2 : c % 2 == 0 ? left : right;
                    var ctx = Guid.Empty;
                    ((IChannelAudioVolume)h.Session).SetAllVolumes(h.Channels, levels, ref ctx);
                }
                catch (Exception) { }
    }

    /// <summary>The page's sessions not held yet: new ones the notification queued, and any found by looking.</summary>
    void HoldNew(List<IAudioSessionManager2> managers)
    {
        var tree = _tree;
        while (_created.TryDequeue(out var s))
            try { if (s.GetProcessId(out uint pid) >= 0 && tree.Contains(pid)) Hold(s, pid); } catch (Exception) { }
        foreach (var m in managers)
        {
            try
            {
                m.GetSessionEnumerator(out var e);
                e.GetCount(out int n);
                for (int i = 0; i < n; i++)
                {
                    e.GetSession(i, out var s);
                    if (s.GetProcessId(out uint pid) >= 0 && tree.Contains(pid)) Hold(s, pid);
                }
            }
            catch (Exception) { }
        }
    }

    /// <summary>A session of the page's held quiet (once each; the marker says so before it is), or in the fallback
    /// left for Apply to set.</summary>
    void Hold(IAudioSessionControl2 s, uint pid)
    {
        lock (_lock)
        {
            string id;
            try { s.GetSessionInstanceIdentifier(out id); } catch (Exception) { return; }
            foreach (var h in _held)
            {
                try { h.Session.GetSessionInstanceIdentifier(out var had); if (had == id) return; } catch (Exception) { }
            }
            var cv = (IChannelAudioVolume)s;
            cv.GetChannelCount(out uint count);
            if (count == 0) return;
            try { File.WriteAllText(_marker, $"{Environment.ProcessId}\n"); } catch (Exception) { }
            if (Mode != "panned")
            {
                var q = new float[count];
                Array.Fill(q, Quiet);
                var ctx = Guid.Empty;
                cv.SetAllVolumes(count, q, ref ctx);
            }
            _held.Add(new Held(s, pid, count));
            _log($"media: the page's audio session held ({count} channels, its process {pid})");
        }
    }

    /// <summary>Every session of the page's back to full, the marker gone.</summary>
    void Restore()
    {
        int put = 0;
        lock (_lock)
        {
            foreach (var h in _held)
            {
                try
                {
                    var one = new float[h.Channels];
                    Array.Fill(one, 1f);
                    var ctx = Guid.Empty;
                    ((IChannelAudioVolume)h.Session).SetAllVolumes(h.Channels, one, ref ctx);
                    put++;
                }
                catch (Exception) { }   // (its process gone already: the watcher's work, if the marker's still there)
            }
            bool all = put == _held.Count;
            if (_held.Count > 0) _log($"media: the page's audio sessions back to full ({put} of {_held.Count})");
            _held.Clear();
            if (all) try { File.Delete(_marker); } catch (Exception) { }
        }
    }

    // ---- the page's processes --------------------------------------------------------------------------------------

    /// <summary>The browser process and everything under it (its audio service among them).</summary>
    HashSet<uint> TreeNow() => Tree(_pid);

    public static HashSet<uint> Tree(uint root)
    {
        var tree = new HashSet<uint> { root };
        var all = new List<(uint Pid, uint Parent)>();
        IntPtr snap = CreateToolhelp32Snapshot(2 /* TH32CS_SNAPPROCESS */, 0);
        if (snap == new IntPtr(-1)) return tree;
        try
        {
            var e = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (Process32FirstW(snap, ref e))
                do all.Add((e.th32ProcessID, e.th32ParentProcessID)); while (Process32NextW(snap, ref e));
        }
        finally { CloseHandle(snap); }
        for (bool grew = true; grew;)
        {
            grew = false;
            foreach (var (pid, parent) in all)
                if (tree.Contains(parent) && pid != 0 && tree.Add(pid)) grew = true;
        }
        return tree;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PROCESSENTRY32W
    {
        public uint dwSize, cntUsage, th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
}
