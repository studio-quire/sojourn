using Microsoft.Extensions.Logging;
using Sojourn.Core.Access;

namespace Sojourn.Access;

/// <summary>
/// A newer build (docs/access-app.md > Updating itself): said once after logging in, got and started by one press of
/// Control+Shift+U (Help's item and `//update` are the same), while she goes on. Updater.cs makes it, Builds.cs says which
/// build runs; here is what she hears and when it restarts. Ready, it logs out, starts the new build and logs her in where
/// she was, unless that would break into something (<see cref="InTheMiddle"/>): then it says so and waits for the key, or
/// for the next time she opens the app. It never restarts by itself later. GitHub sees the requests as any download
/// would; nothing of hers goes with them. SOJOURN_UPDATE_FEED stands in for GitHub's answer about the newest release (its
/// list still has to be signed). The word after login by Claude Opus 5.5, when the blind tester had twice gone
/// on running an old build; the rest by Claude Opus 5.6.
/// </summary>
public sealed partial class MainForm
{
    /// <summary>Which build runs; null in the repo, where nothing updates.</summary>
    readonly Builds? _builds;
    /// <summary>Log out, start the app again (the build Builds names) and log in where she was.</summary>
    public event Action? RestartAsked;

    Updater? _updater;
    Release? _newer;                       // out, and she's been told
    CancellationTokenSource? _updating;    // while one is being got
    bool _checking, _restarting;

    Updater Updater => _updater ??= new Updater(_builds!, line => Host?.Log.LogInformation("{Line}", line),
        Environment.GetEnvironmentVariable("SOJOURN_UPDATE_FEED") is { Length: > 0 } f ? f : null);

    /// <summary>After arriving: a build that's new to her, or one that wouldn't start, then whether a newer one is out.</summary>
    async Task SayBuildsAsync()
    {
        if (_builds is not { } builds) return;
        await Task.Delay(TimeSpan.FromSeconds(4));   // (the arrival's own lines first)
        if (_ended) return;
        var was = builds.Read();
        if (was.Failed != null || was.Fresh) builds.Change(s => s with { Failed = null, Fresh = false });
        if (was.Failed is { } f)
            Announce($"Sojourn Access {f} didn't start on this PC, so you're on {AppInfo.Version}, which did. Nothing of yours has changed. "
                     + "It isn't offered again by itself; the next one is. Help, Send a log, tells its makers.");
        else if (was.Fresh && builds.Me.Same(was.Use))
            Announce(was.Skip is { } left ? $"You're back on Sojourn Access {AppInfo.Version}. {left} isn't offered again by itself; the next one is. Control+Shift+U still gets it."
                : $"You're on Sojourn Access {AppInfo.Version} now. Go on opening it as you always have, from the same folder: that starts the newest one here."
                  + (builds.BackTo is { } b ? $" If something's wrong with it, the Help menu has Go back to {b.Version}." : ""));
        await Task.Delay(TimeSpan.FromSeconds(6));
        if (!_ended) await LookForNewerAsync(asked: false);
    }

    /// <param name="asked">by her key: at once, and said either way; else said only when there's one she hasn't gone back from</param>
    async Task LookForNewerAsync(bool asked)
    {
        if (_checking) return;
        _checking = true;
        Release r;
        try { r = await Updater.NewestAsync(); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or InvalidOperationException)
        {
            Host?.Log.LogInformation("update: GitHub's newest release not read ({Why})", e.Message);
            if (asked && !_ended) Answer("GitHub didn't answer, so I can't tell.");
            return;
        }
        finally { _checking = false; }
        if (_ended) return;
        if (!Sojourn.Access.Build.Newer(r.Version, AppInfo.Version))
        {
            if (asked) Answer($"You're on the newest, Sojourn Access {AppInfo.Version}.");
            return;
        }
        if (!asked && r.Version == _builds!.Read().Skip) return;
        _newer = r;
        var how = _builds!.Waiting?.Version == r.Version ? "It's here already: Control+Shift+U starts it."
            : r.List != null ? "Control+Shift+U gets it and starts it." : "Control+Shift+K has its link.";
        Host?.Log.LogInformation("update: {Version} is out", r.Version);
        var line = $"You're on Sojourn Access {AppInfo.Version}, and {r.Version} is out. {how}";
        NoteLinks(r.Page, "");
        AppendChat($"{line} {r.Page}");
        if (asked) Reader?.Answer(line);
        else Reader?.Say(AnnounceKind.Notices, line, from: LineFrom.App);
    }

