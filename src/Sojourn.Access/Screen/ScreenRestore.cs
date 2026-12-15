using System.Diagnostics;
using Microsoft.Web.WebView2.Core;

namespace Sojourn.Access.Screen;

/// <summary>
/// WebView2's sound put back to full after Sojourn Access ended with a screen's page held quiet (ScreenSound: Windows
/// keeps a session's volumes for the next WebView2 of any app on the PC, so a crash mid-film would leave other apps'
/// pages near silent). This program again as `--screen-restore PID BASEDIR`: started at a screen's first play, it waits
/// for that app to end; if its marker is still there, it opens a page of silence in WebView2 (a session to set), puts
/// its channels back to full and closes, so the session that ends last, and is kept, is at full. At the app's start,
/// one is started for any marker left by an app no longer running (a power cut takes the watcher too).
/// Claude Opus 5.5, 2026-12-14.
/// </summary>
static class ScreenRestore
{
    public const string Arg = "--screen-restore";

    /// <summary>The watcher for this app, once (MainForm.Screen.cs, at a first play).</summary>
    public static void Watch(string baseDir) => Start(Environment.ProcessId, baseDir);

    /// <summary>At the app's start: markers of apps no longer running, each put right by a restorer of its own.</summary>
    public static void AtStart(string baseDir)
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(baseDir, "screen-sound-held-*"))
                if (int.TryParse(Path.GetFileName(f)["screen-sound-held-".Length..], out int pid) && !Running(pid))
                    Start(pid, baseDir);
        }
        catch (Exception e) { Console.Error.WriteLine($"access: screen restore at start: {e.Message}"); }
    }

    static bool Running(int pid)
    {
        // (a number Windows has given to another program since counts as ended)
        try { using var p = Process.GetProcessById(pid); return !p.HasExited && (p.ProcessName.Contains("Sojourn", StringComparison.OrdinalIgnoreCase) || p.ProcessName == "dotnet"); }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    static void Start(int pid, string baseDir)
    {
        try
        {
            var psi = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
            // run by dotnet (in the repo) the program is the dll; a packaged build is its own exe (as Program's restart)
            if (Path.GetFileNameWithoutExtension(Environment.ProcessPath) is "dotnet")
                psi.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "SojournAccess.dll"));
            psi.ArgumentList.Add(Arg);
            psi.ArgumentList.Add(pid.ToString(System.Globalization.CultureInfo.InvariantCulture));
            psi.ArgumentList.Add(baseDir);
            using var p = Process.Start(psi);
        }
        catch (Exception e) { Console.Error.WriteLine($"access: screen restore not started: {e.Message}"); }
    }

    /// <summary>The restorer's own run (Program.Main, before anything else of the app).</summary>
    public static int Run(string[] args)
    {
        if (args.Length < 3 || !int.TryParse(args[1], out int pid)) return 2;
        string baseDir = args[2], marker = ScreenSound.MarkerIn(baseDir, pid);
        try
        {
            using var p = Process.GetProcessById(pid);
            if (pid != Environment.ProcessId && Running(pid)) p.WaitForExit();
        }
        catch (ArgumentException) { }   // (gone already)
        if (!File.Exists(marker)) return 0;
        string log = Path.Combine(baseDir, "logs", "screen-restore.txt");   // (not a .log: Send a log lists those as sessions)
        void Note(string line)
        {
            try { File.AppendAllText(log, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}\n"); } catch (Exception) { }
        }
        Note($"Sojourn Access {pid} ended with a screen's sound held quiet: putting WebView2's back to full");
        int code = 1;
        var form = new Form { ShowInTaskbar = false, Opacity = 0, FormBorderStyle = FormBorderStyle.None, Size = new Size(1, 1) };
        var host = new Panel { Dock = DockStyle.Fill };
        form.Controls.Add(host);
        var hwnd = host.Handle;   // (made without the form ever showing)
        async void Go()
        {
            CoreWebView2Controller? c = null;
            try
            {
                var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(baseDir, "screen-restore-web"),
                    new CoreWebView2EnvironmentOptions("--disable-gpu --autoplay-policy=no-user-gesture-required"));
                c = await env.CreateCoreWebView2ControllerAsync(hwnd);
                uint browser = c.CoreWebView2.BrowserProcessId;
                c.CoreWebView2.NavigateToString(ScreenPage.Silence);
                var sw = Stopwatch.StartNew();
                int put = 0;
                while (sw.ElapsedMilliseconds < 15_000 && put == 0)
                {
                    await Task.Delay(100);
                    put = await Task.Run(() => FullAgain(browser));
                }
                Note(put > 0 ? $"done: {put} session(s) at full" : "no session came in 15 s: not put back");
                if (put > 0) { File.Delete(marker); code = 0; }
            }
            catch (Exception e) { Note($"failed: {e.GetType().Name}: {e.Message}"); }
            finally
            {
                try { c?.Close(); } catch (Exception) { }
                Application.ExitThread();   // (on the window's thread: Go's awaits come back to it)
            }
        }
        var timer = new System.Windows.Forms.Timer { Interval = 50 };
        timer.Tick += (_, _) => { timer.Stop(); Go(); };
        timer.Start();
        Application.Run();
        return code;
    }

    /// <summary>On an MTA thread: every session of that browser's processes, its channels at full.</summary>
    static int FullAgain(uint browser)
    {
        int put = 0;
        var tree = ScreenSound.Tree(browser);
        foreach (var m in Wasapi.SessionManagers())
        {
            m.GetSessionEnumerator(out var e);
            e.GetCount(out int n);
            for (int i = 0; i < n; i++)
            {
                e.GetSession(i, out var s);
                if (s.GetProcessId(out uint pid) < 0 || !tree.Contains(pid)) continue;
                var cv = (IChannelAudioVolume)s;
                cv.GetChannelCount(out uint count);
                var one = new float[count];
                Array.Fill(one, 1f);
                var ctx = Guid.Empty;
                cv.SetAllVolumes(count, one, ref ctx);
                put++;
            }
        }
        return put;
    }
}
