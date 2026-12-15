using Microsoft.Web.WebView2.Core;
using Sojourn.Session.Media;

namespace Sojourn.Access.Screen;

/// <summary>
/// The page of a screen played here: a WebView2 in the main window's Screen area, its controller held here rather than by
/// WebView2's own WinForms control, which ties the page's visibility to the control's (a page hidden from its start never
/// starts its media: Chromium defers a hidden frame's media until it's first shown, measured 2026-12-14). Here a page
/// stays visible to Chromium, though off screen, until it has played sound, then goes to the background, where it plays
/// on with its video track off (light on the processor), and is visible again while she's in it.
///
/// Edge's codecs (H.264, AAC: what CEF's minimal build lacks), its accessibility tree for her screen reader. No
/// developer tools, browser shortcuts, downloads, popups of their own (one her press opens comes here instead), saved
/// passwords or autofill; every permission refused. The app's own keys pressed in the page come out through
/// <see cref="AppKey"/>.
/// Claude Opus 5.5, 2026-12-14.
/// </summary>
sealed class ScreenPage : Control
{
    /// <summary>A page playing silence: a page's audio session (ScreenSound holds it quiet before anything's heard).</summary>
    public const string Silence = "<!doctype html><html><head><title>.</title></head><body><script>"
        + "const c = new AudioContext(), o = c.createOscillator(), g = c.createGain(); g.gain.value = 0; o.connect(g).connect(c.destination); o.start();"
        + "</script></body></html>";

    CoreWebView2Controller? _c;
    bool _shown, _waitsForSound = true, _ours;
    long _soundSince;
    bool _privateOk;

    public CoreWebView2? Core => _c?.CoreWebView2;
    public uint BrowserPid { get; private set; }
    /// <summary>The focus is inside the page (as WebView2 tells it).</summary>
    public bool Inside { get; private set; }

    /// <summary>A key pressed in the page that the app takes (its own keys: areas, F8, Shift+F8, ...): true if taken.</summary>
    public Func<Keys, bool>? AppKey;
    /// <summary>A Second Life link followed in the page (the app's to handle, as in chat).</summary>
    public Action<string>? Slurl;
    /// <summary>The page went somewhere by her own press: its address.</summary>
    public Action<string>? WentByHand;
    /// <summary>A navigation refused (its reason, MediaUrls': "private address" ...).</summary>
    public Action<string>? Refused;

    public ScreenPage()
    {
        SetStyle(ControlStyles.Selectable, true);
        TabStop = true;
        AccessibleRole = AccessibleRole.Pane;
    }