    /// <summary>Control+Shift+U, Help's item and //update: the next thing to do about a newer build. How far it is while one
    /// is being got; started, when it's here; got, when she's been told of one; else asked about.</summary>
    void UpdateKey()
    {
        if (_ended || _restarting) return;
        if (_builds is not { } builds) { Answer("This build comes from the source, not a release."); return; }
        if (_updating != null) { Answer($"{ProgressWords()} //update stop stops it."); return; }
        if (builds.Waiting is { } w && (_newer == null || !Sojourn.Access.Build.Newer(_newer.Version, w.Version)))
        {
            ByHer("start the new build.", () =>
            {
                var loses = LosesEdits("Restarting");
                if (loses.Length > 0 && !QuitDialog.Ask(this, $"{loses}Log out and start Sojourn Access {w.Version}?", "Start the new build?", "&Start it")) { Reader?.Answer("Still here.", keep: false); return; }
                Restart($"Logging out and starting Sojourn Access {w.Version}.");
            });
            return;
        }
        if (_newer is { List: not null } r) ByHer("get the new build.", () => _ = GetAsync(r));
        else _ = LookForNewerAsync(asked: true);
    }

    /// <summary>By the person's own press alone: the assistant can run programs, and a program can post keys.</summary>
    void ByHer(string what, Action act)
    {
        if (RealInput.Acting) act();
        else Hello.Instead(_set.ConfirmByHello, Handle, what, RealInput.Why, t => Answer(t), act);
    }

    async Task GetAsync(Release r)
    {
        if (_updating != null) return;
        using var stop = _updating = new CancellationTokenSource();
        Answer($"Getting Sojourn Access {r.Version}. Carry on meanwhile: you'll hear how far it is. When it's ready you're logged out, it starts, and you're logged in where you were. "
               + "Control+Shift+U says how far it is, and //update stop stops it.");
        using var tick = new System.Windows.Forms.Timer { Interval = 1000 };
        long saidAt = Environment.TickCount64;
        var said = Updater.Progress;
        bool waited = false;
        tick.Tick += (_, _) =>
        {
            var p = Updater.Progress;
            long quiet = Environment.TickCount64 - saidAt;
            bool drop = Updater.Waiting && !waited;
            waited = Updater.Waiting;
            // a fifth further on and 20 s since, or a minute whatever it's at: that it's still going is worth hearing too
            if (!drop && quiet < 60_000 && !(quiet >= 20_000 && (p.Step != said.Step || p.Percent >= said.Percent + 20))) return;
            (saidAt, said) = (Environment.TickCount64, p);
            Reader?.Say(AnnounceKind.Notices, ProgressWords(), keep: false, from: LineFrom.App);
        };
        tick.Start();
        try
        {
            await Updater.Run(r, bytes => BeginInvoke(() =>
            {
                saidAt = Environment.TickCount64;
                if (bytes > 0) Reader?.Say(AnnounceKind.Notices, $"{Updater.Words(bytes)} to download.", from: LineFrom.App);
            }), stop.Token);
        }
        catch (OperationCanceledException) { if (!_ended) Answer($"Stopped. You're still on {AppInfo.Version}. Control+Shift+U goes on from there."); return; }
        catch (UpdateFailed e)
        {
            if (!_ended) Answer($"{e.Message} Nothing has changed: you're still on {AppInfo.Version}. Control+Shift+U tries again.");
            return;
        }
        finally { _updating = null; }
        if (_ended) return;
        if (InTheMiddle() is not { } why)
        {
            Answer($"Sojourn Access {r.Version} is ready. Logging out and starting it now.");
            await Task.Delay(TimeSpan.FromSeconds(4));   // (time to hear it, or to start typing)
            if (_ended || _restarting) return;
            why = InTheMiddle();
            if (why == null) { Restart(null); return; }
        }
        Host?.Log.LogInformation("update: ready, and waiting: {Why}", why);
        Answer($"Sojourn Access {r.Version} is ready, and waits because {why}. Control+Shift+U starts it when you like; or it starts the next time you open Sojourn Access.");
    }

