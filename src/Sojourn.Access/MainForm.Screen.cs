using System.Text.Json.Nodes;
using LibreMetaverse;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;
using Sojourn.Access.Screen;
using Sojourn.Session.Control;
using Sojourn.Session.Media;
using NVector3 = System.Numerics.Vector3;

namespace Sojourn.Access;

/// <summary>
/// A screen played here (docs/access-app.md > Screens and web pages): a screen's page or video in the main window's
/// Screen area (WebView2), its sound from the screen's place in world audio's mix, faded with distance as the viewer
/// fades media, for another tester who watches films with others and wanted one window and the sound from the screen. One at a time, only by her press (or the assistant's, confirmed by her): Play it here on a screen's
/// menu, //media play, the assistant's play. F8 goes into its page and back where she was; Shift+F8 stops it. The
/// screen going on to another address is followed; leaving its range or region, or a teleport, stops it. Her presses
/// in the page are hers alone: nothing goes to the region (no ObjectMediaNavigate).
/// Claude Opus 5.5.
/// </summary>
public sealed partial class MainForm
{
    const float RollOffMin = 40, RollOffMax = 80, RollOffRate = 0.02f, MediaLevel = 0.3f;   // MediaManager's, the viewer's MediaRollOff* and AudioLevelMedia

    TabPage? _screenPage;
    ScreenPage? _page;
    CoreWebView2Environment? _webEnv;
    ScreenSound? _screenSound;
    /// <summary>The screen playing here: as last seen in _screens (its Key names it), the address the page was sent to.</summary>
    Screen? _playing;
    string? _playingUrl;
    ulong _playingRegion;
    int _playGen;
    long _playStartedAt, _loadedAt, _heardAt;
    bool _titleSaid, _nothingHeardSaid, _screenKeysTaught, _screenWatcher;
    string? _playNext;
    long _playNextSince, _playNextSaidAt;
    Control? _beforePage;
    TabPage? _beforePageArea;

    bool PlayingHere => _playing != null;

    bool PlayingThis(Screen s) => _playing is { } p && p.Key == s.Key;

    /// <summary>The Screen area (not one of Alt's numbers: F8 goes in and back) and its page.</summary>
    void BuildScreen()
    {
        _screenPage = new TabPage("Screen playing here") { Name = "screenPage", AccessibleName = "Screen playing here" };
        _page = new ScreenPage { Name = "screenWeb", Dock = DockStyle.Fill, AccessibleName = "Its page" };
        _screenPage.Controls.Add(_page);
        _page.AppKey = PageKey;
        _page.Slurl = url => BeginInvoke(() => OpenLink(url));
        _page.Refused = why => BeginInvoke(() => Host?.Log.LogInformation("media: the screen's page was kept from a {Why}", why));
        _page.WentByHand = url => Host?.Log.LogInformation("media: {Name}'s page went to {Site} by her own press", _playing?.Called, Site(url));
        _areas.SelectedIndexChanged += (_, _) => _page?.Show(_areas.SelectedTab == _screenPage);
    }

    /// <summary>A key pressed inside the page that's the app's: F8 back out, Shift+F8 stop, and the main window's own
    /// command keys (areas, read-out, ...), which never reach the window from there. Page keys (Escape, Control+C, Tab,
    /// the arrows) stay the page's.</summary>
    bool PageKey(Keys k)
    {
        if (k == Keys.F8) { BeginInvoke(ScreenKey); return true; }
        if (k == (Keys.Shift | Keys.F8)) { BeginInvoke(() => StopScreen("yours")); return true; }
        if (k is Keys.Escape or (Keys.Control | Keys.C) or (Keys.Control | Keys.V) or (Keys.Control | Keys.X) or (Keys.Control | Keys.A)
            or (Keys.Control | Keys.Z) or (Keys.Control | Keys.Y) or (Keys.Control | Keys.F)) return false;
        if ((k & (Keys.Control | Keys.Alt)) == 0 && (k & Keys.KeyCode) is < Keys.F1 or > Keys.F24) return false;
        return CommandKey(k);
    }