    public async Task OpenAsync(CoreWebView2Environment env, bool privateOk)
    {
        _privateOk = privateOk;
        var c = _c = await env.CreateCoreWebView2ControllerAsync(Handle);
        c.Bounds = ClientRectangle;
        c.IsVisible = true;
        BrowserPid = c.CoreWebView2.BrowserProcessId;
        var core = c.CoreWebView2;
        var st = core.Settings;
        st.AreDevToolsEnabled = false;
        st.AreBrowserAcceleratorKeysEnabled = false;
        st.IsStatusBarEnabled = false;
        st.IsZoomControlEnabled = false;
        st.IsPasswordAutosaveEnabled = false;
        st.IsGeneralAutofillEnabled = false;
        st.AreHostObjectsAllowed = false;
        st.IsWebMessageEnabled = false;
        // as the VR client's CEF sends it (Chrome's own with Sojourn's product after it), the engine's own version
        st.UserAgent = System.Text.RegularExpressions.Regex.Replace(st.UserAgent, @" Edg/[\d.]+", "") + " Sojourn/0.1";
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.DownloadStarting += (_, e) => e.Cancel = true;
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;   // never a window of its own
            if (e.IsUserInitiated && Uri.TryCreate(e.Uri, UriKind.Absolute, out Uri? _)) core.Navigate(e.Uri);
        };
        core.NavigationStarting += (_, e) =>
        {
            if (Refuse(e.Uri)) { e.Cancel = true; return; }
            _waitsForSound = true;
            Visibility();
            // (WebView2 counts the app's own Navigate as the user's too: ours are marked as they're asked for)
            bool ours = _ours || e.IsRedirected;
            _ours = false;
            if (!ours && e.IsUserInitiated) WentByHand?.Invoke(e.Uri);
        };
        core.FrameNavigationStarting += (_, e) => { if (Refuse(e.Uri)) e.Cancel = true; };
        core.IsDocumentPlayingAudioChanged += (_, _) =>
        {
            if (core.IsDocumentPlayingAudio) _soundSince = Environment.TickCount64;
            else _soundSince = 0;
        };
        c.AcceleratorKeyPressed += (_, e) =>
        {
            if (e.KeyEventKind is not (CoreWebView2KeyEventKind.KeyDown or CoreWebView2KeyEventKind.SystemKeyDown) || e.PhysicalKeyStatus.WasKeyDown != 0) return;
            var k = (Keys)e.VirtualKey;
            if (k is Keys.ControlKey or Keys.ShiftKey or Keys.Menu) return;
            if (GetKeyState(0x11) < 0) k |= Keys.Control;
            if (GetKeyState(0x10) < 0) k |= Keys.Shift;
            if (e.KeyEventKind == CoreWebView2KeyEventKind.SystemKeyDown || GetKeyState(0x12) < 0) k |= Keys.Alt;
            // back and forward through the page's own history (a browser's, which its shortcuts being off took away)
            if (k == (Keys.Alt | Keys.Left)) { e.Handled = true; if (core.CanGoBack) core.GoBack(); return; }
            if (k == (Keys.Alt | Keys.Right)) { e.Handled = true; if (core.CanGoForward) core.GoForward(); return; }
            if (AppKey?.Invoke(k) == true) e.Handled = true;
        };
        // Tab past the page's last control stays in the page: leaving is F8's
        c.MoveFocusRequested += (_, e) => e.Handled = true;
        c.GotFocus += (_, _) => Inside = true;
        c.LostFocus += (_, _) => Inside = false;
    }

    /// <summary>The app's own navigation (the screen's address, the silence before it, the blank after).</summary>
    public void Go(string url)
    {
        if (Core is not { } core) return;
        _ours = true;
        if (url.StartsWith("<", StringComparison.Ordinal)) core.NavigateToString(url);
        else core.Navigate(url);
    }

    bool Refuse(string url)
    {
        if (url.StartsWith("about:", StringComparison.OrdinalIgnoreCase) || url.StartsWith("data:text/html", StringComparison.OrdinalIgnoreCase)) return false;
        var why = MediaUrls.WebRefusal(url, _privateOk);
        if (why == null) return false;
        if (why == "slurl") Slurl?.Invoke(url);
        else Refused?.Invoke(why);
        return true;
    }

    /// <summary>Her area showing it (or not): Visibility follows.</summary>
    public void Show(bool shown)
    {
        _shown = shown;
        Visibility();
    }

    /// <summary>A few times a second: a page that has played sound 3 s goes to the background unless she's in it.</summary>
    public void Tick()
    {
        if (_waitsForSound && _soundSince != 0 && Environment.TickCount64 - _soundSince > 3000)
        {
            _waitsForSound = false;
            Visibility();
        }
    }

    void Visibility()
    {
        if (_c != null) _c.IsVisible = _shown || _waitsForSound;
    }

    public bool Background => _c is { IsVisible: false };

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_c != null) _c.Bounds = ClientRectangle;
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        _c?.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
    }

    public void Close()
    {
        var c = _c;
        _c = null;
        Inside = false;
        try { c?.Close(); } catch (Exception) { }
        BrowserPid = 0;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Close();
        base.Dispose(disposing);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern short GetKeyState(int vk);
}
