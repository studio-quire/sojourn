using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Sojourn.Core.Agents;

namespace Sojourn.Access;

/// <summary>
/// The parcel's music from wherever she is: `//music` (off, on, down or quieter, up or louder, a volume; alone, how loud
/// and what's playing) and F7, off and on again. A blind newcomer's first login: a place's music drowned
/// NVDA, and another tester had to talk her through finding Alt+0's Music volume and stepping it down. The same settings as
/// Alt+0's rows (`music`, `music_volume`), set as hers through SojournSettings, so they're kept; off leaves the volume as
/// it was, for when it's on again. A volume steps as the row does, but stops at the ends. A newcomer hears of F7 with the
/// first song of her first sessions with music (TakeMusicTip).
/// </summary>
public sealed partial class MainForm
{
    ToolStripMenuItem _musicItem = null!;

    static string Level(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    static double Step(string s) => double.Parse(s, CultureInfo.InvariantCulture);

    /// <summary>Why there's no music to change (no sound engine), or null.</summary>
    string? NoMusic() => Host?.Audio != null ? null
        : SoundWords.Missing(Host) ?? "Sounds are off in this session (--no-sounds), music too.";

    async Task MusicWordsAsync(string words)
    {
        MusicKnown();
        if (NoMusic() is { } none) { Answer(none); return; }
        var w = words.Trim().TrimEnd('.').ToLowerInvariant();
        switch (w)
        {
            case "": Answer(MusicNow()); return;
            case "off" or "mute": Answer(await SetMusicAsync(false, "//music on")); return;
            case "on" or "unmute": Answer(await SetMusicAsync(true, "//music on")); return;
            case "down" or "quieter": Answer(await StepMusicAsync(-1)); return;
            case "up" or "louder": Answer(await StepMusicAsync(+1)); return;
        }
        bool pct = w.EndsWith('%');
        if (!double.TryParse(w.TrimEnd('%').Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
        {
            Answer("//music alone says how loud the music is and what's playing; //music off, on, down, up, or a volume from 0 to 3.3.");
            return;
        }
        if (pct) v /= 100;
        double top = Step(MusicSteps[^1]);
        if (v < 0 || v > top + 0.001)
        {
            Answer($"//music takes a volume from 0 to {Level(top)} (1 is as loud as other viewers start it); it's {Level(Host!.Settings.MusicVolume)} now.");
            return;
        }
        Answer(await SetMusicVolumeAsync(v));
    }

    /// <summary>F7 (and World's Music): off, and on again.</summary>
    async Task ToggleMusicAsync()
    {
        MusicKnown();
        if (NoMusic() is { } none) { Reader?.Answer(none); return; }
        Reader?.Answer(await SetMusicAsync(!Host!.Settings.Music, "F7"));
    }

    /// <summary>`//music` alone: on or off, its volume, and what's playing.</summary>
    string MusicNow()
    {
        var st = Host!.Settings;
        var level = Level(st.MusicVolume);
        if (!st.Music)
            return $"Music off, its volume kept at {level}. "
                   + (Host.Audio!.Music.ParcelUrl.Length > 0 ? "This parcel has music: //music on plays it." : "No music on this parcel.");
        return $"Music on, volume {level}{(st.MusicVolume <= 0.001 ? ", silent" : "")}. {MusicWords() ?? "No music on this parcel."}";
    }

    /// <summary>Music on or off, the volume left as it is. <paramref name="back"/>: what turns it on again, as said.</summary>
    async Task<string> SetMusicAsync(bool on, string back)
    {
        var st = Host!.Settings;
        if (st.Music == on)
            return on ? $"Music is on already, volume {Level(st.MusicVolume)}." : $"Music is off already. {back} brings it back.";
        var r = await SettingsOp(new JsonObject { ["music"] = on }, "set");
        if (PersonOps.Error(r) is { } e) return $"Not changed: {e}";
        MusicSettingsShown();
        if (!on) return $"Music off. {back} brings it back.";
        var said = $"Music on, volume {Level(st.MusicVolume)}.";
        if (st.MusicVolume <= 0.001) said += " That's silent: //music up makes it louder.";
        else if (Host.Audio!.Music.ParcelUrl.Length == 0) said += " No music on this parcel.";
        return said;
    }

    /// <summary>The next of Alt+0's steps down or up from the volume as it is (which needn't be a step), stopping at the
    /// ends.</summary>
    async Task<string> StepMusicAsync(int dir)
    {
        double now = Host!.Settings.MusicVolume;
        int at = dir > 0 ? Array.FindIndex(MusicSteps, x => Step(x) > now + 0.001) : Array.FindLastIndex(MusicSteps, x => Step(x) < now - 0.001);
        if (at < 0) return dir > 0 ? $"Music volume is {Level(now)} already, the loudest." : $"Music volume is {Level(now)} already: silent.";
        return await SetMusicVolumeAsync(Step(MusicSteps[at]));
    }

    async Task<string> SetMusicVolumeAsync(double v)
    {
        var r = await SettingsOp(new JsonObject { ["music_volume"] = v }, "set");
        if (PersonOps.Error(r) is { } e) return $"Not changed: {e}";
        MusicSettingsShown();
        var said = $"Music volume: {Level(v)}{(v <= 0.001 ? ", silent" : v >= Step(MusicSteps[^1]) - 0.001 ? ", the loudest" : "")}.";
        if (!Host!.Settings.Music) said += " Music is off: //music on brings it back.";
        return said;
    }

    void MusicSettingsShown()
    {
        if (_areas.SelectedTab == _settingsPage) _ = RefreshSettings();
    }

    // --- F7's tip: "F7 turns the music off." beside the first song's title in a session (the evening's dev session's yes), in the first three sessions it's said in, and never again once she's used F7 or //music; kept for the
    // account (access-tips.json in its state folder). Where no title is read 10 s into the music (a stream that sends
    // none, or titles not read out), said alone. Not while F6 mutes what arrives, nor with the music silent: then it
    // waits, uncounted.

    const int MusicTipSessions = 3;
    readonly object _musicTipLock = new();
    AccountStore? _tips;
    volatile bool _musicTipDone;   // this session: said, or not due
    long _musicAudibleAt;

    AccountStore Tips => _tips ??= new AccountStore(Host!.Session, "access-tips.json");   // (under _musicTipLock)

    static int Told(JsonObject d) => d["music_told"] is JsonValue v && v.TryGetValue<int>(out var n) ? n : 0;

    static bool Known(JsonObject d) => d["music_known"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    /// <summary>The tip's words, once, when it's due (AccessWiring.MusicTip, off the window's thread, and WatchMusicTip);
    /// counted as said. Null otherwise.</summary>
    string? TakeMusicTip()
    {
        if (_musicTipDone || Host is not { } h || !h.Settings.Music || h.Settings.MusicVolume <= 0.001 || _set.MuteAll) return null;
        lock (_musicTipLock)
        {
            if (_musicTipDone) return null;
            _musicTipDone = true;
            var (told, known) = Tips.Read(d => (Told(d), Known(d)));
            if (known || told >= MusicTipSessions) return null;
            Tips.Change(d => d["music_told"] = told + 1);
            h.Log.LogInformation("music: F7's tip said (session {N} of at most {Most})", told + 1, MusicTipSessions);
            return "F7 turns the music off.";
        }
    }

    /// <summary>She's used F7 or //music: the tip's not said again, in this session or any.</summary>
    void MusicKnown()
    {
        _musicTipDone = true;
        if (Host == null) return;
        lock (_musicTipLock)
            if (!Tips.Read(Known)) Tips.Change(d => d["music_known"] = true);
    }

    /// <summary>The slow tick: the tip alone, 10 s into music heard with no title said.</summary>
    void WatchMusicTip()
    {
        if (_musicTipDone || Host?.Audio is not { } audio) return;
        var m = audio.Music;
        if (!(Host.Settings.Music && m.On && m.State == "playing" && Host.Settings.MusicVolume > 0.001)) { _musicAudibleAt = 0; return; }
        long now = Environment.TickCount64;
        if (_musicAudibleAt == 0) _musicAudibleAt = now;
        else if (now - _musicAudibleAt >= 10_000 && TakeMusicTip() is { } tip) Announce($"Music playing. {tip}");
    }
}