    // --- playing --------------------------------------------------------------------------------------------------------

    /// <summary>Plays a screen here (her press, //media play, the assistant's once she's confirmed).</summary>
    async void PlayScreen(Screen s)
    {
        var why = MediaUrls.WebRefusal(s.Url, _mediaPrivateOk);
        if (why == "slurl") { OpenLink(s.Url); return; }
        if (why == "private address") { Answer($"{s.Called} is at an address on a private network, so it isn't played."); return; }
        var scheme = MediaUrls.Parse(s.Url).Scheme;
        if (scheme is not ("http" or "https") || !Uri.TryCreate(BrowserUrl(s.Url), UriKind.Absolute, out var u))
        {
            OpenScreen(s);   // (a page kept in the object with no web page in it is read out there; the rest say why)
            return;
        }
        if (PlayingThis(s)) { Answer($"{s.Called} is playing here already. F8 goes into its page."); return; }
        string stopped = "";
        if (_playing is { } other)
        {
            await EndPlayingAsync($"for {s.Called}");
            stopped = $"Stopped {other.Called}. ";
        }
        int gen = ++_playGen;
        _playing = s;
        _playingUrl = s.Url;
        _playingRegion = _ops.Client?.Network.CurrentSim?.Handle ?? 0;
        _playStartedAt = Environment.TickCount64;
        _loadedAt = _heardAt = 0;
        _titleSaid = _nothingHeardSaid = false;
        _failed = null;
        _playNext = null;
        _screenLast = s.Key;
        var teach = _screenKeysTaught ? "" : " F8 goes into its page and back, Shift+F8 stops it.";
        _screenKeysTaught = true;
        Answer($"{stopped}Playing {s.Called} here.{teach}");
        Host?.Log.LogInformation("media: playing {Name} here, {Site} (Windows {Os})", s.Called, PageWords(s.Url), Environment.OSVersion.Version);
        try
        {
            if (!await OpenPageAsync()) return;
            if (gen != _playGen)
            {
                if (_playing == null) ClosePage();   // (stopped while its page was being made: nothing else ends WebView2's processes)
                return;
            }
            var page = _page!;
            var core = page.Core!;
            core.IsMuted = false;
            var sound = _screenSound = new ScreenSound(page.BrowserPid, Host?.Audio != null && SoundWords.Missing(Host) == null, _opt.BaseDir,
                line => Host?.Log.LogInformation("{Line}", line));
            if (!_screenWatcher)
            {
                _screenWatcher = true;
                ScreenRestore.Watch(_opt.BaseDir);
            }
            SoundAt(force: true);
            // a page of silence first, so its audio session is held before anything's heard (ScreenSound)
            page.Go(ScreenPage.Silence);
            for (int i = 0; i < 30 && gen == _playGen && sound.SessionsHeld == 0; i++) await Task.Delay(100);
            if (gen != _playGen) return;
            if (sound.SessionsHeld == 0) Host?.Log.LogInformation("media: no audio session from the page in 3 s: going on");
            page.Go(u.AbsoluteUri);
        }
        catch (Exception e)
        {
            if (gen != _playGen) return;
            Host?.Log.LogInformation("media: couldn't play {Name} here: {Error}", s.Called, e.ToString());
            await EndPlayingAsync("failed");
            Answer(e is WebView2RuntimeNotFoundException
                ? "Playing here needs Microsoft Edge WebView2, which isn't on this PC. Open its web page in your browser, on the same menu, still works."
                : $"Couldn't play {s.Called} here. Open its web page in your browser, on the same menu, still works.");
        }
    }

