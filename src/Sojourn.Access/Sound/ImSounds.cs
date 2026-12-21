using Sojourn.Access.Walk;

namespace Sojourn.Access.Sound;

/// <summary>
/// A sound of its own for someone's IMs, or a group's chat, in place of the usual IM (or group) sound, so who wrote can
/// be told before the words: a blind tester's wish, after chasing down which IM a sound was for. Chosen by
/// ear from a list (a person's or group's Applications key, a conversation's, or //imsound), kept by key in
/// access-settings.json (AccessSettings.ImSoundFor), played by Earcons at the IM's (or group chat's) level. The sounds
/// are made in Walk/CueSounds.Own.cs and CueSounds.OwnMore.cs; since then any sound in her inventory can be one
/// too (InventorySounds), kept by its asset's key. Written by Claude Opus 5.5.
/// </summary>
public static class ImSounds
{
    /// <summary>The made sounds by the names she chooses them by, in the order listed, with other words that find them.
    /// A name, once given, stays: settings keep it.</summary>
    public static readonly (string Name, CueSounds.Cue Cue, string[] Also)[] All =
    {
        ("bee", CueSounds.Cue.ImBee, new[] { "buzz", "buzzing" }),
        ("bird call", CueSounds.Cue.ImBird, new[] { "bird" }),
        ("boing", CueSounds.Cue.ImBoing, new[] { "spring" }),
        ("bongos", CueSounds.Cue.ImBongos, new[] { "bongo", "drums" }),
        ("car horn", CueSounds.Cue.ImCarHorn, new[] { "car", "beep", "beep beep", "car beep", "car beeping" }),
        ("cat", CueSounds.Cue.ImCat, new[] { "meow", "miaow", "cat's meow", "kitten" }),
        ("cricket", CueSounds.Cue.ImCricket, Array.Empty<string>()),
        ("duck", CueSounds.Cue.ImDuck, new[] { "quack" }),
        ("frog", CueSounds.Cue.ImFrog, new[] { "croak", "ribbit" }),
        ("harp", CueSounds.Cue.ImHarp, Array.Empty<string>()),
        ("heartbeat", CueSounds.Cue.ImHeartbeat, new[] { "heart" }),
        ("horn", CueSounds.Cue.ImHorn, Array.Empty<string>()),
        ("music box", CueSounds.Cue.ImMusicBox, Array.Empty<string>()),
        ("ocean wave", CueSounds.Cue.ImWave, new[] { "wave", "ocean" }),
        ("sleigh bells", CueSounds.Cue.ImSleighBells, Array.Empty<string>()),
        ("steel drum", CueSounds.Cue.ImSteelDrum, Array.Empty<string>()),
        ("train whistle", CueSounds.Cue.ImTrainWhistle, new[] { "train", "whistle", "steam whistle" }),
        ("wind chime", CueSounds.Cue.ImChime, new[] { "chime", "wind chimes" }),
    };

    public static CueSounds.Cue? CueOf(string? name) => name == null ? null : All.FirstOrDefault(s => s.Name == name) is { Name: not null } s ? s.Cue : null;

    /// <summary>Words as she might type them: any case, extra spaces, "the" or "a" before them.</summary>
    public static string Plain(string words)
    {
        var w = string.Join(' ', words.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
        foreach (var a in new[] { "the ", "a " }) if (w.StartsWith(a)) w = w[a.Length..];
        return w;
    }

    /// <summary>A made sound named in words (its name or another word for it): its name; "" for the usual sound; null
    /// for neither.</summary>
    public static string? Find(string words)
    {
        var w = Plain(words);
        // the usual one: "usual", "the usual IM sound", "default"
        if (w.StartsWith("usual") || w == "default") return "";
        return All.FirstOrDefault(s => s.Name == w || s.Also.Contains(w)).Name;
    }

    public static string Names => string.Join(", ", All.Select(s => s.Name));

    /// <summary>A kept sound from her inventory is kept by its asset's key (a made one by its name).</summary>
    public static bool IsAsset(string? sound, out LibreMetaverse.UUID asset)
    {
        asset = LibreMetaverse.UUID.Zero;
        return sound != null && LibreMetaverse.UUID.TryParse(sound, out asset) && asset != LibreMetaverse.UUID.Zero;
    }
}
