using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Sojourn.Core.Access;

namespace Sojourn.Access;

/// <summary>
/// The start of another build than the one opened (Builds.cs), from this one's process: watched until its login window is
/// up, and started over, then given up for the one before, if it ends first. Meanwhile, if that takes a moment or the
/// build is new (Windows looks a new program over before its first run), a small window says what's going on, so she's
/// never left in front of nothing. Claude Opus 5.6.
/// </summary>
sealed class BuildStart : Form
{
    /// <summary>The name of the event a started build sets once its login window is up.</summary>
    const string UpVariable = "SOJOURN_STARTED_BY";

    /// <summary>Whether another build runs instead of this one, which then ends. Whatever goes wrong here, this one runs.</summary>
    public static bool HandedOver(Builds builds, string[] args)
    {
        try { return builds.ToStart() != null && Started(builds, args); }
        catch (Exception e)
        {
            Console.Error.WriteLine($"access: couldn't start the build in use: {e}");
            return false;
        }
    }

    static bool Started(Builds builds, string[] args)
    {
        // Enter pressed again on the program while it's still starting: that start first, so its tries aren't counted twice
        using var one = new Mutex(false, builds.Lock + "-starting");
        bool held;
        try { held = one.WaitOne(TimeSpan.FromSeconds(1)); } catch (AbandonedMutexException) { held = true; }
        if (!held) return true;   // (that start has a window of its own that says how it's going: this one ends)
        try
        {
            while (builds.ToStart() is { } b)
            {
                builds.Trying(b);
                using var start = new BuildStart(b, args, fresh: builds.Read().Fresh);
                if (start.Go()) return true;
                if (start._hung) builds.GiveUp(b);   // (no second five minutes)
            }
            return false;
        }
        finally { one.ReleaseMutex(); }
    }

    /// <summary>The login window is up: said to the process that started this one, if one did.</summary>
    public static void SayUp()
    {
        if (Environment.GetEnvironmentVariable(UpVariable) is not { Length: > 0 } name) return;
        Environment.SetEnvironmentVariable(UpVariable, null);
        if (EventWaitHandle.TryOpenExisting(name, out var up)) using (up) up.Set();
    }

    /// <summary>How long a start may take, said to be going on meanwhile; then it's ended and the build before starts.</summary>
    static readonly int PatienceMs = int.TryParse(Environment.GetEnvironmentVariable("SOJOURN_TEST_START_PATIENCE"), out var ms) ? ms : 300_000;
    bool _hung;
    readonly Build _build;
    readonly string[] _args;
    readonly bool _fresh;
    readonly TextBox _words = new() { Name = "starting", AccessibleName = "Starting", ReadOnly = true, Multiline = true, Dock = DockStyle.Fill, TabStop = true };
    readonly System.Windows.Forms.Timer _tick = new() { Interval = 200 };

    BuildStart(Build build, string[] args, bool fresh)
    {
        (_build, _args, _fresh) = (build, args, fresh);
        Name = "buildStart";
        Text = $"Starting Sojourn Access {build.Version}";
        AccessibleName = Text;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(460, 140);
        MinimizeBox = MaximizeBox = false;
        Icon = AppIcon.Load();
        _words.Text = fresh ? "The first start of a new build can take a minute. Its login window comes next."
            : "Its login window comes next.";
        Controls.Add(_words);
        ActiveControl = _words;
    }

    /// <summary>Whether it started: its login window came up. Ended before that it didn't, whatever it ended with
    /// (a program that quits as if all were well leaves her with nothing); not up after PatienceMs, it's ended (_hung).</summary>
    bool Go()
    {
        var name = $"Local\\SojournAccessUp-{Guid.NewGuid():N}";
        using var up = new EventWaitHandle(false, EventResetMode.ManualReset, name);
        var psi = new ProcessStartInfo(_build.Exe) { UseShellExecute = false, WorkingDirectory = _build.Folder };
        foreach (var a in _args) psi.ArgumentList.Add(a);
        psi.Environment[UpVariable] = name;
        Process p;
        try { p = Process.Start(psi)!; }
        catch (Win32Exception) { return false; }
        AllowSetForegroundWindow(p.Id);
        using var _ = p;
        var since = Stopwatch.StartNew();
        // most starts are over before a window here would be of use
        while (!_fresh && since.ElapsedMilliseconds < 2500)
        {
            if (up.WaitOne(50)) return true;
            if (p.HasExited) return up.WaitOne(0);
        }
        bool? went = null;
        using var nvda = NvdaVoice.Load(new[] { AppContext.BaseDirectory });
        var uia = new FormVoice(this);
        long said = since.ElapsedMilliseconds;
        _tick.Tick += (_, _) =>
        {
            if (up.WaitOne(0)) went = true;
            else if (p.HasExited) went = up.WaitOne(0);
            else if (since.ElapsedMilliseconds > PatienceMs)
            {
                (_hung, went) = (true, false);
                try { p.Kill(entireProcessTree: true); } catch (Exception e) when (e is Win32Exception or InvalidOperationException) { }
            }
            if (went != null) { Close(); return; }
            // (asked for again each time: Windows takes it back at the person's next key)
            if (ActiveForm == this) AllowSetForegroundWindow(p.Id);
            if (since.ElapsedMilliseconds - said < 12_000) return;
            said = since.ElapsedMilliseconds;
            if (nvda == null || ScreenReaders.Running(nvda) != "NVDA" || !nvda.Speak("Still starting.", interrupt: false)) uia.Speak("Still starting.", interrupt: false);
        };
        Shown += (_, _) => { Activate(); _words.SelectionLength = 0; _tick.Start(); };
        FormClosing += (_, _) =>
        {
            _tick.Stop();
            // its window in front, should Windows have left it behind this one
            if (went == true && ActiveForm == this)
                try { p.Refresh(); if (p.MainWindowHandle is var w && w != 0) SetForegroundWindow(w); }
                catch (InvalidOperationException) { }
        };
        Application.Run(this);
        return went ?? true;   // (closed by her: the build goes on starting)
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _tick.Dispose();
        base.Dispose(disposing);
    }

    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint window);
}