    /// <summary>WebView2 and the page, made at the first play (its data under the app's own folder, per account).</summary>
    async Task<bool> OpenPageAsync()
    {
        if (_page is not { } page || Host is not { } host) return false;
        if (page.Core != null) return true;
        // the view's graphics aren't needed (she doesn't see the picture), and her laptop's lost its device under load:
        // drawing and decoding on the processor; autoplay as a viewer has it, once she's started it
        _webEnv ??= await CoreWebView2Environment.CreateAsync(null, Path.Combine(host.Agent.StateDir ?? _opt.BaseDir, "screen-web"),
            new CoreWebView2EnvironmentOptions("--disable-gpu --autoplay-policy=no-user-gesture-required"));
        if (_screenPage != null && !_areas.TabPages.Contains(_screenPage)) _areas.TabPages.Add(_screenPage);
        _ = page.Handle;   // (made though its area isn't showing)
        await page.OpenAsync(_webEnv, _mediaPrivateOk);
        var core = page.Core!;
        core.DocumentTitleChanged += (_, _) => TitleChanged();
        core.NavigationCompleted += (_, e) => Loaded(e.IsSuccess, e.WebErrorStatus);
        core.IsDocumentPlayingAudioChanged += (_, _) =>
        {
            if (core.IsDocumentPlayingAudio && _heardAt == 0 && _playing is { } p && _loadedAt != 0)
            {
                _heardAt = Environment.TickCount64;
                Host?.Log.LogInformation("media: {Name}'s sound first heard {Secs:0.0} s after it was started", p.Called, (_heardAt - _playStartedAt) / 1000.0);
            }
        };
        core.ProcessFailed += (_, e) =>
        {
            if (_playing is not { } p) return;
            Host?.Log.LogInformation("media: {Name}'s page: {Kind} ({Reason})", p.Called, e.ProcessFailedKind, e.Reason);
            if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited
                or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
            {
                _ = StopScreenAsync("its page stopped working", $"{p.Called}'s page stopped working. Play it here starts it again.");
            }
        };
        return true;
    }

    void TitleChanged()
    {
        if (_playing is not { } p || _page?.Core is not { } core || _loadedAt == 0 || _titleSaid) return;
        var t = core.DocumentTitle?.Trim() ?? "";
        if (t.Length == 0 || t == "." || Uri.TryCreate(t, UriKind.Absolute, out _) || t.Contains("://")) return;
        _titleSaid = true;
        // a video that's the page itself is titled by its file's name, a piece of the address: neither said nor logged
        if (Uri.TryCreate(core.Source, UriKind.Absolute, out var src) && Path.GetFileName(Uri.UnescapeDataString(src.AbsolutePath)) is { Length: > 0 } file
            && t.StartsWith(file, StringComparison.OrdinalIgnoreCase)) return;
        Announce($"{p.Called}: {t}.");
        Host?.Log.LogInformation("media: {Name}'s page: \"{Title}\"", p.Called, t);
    }

    void Loaded(bool ok, CoreWebView2WebErrorStatus status)
    {
        if (_playing is not { } p || _page?.Core is not { } core) return;
        if (core.Source.StartsWith("data:", StringComparison.Ordinal) || core.Source == "about:blank") return;   // (the silence)
        _loadedAt = Environment.TickCount64;
        if (ok)
        {
            Host?.Log.LogInformation("media: {Name}'s page loaded, {Site}, in {Secs:0.0} s", p.Called, Site(core.Source), (_loadedAt - _playStartedAt) / 1000.0);
            TitleChanged();
            return;
        }
        if (status == CoreWebView2WebErrorStatus.OperationCanceled) return;   // (a navigation of its own took its place)
        Host?.Log.LogInformation("media: {Name}'s page didn't load, {Site}: {Status}", p.Called, Site(core.Source), status);
        // a video that's the page itself reports its connection cut off as it plays (its player takes over the download):
        // said only if nothing's heard in AbortedWait (ScreenTick)
        _failed = status;
        if (status is CoreWebView2WebErrorStatus.ConnectionAborted or CoreWebView2WebErrorStatus.Unknown) return;
        SayFailed(p);
    }

    CoreWebView2WebErrorStatus? _failed;
    const long AbortedWait = 15_000;   // ms of nothing heard after a load cut off as its player took over, before it's said

