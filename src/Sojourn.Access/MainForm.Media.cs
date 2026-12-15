using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LibreMetaverse;
using Microsoft.Extensions.Logging;
using Sojourn.Core;
using Sojourn.Core.Access;
using Sojourn.Core.Agents;
using Sojourn.Core.Leap;
using Sojourn.Render.Media;
using Sojourn.Session;
using Sojourn.Session.Assistant;
using Sojourn.Session.Media;

namespace Sojourn.Access;

/// <summary>
/// Media nearby (docs/access-app.md > Screens and web pages): what's on the screens around her (a cinema's, a club's: web
/// pages and video on objects' faces, the parcel's media), listed in Objects by Alt+Shift+8 and said by //media, played
/// here (MainForm.Screen.cs) or opened in her own browser. The page is the same one everyone there has, so a film a page
/// plays for a room full of people is heard in time with them. MediaManager looks and never plays here, so nothing is
/// loaded and no site learns of her until she plays or opens it.
/// Claude Opus 5.5, 2026-12-10, after a tester's friend asked to watch films with others; played here 2026-12-14.
/// </summary>
public sealed partial class MainForm
{
    const int ShowMedia = 3;
    const float MediaRange = 100;
    const string ParcelMediaRow = "parcelMedia";

    /// <summary>A face showing something (or the parcel's media: Thing and Prim zero). Name: its object's, once it's known.</summary>
    sealed record Screen(string Key, UUID Thing, UUID Prim, int Face, string? Name, string? PartName, string Url, bool AutoPlay, bool Worn, bool Mine,
        MediaPermission Uses, Vector3 Pos, float Dist)
    {
        public bool OfParcel => Thing == UUID.Zero;
        /// <summary>Its page is kept in the object itself (a data: address); Url is the web page that holds, if it does.</summary>
        public bool Kept { get; init; }
        /// <summary>"Cinema Screen"; a part's own name, or that it's a part, when the screen isn't the whole object.</summary>
        public string Called => OfParcel ? "This parcel's media"
            : PartName is { Length: > 0 } part ? $"{part}, part of {Name ?? "an object"}"
            : Prim != Thing ? $"part of {Name ?? "an object"}" : Name ?? "an object";
    }

    MediaManager? _media;
    bool _mediaPrivateOk;
    long _mediaLookedAt;
    /// <summary>What's showing within range as of the last second, the parcel's first, then nearest first. Any thread reads it.</summary>
    volatile IReadOnlyList<Screen> _screens = [];

    bool ShowingMedia => _objectsShow.SelectedIndex == ShowMedia;

    void StartMedia(SessionHost host)
    {
        _mediaPrivateOk = Uri.TryCreate(host.Options.LoginUri, UriKind.Absolute, out var login) && login.IsLoopback;
        var m = _media = new MediaManager(host.Session, new MediaSurfaces(), "", "", _mediaPrivateOk, line => host.Log.LogInformation("{Line}", line))
        {
            Enabled = false, Within = MediaRange, LookEveryMs = 3000,
        };
        var hooked = new System.Runtime.CompilerServices.ConditionalWeakTable<GridClient, object>();
        void Hook(GridClient c)
        {
            if (hooked.TryGetValue(c, out _)) return;
            hooked.Add(c, new object());
            m.Hook(c);
        }
        lock (AgentSession.ClientHooks) AgentSession.ClientHooks.Add(Hook);
        if (host.Session.Client is { } now) Hook(now);
        _cmd.Media = words => (Task)Invoke(() => MediaWordsAsync(words));
        host.Session.Api.Register(new ScreensApi(host.Session, this));
        host.Assistant.Confirmations.Cases.Add(new Confirmations.Case(
            // (a page played here is opened for her as much as one in her browser: the same kind, worded by the op)
            (pump, op, a) => pump == "SojournMedia" && op is "open" or "play" && FindScreen(a.Str("media")) != null ? "open" : null,
            (_, op, a) =>
            {
                if (FindScreen(a.Str("media")) is not { } s) return Task.FromResult((op == "play" ? "Play a screen here" : "Open a web page", ""));
                _screensAsked.AddOrUpdate(a, s);
                return Task.FromResult(op == "play"
                    ? ($"Play {s.Called} here", $"Its {PageWords(s.Url)}, its sound from the screen. The site sees your address.")
                    : ($"Open {Site(s.Url)} in your browser", $"What {(s.OfParcel ? "this parcel" : s.Called)} shows. The site sees your address."));
            }));
    }

