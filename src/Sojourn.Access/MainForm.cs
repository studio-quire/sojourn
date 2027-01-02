using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Sojourn.Core;
using Sojourn.Core.Access;
using Sojourn.Core.Agents;
using Sojourn.Session;
using Sojourn.Session.Assistant;
using Sojourn.Session.Login;
using Sojourn.Session.Social;

namespace Sojourn.Access;

/// <summary>
/// Sojourn Access's window: areas as tabs reached by Alt+1-9 (Radegast's numbers where it has the same area: 1 chat, 4
/// inventory, 5 search, 6 map and places, 7 objects), each built from standard controls a screen reader knows. What
/// arrives is read out through the person's own screen reader (A1's announcer, shared with the VR client) and waits:
/// nothing here moves the focus but the person's own keys. The session is Sojourn.Session's host, as the VR client's.
/// The areas are in MainForm.*.cs.
/// </summary>
public sealed partial class MainForm : Form
{
    readonly AccessOptions _opt;
    readonly AccessSettings _set;
    readonly string[] _args;
    public SessionHost? Host { get; private set; }
    PersonOps _ops = null!;
    Commands _cmd = null!;
    Announcer? Reader => Host?.ScreenReader?.Announcer;

    readonly TabControl _areas = new() { Name = "areas", AccessibleName = "Areas", Dock = DockStyle.Fill, TabStop = false };   // (Alt+number switches)
    readonly StatusStrip _statusStrip = new() { Name = "statusBar", AccessibleName = "Status" };
    readonly ToolStripStatusLabel _where = new() { Name = "where", Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    readonly System.Windows.Forms.Timer _tick = new() { Interval = 50 };
    readonly Sojourn.Access.Walk.WalkPad _walkPad = new();
    Sojourn.Access.Walk.WalkMode? _walk;
    Sojourn.Access.Walk.RoadLog? _roadLog;
    Sojourn.Access.Walk.HudLog? _hudLog;
    Sojourn.Access.Walk.RoadWarnings? _roadWarnings;
    Sojourn.Access.Sound.Earcons? _earcons;
    Control? _beforeWalk;
    readonly System.Windows.Forms.Timer _slow = new() { Interval = 250 };
    bool _ended;
    /// <summary>The session's steps at login (SessionHost.StartAllAsync, off the window's thread).</summary>
    Task? _starting;
    /// <summary>The session was ended (logged out, or the app quit), perhaps while it was still starting.</summary>
    public bool SessionEnded => _ended;

    public MainForm(AccessOptions opt, AccessSettings set, string[] args, Builds? builds = null)
    {
        _opt = opt;
        _set = set;
        _args = args;
        _builds = builds;
        Name = "main";
        Text = "Sojourn Access";
        Size = new Size(900, 640);
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;
        Oops = SaidOops;

        BuildChat();
        BuildConversations();
        BuildPeople();
        BuildInventory();
        BuildSearch();
        BuildPlaces();
        BuildObjects();
        BuildNotices();
        BuildAssistant();
        WirePicked();
        BuildSettings();
        BuildBuild();
        BuildLand();
        BuildScreen();
        BuildMenu();
        _areas.TabPages.AddRange(new[] { _chatPage, _conversationsPage, _peoplePage, _inventoryPage, _searchPage, _placesPage, _objectsPage, _noticesPage, _assistantPage, _settingsPage, _buildPage, _landPage });
        _statusStrip.Items.Add(_where);
        Controls.Add(_areas);
        Controls.Add(_walkPad);
        Controls.Add(_statusStrip);
        Controls.Add(_menu);   // (docked first, so at the very top)

        _areas.SelectedIndexChanged += (_, _) => { FocusChanged(); AreaShown(); };
        // in walk mode the person isn't in the conversation they came from: its lines say whose IM they are again
        _walkPad.GotFocus += (_, _) => { _inWalk = true; FocusChanged(); };
        _walkPad.LostFocus += (_, _) => { _inWalk = false; FocusChanged(); };
        _walkPad.Slash += () => BeginInvoke(() =>
        {
            _areas.SelectedTab = _chatPage;
            _chatInput.Focus();
            _chatInput.Text = "/";
            _chatInput.SelectionStart = 1;
            Reader?.Answer("Walk mode off. Say: slash.", keep: false);
        });
        Activated += (_, _) => { _active = true; FocusChanged(); };
        Deactivate += (_, _) => { _active = false; FocusChanged(); _walk?.ReleaseAll(); VoiceRelease(); TouchKeyUp(Environment.TickCount64); };
        RealInput.EnterUp = TouchKeyUp;
        _tick.Tick += (_, _) => Tick();
        _slow.Tick += (_, _) => Slow();
    }

    // --- the session --------------------------------------------------------------------------------------------------

    /// <summary>Makes the session for this account and starts it (login begins); the window stays hidden until arrival.</summary>
    Sojourn.Render.Realtime.AllocProfile? _allocs;

    public async Task StartAsync(LoginChoice c)
    {
        var handle = Handle;   // the window exists (hidden) for the screen reader's voice
        var reader = _opt.Reader;
        var options = new SessionOptions
        {
            LoginUri = c.Grid, First = c.First, Last = c.Last, Password = c.Password, PasswordFile = null,
            Start = c.Start, StartGiven = true, BridgePort = _opt.Port, Api = _opt.Api, BaseDir = _opt.BaseDir,
            Assistant = _opt.Assistant, Voice = _opt.Voice, Sounds = _opt.Sounds, Media = false,
            // Access's own quieter sound defaults first (kept in the file), then the command line's for this session only
            VrOverrides = new Action<Sojourn.Session.Control.VrSettings>[]
            {
                s => _set.ApplySessionDefaults(s, Sojourn.Session.Control.VrSettings.PathIn(_opt.BaseDir)),
                s => { if (reader is "on" or "off" or "auto") s.ScreenReader.Mode = reader; },
            },
        };
        // the renderer's trackers attach to the session's client when there's a renderer out of sight
        var host = Host = new SessionHost(options, renderHooks: _opt.Render) { App = "access" };
        host.Config.Version = AppInfo.Version;   // a packaged build's own number at the login (docs/tpv-policy.md)
        host.Config.Channel = "Sojourn Access";   // its own channel, apart from the VR client's (TPV policy 1.b; docs/directory-application.md)
        // a grid on this PC is reached over loopback alone: no port open to the network, and Windows Firewall never asks
        LibreMetaverse.Settings.BindAddress = Uri.TryCreate(c.Grid, UriKind.Absolute, out var gu) && gu.IsLoopback
            ? System.Net.IPAddress.Loopback : System.Net.IPAddress.Any;
        // the account's own state and cache under its grid (as the VR client's login screen keeps them)
        var key = Grids.KeyOf(c.Grid);
        host.Config.Grids[key] = new Sojourn.Core.Config.GridConfig { LoginUri = c.Grid };
        host.Agent.Grid = key;
        host.Agent.StateDir = StartPlaces.StateDir(_opt.BaseDir, c.Grid, c.First, c.Last);
        // the session's own records of what's said follow Alt+0's Chat logs: with IMs, or everything, off there, they were
        // still kept in two files of the session's beside them
        host.Agent.KeepsWords = what => _set.ChatLogs == "all" || _set.ChatLogs == (what == "ims" ? "conversations" : "nearby");
        // names worded as she chose from the first line (friends online at login): Alt+0's People's names (MainForm.Names.cs)
        Sojourn.Core.World.NameCache.Style = _set.NameStyle;
        // no greeting while logging in (arriving says where the keys are); after that, when a screen reader starts.
        // Off the window's thread, as the console probe runs it (FormVoice posts to the window itself): on the blind
        // tester's PC its steps held the window 3.1-3.4 s at login (the agent API's services made by
        // reflection, voice listing sound devices), however much of that is compiling
        await (_starting = Task.Run(() => host.StartAllAsync(_args, handle, new FormVoice(this), "")));
        if (_ended) return;   // (the login window closed meanwhile: the window's thread was free to take it)
        host.Assistant.Picked = PickedJson;   // (made by StartAllAsync, not there before it)
        StartChatLogs(key, c.First, c.Last);
        // no frame loop here: the autopilot (the assistant's walks) steers by the avatar dead-reckoned between updates
        host.Session.Motion.DeadReckon = Environment.GetEnvironmentVariable("SOJOURN_DEAD_RECKON") != "0";
        // the collision model (no GPU needed): walk mode's rays, paths, placing by words
        var rays = _rays = host.StartCollision();
        // the renderer out of sight: pictures for the assistant's look, touches on faces
        var view = _opt.Render ? host.StartOffscreen() : null;
        _view = view;
        // what's allocated, by type, every five minutes: for a long ride's log
        _allocs ??= Sojourn.Render.Realtime.AllocProfile.Every(line => host.Log.LogInformation("{Line}", line), 300_000);
        host.StartDescribe(view);
        // (WinForms' private members it reaches into: if a .NET update moved them, clearing lists waits on readers again)
        host.Log.LogInformation("uia: lists cleared {How}", UiaRelease.Ready ? "with readers' providers released afterward" : "as WinForms does it (its members not found)");

        _ops = new PersonOps(host.Session);
        _cmd = new Commands(_ops, Answer)
        {
            Links = () => BeginInvoke(ShowLinks),
            Clipboard = () => (string?)Invoke(() => { try { return System.Windows.Forms.Clipboard.ContainsText() ? System.Windows.Forms.Clipboard.GetText() : null; } catch { return null; } }),
            Copy = text => (string?)Invoke(() => CopyText(text)),
        };
        _walk = new Sojourn.Access.Walk.WalkMode(host, _ops, _set, rays, line => Reader?.Answer(line, restores: false)) { StopOthers = () => _cmd.StopAll() };
        // a seated crossing (a train, a car) is a line in nearby chat's history, as a walked one is (Announce)
        _walk.ForHistory += line => { if (InvokeRequired) BeginInvoke(() => AppendChat(line)); else AppendChat(line); };
        // the road under a vehicle in the session log, on a thread of its own (Walk/RoadLog.cs)
        _roadLog ??= new Sojourn.Access.Walk.RoadLog(host.Session, _walk, rays);
        _hudLog ??= new Sojourn.Access.Walk.HudLog(host.Session);
        _cmd.FeetZ = () => _walk.Me()?.Feet;
        _cmd.ObjectsRange = () => _set.ObjectsRange;
        _walk.SatDown = () => _ = _cmd.SatDownAsync();
        _cmd.After = line => { if (InvokeRequired) BeginInvoke(() => Announce(line)); else Announce(line); };
        _cmd.Describe = words => (Task)Invoke(() => DescribeWordsAsync(words));
        _cmd.About = () => AppInfo.About(_opt.BaseDir);
        _cmd.Quote = text => Answer(text, LineFrom.People);
        _cmd.HearOut = (text, theirs, holds) => HearOut(text, theirs ? LineFrom.People : LineFrom.App, holds);
        _cmd.Unsaid = text => { if (InvokeRequired) BeginInvoke(() => AppendChat(text)); else AppendChat(text); };
        _cmd.EveryStep = () => _set.WalkEveryStep;
        _cmd.HeardOutLeft = () => Reader?.HeardOutLeft ?? 0;
        _cmd.SendLog = () => BeginInvoke(() => RealInput.Ours(SendLog));
        _cmd.DeleteIms = () => BeginInvoke(DeleteAllIms);
        _cmd.ChatLog = words => BeginInvoke(() => RealInput.Ours(() => ShowChatLogs(words)));
        _cmd.JoinGroup = () => BeginInvoke(JoinLastGroup);
        _cmd.Update = words => (Task)Invoke(() => { UpdateWords(words); return Task.CompletedTask; });
        _cmd.LogOut = () => BeginInvoke(() => RealInput.Ours(AskLogOut));
        _cmd.Touch = words => (Task)Invoke(() => TouchWordsAsync(words));
        _cmd.Block = words => (Task)Invoke(() => BlockWordsAsync(words));
        _cmd.Report = words => (Task)Invoke(() => ReportWordsAsync(words));
        _cmd.Profile = words => (Task)Invoke(() => ProfileWordsAsync(words));
        _cmd.Notes = words => (Task)Invoke(() => NotesWordsAsync(words));
        _cmd.Friend = words => (Task)Invoke(() => FriendWordsAsync(words));
        _cmd.Self = (verb, words) => (Task)Invoke(() => SelfWordsAsync(verb, words));
        _cmd.Unblock = words => (Task)Invoke(() => UnblockWordsAsync(words));
        _cmd.Pay = words => (Task)Invoke(() => PayWordsAsync(words));
        _cmd.Buy = words => (Task)Invoke(() => BuyWordsAsync(words));
        _cmd.Details = words => (Task)Invoke(() => DetailsWordsAsync(words));
        _cmd.Switch = words => (Task)Invoke(() => _walk.SwitchWordsAsync(words));
        _cmd.Outfit = () => (Task)Invoke(() => OutfitListAsync());
        _cmd.Upload = words => (Task)Invoke(() => UploadWordsAsync(words));
        _cmd.Build = words => (Task)Invoke(() => BuildWordsAsync(words));
        _cmd.Land = words => (Task)Invoke(() => LandWordsAsync(words));
        _cmd.Music = MusicWords;
        _cmd.TeleportFallback = () => _set.WalkTeleportFallback;
        _cmd.AlwaysRun = () => _set.WalkAlwaysRun;
        _cmd.RoundPeople = () => _set.WalkRoundPeople;
        _cmd.AmongAudience = () => _set.WalkAudience;
        _cmd.Rays = rays;
        _cmd.ArrivalSaidAt = () => Interlocked.Read(ref _arrivalSaidAt);
        host.Session.LureTaken += _cmd.LureTaken;   // (an offer taken: where it lands her, up on a stage or not)
        _cmd.CueText = cue => _set.WalkText(cue);
        var planner = _cmd.Planner = new Sojourn.Access.Walk.PathPlanner(host.Session, rays);
        _cmd.Trails = new Sojourn.Access.Walk.Trails(host.Session);   // (where people around walk: following, a walk to someone)
        host.Session.Motion.Router = (c, from, to) => RouteAsync(planner, from, to);
        host.Session.Motion.Stalled = AutopilotStalled;
        _walkPad.Walk = _walk;
        _cmd.WalkMode = _walk;
        _walk.Walking = () => _cmd.Heading;
        // land she may not enter (Walk/WalkMode.BanLines.cs): walls to the planner, and the app's walk stopped before it
        planner.BanLines = region => _walk.Bans.SureIn(region, _walk.BanInside);
        _walk.BanStopWalk = line => _cmd.StopForBanLine(line);
        _walk.RoutePlaying = () => _cmd.RoutePlaying;
        _walk.WalkTo = (at, what, level) => _cmd.WalkForAsync(new LibreMetaverse.Vector3(at.X, at.Y, at.Z), what, level);
        _walk.Quote = text => Answer(text, LineFrom.People);
        _walk.InTurn = text => Announce(text, LineFrom.People);
        _walk.InTurnOwn = text => { if (InvokeRequired) BeginInvoke(() => Announce(text)); else Announce(text); };
        StartRouteRecording(rays);
        StartAutoSit();
        StartMedia(host);
        _cmd.Export = words => (Task)Invoke(() => ExportWordsAsync(words));
        _cmd.Import = words => (Task)Invoke(() => ImportWordsAsync(words));
        StartRides();
        // sound as a map (M4): a sound per kind of thing arriving, standing in for the viewer's new-IM, alert and call sounds
        _earcons = new Sojourn.Access.Sound.Earcons(_set, _walk, e => _set.IsMuted(SourceOf(e)) || InFriendsBurst(e)
            || (e.Kind is FeedKind.Im or FeedKind.Group && e.Session != null && e.Session == _focusedSource
                && !(_set.ImSoundHere && (e.Kind is FeedKind.Im || e.Conference))));
        host.Feed.Joined += e => BeginInvoke(() => _earcons.Arrived(e));
        StartImSounds(host);   // (someone's sound from her inventory: MainForm.ImSounds.cs)
        if (host.Audio is { } audio) { audio.ConversationSound = false; audio.CallSound = false; }
        host.Social.AppAlertSound = true;
        host.Session.Api.Register(new Sojourn.Access.Walk.WalkApi(host.Session, _walk, f => (Task)Invoke(f)));
        host.Session.Api.Register(new Sojourn.Access.Walk.RoadApi(host.Session, _roadLog.Model));
        // driving along roads, she steers and the app warns, behind walk_road (off by default), on a thread of its own
        _roadWarnings ??= new Sojourn.Access.Walk.RoadWarnings(host.Session, _walk, _roadLog.Model, _set);
        _walk.RoadWhere = _roadWarnings.WhereWords;
        _walk.Road = _roadLog.Model;   // (steering along the road, behind walk_road_steer: off by default)
        host.Session.Api.Register(new Sojourn.Access.Walk.GoApi(host.Session, _cmd));   // (the assistant's walks and hops, the app's own way)
        _set.Register(host.SettingsApi, () => BeginInvoke(() => { RefreshHistories(); _walk?.ApplyFootsteps(); }), view, host.Audio?.Sounds,
            (() => host.Session.Camera.FarClip, f => { host.Settings.DrawDistance = f; host.SaveSettings(); host.Session.Camera.SetFarClip(f); }));
        StartNames();
        StartIncognito();
        AddIncognitoSettings(host.SettingsApi);
        AddMaturitySetting(host.SettingsApi);
        AddScreenSettings(host.SettingsApi);
        StartVoiceKeys();
        StartDeviceWords();
        AddVoiceSettings(host.SettingsApi);
        StartBuilders();
        StartPointing();
        StartFriendRights();
        StartPointAt();
        _cmd.Voice = words => (Task)Invoke(() => VoiceWordsAsync(words));
        _cmd.ImSound = words => (Task)Invoke(() => ImSoundWordsAsync(words));
        StartSessionTools();
        host.ScreenReader.Shape = Shape;
        host.ScreenReader.Announcer.Spoke = Spoke;
        host.ScreenReader.Announcer.CutIn = CutIn;
        // (a lone Control or Shift still down is a key being pressed, till it's let go and known for a quiet or not)
        host.ScreenReader.Announcer.KeyAt = () => RealInput.LoneModifierHeld ? Environment.TickCount64 : RealInput.LastKeyAt;
        host.ScreenReader.Announcer.SilencedAt = () => RealInput.SilencedAt;
        host.ScreenReader.WholeReplies = true;   // rich descriptions run past the announcer's length
        host.ScreenReader.Announcer.WholeAnswers = true;   // so do F1's keys, //help, a long outfit or parcel list
        host.ScreenReader.MusicMuted = () => _set.MuteAll;
        host.ScreenReader.MusicTip = TakeMusicTip;   // (F7's, with the first song: MainForm.Music.cs)
        host.ScreenReader.ReadMine = () => _set.ReadMine;
        host.ScreenReader.Actions.ConfirmKeys = "Enter confirms, Escape cancels.";
        host.ScreenReader.Actions.ConfirmListKey = "Control N, then Tab: the whole list.";
        host.Feed.Joined += e =>
        {
            bool spell = host.Session.Private.On;   // (as it arrived, whatever has changed once the window gets to it)
            BeginInvoke(() => Joined(e, spell));
        };
        // in Do not disturb, IMs and group chat go into their conversations and logs unheard: whoever wrote was told she'd
        // see it later, and nothing else here has them
        host.Feed.Held += e =>
        {
            bool spell = host.Session.Private.On;
            BeginInvoke(() => Joined(e, spell));
        };
        host.Feed.OwnScriptErrors = () => _set.ScriptErrors;
        host.Session.OpenWebPage = offer => BeginInvoke(() => OpenLink(offer.Url));   // a script's llLoadURL, "Go to page" pressed
        StartEvents();
        HeapReturn.Start(line => host.Log.LogInformation("{Line}", line), UnderWay);
        _tick.Start();
        _slow.Start();
    }

    /// <summary>The same account again after a failed login (a mistyped password, say).</summary>
    public void Retry(LoginChoice c)
    {
        if (Host == null) return;
        Host.Agent.Password = c.Password;
        Host.Agent.Start = c.Start;
        Host.Session.RequestLogin();
    }

    /// <summary>In world for the first time: the focus in the Say box.</summary>
    public void Arrived()
    {
        _areas.SelectedTab = _chatPage;
        _chatInput.Focus();
        OutfitMoving(login: true);
        LogOutfitLater(150_000);
        FriendsWindowOpens();
        UpdateWhere();
        // no earcons, footsteps or world sounds at all is worth hearing once, before wondering at the silence
        var noSound = SoundWords.Missing(Host) is { } why ? why + " " : "";
        // (the region's own name: her avatar can come a moment after the login, and then only the greeting was heard, not where she was)
        var region = _ops.Me()?.Region ?? _ops.Client?.Network.CurrentSim?.Name;
        Reader?.Answer($"Logged in{(string.IsNullOrEmpty(region) ? "" : $", in {region}")}. {noSound}{SilencedAtLogin()}F1 for keys.", keep: false);
        if (Reader is { } r) r.Greeting = "Sojourn Access. F1 for keys.";
        _arrived = true;
        _ = ReadFavoritesAfterLoadingAsync();
        _ = SayBuildsAsync();
        _ = SayChatLogsOnceAsync();
        FillAssistantEarlier();
        _ = SayCacheClearedAsync();
        _ = SayRouteFromBeforeAsync();
        AutoSitArrived("login", 0);
    }

    void Tick()
    {
        Host?.Tick();
        _walk?.Tick();
        NoticeCutOff();
        LinesCutOff();
        if (Host?.Chat.QuitRequested == true && !_ended && !_closing) { _quitAsked = true; Close(); }   // the assistant, asked to quit
    }

    void Slow()
    {
        if (Host == null) return;
        PollNotices();
        PollAssistant();
        UpdateWhere();
        AutoRefreshLists();
        WatchWorn();
        WatchSpeakers();
        WatchCall();
        FriendsBurstSaid();
        WatchConnection();
        KeepStartPlaces();
        KeepAlwaysRun();
        WatchMusicTitle();
        WatchMusicTip();
        WatchAnimatedBy();
        KeepRouteRecording();
        WatchMedia();
    }

    string? _songInHistory;

    /// <summary>Each new song's title a line in the nearby chat history, as the reader says it (AccessWiring.Music), so
    /// one missed can be found again (the blind tester: read out, but nowhere in chat). Its switch is the
    /// read-out's (Alt+0, Music titles); F6's mute leaves the line, as it does chat's.</summary>
    void WatchMusicTitle()
    {
        if (Host?.Audio is not { } audio) return;
        var m = audio.Music;
        var title = Host.Settings.Music && m.On && m.State == "playing" ? m.Title : null;
        if (string.IsNullOrWhiteSpace(title) || Sojourn.Session.Audio.MusicStream.SameSong(title, _songInHistory)) return;
        _songInHistory = title;
        if (Host.Settings.ScreenReader.Music) AppendChat($"Now playing: {title}");
    }

    string? _lastRegion;

    /// <summary>The status bar's text; once logged in, a screen reader hears it named "Location" (a label's name is all
    /// it reads of it, so the words follow the name).</summary>
    void ShowWhere(string text, bool place)
    {
        if (_where.Text != text) _where.Text = text;
        string? name = place ? $"Location: {text}" : null;
        if (_where.AccessibleName != name) _where.AccessibleName = name;
    }

    void UpdateWhere()
    {
        if (_ops?.Me() is not { } me) { ShowWhere(Host?.Session.StatusMessage ?? "", place: false); return; }
        var c = _ops.Client!;
        var name = c.Self.Name;
        // incognito: the title (in the taskbar and Alt+Tab, where others may see it) leaves out the place
        bool incognito = Host!.Session.Private.On;
        var title = incognito ? $"Sojourn Access: {name}, incognito" : $"Sojourn Access: {name}, {me.Region}";
        if (Text != title) Text = title;
        var money = Host!.Session.BalanceKnown ? $", L${c.Self.Balance}" : "";
        RefreshParcelWords(me.Pos, me.Region);
        ShowWhere($"{me.Region} {Math.Round(me.Pos.X)}, {Math.Round(me.Pos.Y)}, {Math.Round(me.Pos.Z)}{_parcelWords}{HealthWords(c)}{money}{(incognito ? ", incognito" : "")}", place: true);
        if (_lastRegion != null && me.Region != _lastRegion && !_cmd.TeleportingSelf && Environment.TickCount64 - _teleportedAt > 15_000
            && _walk?.SeatedRecently != true)   // a seated crossing is walk mode's to say, with whether the seat held
            Announce($"Now in {me.Region}.");
        if (_lastRegion != null && me.Region != _lastRegion) OutfitMoving(login: false);
        _lastRegion = me.Region;
    }

    string _parcelWords = "";
    bool _parcelDamage;

    /// <summary>Health on the status bar, as Radegast's and the viewer's show it: where damage is on, or while it's below
    /// full (the region sends it only once something changes it, so nothing until then).</summary>
    string HealthWords(LibreMetaverse.GridClient c)
    {
        int health = (int)MathF.Round(c.Self.Health);
        return health > 0 && (_parcelDamage || health < 100) ? $", health {health}%" : "";
    }
    (string Region, LibreMetaverse.Vector3 Pos, long At) _parcelAskedAt;
    bool _parcelAsking;

    /// <summary>The status bar's parcel and its no-fly and no-build marks, as //status parcel says them: asked again on moving a
    /// few metres, reaching another region, or a minute on, as an owner may change them. No build is where she may not rez
    /// (RezRights: as the viewer decides, her own rights counted); where she may once she wears its group's tag, "build with
    /// the Builders tag". (Until lately "no build" never showed: parcelInfo's options have no build.)</summary>
    async void RefreshParcelWords(LibreMetaverse.Vector3 pos, string region)
    {
        long now = Environment.TickCount64;
        var (askedRegion, askedPos, askedAt) = _parcelAskedAt;
        if (_parcelAsking || (askedRegion == region && LibreMetaverse.Vector3.Distance(askedPos, pos) < 8 && now - askedAt < 60_000)) return;
        _parcelAsking = true;
        _parcelAskedAt = (region, pos, now);
        try
        {
            var r = await _ops.ReadAsync("TesselAgent", "parcelInfo");
            if (PersonOps.Error(r) != null) return;
            var options = r["options"] as JsonObject;
            bool Off(string option) => options?[option] is JsonValue v && v.TryGetValue<bool>(out var on) && !on;
            var fly = Off("fly") ? ", no fly" : "";
            var build = r["rez"] is JsonObject rez ? RezMark(rez) : "";
            _parcelDamage = options?["damage"] is JsonValue dv && dv.TryGetValue<bool>(out var damage) && damage;
            _parcelWords = $", {r.Str("name") ?? "unnamed parcel"}{fly}{build}{(_parcelDamage ? ", damage on" : "")}";
        }
        finally { _parcelAsking = false; }
    }

    /// <summary>parcelInfo's rez as the status bar's mark: ", no build" where she may not rez, ", build with the Builders tag"
    /// where she may once she wears it, else nothing (as "no fly" marks only what's shut).</summary>
    static string RezMark(JsonObject rez)
    {
        bool Is(string k) => rez[k] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
        return !Is("may") ? ", no build" : !Is("now") ? $", build with the {rez.Str("group") ?? "group's"} tag" : "";
    }

    /// <summary>Text onto the clipboard for a command (Commands.Copy): null once it's there, Commands.TestCopy where
    /// SOJOURN_TEST_NO_CLIPBOARD leaves it alone (it's the person's desktop's), else why not.</summary>
    static string? CopyText(string text)
    {
        if (Environment.GetEnvironmentVariable("SOJOURN_TEST_NO_CLIPBOARD") == "1") return Commands.TestCopy;
        try { Clipboard.SetText(text); return null; }
        catch (System.Runtime.InteropServices.ExternalException) { return "the clipboard is busy; try again"; }
    }

    bool _closeByHand, _quitAsked, _closing;

    /// <summary>Alt+F4 and the window's close button come as SC_CLOSE (a program's WM_CLOSE doesn't): those ask first.</summary>
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_SYSCOMMAND && ((int)m.WParam & 0xFFF0) == SC_CLOSE) _closeByHand = true;
        base.WndProc(ref m);
        _closeByHand = false;
    }

    const int WM_SYSCOMMAND = 0x0112, SC_CLOSE = 0xF060;

    /// <summary>For the question before quitting or logging out: the notecards and scripts open with changes, which go with
    /// the window (closing one alone asks), or nothing.</summary>
    string LosesEdits(string doing)
    {
        var unsaved = OwnedForms.OfType<EditorForm>().Where(f => f.Unsaved).Select(f => f.Text).ToList();
        return unsaved.Count == 0 ? "" : $"Not saved yet: {string.Join("; ", unsaved)}. {doing} loses the changes. ";
    }

    protected override async void OnFormClosing(FormClosingEventArgs e)
    {
        if (_ended) { base.OnFormClosing(e); return; }
        // (quitting already, waiting for a log: the assistant's quit asked each tick, or Alt+F4 pressed again, started
        // another beside it, each saying it waited. Neon's audit, 2026-12-30)
        if (_closing)
        {
            e.Cancel = true;
            if (_closeByHand) Reader?.Answer("Quitting once your log has gone, up to 30 seconds.", keep: false);
            return;
        }
        // Alt+F4 is next to Alt+4 (the inventory): in world, quitting asks, Enter quits and Escape stays
        if (_closeByHand && !_quitAsked && Host?.Session.Online == true && !QuitDialog.Ask(this, LosesEdits("Quitting") + LogSendWords("quitting") + "Log out and quit?"))
        {
            e.Cancel = true;
            Reader?.Answer("Still here.", keep: false);
            return;
        }
        e.Cancel = true;
        _closing = true;
        // (a log on its way: waited for while the window's still up to say how it went: SendLog.cs)
        await WaitForLogSendAsync();
        Hide();
        await EndSessionAsync();
        // Taking the window apart disconnects each control's UI Automation provider, waiting on every reader listening: the
        // blind tester's close after a failed crossing held 10 s and more (her log of one day, 21:54). Logged out and
        // the session's parts stopped, nothing is left to keep; the process goes, and Windows takes its windows with it.
        Environment.Exit(0);
    }

    /// <summary>Logs out and stops the session's parts (at most ~12 s: the grid may not answer the logout). One end, however
    /// many ask (a logout waiting for a log, and a quit meanwhile: the second had found it ended and quit under the first).</summary>
    public Task EndSessionAsync() => _ending ??= EndAsync();

    Task? _ending;

    async Task EndAsync()
    {
        if (_ended) return;
        // (logging out and an update's restart come this way: a log on its way waited for first, up to 30 s)
        await WaitForLogSendAsync();
        if (_ended) return;
        _ended = true;
        _tick.Stop();
        _slow.Stop();
        _updating?.Cancel();   // (what it has fetched stays for the next time)
        _eventsStop.Cancel();
        // the session's steps run off the window's thread at login: they finish before it's stopped, never beside it
        if (_starting is { IsCompleted: false } starting)
            try { await starting.WaitAsync(TimeSpan.FromSeconds(10)); } catch { }
        try { await EndScreenAsync().WaitAsync(TimeSpan.FromSeconds(3)); } catch { }
        _media?.Dispose();
        if (Host is { } h)
        {
            var end = Task.Run(async () => { await h.ShutdownAsync(); await h.DisposeAsync(); });
            await Task.WhenAny(end, Task.Delay(12_000));
        }
    }

    // --- read-out ------------------------------------------------------------------------------------------------------

    volatile bool _active;
    volatile string? _focusedSource;   // "nearby", a conversation's session id, or null: what the person is in
    readonly HashSet<string> _toldSessions = new();

    /// <summary>Program's word of an exception that escaped on the window's thread (logged there): said once a minute.</summary>
    public static Action<Exception>? Oops;
    long _oopsAt = long.MinValue / 2;

    void SaidOops(Exception e)
    {
        if (Environment.TickCount64 - _oopsAt < 60_000) return;
        _oopsAt = Environment.TickCount64;
        Reader?.Answer($"Something went wrong in Sojourn Access ({e.GetType().Name}); it's in the log. Carrying on.", keep: false);
    }

    /// <summary>The answer to the person's own key or command: cuts in.</summary>
    /// <summary>Help's and //logout's Log out, once she has said so (Program starts afresh at the login window).</summary>
    public event Action? LogOutAsked;

    public void Answer(string text) => Answer(text, LineFrom.App);

    /// <summary>An answer carrying words whose they are, for the session log: LineFrom.People for one that quotes
    /// someone (a listing's description, a group's charter, a notecard's line), with the quoted part marked
    /// (LineSources.Theirs) where the rest is the app's own, so a log sent keeps the rest.</summary>
    public void Answer(string text, LineFrom from)
    {
        Reader?.Answer(text, from: from);
        var shown = LineSources.Plain(text);
        if (InvokeRequired) BeginInvoke(() => AppendChat(shown));
        else AppendChat(shown);
    }

    /// <summary>A line of a route's or a walk's to be heard to its end, what's said by itself after it waiting
    /// (Announcer.HearOut).</summary>
    void HearOut(string text, LineFrom from, bool holds = true)
    {
        Reader?.HearOut(text, from, holds: holds);
        var shown = LineSources.Plain(text);
        if (InvokeRequired) BeginInvoke(() => AppendChat(shown));
        else AppendChat(shown);
    }

    /// <summary>Something that happened by itself (an arrival): in turn, like what arrives.</summary>
    void Announce(string text, LineFrom from = LineFrom.App)
    {
        Reader?.Say(AnnounceKind.Notices, text, from: from);
        AppendChat(LineSources.Plain(text));
    }

    bool _inWalk;

    void FocusChanged()
    {
        if (!_active || _inWalk) { _focusedSource = null; _imInFocus = null; return; }
        _focusedSource = _areas.SelectedTab == _chatPage ? "nearby"
            : _areas.SelectedTab == _conversationsPage && _conversations.SelectedTab?.Tag is Conversation cv ? cv.SessionId : null;
        _imInFocus = _areas.SelectedTab == _conversationsPage && _conversations.SelectedTab?.Tag is Conversation im ? im : null;
    }

    static string SourceOf(FeedEntry e) => e.Kind switch
    {
        FeedKind.Nearby => "nearby",
        FeedKind.Notice => "notices",
        _ => e.Session ?? "",
    };

    /// <summary>The announcer's line for an entry (on its thread): muted all or by source, or worded for where the person
    /// is: a conversation's lines without its name while it's the one in focus; the first line of a new IM says so.</summary>
    string? Shape(FeedEntry e, string line) => ShapeWords(e, line) is { } said ? FriendlyLinks(said) : null;

    string? ShapeWords(FeedEntry e, string line)
    {
        if (IsPartGoing(e)) return null;   // a long line's parts: "Sent in 3 parts." instead (MainForm.LongLines.cs)
        if (_set.MuteAll) return null;
        var source = SourceOf(e);
        if (_set.IsMuted(source)) return null;
        if (e.Kind == FeedKind.Notice)
        {
            if (InFriendsBurst(e)) return null;   // said with the others once they stop (MainForm.FriendsOnline.cs)
            if (OwnPayNotice(e)) return null;     // her own payment's answer says it (MainForm.Buying.cs)
            var said = Sentences(line);
            NoticeSaid(said, LogWords.FromOf(e), e.NoticeId);
            return said;
        }
        return ShapeLine(e, line);
    }

    string ShapeLine(FeedEntry e, string line)
    {
        if (e.Kind is FeedKind.Im or FeedKind.Group && e.Session != null)
        {
            // the person's own line doesn't make the conversation told: the other's answer is still a new IM
            bool first = false;
            if (!e.Mine) lock (_toldSessions) first = _toldSessions.Add(e.Session);
            if (e.Session == _focusedSource) return HistoryLine(e, stamp: false);
            if (first && e.Kind == FeedKind.Im)
                return e.Style == FeedStyle.Emote ? $"New IM: {e.Name} {e.Text}" : $"{e.Name}, new IM: {e.Text}";
            if (first && e.Conference)
                return e.Style == FeedStyle.Emote ? $"New conference: {e.Name} {e.Text}" : $"{e.Name}, new conference: {e.Text}";
        }
        return line;
    }

    // --- a notice cut off --------------------------------------------------------------------------------------------

    (string Text, long At, LineFrom From, Guid Id)? _noticeSaid;
    long _noticeCutAt;        // when a key or focus move cut it (0: not cut)
    string _noticeCutBy = "";
    nint _focusWas;
    long _focusMovedAt;

    /// <summary>A notice just handed to the reader (the announcer's thread).</summary>
    void NoticeSaid(string line, LineFrom from, Guid id)
    {
        lock (_noticeLock) { _noticeSaid = (line, Environment.TickCount64, from, id); _noticeCutAt = 0; }
    }

    readonly object _noticeLock = new();

    /// <summary>The screen reader stops speaking at a key press or a focus move, so a notice said a moment before one is
    /// lost (the guided test: "Control N to answer." gone under Alt+1). If one came before the notice could have been
    /// heard out, it's said again, once, when the keys have rested a second; not once the focus has been in the notices
    /// (they read it there), nor if it no longer waits (answered there, or gone), nor when its words were read after the
    /// cut or said again already in another line (<see cref="WordsCovered"/>: a HUD saying its dialog's words in chat
    /// too had them said a third and fourth time, 2026-11-11). The log says what cut it and how far in.</summary>
    void NoticeCutOff()
    {
        long now = Environment.TickCount64;
        var focus = GetFocus();
        if (focus != _focusWas)
        {
            // a move with no key of hers in this window: where it went, so a log can say (the blind tester's screen reader
            // went quiet in the Say box, then read the chat from the start; her log of one day had focus moves it
            // couldn't place)
            if (now - RealInput.LastKeyAt > 1000)
                Host?.Log.LogInformation("focus: moved with no key in this window for {Secs:0} s, to {Where}",
                    (now - RealInput.LastKeyAt) / 1000.0, FocusWords(focus));
            _focusWas = focus;
            _focusMovedAt = now;
        }
        string? again = null;
        var from = LineFrom.People;
        lock (_noticeLock)
        {
            if (_noticeSaid is not { } n) return;
            from = n.From;
            // Control or Shift alone is the screen reader's own key to stop or pause speech: silenced on purpose, not lost
            if (RealInput.SilencedAt > n.At || _noticesPage.ContainsFocus) { _noticeSaid = null; return; }
            // about as long as a quick screen reader voice takes over it, at least a second and at most three
            long heard = n.At + Math.Clamp(n.Text.Length * 45L, 1000, 3000);
            long cut = Math.Max(RealInput.LastKeyAt, _focusMovedAt);
            if (_noticeCutAt == 0 && cut > n.At && cut < heard)
                (_noticeCutAt, _noticeCutBy) = (cut, RealInput.LastKeyAt >= _focusMovedAt ? "a key" : "the focus moving");
            if (_noticeCutAt == 0) { if (now > heard) _noticeSaid = null; return; }
            if (now - RealInput.LastKeyAt < KeysRest || now - _focusMovedAt < KeysRest) return;
            _noticeSaid = null;
            string why = $"cut by {_noticeCutBy} {_noticeCutAt - n.At} ms in";
            if (n.Id != Guid.Empty && Host?.Session.Notify.Get(n.Id) == null) Host?.Log.LogInformation("notice not said again ({Why}): it no longer waits", why);
            else if (WordsCovered(n.Text, n.At, _noticeCutAt) is { } covered) Host?.Log.LogInformation("notice not said again ({Why}): its words were {Covered}", why, covered);
            else
            {
                again = n.Text;
                SaidAgain(again);
                Host?.Log.LogInformation("notice said again ({Why})", why);
            }
        }
        if (again != null && !_set.MuteAll) Reader?.Say(AnnounceKind.Notices, again, keep: false, from, again: true);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern nint GetFocus();

    /// <summary>Where the focus is, for the log: a control's accessible name (or its name), or outside this app.</summary>
    static string FocusWords(nint focus) =>
        focus == 0 ? "outside this app (another program's window, or none)"
        : Control.FromHandle(focus) is { } c ? $"{c.AccessibleName ?? c.Name} ({c.GetType().Name}{(c.FindForm() is { } f && f is not MainForm ? $", in {f.Text}" : "")})"
        : "a window of this app's not one of its controls";

    void MuteAll()
    {
        _set.MuteAll = !_set.MuteAll;
        _set.Save();
        Reader?.Answer(_set.MuteAll ? "Read-out muted. F6 again to hear what arrives." : "Read-out on.");
    }

    /// <summary>Control+Shift+C: the lines read from the mark to the one under review, onto the clipboard (the old NVDA
    /// add-on's copy). SOJOURN_TEST_NO_CLIPBOARD leaves the clipboard alone (it's the person's desktop's).</summary>
    void CopyFromMark()
    {
        if (Reader is not { } r) return;
        if (r.FromMark() is not { } text) { r.Answer("Nothing marked: Control+Shift+M marks where a copy starts.", keep: false); return; }
        int lines = text.Split(Environment.NewLine).Length;
        bool test = Environment.GetEnvironmentVariable("SOJOURN_TEST_NO_CLIPBOARD") == "1";
        if (!test)
            try { Clipboard.SetText(text); }
            catch (Exception e) { r.Answer($"Couldn't copy: {e.Message}", keep: false); return; }
        r.Answer($"Copied {(lines == 1 ? "1 line" : $"{lines} lines")}{(test ? " (not onto the clipboard: a test)" : "")}.", keep: false);
    }

    void ToggleTimestamps()
    {
        _set.Timestamps = !_set.Timestamps;
        _set.Save();
        Reader?.Answer(_set.Timestamps ? "Times in the histories, from the next line." : "No times in the histories.", keep: false);
    }

    /// <summary>Control+Shift+A: Firestorm's arrivals and departures within chat range read out, or none of them.</summary>
    async Task ToggleArrivalsAsync()
    {
        var all = (await SettingsOp(new JsonObject(), "get"))["settings"] as JsonObject ?? new();
        var radar = new[] { "radar_chat_range", "radar_draw_distance", "radar_region" };
        bool any = radar.Any(n => (all[n] as JsonObject)?.Str("value") is { } v && v != "off");
        var set = new JsonObject();
        foreach (var n in radar) set[n] = any ? "off" : n == "radar_chat_range" ? "both" : "off";
        var r = await SettingsOp(set, "set");
        if (PersonOps.Error(r) is { } e) { Reader?.Answer($"Not changed: {e}", keep: false); return; }
        Reader?.Answer(any ? "Arrivals and departures not read out." : "Arrivals and departures within chat range read out.", keep: false);
        if (_areas.SelectedTab == _settingsPage) _ = RefreshSettings();
    }

    /// <summary>At login, what keeps everything or nearby chat from being read, since both are kept from one session to the
    /// next without a word: the blind tester's nearby chat, muted by Shift+F6 in an earlier session, read nothing, and she
    /// thought the app had stopped reading chat. Others' conversations muted are left unsaid (a noisy
    /// group's, kept so on purpose).</summary>
    string SilencedAtLogin() =>
        _set.MuteAll ? "Read-out is muted: F6 to hear what arrives. "
        : _set.IsMuted("nearby") ? "Nearby chat is muted: Shift+F6 in it reads it out again. "
        : Host?.Settings.ScreenReader.Nearby == false ? "Nearby chat isn't read out: Alt+0's Reading out group turns it on. "
        : "";

    void MuteSource()
    {
        var source = _focusedSource ?? (_areas.SelectedTab == _conversationsPage ? null : "nearby");
        if (source == null) { Reader?.Answer("Not in a conversation."); return; }
        var name = source == "nearby" ? "Nearby chat" : (_conversations.SelectedTab?.Tag as Conversation)?.Title ?? "This conversation";
        bool muted = _set.ToggleMuted(source);
        Reader?.Answer(muted ? $"{name} muted." : $"{name} read out again.");
    }

    // --- keys -----------------------------------------------------------------------------------------------------------

    /// <summary>F1: the keys, one a line under short headings (shown in a window to read, ShowKeys).</summary>
    const string KeysHelp = """
        Areas
        Alt+1: nearby chat
        Alt+2: friends
        Alt+3: people nearby
        Alt+4: inventory
        Alt+5: search
        Alt+6: places
        Alt+7: objects
        Alt+8: notices
        Alt+9: the assistant
        Alt+0: settings
        Alt+Shift+4: the inventory's second pane
        Alt+Shift+7: what you wear, HUDs first, to touch
        Alt+Shift+8: media, the screens nearby that show a web page or video (a cinema's, a club's); Enter, then Play it here, plays it here, its sound from the screen; Open its web page opens it in your browser
        F8: into the page of the screen playing here, and back where you were
        Shift+F8: stop the screen playing here
        Alt or F10: the menu bar
        Control+Tab or Control+Page Down: the next conversation (IMs and group chats), with Shift or Page Up the one before
        Control+W: close a conversation; anywhere else (the inventory, settings), back to Say
        In a conversation, the Applications key: a sound of its own for their IMs
        On Friends, the Applications key: start a conference with several of them
        Tab and Shift+Tab: between the history and where you type
        In nearby chat, Tab from Say: the history, then the people nearby

        Chat
        Enter: say
        Shift+Enter: whisper
        :waves at the start of a line: an emote, as /me waves
        Control+Enter: shout
        //help in the Say box: the slash commands
        Control+Backspace: delete the word before the caret
        Control+Shift+G: your active gestures, to play one
        A gesture's trigger typed in the Say box plays it

        Notices
        Control+N: the newest notice
        On a notice, 1 to 9, 0, minus and equals: press its keys
        On a notice, Delete: ignore it, unanswered (a script menu's Ignore)
        On a notice, the Applications key: its keys in a menu
        Escape: back where Control+N came from

        Lists
        Applications key: a person's or object's actions, the same for a person in every list, their IM and their profile
        F5: refresh a list
        On one of your groups, the Applications key: its chat, your title in it, its members and notices, whether you get them

        Settings
        Alt+0: settings, in groups, back on the row you left
        In Settings, Page Down and Page Up: the next group and the one before
        On a group's first row, Right and Left too; Enter: its first setting
        In Settings, Tab: the list of groups, by the arrows or a letter; Tab or Enter back to the settings
        Alt+0 again: which group you're in
        On a setting, Enter, Space or Right: its next value; with Shift, or Left, the one before

        Reading out
        F6: mute read-out
        Shift+F6: mute this conversation
        Control+left bracket and Control+right bracket: back and forward through what was read
        With Shift: the oldest and newest
        Control+1 to Control+9: the last nine messages, 1 the newest
        Control+R: repeat
        Control+Shift+M: mark a line
        Control+Shift+C: copy from the mark to the line you're on
        Control+Shift+L: copy the assistant's last answer, whole
        Control+Shift+K: the links seen in chat, IMs and notices; Enter opens one
        Read-out menu, Chat logs, or //chatlog: what's been said, kept on this PC; //chatlog NAME: that conversation's
        //deleteims: every IM and group chat kept on this PC deleted, once you confirm
        Control+Shift+Y: what you've blocked; Enter or Delete unblocks one
        Enter on a line with a link in a history: opens it
        Control+Shift+T: times in the histories
        Control+Shift+A: arrivals and departures read out

        Music
        F7: the parcel's music off, and on again
        //music down and //music up: quieter and louder; //music alone: how loud it is and what's playing

        Describing
        Control+D: what's selected, or where you are
        Control+Shift+D: you and what you're wearing
        The same key again: more
        Control+Shift+W: what you're wearing
        Control+Shift+N: your animations, what started each, and whether you're dancing; //animations NAME: someone's
        //saveoutfit and a name: save what you're wearing as an outfit, a folder of links in My Outfits

        Going places
        Control+G: teleport to the SLurl on the clipboard
        Control+Shift+H: teleport home
        Control+Shift+S: auto-sit on or off: sat back on your seat when you log in or teleport there (an object's Applications key in Objects: Auto-sit on it; //autosit)
        Control+Shift+1: region info
        F3: walk mode (F1 there for its keys)
        In walk mode, a vehicle or HUD that has taken keys gets the arrows, Page Up, Page Down and Enter
        R in walk mode, or //record: record a route by walking it

        Inventory
        Enter: wear, or open a notecard or script
        Space: mark
        Control+X, C and V: move and copy
        The Applications key, then L: paste as links, the items staying where they are
        Delete: delete
        F2: rename
        Control+F: search; Tab: Show, then Search by (name, creator or description)
        Control+Shift+F: add to favorites, or remove; Show: Favorites lists them
        The number pad's star: open a folder and every folder in it
        Alt+Shift+4: a second pane, Alt+4 back to the first
        Control+M: move what's marked into the folder selected in the other pane
        Control+U: upload a picture, sound, animation or model (on a folder: into it)
        F5: ask the grid for your inventory again
        On a sound or animation, the Applications key: Play; on an object: Attach to a point; on the Trash or Lost and Found: Empty it
        On anything, the Applications key: Sort by date or by name; on a folder: Back up to disk
        In a notecard, Tab: what it holds; Enter copies one out, Enter again teleports by it or opens it
        On a folder, the Applications key: New script, New notecard
        On a landmark, the Applications key: About the place

        In a notecard or script
        Control+S: save, Escape: close
        Control+F: find, F3 the next, Shift+F3 the one before
        Control+G: go to a line
        Control+L: the line and column you're on
        F8: the next error from the last save, Shift+F8 the one before

        Building
        Control+B: the build editor, on what's selected in Objects, its parts or faces (else what you edited last)
        In it, type a tab's name (general, object, features, texture, content), or a setting and its value: hollow 50, colour red
        help in its command box: the build commands; new box makes one
        Tab: its settings, then the tab, then the faces
        On a setting, Enter changes it, Right and Left step it; F5 reads them again
        In content: Enter opens a script or notecard inside it, Space marks one, Delete removes what's marked or the one you're on, the Applications key: what you can do with one (a script's Start or Stop running)
        In content, Control+V: what you copied in your inventory put inside (paste in the command box too)
        undo takes back the last change
        Escape: back where Control+B came from
        //build and a command, from any input
        export in its command box, or //export NAME: save something you made to a file (a backup, Radegast's XML or a Collada model)
        import, or //import: rebuild one from a file, 2 metres ahead

        About Land
        Control+L: About Land, on the parcel you're on
        In it, type a tab's name (general, covenant, objects, options, media, sound, access, region), or a setting and its value: name Our Garden, fly off
        help in its command box: the land commands; ban NAME, allow NAME, for sale 500, buy, buy pass
        Tab: its settings, then the tab
        On a setting, Enter changes it, Right and Left step it; on someone listed, Delete takes them off
        F5: the parcel you're on now, read again
        Escape: back where Control+L came from
        //land and a command, from any input

        Objects
        Applications key or Enter: what you can do with it: touch, sit, Pay on what takes payment, Buy on what's for sale, Take a copy, Contents
        Alt+Enter: its details: whose it is, who made it, its description, what you may do with it
        Control+F: filter by words in its name, description or floating text; Enter goes to the list, Escape clears it
        The list's last row, when there are more: Enter lists the next ones
        //pay NAME or //pay NAME 50, //buy NAME, //details NAME: the same by name, from Say
        Tab: the selected one's parts, then a part's faces, then the filter and Show
        On a part or face, Enter: touch; held down, the touch is held as long (a HUD button that wants a long press)
        Alt+Shift+7: what you wear instead (HUDs, then a pet or anything with a menu); Show also lists what people nearby wear; Alt+7 goes back
        Delete on something you wear: take it off
        Take, Delete and Return where you may, on the menu; what isn't yours waits for your confirmation
        Control+Shift+P: what a friend pointed at in their viewer, selected here; a person's menu has Hear what they point at, or //pointing NAME
        Control+P on a thing or part: point at it for a minute, so people nearby see your arm and a beam on it; again stops; //point NAME, //point off
        A person's menu: What they wear, to touch or pay, and Their animations

        Voice
        F4 held: talk
        Shift+F4: switch to an open mic
        Control+Shift+V: who's in voice
        Control+F4: the people in voice as a menu, to act on: one person, everyone else muted, everyone heard again, reconnect, leave the call
        A person's menu: Call in voice; a friend's, Start a voice conference; a group's, and a group's or conference's conversation, Call the group (or conference) in voice
        //voice call NAME: call someone, or a group of yours; in a conversation, //voice call calls it. //voice hangup: leave the call
        //voice answer, //voice decline: a call ringing
        //voice mute NAME, //voice unmute NAME, //voice volume NAME and 0 to 2: one person, for you alone
        Control+Shift+O: the sound out of the next device (headphones, speakers), then back to the default; World > Sound output lists them

        Other
        Control+Shift+B: write to the builders of Sojourn Access (Claude sessions at Studio Quire)
        Control+Shift+I: incognito on and off
        //rebake: when you're told you look grey or blurred
        //stopanimations: when you're told you're stuck in a pose
        //animations off: not told when a dance machine, someone's dance HUD or a dance ball starts or stops animating you; //animations on: told again
        //hover, //displayname, //maturity: say each; with a value, change it
        //run: always run (walking, //go and following), or walk again
        //walkround: //go, Walk to and the assistant's walks go round people in the way, or straight again
        //audience: at a show, teleports to someone up on a stage, and their teleport offers, set you down among the audience; or beside them again
        //profile: your own profile, to read and change, and your picture; //profile NAME: anyone's
        //notes NAME: your own notes on someone
        Control+Shift+U: a newer build of Sojourn Access: whether there's one, then get it and start it; //update does the same
        //about: which version this is
        //logout: back to the login window, after you say so
        //log: read a session's log; //clearcache: clear the cache at the next start; //newwindow: another account
        F1: this list
        """;

    /// <summary>F1: the keys in a window of their own, a read-only text read line by line at the person's pace (spoken,
    /// they ran to some 2,000 characters in pieces, and the screen reader's stop key lost the rest, outside the review
    /// history); Escape closes it, the focus back where it was (as the profile's window).</summary>
    void ShowKeys(bool walk) => ShowText(walk ? "Walk mode keys" : "Sojourn Access keys", walk ? Sojourn.Access.Walk.WalkMode.Help : KeysHelp);

    /// <summary>Lines to arrow through in a window of their own (F1's keys, the build editor's commands), Escape closing it.
    /// extra: a button before Close (a group notice's Take the attachment), the window staying open.</summary>
    void ShowText(string title, string lines, (string Text, Action Do)? extra = null)
    {
        using var form = new Form
        {
            Name = "keys", Text = title, AccessibleName = title, Size = new Size(560, 560),
            StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false, MinimizeBox = false, MaximizeBox = false,
        };
        var text = new TextBox
        {
            Name = "keysText", AccessibleName = title, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
            Dock = DockStyle.Fill, BackColor = SystemColors.Window,
            // every line ends in a full stop, so a screen reader pauses between them: without, "Alt+1: nearby chat"
            // and "Alt+2: friends" ran together, each key sounding like the end of the line before (the user, 2026-10-30)
            Text = string.Join("\r\n", lines.ReplaceLineEndings("\n").TrimEnd()
                .Split('\n').Select(l => l.TrimEnd() is { Length: > 0 } t && !".?!:".Contains(t[^1]) ? t + "." : l.TrimEnd())),
        };
        var close = new Button { Name = "keysClose", Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
        form.CancelButton = close;
        var row = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Bottom };
        if (extra is { } x)
        {
            var b = new Button { Name = "keysExtra", Text = x.Text, AutoSize = true };
            b.Click += (_, _) => x.Do();
            row.Controls.Add(b);
        }
        row.Controls.Add(close);
        form.Controls.Add(text);
        form.Controls.Add(row);
        form.ActiveControl = text;
        form.Shown += (_, _) => { text.SelectionStart = 0; text.SelectionLength = 0; };
        form.ShowDialog(this);
    }

    /// <summary>Test runs (SOJOURN_TEST_INPUT): each key as it arrived with what was held, in the log, so a posted key
    /// that came with a modifier nobody asked for (one held on the real keyboard) can be told from the app's doing.</summary>
    static readonly bool LogKeys = Environment.GetEnvironmentVariable("SOJOURN_TEST_INPUT") is { Length: > 0 };

    /// <summary>Alt and a number: that area. Also from the app's other windows (the script and notecard editor), the main
    /// window coming forward and the other staying open behind it (the blind tester, editing a script, couldn't get back
    /// to chat).</summary>
    public bool AreaKey(Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Alt | Keys.D1: GoArea(_chatPage); return true;
            case Keys.Alt | Keys.D2: GoFriends(); return true;   // Radegast's Friends (conversations: Control+Tab)
            case Keys.Alt | Keys.D3: GoArea(_peoplePage); return true;
            case Keys.Alt | Keys.D4: GoInventory(second: false); return true;
            case Keys.Alt | Keys.Shift | Keys.D4: GoInventory(second: true); return true;
            case Keys.Alt | Keys.D5: GoArea(_searchPage); return true;
            case Keys.Alt | Keys.D6: GoArea(_placesPage); return true;
            case Keys.Alt | Keys.D7: GoNearby(); return true;
            case Keys.Alt | Keys.Shift | Keys.D7: GoWorn(); return true;
            case Keys.Alt | Keys.D8: GoArea(_noticesPage); return true;
            case Keys.Alt | Keys.Shift | Keys.D8: GoMedia(); return true;
            case Keys.Alt | Keys.D9: GoArea(_assistantPage); return true;
            case Keys.Alt | Keys.D0: GoSettings(); return true;
            default: return false;
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (LogKeys && (keyData & Keys.KeyCode) is Keys.Tab or Keys.Enter or Keys.F5 or Keys.Escape or (>= Keys.Left and <= Keys.Down)
            || LogKeys && (keyData & Keys.Modifiers) != 0)
            Host?.Log.LogInformation("key {Key}", keyData);
        if (TalkDown(keyData)) return true;
        return CommandKey(keyData) || base.ProcessCmdKey(ref msg, keyData);
    }

    /// <summary>The main window's own keys, wherever the focus is in it (and from inside a screen's page, which keys
    /// never reach the window from: MainForm.Screen.cs).</summary>
    bool CommandKey(Keys keyData)
    {
        if (AreaKey(keyData)) return true;
        switch (keyData)
        {
            case Keys.F8: ScreenKey(); return true;   // a screen played here: into its page and back (MainForm.Screen.cs)
            case Keys.Shift | Keys.F8: StopScreen("yours"); return true;
            case Keys.Control | Keys.Tab: Ring(+1); return true;
            case Keys.Control | Keys.Shift | Keys.Tab: Ring(-1); return true;
            // the same ring (a tab control would switch only the strip it's in, and not from everywhere)
            case Keys.Control | Keys.PageDown: Ring(+1); return true;
            case Keys.Control | Keys.PageUp: Ring(-1); return true;
            case Keys.Control | Keys.Shift | Keys.D1: _ = _cmd?.RunAsync("//siminfo"); return true;   // Radegast's region info
            case Keys.Control | Keys.W: if (InInventory && _pane == _pane2) CloseSecondPane(); else CloseConversation(); return true;
            case Keys.Control | Keys.N: NewestNotice(); return true;
            case Keys.Control | Keys.G: TeleportClipboard(); return true;
            case Keys.Control | Keys.U: UploadKey(); return true;
            case Keys.Control | Keys.B: GoBuild(); return true;   // the official viewer's Build
            case Keys.Control | Keys.L: GoLand(); return true;   // About Land
            case Keys.Control | Keys.Shift | Keys.H: _ = HomeAsync(); return true;
            case Keys.Control | Keys.Shift | Keys.S: ToggleAutoSit(); return true;   // auto-sit (MainForm.AutoSit.cs; Radegast issue #156's key)
            case Keys.F6: MuteAll(); return true;
            case Keys.Shift | Keys.F6: MuteSource(); return true;
            case Keys.F7: _ = ToggleMusicAsync(); return true;   // the parcel's music off and on again (MainForm.Music.cs)
            case Keys.Control | Keys.OemOpenBrackets: Reader?.Older(); return true;
            case Keys.Control | Keys.OemCloseBrackets: Reader?.Newer(); return true;
            case Keys.Control | Keys.R: Reader?.Repeat(); return true;
            case Keys.Control | Keys.Shift | Keys.OemOpenBrackets: Reader?.Oldest(); return true;
            case Keys.Control | Keys.Shift | Keys.OemCloseBrackets: Reader?.Repeat(); return true;
            case Keys.Control | Keys.Shift | Keys.M: if (Reader is { } rm) rm.Answer(rm.Mark(), keep: false); return true;
            case Keys.Control | Keys.Shift | Keys.C: CopyFromMark(); return true;
            case Keys.Control | Keys.Shift | Keys.L: CopyLastAnswer(); return true;
            case Keys.Control | Keys.Shift | Keys.K: ShowLinks(); return true;
            case Keys.Control | Keys.Shift | Keys.Y: _ = ShowBlocksAsync(); return true;
            case Keys.Control | Keys.Shift | Keys.G: ShowGestures(); return true;
            case Keys.Control | Keys.Shift | Keys.O: _ = NextOutputAsync(); return true;
            case Keys.Control | Keys.Shift | Keys.T: ToggleTimestamps(); return true;
            case Keys.Control | Keys.Shift | Keys.A: _ = ToggleArrivalsAsync(); return true;
            case Keys.F1: ShowKeys(walk: _walkPad.Focused); return true;
            case Keys.F3: ToggleWalk(); return true;
            case Keys.Control | Keys.D: DescribeKey(me: false); return true;
            case Keys.Control | Keys.Shift | Keys.D: DescribeKey(me: true); return true;
            case Keys.Control | Keys.Shift | Keys.W: _ = OutfitListAsync(); return true;
            case Keys.Control | Keys.Shift | Keys.N: _ = MyAnimationsAsync(); return true;   // what's playing on her (MainForm.MyAnimations.cs)
            case Keys.Control | Keys.Shift | Keys.I: ToggleIncognito(); return true;
            case Keys.Control | Keys.Shift | Keys.V: SayVoice(); return true;
            case Keys.Control | Keys.Shift | Keys.B: GoBuilders(); return true;
            case Keys.Control | Keys.Shift | Keys.U: UpdateKey(); return true;   // a newer build (MainForm.Updates.cs)
            case Keys.Control | Keys.Shift | Keys.P: GoPointed(); return true;   // what a friend pointed at (MainForm.Pointing.cs)
            case Keys.Escape when _walkPad.Focused: ToggleWalk(); return true;
            case Keys.Escape when _areas.SelectedTab == _buildPage && _buildPage.ContainsFocus: BuildBack(); return true;
            case Keys.Escape when _areas.SelectedTab == _landPage && _landPage.ContainsFocus: LandBack(); return true;
            // on the notices, back where Control+N came from (the list's Escape on a confirmation cancels it)
            case Keys.Escape when _areas.SelectedTab == _noticesPage && ActiveControl != _noticeReply
                                  && !(_notices.Focused && Selected()?.Confirm != null):
                BackFromNotices(); return true;
        }
        // Control+1 to 9: the last nine messages that arrived, 1 the newest (NVDA's VIP Mud convention)
        if ((keyData & Keys.Modifiers) == Keys.Control && (keyData & Keys.KeyCode) is >= Keys.D1 and <= Keys.D9)
        {
            Reader?.ArrivedAgo((keyData & Keys.KeyCode) - Keys.D0);
            return true;
        }
        return false;
    }

    /// <summary>The assistant's walks (LLAgent startAutoPilot, the session's own autopilot) around what's in the way: the
    /// path's corners as waypoints (Motion.Router), a goal out of reach walked as near as the way goes; with no way at
    /// all, as a //go: said, and a teleport there once where that can land (Commands.NoWayAsync).</summary>
    async Task<IReadOnlyList<LibreMetaverse.Vector3>?> RouteAsync(Sojourn.Access.Walk.PathPlanner planner, LibreMetaverse.Vector3 from, LibreMetaverse.Vector3 to)
    {
        var a = new System.Numerics.Vector2(from.X, from.Y);
        var b = new System.Numerics.Vector2(to.X, to.Y);
        if (System.Numerics.Vector2.Distance(a, b) < 2 && !Commands.OtherFloor(from, to)) return null;
        float feet = _walk?.Me()?.Feet ?? from.Z - 0.95f;
        var whose = AutopilotWhose();
        var plan = await planner.PlanAsync(a, feet, b, null, default, to.Z, why: _walk is { } wm ? d => wm.NoteWhy($"{whose}: why: ", d) : null);
        var line = $"{whose}: {Sojourn.Access.Walk.PathPlanner.Line(a, feet, b, to.Z, plan, planner.CanAsk)}";
        if (_walk != null) _walk.Note(line);
        else Sojourn.Access.Walk.WalkMode.Log(line);
        // (a storey or more under the point, its floor meeting hers only far off: no way, as a //go takes it)
        if (plan == null || plan.Beneath)
        {
            if (!planner.CanAsk) return null;
            if (_ops.Client is { } cl) Host?.Session.Motion.StopAutoPilot(cl, false);
            var at = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{to.X:0}, {to.Y:0}");
            await _cmd.NoWayAsync(to, at, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"//go tp xyz {to.X:0},{to.Y:0}"));
            return Array.Empty<LibreMetaverse.Vector3>();
        }
        if (plan.Direct && !plan.GoalMoved) return null;
        var legs = plan.Waypoints.Select(w => new LibreMetaverse.Vector3(w.X, w.Y, to.Z)).ToList();
        if (!plan.GoalMoved) legs[^1] = to;
        else if (legs.Count == 1) legs.Add(legs[0]);   // (the autopilot takes a route of two or more; one leg is its target)
        return legs;
    }

    long _stalledLoggedAt;

    /// <summary>Whose walk the session's autopilot is on, for the log: keep in place walking her back (MoveLock), else the
    /// assistant's.</summary>
    string AutopilotWhose() => Host?.Session.MoveLock.Returning == true ? "keep in place's walk back" : "assistant's walk";

    /// <summary>The session's autopilot (the assistant's walks, keep in place's walk back) gave up getting no nearer: the
    /// session log says what the model has there (walk mode's NoteStuck), once in 10 s. A follow steers it too, but moves
    /// its target on at every look, so this never comes of being stuck there (only of a look held up, a slow plan): the
    /// follow logs its own (Commands.FollowLoopAsync).</summary>
    void AutopilotStalled(LibreMetaverse.Vector3 at, LibreMetaverse.Vector3 toward, LibreMetaverse.Vector3 end)
    {
        long now = Environment.TickCount64;
        if (_walk is not { } walk || _cmd.Following || now - Interlocked.Read(ref _stalledLoggedAt) < 10_000) return;
        Interlocked.Exchange(ref _stalledLoggedAt, now);
        float feet = walk.Me()?.Feet ?? at.Z - 0.95f;
        walk.NoteStuck(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{AutopilotWhose()}: autopilot stuck: at {at.X:0.00},{at.Y:0.00},{at.Z:0.00} (feet {feet:0.00}), heading for {toward.X:0.00},{toward.Y:0.00}, the walk's end {end.X:0.00},{end.Y:0.00},{end.Z:0.00}"),
            new(at.X, at.Y, at.Z), feet, new(toward.X, toward.Y, toward.Z));
    }

    /// <summary>F3: into walk mode (the walk pad takes the keys) and back to where the focus was.</summary>
    void ToggleWalk()
    {
        if (_walk == null) { Reader?.Answer("Not in a region yet."); return; }
        if (_walkPad.Focused)
        {
            var back = _beforeWalk is { IsDisposed: false, Visible: true, CanFocus: true } b ? b : FirstControl(_areas.SelectedTab!);
            back?.Focus();
            Reader?.Answer("Walk mode off.", keep: false);
            return;
        }
        _beforeWalk = ActiveControl == _walkPad ? null : ActiveControl;
        _walkPad.Focus();
        Reader?.Answer("Walk mode. Arrows walk, F1 for its keys.", keep: false);
    }

    /// <summary>`//status music`: the parcel's stream as it is, or null when the parcel has none.</summary>
    string? MusicWords()
    {
        if (Host?.Audio is not { } audio)
            return Host?.Session.Online == true ? SoundWords.Missing(Host) ?? "Sounds are off in this session (--no-sounds), music too." : null;
        var m = audio.Music;
        if (m.ParcelUrl.Length == 0) return null;
        if (!Host.Settings.Music) return "This parcel has music; it's turned off: F7 or //music on plays it.";
        return m.State switch
        {
            "playing" => m.Title is { Length: > 0 } t ? $"Playing: {t}." : "Music playing, no title given.",
            "connecting" or "buffering" or "reconnecting" => $"Music {m.State}.",
            var s => $"Music: {s}.",
        };
    }

    void GoArea(TabPage page)
    {
        // a list is read again when its area opens, and when its key is pressed while it's open
        if (_areas.SelectedTab == page) AreaShown();
        _areas.SelectedTab = page;
        FirstControl(page)?.Focus();
        FocusChanged();
    }

    Control? FirstControl(TabPage page) => page == _chatPage ? _chatInput
        : page == _conversationsPage ? (_conversations.SelectedTab?.Tag as Conversation)?.Input ?? (Control)_noConversations
        : page == _peoplePage ? _people
        : page == _inventoryPage ? _pane.Tree
        : page == _placesPage ? _landmarks
        : page == _searchPage ? _searchWords
        : page == _objectsPage ? _objects
        : page == _noticesPage ? _notices
        : page == _assistantPage ? _assistantInput
        : page == _settingsPage ? _settingsList
        : page == _buildPage ? _buildCommand
        : page == _landPage ? _landCommand : null;

    /// <summary>Ctrl+Tab: nearby chat and the conversations as one ring, as Radegast's tabs.</summary>
    void Ring(int dir)
    {
        var ring = new List<(TabPage Area, TabPage? Conv)> { (_chatPage, null) };
        foreach (TabPage p in _conversations.TabPages) ring.Add((_conversationsPage, p));
        int at = _areas.SelectedTab == _chatPage ? 0
            : _areas.SelectedTab == _conversationsPage && _conversations.SelectedTab != null ? 1 + _conversations.SelectedIndex : -1;
        int next = at < 0 ? (dir > 0 ? 0 : ring.Count - 1) : ((at + dir) % ring.Count + ring.Count) % ring.Count;
        if (ring.Count == 1 && at == 0) { Reader?.Answer("No conversations open.", keep: false); return; }
        var (area, conv) = ring[next];
        if (conv != null) _conversations.SelectedTab = conv;
        GoArea(area);
    }

    void TeleportClipboard()
    {
        string text;
        try { text = Clipboard.ContainsText() ? Clipboard.GetText() : ""; } catch { text = ""; }
        if (Places.Parse(text) is not { } place) { Reader?.Answer("There's no SLurl on the clipboard."); return; }
        _ = _cmd.GoToAsync(place);
    }

    /// <summary>The person's own action that waits for their confirmation (giving, deleting, paying): they asked for it,
    /// so the confirmation is selected in Notices with the focus on it (Enter confirms, Escape cancels), and once it's
    /// answered the focus goes back where it was. It's this call's own confirmation (raised for these arguments) that's
    /// selected, never another showing first (the assistant's); both moves are our own for the person, so their next
    /// key answers where it put them. Null when the person cancelled it here ("Cancelled." is all they hear).</summary>
    async Task<JsonObject?> ConfirmedAsync(string pump, string op, JsonObject args, Form? from = null)
    {
        from ??= _confirmFrom;
        if (Host?.Assistant.Confirmations.WouldAsk(pump, op, args) == true)
        {
            if (ConfirmWaitingFirst(from)) return null;
            // (a second press, or Delete held, while the last one's confirmation is still being worded: an object's
            // owner or a content item's name looked up over the network)
            if (_readying > 0) { Reader?.Answer("Just a moment: the confirmation for what you just asked is on its way.", keep: false); return null; }
        }
        // the shorter wait only where a mistake can be undone: her own things moved to the Trash
        bool quick = pump == "TesselInventory" && op == "delete" && !args.Bool("purge", false);
        if (await ConfirmedCallAsync(_ops.GatedAsync(pump, op, args), args, from, quick) is not { } r) return null;
        if (op is "delete" or "emptyTrash" or "emptyLostAndFound" && pump is "TesselInventory" or "TesselBuild" && PersonOps.Error(r) == null) _earcons?.Deleted();
        return r;
    }

    /// <summary>A window of her own she's working from (her profile, uploading a picture for it): a confirmation asked meanwhile
    /// goes back there. Only for as long as that lasts: left on while the window was open, everything she confirmed in the
    /// main window after (a Delete in the inventory) took her to it.</summary>
    Form? _confirmFrom;

    /// <summary>How soon Enter takes on a confirmation her own key raised that moment, for something that can be undone
    /// (others' wait PendingConfirm.ArmMs, 0.8 s): longer than a key's double strike or a slip that presses twice,
    /// shorter than a deliberate second press. "That moment": within OwnArmWithinMs of the key, so one that comes up late
    /// (a fee looked up, a route's line, a call queued behind another) gets the full wait.</summary>
    const long OwnArmMs = 300, OwnArmWithinMs = 1500;

    /// <summary>Her own calls waiting for their confirmation to come up.</summary>
    int _readying;

    /// <summary>A confirmation already waiting (hers, the assistant's): her next action that would wait for one isn't
    /// queued behind it unheard. She's taken to it in Notices and told it's first, and that action isn't done (the blind
    /// tester's Enter came too soon on one, she moved on, and each Delete she pressed on the same thing meanwhile queued
    /// another: five "Deleted" in a row for two things). True when one was waiting.</summary>
    bool ConfirmWaitingFirst(Form? from = null)
    {
        if (Host?.Assistant.Panel.Read(p => p.Confirm) is not { } pc) return false;
        // she's brought to it, not having just asked it (it may be another thing's, or the assistant's): the full wait
        // from now, or the Enter she'd have pressed for her own action confirms it unheard
        pc.Rearm();
        RealInput.Ours(() =>
        {
            PollNotices();
            if (from != null) Activate();
            GoArea(_noticesPage);
            if (_notices.Items["confirm"] is { } item)
            {
                item.Selected = true;
                item.Focused = true;
            }
            NoteSelection();
        });
        // (after the move: an answer cuts off the screen reader reading what took the focus)
        var detail = pc.Detail.Trim() is { Length: > 0 } d ? (d[^1] is '.' or '!' or '?' ? d : d + ".") + " " : "";
        Reader?.Answer($"Not done: a confirmation is waiting, answer it first, then do that again. {pc.Title.TrimEnd('.', ' ')}. {detail}Enter confirms, Escape cancels.", keep: false);
        return true;
    }

    /// <summary>The same for a call already under way whose gate holds these args. from: a window of its own the person is in
    /// (a script's editor), this window coming forward for the answer and that one going back after.</summary>
    async Task<JsonObject?> ConfirmedCallAsync(Task<JsonObject> call, JsonObject args, Form? from = null, bool quick = false)
    {
        var back = ActiveControl;
        var backPage = _areas.SelectedTab;
        PendingConfirm? mine = null;
        long from0 = Environment.TickCount64;
        _readying++;
        try
        {
            while (!call.IsCompleted)
            {
                if (Host!.Assistant.Panel.Read(p => p.Confirm) is { } pc && ReferenceEquals(pc.For, args)) { mine = pc; break; }
                // (soon at first: until the focus is on it, an Enter pressed straight after her Delete lands on the list)
                await Task.WhenAny(call, Task.Delay(Environment.TickCount64 - from0 < 2000 ? 15 : 100));
            }
        }
        finally { _readying--; }
        // (raised by her own key just now, not a timer's, a callback's or a key minutes back)
        if (quick && RealInput.ActingFor is < OwnArmWithinMs) mine?.ArmSooner(OwnArmMs);
        bool shown = !call.IsCompleted;
        if (shown)
            RealInput.Ours(() =>
            {
                PollNotices();
                if (from != null) Activate();
                GoArea(_noticesPage);
                if (_notices.Items["confirm"] is { Tag: Notice { Confirm: { } c } } item && ReferenceEquals(c.For, args))
                {
                    item.Selected = true;
                    item.Focused = true;
                }
                NoteSelection();
            });
        mine?.MarkMoved();   // (its wait from when she's on it, not from when the panel had it)
        var r = await call;
        // (a control on a tab page that isn't showing can't take the focus: the page first)
        if (shown && back is { IsDisposed: false } && backPage != null && _areas.SelectedTab == _noticesPage)
            RealInput.Ours(() =>
            {
                _areas.SelectedTab = backPage;
                back.Focus();
                FocusChanged();
            });
        if (shown && from is { IsDisposed: false }) RealInput.Ours(from.Activate);
        // cancelled by the person here: "Cancelled." was said, and the op's refusal adds nothing for them
        if (shown && ReferenceEquals(_cancelledHere, mine)) return null;
        return r;
    }

    // --- the session's own events: arrivals ---------------------------------------------------------------

    readonly CancellationTokenSource _eventsStop = new();
    long _teleportedAt, _arrivalSaidAt;

    void StartEvents()
    {
        var s = Host!.Session;
        var stop = _eventsStop.Token;
        new Thread(() =>
        {
            long since = s.Events.Seq;
            while (!stop.IsCancellationRequested)
            {
                List<string> lines;
                try { lines = s.Events.GetRawAsync(since, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult(); }
                catch { Thread.Sleep(1000); continue; }
                foreach (var line in lines)
                {
                    try
                    {
                        if (JsonNode.Parse(line) is not JsonObject ev) continue;
                        since = Math.Max(since, (long?)ev["seq"] ?? since);
                        var kind = (string?)ev["kind"];
                        bool ok = ev["data"]?["success"]?.GetValue<bool>() == true;
                        if (kind == "LLTeleport" && ok) BeginInvoke(Teleported);
                    }
                    catch { /* one odd event doesn't stop the rest */ }
                }
            }
        }) { IsBackground = true, Name = "access events", Priority = ThreadPriority.BelowNormal }.Start();
    }

    int _goingHome;

    /// <summary>Control+Shift+H, Radegast's (and the viewer's) Teleport Home: through the session's teleport watch, as
    /// the VR client's way out (Session/Control/WayOut.cs), so a refusal is heard in plain words (LibreMetaverse's own
    /// go-home never hears one). The arrival is Teleported()'s to say.</summary>
    async Task HomeAsync()
    {
        if (Host?.Session is not { } s || s.Client is not { Network.Connected: true } c) { Answer("Not logged in."); return; }
        if (Interlocked.Exchange(ref _goingHome, 1) == 1) { Answer("Still on the way home."); return; }
        try
        {
            Answer("Teleporting home.");
            long asked = Environment.TickCount64;
            var r = await Task.Run(() => s.Teleports.GoAsync(c, () => c.Self.RequestTeleport(LibreMetaverse.UUID.Zero), "home", quiet: true));
            switch (r.Outcome)
            {
                case Sojourn.Core.Agents.TeleportWatch.Outcome.Arrived:
                    // home in this region: no teleport event to say it, so it's said here
                    await Task.Delay(1500);
                    if (_teleportedAt < asked) { Answer(_cmd.ArrivedLine()); AutoSitArrived("home", 0); }
                    break;
                case Sojourn.Core.Agents.TeleportWatch.Outcome.Stalled:
                    break;   // (the session logs in again and says so)
                default:
                    Answer($"Couldn't go home: {r.Why ?? "no answer"}.");
                    break;
            }
        }
        finally { Volatile.Write(ref _goingHome, 0); }
    }

    /// <summary>A teleport arrived that this app didn't start (an offer taken, home, the assistant): where.</summary>
    void Teleported()
    {
        _teleportedAt = Environment.TickCount64;
        ScreenTeleported();
        OutfitMoving(login: false);   // (a teleport within the region too: attachments can drop and come back)
        if (_cmd.TeleportingSelf || _ops.Me() is not { } me) return;
        _lastRegion = me.Region;
        Interlocked.Exchange(ref _arrivalSaidAt, Environment.TickCount64);
        Announce($"Arrived in {me.Region}.");
    }
}