    void SayFailed(Screen p)
    {
        if (_failed is not { } status) return;
        _failed = null;
        Announce($"{p.Called}'s page didn't load ({LoadWords(status)}). It may come back when the screen shows something new.");
        _titleSaid = true;
        _nothingHeardSaid = true;
    }

    static string LoadWords(CoreWebView2WebErrorStatus s) => s switch
    {
        CoreWebView2WebErrorStatus.HostNameNotResolved or CoreWebView2WebErrorStatus.CannotConnect or CoreWebView2WebErrorStatus.ServerUnreachable
            or CoreWebView2WebErrorStatus.ConnectionAborted or CoreWebView2WebErrorStatus.ConnectionReset or CoreWebView2WebErrorStatus.Disconnected
            => "its site couldn't be reached",
        CoreWebView2WebErrorStatus.Timeout => "its site took too long to answer",
        CoreWebView2WebErrorStatus.CertificateCommonNameIsIncorrect or CoreWebView2WebErrorStatus.CertificateExpired
            or CoreWebView2WebErrorStatus.ClientCertificateContainsErrors or CoreWebView2WebErrorStatus.CertificateRevoked
            or CoreWebView2WebErrorStatus.CertificateIsInvalid => "its site's security certificate isn't valid",
        _ => "its site refused it or something went wrong on the way",
    };

    /// <summary>Stops what's playing here, said.</summary>
    void StopScreen(string reason)
    {
        if (_playing is not { } p) { Answer("Nothing is playing here."); return; }
        _ = StopScreenAsync(reason, reason == "yours" ? $"Stopped {p.Called}." : $"{p.Called} stopped: {reason}.");
    }

    async Task StopScreenAsync(string reason, string said)
    {
        if (_playing is not { } p) return;
        bool inside = _areas.SelectedTab == _screenPage;
        if (inside) PageBack(say: false);
        await EndPlayingAsync(reason);
        Answer(said);
    }

    /// <summary>The page silenced, its sound let go of (its sessions back to full first: ScreenSound), then closed with
    /// WebView2's processes (a hundred or more megabytes idle, on a PC that's short of memory; the next play starts them
    /// again in about a second).</summary>
    async Task EndPlayingAsync(string reason)
    {
        if (_playing is not { } p) return;
        _playGen++;
        _playing = null;
        _playingUrl = null;
        _playNext = null;
        Host?.Log.LogInformation("media: stopped {Name} ({Reason}), after {Secs:0} s", p.Called, reason, (Environment.TickCount64 - _playStartedAt) / 1000.0);
        try
        {
            if (_page?.Core is { } core)
            {
                core.IsMuted = true;
                _page.Go("about:blank");
            }
        }
        catch (Exception) { }
        if (_screenSound is { } sound)
        {
            _screenSound = null;
            await Task.WhenAny(sound.StopAsync(), Task.Delay(2000));
        }
        ClosePage();
    }

    void ClosePage()
    {
        _page?.Close();
        _webEnv = null;
        if (_screenPage != null && _areas.TabPages.Contains(_screenPage) && _areas.SelectedTab != _screenPage) _areas.TabPages.Remove(_screenPage);
    }

    // --- each tick: where it is, how loud, what it shows ----------------------------------------------------------------

    /// <summary>A few times a second (WatchMedia): the sound's place and loudness; each second, the screen still there, in
    /// range, in her region, and showing the address it did (the next film followed).</summary>
    void ScreenTick(bool second)
    {
        if (_playing is not { } p) return;
        _page?.Tick();
        if (second) ScreenWatch(p);
        SoundAt(force: false);
        // (a video that's the page itself, its load cut off as its player took over: a remote MP4 was first heard 7 s after
        // that, and at 5 s another tester heard "didn't load" just before the film; the nothing-heard line waits
        // on this one, so only one of them is said)
        if (_failed != null && _playing is { } failed && Environment.TickCount64 - _loadedAt > AbortedWait)
        {
            if (_heardAt != 0) _failed = null;
            else SayFailed(failed);
        }
        if (_playing is { } still && _failed == null && !_nothingHeardSaid && _loadedAt != 0 && _heardAt == 0 && Environment.TickCount64 - _loadedAt > 12_000)
        {
            _nothingHeardSaid = true;
            Host?.Log.LogInformation("media: nothing heard from {Name} in 12 s since its page loaded", still.Called);
            Announce($"Nothing heard from {still.Called} yet: its page may want a press. F8 goes into it.");
        }
    }