    /// <summary>The screen each of the assistant's opens asked her about, by the call's own arguments: she may have walked on
    /// or the screen changed by the time she answers, and it's the site she was told that opens, or nothing.</summary>
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<JsonObject, Screen> _screensAsked = new();

    /// <summary>A few times a second: where her ears are, and each second what's showing (the log's lines for it, a screen she
    /// opened having gone on to another page).</summary>
    void WatchMedia()
    {
        if (_media is not { } m || Host?.Session is not { } s || _ops?.Client?.Network.CurrentSim is not { } sim || _ops.Me() is not { } me) { _screens = []; ScreenTick(false); return; }
        m.Listen(sim.Handle, new(me.Pos.X, me.Pos.Y, me.Pos.Z), System.Numerics.Vector3.UnitX);
        long now = Environment.TickCount64;
        if (now - _mediaLookedAt < 1000 || s.Region is not { } w) { ScreenTick(false); return; }
        _mediaLookedAt = now;
        var items = m.Locked(() => m.ItemsUnlocked
            .Where(i => i.Url.Length > 0 && !i.Url.StartsWith("about:") && !i.OnOthers && i.Kind != MediaItemKind.Page && i.Region == sim.Handle)
            // (a page kept in the object itself goes by the web page it holds, where it holds one)
            .Select(i => (i.Key, i.Kind, i.PrimId, i.Face, Url: KeptPage.Look(i.Url).Link ?? i.Url, Kept: KeptPage.Is(i.Url), Auto: i.AutoPlayFlag, i.Mine, i.Interact, i.Owner)).ToList());
        var list = new List<Screen>();
        foreach (var i in items)
        {
            if (i.Kind == MediaItemKind.Parcel)
            {
                list.Add(new Screen(i.Key, UUID.Zero, UUID.Zero, -1, null, null, i.Url, i.Auto, false, i.Mine, i.Interact, default, 0) { Kept = i.Kept });
                continue;
            }
            if (w.PrimById(i.PrimId) is not { } prim || s.Mutes.IsMuted(prim.ID, null, i.Owner)) continue;
            var root = s.Objects.RootOf(w, prim);
            bool part = root.ID != prim.ID;
            var at = w.RegionPosition(prim);
            var own = part && prim.Properties?.Name is { Length: > 0 } n && n is not ("Object" or "Primitive") && n != root.Properties?.Name ? n : null;
            list.Add(new Screen(i.Key, root.ID, prim.ID, i.Face, root.Properties?.Name is { Length: > 0 } rn ? rn : null, own, i.Url, i.Auto,
                root.ParentID != 0 && root.ParentID == _ops.Client.Self.LocalID, i.Mine, i.Interact, at, Vector3.Distance(at, me.Pos)) { Kept = i.Kept });
        }
        _screens = list.OrderBy(x => x.OfParcel ? 0 : 1).ThenBy(x => x.Dist).ToList();
        NoteScreens(now);
        FollowOpened(now);
        SayStarted(now);
        ScreenTick(true);
    }