    string ProgressWords()
    {
        var p = Updater.Progress;
        return Updater.Waiting ? "The connection to GitHub dropped; trying again." : p.Step switch
        {
            UpdateStep.Checking => $"The new build: checking what's here already, {p.Percent} percent.",
            UpdateStep.Downloading => $"The new build: downloading, {p.Percent} percent of {Updater.Words(p.Total)}.",
            UpdateStep.Building => $"The new build: putting it together, {p.Percent} percent.",
            _ => "The new build: asking GitHub for the list of its files.",
        };
    }

    /// <summary>What a restart would break into just now, to follow "because", or null.</summary>
    string? InTheMiddle()
    {
        if (LosesEdits("").Length > 0) return "something you're editing isn't saved";
        if (Environment.TickCount64 - RealInput.LastTypedAt < 30_000 || _chatInput.TextLength > 0) return "you're writing";
        if (Application.OpenForms.OfType<Form>().Any(f => f.Modal)) return "a window is open";
        if (Voice?.CallNow != null) return "you're in a voice call";
        if (_uploading) return "an upload is under way";
        if (_logSend is { IsCompleted: false }) return "your log is still on its way to Studio Quire";
        if (Host?.Session.Private.On == true) return "you're incognito, which a restart would end";
        if (Host?.Assistant.Panel.Read(p => p.Working) == true) return "the assistant is working";
        // (asked straight, as UnderWay gives one reason and another can stand before it: a window held a moment, and an update
        // would have ended a route being recorded)
        if (_route is { On: true } || _rides is { On: true }) return "you're recording";
        if (_cmd.RoutePlaying || _cmd.Following || _walk?.DrivingWords != null || _walk?.LegName != null) return "you're on the move";
        if (Host?.Assistant.Panel.Read(p => p.Confirm != null) == true) return "a question waits for your answer";
        return UnderWay() is "moving in the last half minute" or "driving after someone" or "following" or "walking" or "a route playing"
            or "a route being recorded" or "a ride being recorded" ? "you're on the move" : null;
    }

    void Restart(string? words)
    {
        _restarting = true;
        if (words != null) Answer(words);
        Host?.Log.LogInformation("update: restarting");
        RestartAsked?.Invoke();
    }

    /// <summary>`//update`, `//update stop`, `//update back`.</summary>
    void UpdateWords(string words)
    {
        switch (words.Trim().ToLowerInvariant())
        {
            case "stop" or "cancel" when _updating is { } u: u.Cancel(); break;
            case "stop" or "cancel": Answer("No new build is being fetched."); break;
            case "back": GoBack(); break;
            default: UpdateKey(); break;
        }
    }

    /// <summary>Help > Go back to the build before: asked first, as it logs out.</summary>
    void GoBack()
    {
        if (_builds?.BackTo is not { } b) { Answer("There's no earlier build here to go back to."); return; }
        if (_updating != null) { Answer("A new build is being fetched: //update stop first."); return; }
        ByHer("go back a build.", () =>
        {
            if (!QuitDialog.Ask(this, $"{LosesEdits("Going back")}Log out and go back to Sojourn Access {b.Version}?", "Go back?", "&Go back")) { Reader?.Answer("Still here.", keep: false); return; }
            _builds.GoBack();
            Restart($"Logging out and going back to {b.Version}.");
        });
    }

    /// <summary>Help's two items as things are now.</summary>
    void BuildItemsShown()
    {
        _newerItem.Text = _updating != null ? "The &new build: how far it is"
            : _builds?.Waiting is { } w && (_newer == null || !Sojourn.Access.Build.Newer(_newer.Version, w.Version)) ? $"Start the &new build, {w.Version}"
            : _newer is { List: not null } r ? $"Get the &new build, {r.Version}" : "&Newer build?";
        var back = _builds?.BackTo;
        _backItem.Visible = back != null;
        _backItem.Text = $"Go back to {back?.Version}...";
    }
}