    void ScreenWatch(Screen p)
    {
        long now = Environment.TickCount64;
        var region = _ops.Client?.Network.CurrentSim?.Handle ?? 0;
        if (region != _playingRegion) { _ = StopScreenAsync("left the region", $"{p.Called} stopped: you left its region."); return; }
        var s = _screens.FirstOrDefault(x => x.Key == p.Key);
        if (s == null)
        {
            var me = _ops.Me();
            bool far = !p.OfParcel && me is { } m && Vector3.Distance(m.Pos, p.Pos) > MediaRange - 5;
            _ = far ? StopScreenAsync("out of range", $"{p.Called} stopped: you're out of its range.")
                : StopScreenAsync("shows nothing now", $"{p.Called} stopped: it isn't showing anything now.");
            return;
        }
        _playing = s;
        if (s.Url == _playingUrl) { _playNext = null; return; }
        // the next film: followed once it's stayed 3 s, as the viewer follows it; said at most twice a minute
        if (s.Url != _playNext) { _playNext = s.Url; _playNextSince = now; return; }
        if (now - _playNextSince < 3000) return;
        _playNext = null;
        _playingUrl = s.Url;
        if (MediaUrls.WebRefusal(s.Url, _mediaPrivateOk) is not null || MediaUrls.Parse(s.Url).Scheme is not ("http" or "https")
            || !Uri.TryCreate(BrowserUrl(s.Url), UriKind.Absolute, out var u))
        {
            _ = StopScreenAsync("went to what can't play here", $"{s.Called} went on to something that can't play here, so it stopped. //media open opens it.");
            return;
        }
        Host?.Log.LogInformation("media: {Name} went on to {Site}, followed", s.Called, PageWords(s.Url));
        _loadedAt = _heardAt = 0;
        _titleSaid = _nothingHeardSaid = false;
        _failed = null;
        _playStartedAt = now;
        _page?.Go(u.AbsoluteUri);
        if (now - _playNextSaidAt >= 30_000)
        {
            _playNextSaidAt = now;
            Announce($"{s.Called} went on to something new, {PageWords(s.Url)}, playing here.");
        }
    }

    /// <summary>The sound's loudness and place: the media volume at the viewer's level, the viewer's roll-off for a face (full
    /// to 40 m, nothing at 80), from the screen's two sides; the parcel's media and something worn centred.</summary>
    void SoundAt(bool force)
    {
        if (_playing is not { } p || _screenSound is not { } sound || Host is not { } host) return;
        var me = _walk?.Me();
        float gain = MediaLevel * Math.Clamp(host.Settings.MediaVolume, 0, 2);
        bool placed = !p.OfParcel && !p.Worn && me != null;
        (double, double, double) l = default, r = default;
        float pan = 0;
        if (placed && me is { } b)
        {
            var ear = b.Pos + new NVector3(0, 0, 0.7f);
            var at = new NVector3(p.Pos.X, p.Pos.Y, p.Pos.Z);
            float d = NVector3.Distance(ear, at);
            if (d > RollOffMax) gain = 0;
            else if (d > RollOffMin)
            {
                float att = 1 + RollOffRate * (d - RollOffMin);
                gain *= MathF.Min(1, 1 / (att * att));
            }
            var (a, half) = ScreenAxis(p, at, ear);
            Utils.LongToUInts(b.Region, out uint rx, out uint ry);
            var L = at - a * half;
            var R = at + a * half;
            l = (rx + (double)L.X, ry + (double)L.Y, L.Z);
            r = (rx + (double)R.X, ry + (double)R.Y, R.Z);
            // for the page's own output, where there's no capture: the screen's bearing from her facing, left -1 to right 1
            float bearing = MathF.Atan2(at.Y - ear.Y, at.X - ear.X) - b.Yaw;
            pan = -MathF.Sin(bearing);
        }
        sound.Set(gain, placed, l, r, pan, Math.Clamp(host.Settings.AudioVolume, 0, 2));
    }

