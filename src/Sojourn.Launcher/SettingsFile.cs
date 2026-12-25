using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Sojourn.Session.Control;

namespace Sojourn.Launcher;

/// <summary>
/// The settings the launcher shows, read from and written into the client's own settings file (vr-settings.json in the
/// base dir, Sojourn.Session's VrSettings, camelCase): only the keys named here are touched, everything else is kept as
/// it was. The client reads the file when it starts; while it runs the launcher leaves the file alone (the client saves
/// it whole from its menu).
///
/// Graphics presets (GraphicsPresets, shared with the headset's menu): a few of the view's settings set together. A file
/// whose values match none of them shows as "yours" and is left as it is until a preset is picked.
/// </summary>
sealed class SettingsFile
{
    readonly string _path;
    public SettingsFile(string path) => _path = path;

    public bool Exists => File.Exists(_path);

    JsonObject Read()
    {
        try { return ReadToChange(); }
        catch (Exception) { return new(); }
    }

    /// <summary>The file as it stands (one that isn't settings at all counts as none); one that can't be read throws.</summary>
    JsonObject ReadToChange()
    {
        try { return File.Exists(_path) ? JsonNode.Parse(File.ReadAllText(_path)) as JsonObject ?? new() : new(); }
        catch (JsonException) { return new(); }
    }

    void Change(Action<JsonObject> change)
    {
        // (a file the client or a virus scan holds for a moment is waited for, half a second at most: written back from
        // nothing, it would lose every other setting; one that still can't be read or written keeps what it had)
        for (int i = 0; ; i++)
            try
            {
                var o = ReadToChange();
                change(o);
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                var tmp = _path + ".launcher.tmp";
                File.WriteAllText(tmp, o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                File.Move(tmp, _path, overwrite: true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { if (i == 9) return; Thread.Sleep(50); }
    }

    // ---- crash reports (CrashReport.cs): ask, always or never, as the menu's about section sets it ----

    public string CrashReports => Read()["crashReports"] is JsonValue v && v.TryGetValue(out string? s)
        && s is "ask" or "always" or "never" ? s : "ask";

    // ---- the language of the launcher and the client (VrSettings.UiLanguage): "auto" (Windows') or a code of Lang.All ----

    public string UiLanguage
    {
        get => Str("uiLanguage") is { } s && (s == "auto" || Sojourn.Session.Lang.Find(s) != null) ? s : "auto";
        set => Change(o => o["uiLanguage"] = value);
    }

    // ---- the headset ----

    public bool Seated
    {
        get => Read()["seated"] is JsonValue v && v.TryGetValue(out bool b) && b;
        set => Change(o => o["seated"] = value);
    }

    // ---- graphics: the presets (Sojourn.Session's GraphicsPresets, linked; the headset's menu offers the same) ----

    public static string[] PresetNames => GraphicsPresets.Names;

    /// <summary>The preset the file matches, or "yours".</summary>
    public string Graphics
    {
        get => GraphicsPresets.Match(Read());
        set
        {
            if (!GraphicsPresets.Values.TryGetValue(value, out var keys)) return;
            Change(o => { foreach (var (k, v) in keys) o[k] = v?.DeepClone(); });
        }
    }

    /// <summary>A first start (no settings yet): the balanced preset, so the headset's shadows start capped as
    /// tools/client.py vr has them rather than at the eye's full size.</summary>
    public void FirstStart()
    {
        if (!Exists) Graphics = "balanced";
    }

    // ---- the assistant ----

    /// <summary>Whose models the assistant runs on: VrSettings.AssistantProvider and its values (assistant/provider.py):
    /// the Claude account signed in on this PC, the person's Anthropic key, their OpenRouter key, or the person's own agent
    /// on this PC ("agent": no key, the client starts in dev mode, docs/dev-mode.md); chosen here only. Studio Quire's
    /// relay is Sojourn Access's alone (ProviderKeys.RelayOffered): a saved "relay" gives way at load (FallbackFor)
    /// (the headset's menu shows the model choices for it). The keys go to ProviderKeys, never into this file.
    /// Null: not in the file, the client's default (claude).</summary>
    public const string ProviderKey = "assistantProvider";
    public static readonly (string Value, string Label)[] Providers =
    {
        ("claude", "Claude plan"), ("anthropic", "Anthropic API"), ("openrouter", "OpenRouter"), ("agent", "your agent"),
    };

    public string? Provider
    {
        get => Str(ProviderKey);
        set => Change(o => o[ProviderKey] = value);
    }

    /// <summary>With OpenRouter, the model: "claude" (Claude's three, by the headset's model row) or any OpenRouter id;
    /// the choices offered: Sojourn.Session's OpenRouterCatalog (linked).</summary>
    public string OpenRouterModel
    {
        get => Str("openRouterModel") is { Length: > 0 } m ? m : "claude";
        set => Change(o => o["openRouterModel"] = value);
    }

    /// <summary>With OpenRouter, only providers that don't collect data (on unless the file says otherwise).</summary>
    public bool OpenRouterDenyData
    {
        get => Bool("openRouterDenyDataCollection") ?? true;
        set => Change(o => o["openRouterDenyDataCollection"] = value);
    }

    /// <summary>The assistant under Claude Code's auto mode (on unless the file says otherwise).</summary>
    public bool AutoMode
    {
        get => Bool("assistantAutoMode") ?? true;
        set => Change(o => o["assistantAutoMode"] = value);
    }

    string? Str(string key) => Read()[key] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
    bool? Bool(string key) => Read()[key] is JsonValue v && v.TryGetValue(out bool b) ? b : null;
}