    /// <summary>A screen's site and kind in the log, once (and again when its site changes): which services cinemas and
    /// clubs use, for a log sent to us. The site only: an address's path and query can hold a key to the room.</summary>
    void NoteScreens(long now)
    {
        if (_screensNoted.Count > 400) _screensNoted.Clear();
        foreach (var s in _screens)
        {
            var site = $"{(IsVideo(s.Url) ? "video" : "web page")} at {Site(s.Url)}";
            var had = _screensNoted.GetValueOrDefault(s.Key);
            if (had.Site == site) continue;
            // (its name comes from the region a moment after it does)
            if (!s.OfParcel && s.Name == null && (had.Since == 0 || now - had.Since < 15_000))
            {
                if (had.Since == 0) _screensNoted[s.Key] = (null, now);
                continue;
            }
            _screensNoted[s.Key] = (site, now);
            Host?.Log.LogInformation("media nearby: {Name}{Where}: {Site} ({Shape}){Auto}{Uses}", s.Called,
                s.OfParcel ? "" : string.Create(System.Globalization.CultureInfo.InvariantCulture, $", {s.Dist:0} m off at {s.Pos.X:0},{s.Pos.Y:0},{s.Pos.Z:0}, face {s.Face}"),
                site, LinkShape(s.Url) + (IsVideo(s.Url) ? VideoEnding(s.Url) : "") + (s.Kept ? ", in a page kept in the object" : ""), s.AutoPlay ? ", plays by itself" : "", s.OfParcel || (s.Uses & MediaPermission.Anyone) != 0 ? "" : $", used by {s.Uses} only");
        }
    }