    /// <summary>The screen's width across, as its prim lies (the longer of its two sides), at most 1.5 m each way (the VR
    /// client's from the face itself), turned so its left is on her left as she faces it.</summary>
    (NVector3 Axis, float Half) ScreenAxis(Screen p, NVector3 at, NVector3 ear)
    {
        var w = Host?.Session.Region;
        if (w?.PrimById(p.Prim) is not { } prim) return (NVector3.UnitX, 0);
        var rot = w.RegionRotation(prim);
        var x = Vector3.UnitX * rot * prim.Scale.X;
        var y = Vector3.UnitY * rot * prim.Scale.Y;
        var across = new NVector3(x.X, x.Y, 0).Length() >= new NVector3(y.X, y.Y, 0).Length() ? new NVector3(x.X, x.Y, 0) : new NVector3(y.X, y.Y, 0);
        float len = across.Length();
        if (len < 0.01f) return (NVector3.UnitX, 0);
        var axis = across / len;
        var herRight = new NVector3(at.Y - ear.Y, -(at.X - ear.X), 0);
        if (NVector3.Dot(axis, herRight) < 0) axis = -axis;
        return (axis, MathF.Min(len / 2, 1.5f) * 0.8f);
    }

    /// <summary>A teleport (any): what's playing here stops.</summary>
    void ScreenTeleported()
    {
        if (_playing is { } p) _ = StopScreenAsync("teleported", $"{p.Called} stopped, as you teleported.");
    }

    // --- F8: into the page and back ----------------------------------------------------------------------------------

    /// <summary>F8: into the page playing here, or back where she was.</summary>
    void ScreenKey()
    {
        if (_playing is not { } p || _page?.Core == null || _screenPage == null)
        {
            Answer("Nothing is playing here. Alt+Shift+8 lists the screens nearby; Play it here is on a screen's menu.");
            return;
        }
        if (_areas.SelectedTab == _screenPage) { PageBack(say: true); return; }
        _beforePageArea = _areas.SelectedTab;
        _beforePage = ActiveControl;
        _screenPage.Text = _screenPage.AccessibleName = $"{p.Called}, playing here";
        _page.AccessibleName = $"{p.Called}'s page";
        _areas.SelectedTab = _screenPage;
        _page.Focus();
        FocusChanged();
    }

    void PageBack(bool say)
    {
        var area = _beforePageArea is { } a && _areas.TabPages.Contains(a) && a != _screenPage ? a : _chatPage;
        _areas.SelectedTab = area;
        var back = _beforePage is { IsDisposed: false, CanFocus: true } c && area.Contains(c) ? c : FirstControl(area);
        back?.Focus();
        FocusChanged();
        if (say) Reader?.Answer("Back from the page.", keep: false);
    }

    // --- the media volume, beside the others on Alt+0 ------------------------------------------------------------------

    void AddScreenSettings(SettingsApi api)
    {
        if (Host is not { } host) return;
        api.Add("media_volume", new SettingsApi.Setting("sound", "a screen played here: its sound (1: the viewer's own level for media)", "0-2",
            () => JsonValue.Create(MathF.Round(host.Settings.MediaVolume, 2)),
            SettingsApi.Number("media_volume", 0, 2, "", f => { host.Settings.MediaVolume = f; host.SaveSettings(); })));
    }

    /// <summary>The app ending: the page's sound back to full before its processes go.</summary>
    Task EndScreenAsync() => EndPlayingAsync("the app ending");
}