    /// <summary>", .mp4": a film's file (each viewer plays it from the start) or a stream (.m3u8: everyone at the same moment).</summary>
    static string VideoEnding(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && Path.GetExtension(u.AbsolutePath) is { Length: > 1 and < 7 } ext ? $", {ext}" : "";

    readonly Dictionary<string, (string? Site, long Since)> _screensNoted = new();

    // --- words ----------------------------------------------------------------------------------------------------------

    static bool IsVideo(string url) => MediaUrls.KindOf(url, null) == MediaKind.Video;

    /// <summary>The site an address is at ("youtube.com"), or what else it is.</summary>
    static string Site(string url)
    {
        var u = MediaUrls.Parse(url);
        if (u.Host.Length > 0) return u.Host.StartsWith("www.") ? u.Host[4..] : u.Host;
        return u.Scheme is "data" or "about" or "" ? "no site, kept in the object" : u.Scheme;
    }

    static string PageWords(string url) => MediaUrls.Parse(url).Host.Length == 0 ? "a page kept in the object itself" : $"{(IsVideo(url) ? "video" : "web page")} at {Site(url)}";

    /// <summary>Objects nearby's mark on a thing that shows something.</summary>
    string ScreenMark(UUID thing) => _screens.FirstOrDefault(s => s.Thing == thing) is { } s ? IsVideo(s.Url) ? ", video" : ", web page" : "";

    string MediaEmpty => (_media?.Locked(() => _media.UnfetchedUnlocked) ?? 0) is > 0 and var n
        ? $"No screens or web pages found yet: Second Life still has to say what {n} {(n == 1 ? "shows" : "show")}. F5 looks again."
        : "No screens or web pages nearby.";

    // --- the list -------------------------------------------------------------------------------------------------------

    /// <summary>Alt+Shift+8: Objects listing what shows a web page or video, the focus in it.</summary>
    void GoMedia()
    {
        if (!ShowingMedia) _objectsShow.SelectedIndex = ShowMedia;
        GoArea(_objectsPage);
    }

    /// <summary>The list's things: a line for each address a thing shows, where the screen itself is (a cinema's screen may be a
    /// part of the whole building).</summary>
    async Task<PersonOps.Nearby> MediaPageAsync(string? filter, bool asked)
    {
        for (int i = 0; asked && i < 12 && _screens.Count == 0 && _media is { } m && m.Locked(() => m.UnfetchedUnlocked) > 0; i++) await Task.Delay(250);
        var screens = _screens.Where(s => !s.OfParcel).DistinctBy(s => (s.Thing, s.Url)).ToList();
        var things = (await _ops.ThingsAsync(screens.Select(s => s.Thing).Distinct())).ToDictionary(t => t.Id);
        var list = new List<PersonOps.Thing>();
        foreach (var of in screens.GroupBy(s => s.Thing))
        {
            if (!things.TryGetValue(of.Key, out var t)) continue;
            int row = 0;
            foreach (var s in of)
            {
                var line = t with { Page = s.Url, Row = row++, Called = s.Prim == s.Thing ? t.Name : s.Called };
                line = s.Worn ? line with { Hud = true, WornBy = UUID.Zero, Text = $"on {t.Point}" } : line with { Pos = s.Pos, Dist = s.Dist };
                if (filter == null || new[] { line.Called!, t.Name, Site(s.Url), s.Worn ? "" : t.Text ?? "" }.Any(x => x.Contains(filter, StringComparison.OrdinalIgnoreCase))) list.Add(line);
            }
        }
        return new PersonOps.Nearby(list.OrderBy(t => t.Dist).ToList(), 0, 0);
    }

    string ScreenLine(PersonOps.Thing t) => $"{t.Called}, {(t.Hud ? t.Text : _ops.Where(t.Pos))}, {PageWords(t.Page!)}{(t.Touch || t.PartTouch ? ", touchable" : "")}"
        + (_playing is { } p && p.Thing == t.Id && p.Url == t.Page ? ", playing here" : "");

    string? ParcelMediaLine => _screens.FirstOrDefault(s => s.OfParcel) is { } s
        ? $"This parcel's media, {PageWords(s.Url)}{(PlayingThis(s) ? ", playing here" : "")}. Enter: play it here or open it in your browser." : null;

    List<Screen> ScreensOn(UUID thing) => _screens.Where(s => s.Thing == thing).DistinctBy(s => s.Url).ToList();

    void OpenParcelMedia()
    {
        if (_screens.FirstOrDefault(s => s.OfParcel) is { } s) OpenScreen(s);
        else Answer("This parcel has no media now.");
    }

    void PlayParcelMedia()
    {
        if (_screens.FirstOrDefault(s => s.OfParcel) is { } s) PlayScreen(s);
        else Answer("This parcel has no media now.");
    }

    /// <summary>A thing's menu: what it shows opened, the line's own page where it shows several.</summary>
    void OpenThingPage(PersonOps.Thing t)
    {
        if (ScreenOf(t) is { } s) OpenScreen(s);
    }

    void PlayThingPage(PersonOps.Thing t)
    {
        if (ScreenOf(t) is { } s) PlayScreen(s);
    }

    /// <summary>The screen a line or a thing's menu is about (the line's own page where the thing shows several), or said
    /// why there's none.</summary>
    Screen? ScreenOf(PersonOps.Thing t)
    {
        var on = ScreensOn(t.Id);
        if ((on.FirstOrDefault(s => s.Url == t.Page) ?? (on.Count == 1 ? on[0] : null)) is { } s) return s;
        Answer(on.Count == 0 ? $"{t.Name} isn't showing anything now." : $"{t.Name} shows {on.Count} pages. Alt+Shift+8 lists each.");
        return null;
    }

    /// <summary>The thing's screen playing here (its menu has Go into its page and Stop in place of Play).</summary>
    bool PlayingOn(PersonOps.Thing t) => _playing is { } p && p.Thing == t.Id && (t.Page == null || p.Url == t.Page);

    readonly HashSet<UUID> _screensTouched = new();

    /// <summary>After a touch on a thing or a part: a click on a screen goes to its page in other viewers ("turn on media and
    /// click the screen"), and here opening it is the menu's, so the first time on each, that's added to what's said. One
    /// showing nothing yet may start at a touch: its page is said when it comes (SayStarted).</summary>
    string TouchedScreen(UUID id, UUID thing)
    {
        _screensAwaited[thing] = (Environment.TickCount64 + 20_000, ScreensOn(thing).Select(s => s.Url).ToHashSet());
        return _screens.FirstOrDefault(s => s.Thing == id || s.Prim == id) is { } s && MediaUrls.Parse(s.Url).Host.Length > 0 && _screensTouched.Add(id)
            ? $" It shows a {PageWords(s.Url)}: Play it here, on its menu, plays it, its sound from the screen." : "";
    }

    readonly Dictionary<UUID, (long Until, HashSet<string> Had)> _screensAwaited = new();

    /// <summary>A screen that came on (or went to another page) within 20 s of her touching the thing it's on.</summary>
    void SayStarted(long now)
    {
        foreach (var (thing, t) in _screensAwaited.ToList())
        {
            var s = _screens.FirstOrDefault(s => s.Thing == thing && !t.Had.Contains(s.Url));
            if (s == null && now < t.Until) continue;
            _screensAwaited.Remove(thing);
            if (s == null || _screensOpened.ContainsKey(s.Key) || PlayingThis(s)) continue;   // (one she opened is FollowOpened's to say, one playing here ScreenWatch's)
            _screenLast = s.Key;
            Announce($"{s.Called} now shows {(MediaUrls.Parse(s.Url).Host.Length > 0 ? "a " : "")}{PageWords(s.Url)}. //media play plays it here.");
        }
    }

    static string OpenWords(string? url) => url != null && IsVideo(url) ? "&Open its video in your browser" : "&Open its web page in your browser";

    // --- opening --------------------------------------------------------------------------------------------------------

    sealed record Opened(string Url, string? Next, long Since, long SaidAt);
    readonly Dictionary<string, Opened> _screensOpened = new();
    string? _screenLast;   // the one opened last

    void OpenScreen(Screen s)
    {
        var why = MediaUrls.WebRefusal(s.Url, _mediaPrivateOk);
        if (why == "slurl") { OpenLink(s.Url); return; }
        var scheme = MediaUrls.Parse(s.Url).Scheme;
        if (why == "private address") { Answer($"{s.Called} is at an address on a private network, so it isn't opened."); return; }
        if (scheme is not ("http" or "https") || !Uri.TryCreate(BrowserUrl(s.Url), UriKind.Absolute, out var u))
        {
            if (scheme == "data")
            {
                // (its words are its owner's, as a parcel's description is: the log leaves out just them)
                var words = KeptPage.Look(s.Url).Words;
                Answer($"{s.Called} shows a page kept in the object itself, with no web page in it to open. {(words.Length > 0 ? $"It says: {LineSources.Theirs(words)}" : "It has no words: a picture, most likely.")}",
                    words.Length > 0 ? LineFrom.People : LineFrom.App);
                return;
            }
            Answer(scheme == "about" ? $"{s.Called} shows nothing a browser can open."
                : $"{s.Called} shows a kind of video a browser doesn't play ({scheme}), and Sojourn Access can't play it yet.");
            return;
        }
        _screensOpened[s.Key] = new Opened(s.Url, null, 0, _screensOpened.GetValueOrDefault(s.Key)?.SaidAt ?? 0);
        _screenLast = s.Key;
        Host?.Log.LogInformation("media: opened {Name}, {Site}, in the browser", s.Called, Site(s.Url));
        // (only NVDA is told what to say whatever window is in front)
        var first = _screenOpenedOnce ? "" : Reader?.Reader == "NVDA" ? " You'll still hear chat there, and Alt+Tab comes back." : " Alt+Tab comes back.";
        _screenOpenedOnce = true;
        var music = Host?.Settings.Music == true && Host.Audio?.Music.State == "playing" ? " The parcel's music plays on: Alt+0, Sounds, Parcel's music turns it off." : "";
        Browse(u, first + music);
    }

    bool _screenOpenedOnce;

    /// <summary>What to open for a screen's address: YouTube's embedded player opened on its own refuses to play ("error
    /// 153": it wants a page around it), so its watch page, from the same moment; anything else as it is.</summary>
    static string BrowserUrl(string url)
    {
        if (Regex.Match(url, @"^https?://(?:www\.)?youtube(?:-nocookie)?\.com/embed/(?<id>[\w-]{11})(?:[?&#](?<q>.*))?$", RegexOptions.IgnoreCase) is not { Success: true } m
            || m.Groups["id"].Value is "videoseries" or "live_stream") return url;
        var start = Regex.Match(m.Groups["q"].Value, @"(?:^|[&?])start=(?<s>\d+)") is { Success: true } at ? $"&t={at.Groups["s"].Value}s" : "";
        return $"https://www.youtube.com/watch?v={m.Groups["id"].Value}{start}";
    }

    /// <summary>A screen she opened showing another address (the next film): said, once it has stayed 3 s, at most twice a
    /// minute. One that goes out of range or away is let go of.</summary>
    void FollowOpened(long now)
    {
        foreach (var (key, o) in _screensOpened.ToList())
        {
            if (_screens.FirstOrDefault(s => s.Key == key) is not { } s) { _screensOpened.Remove(key); continue; }
            if (PlayingThis(s)) continue;   // (followed and said where it plays: ScreenWatch)
            if (s.Url == o.Url) { if (o.Next != null) _screensOpened[key] = o with { Next = null }; continue; }
            if (s.Url != o.Next) { _screensOpened[key] = o with { Next = s.Url, Since = now }; continue; }
            if (now - o.Since < 3000 || now - o.SaidAt < 30_000) continue;
            _screensOpened[key] = new Opened(s.Url, null, 0, now);
            _screenLast = key;
            Announce($"{s.Called} shows something new now, {PageWords(s.Url)}. //media open opens it.");
        }
    }

    // --- //media --------------------------------------------------------------------------------------------------------

    /// <summary>//media: what's showing around her (what plays here first); //media play and //media open: the one she
    /// played, opened or was told of last, else the nearest (else the parcel's), or one by NAME; //media stop; //media
    /// list.</summary>
    Task MediaWordsAsync(string words)
    {
        var w = words.Trim();
        var verb = w.Split(' ', 2)[0].ToLowerInvariant();
        var rest = w.Length > verb.Length ? w[verb.Length..].Trim() : "";
        if (verb is "open" or "play")
        {
            var s = rest.Length == 0 ? _screens.FirstOrDefault(x => x.Key == _screenLast) ?? FindScreen(null) : FindScreen(rest);
            if (s == null) Answer(rest.Length == 0 ? MediaEmpty : $"No screen nearby called {rest}. Alt+Shift+8 lists what there is.");
            else if (verb == "play") PlayScreen(s);
            else OpenScreen(s);
        }
        else if (verb == "stop") StopScreen("yours");
        else if (verb == "list") GoMedia();
        else if (w.Length > 0) Answer("//media says what's on the screens nearby, //media play plays the nearest here, //media play NAME one by name, "
            + "//media stop stops it, //media open opens one in your browser, //media list lists them.");
        else
        {
            var shown = _screens.DistinctBy(s => (s.Thing, s.Url)).ToList();
            var here = _playing is { } p ? $"Playing here: {p.Called}. " : "";
            if (shown.Count == 0) { Answer(here + MediaEmpty); return Task.CompletedTask; }
            var said = shown.Take(3).Select(s => s.OfParcel ? $"This parcel's media, {PageWords(s.Url)}." : $"{s.Called}, {(s.Worn ? "worn" : _ops.Where(s.Pos))}, {PageWords(s.Url)}.");
            Answer(here + string.Join(" ", said) + (shown.Count > 3 ? $" And {shown.Count - 3} more." : "")
                + " Alt+Shift+8 lists " + (shown.Count == 1 ? "it" : "them") + ", //media play plays " + (shown.Count == 1 ? "it" : "the nearest")
                + " here, and //media open opens " + (shown.Count == 1 ? "it" : "the nearest") + " in your browser.");
        }
        return Task.CompletedTask;
    }

    /// <summary>A screen by its object's id or words (its name, its site; "parcel"); with none, the nearest, else the parcel's.</summary>
    Screen? FindScreen(string? words)
    {
        var all = _screens;
        if (string.IsNullOrWhiteSpace(words)) return all.FirstOrDefault(s => !s.OfParcel) ?? all.FirstOrDefault();
        var w = words.Trim();
        if (UUID.TryParse(w, out var id)) return all.FirstOrDefault(s => s.Prim == id) ?? all.FirstOrDefault(s => s.Thing == id && !s.OfParcel);
        bool Has(string? text) => text?.Contains(w, StringComparison.OrdinalIgnoreCase) == true;
        return all.FirstOrDefault(s => !s.OfParcel && (Has(s.PartName) || Has(s.Name))) ?? all.FirstOrDefault(s => Has(Site(s.Url)))
            ?? (w.Contains("parcel", StringComparison.OrdinalIgnoreCase) ? all.FirstOrDefault(s => s.OfParcel) : null);
    }

    /// <summary>SojournMedia in Sojourn Access, for the assistant: what's showing around her, one played here or opened in
    /// her browser (each asked of her first), and stopping it. The VR client's has far more.</summary>
    sealed class ScreensApi : LeapApi
    {
        public override string Name => "SojournMedia";
        public override string Desc => "what the screens around the person show (web pages and video), playing one in their app (its sound from the screen) or opening it in their own browser";

        public ScreensApi(AgentSession s, MainForm form) : base(s)
        {
            Op("list", "-> {media: [{name, object_id?, of: object|parcel, dist?, shows: web page|video, site, playing_here?}], still_asking, playing_here?}: nearest first", _ =>
            {
                var playing = form._playing;
                var r = new JsonObject
                {
                    ["media"] = new JsonArray(form._screens.DistinctBy(x => (x.Thing, x.Url)).Take(30).Select(x =>
                    {
                        var o = new JsonObject { ["name"] = x.Called, ["of"] = x.OfParcel ? "parcel" : "object", ["shows"] = IsVideo(x.Url) ? "video" : "web page", ["site"] = Site(x.Url) };
                        if (!x.OfParcel) { o["object_id"] = x.Thing.ToString(); o["dist"] = MathF.Round(x.Dist, 1); }
                        if (playing?.Key == x.Key) o["playing_here"] = true;
                        return (JsonNode)o;
                    }).ToArray()),
                    ["still_asking"] = form._media?.Locked(() => form._media.UnfetchedUnlocked) ?? 0,
                };
                if (playing != null) r["playing_here"] = playing.Called;
                return r;
            });
            Op("open", "{media?: an object's id, or words for its name or site; none: the nearest} -> {opened, site}: in the person's own browser, "
                + "once they've confirmed it", a =>
            {
                if (!form._screensAsked.TryGetValue(a, out var asked)) throw new LeapError("no screen nearby fits that: list shows what there is");
                if (form._screens.FirstOrDefault(x => x.Key == asked.Key) is not { } s || Site(s.Url) != Site(asked.Url))
                    throw new LeapError($"{asked.Called} has gone, or on to another site, since they were asked, so nothing was opened: list shows what there is");
                form.BeginInvoke(() => form.OpenScreen(s));
                return new JsonObject { ["opened"] = s.Called, ["site"] = Site(s.Url) };
            });
            Op("play", "{media?: as open} -> {playing, site}: plays it in the person's app, its sound from the screen's place, once they've confirmed it; "
                + "one at a time (another playing stops); they reach its page by F8", a =>
            {
                if (!form._screensAsked.TryGetValue(a, out var asked)) throw new LeapError("no screen nearby fits that: list shows what there is");
                if (form._screens.FirstOrDefault(x => x.Key == asked.Key) is not { } s || Site(s.Url) != Site(asked.Url))
                    throw new LeapError($"{asked.Called} has gone, or on to another site, since they were asked, so nothing plays: list shows what there is");
                form.BeginInvoke(() => form.PlayScreen(s));
                return new JsonObject { ["playing"] = s.Called, ["site"] = Site(s.Url) };
            });
            Op("stop", "-> {stopped}: stops what plays in the person's app", _ =>
            {
                if (form._playing is not { } p) throw new LeapError("nothing is playing in their app");
                form.BeginInvoke(() => form.StopScreen("yours"));
                return new JsonObject { ["stopped"] = p.Called };
            });
            Op("status", "-> {playing_here?: {name, site, title?, sound: captured|panned|starting, heard, level_db?, sessions_held, page_background}}: what plays in the person's app", _ =>
                (JsonObject)form.Invoke(() =>
                {
                    if (form._playing is not { } p || form._page?.Core is not { } core) return new JsonObject();
                    var sound = form._screenSound;
                    return new JsonObject
                    {
                        ["playing_here"] = new JsonObject
                        {
                            ["name"] = p.Called, ["site"] = Site(core.Source), ["title"] = core.DocumentTitle,
                            ["sound"] = sound?.Mode ?? "none", ["heard"] = core.IsDocumentPlayingAudio,
                            ["level_db"] = sound == null ? null : Math.Round(sound.LevelDb, 1), ["frames"] = sound?.FramesCaptured,
                            ["sessions_held"] = sound?.SessionsHeld ?? 0, ["page_background"] = form._page.Background,
                        },
                    };
                }));
        }
    }
}
