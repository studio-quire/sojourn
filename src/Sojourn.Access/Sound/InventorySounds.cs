using LibreMetaverse;
using Sojourn.Access.Walk;
using Sojourn.Core.Agents;
using Sojourn.Session.Audio;

namespace Sojourn.Access.Sound;

/// <summary>
/// Sounds from the person's own inventory as someone's IM sound (ImSounds; the blind tester's ask, who has
/// many from sound boxes). Second Life's sounds run to 30 seconds at any loudness, so each is shaped to sit with the made
/// ones: the silence before and after it trimmed, at most its first <see cref="MaxSeconds"/> kept (faded out when cut),
/// and made as loud as the IM's bells by the measure the made ones were matched by (Loudness), short of clipping. Shaped
/// sounds go into world audio's bank as the person's own, so a kept one plays the moment an IM comes. A kept sound's
/// asset, as Second Life sent it, is kept in the data folder's im-sounds (<c>ASSET.ogg</c>, outside the cache), so it
/// doesn't wait on the asset server at each login, survives the item being renamed, moved or deleted, and is fetched
/// again only if that copy is gone. Written by Claude Opus 5.5.
/// </summary>
public sealed class InventorySounds
{
    public const double MaxSeconds = 2;
    const double FadeOut = 0.3;

    /// <summary>A sound shaped for an IM: its samples (mono), how long it was without its silences, whether it was cut
    /// to <see cref="MaxSeconds"/>, and the asset as Second Life sent it (to keep).</summary>
    public sealed record Shaped(float[] Pcm, int Rate, double Seconds, bool Cut, byte[] Ogg);

    readonly string _dir;
    readonly AudioWiring? _audio;
    readonly Func<AgentSession?> _session;
    readonly Action<string> _log;
    readonly object _gate = new();
    readonly Dictionary<UUID, Task<Shaped?>> _going = new();
    readonly Dictionary<UUID, Shaped> _ready = new();
    readonly HashSet<UUID> _failed = new();

    public InventorySounds(string baseDir, AudioWiring? audio, Func<AgentSession?> session, Action<string> log)
    {
        _dir = Path.Combine(baseDir, "im-sounds");
        _audio = audio;
        _session = session;
        _log = log;
    }

    // our own ids for shaped sounds in the bank (as CueSounds' are), one per asset
    static readonly UUID Space = new("5a0c5e00-ca11-4a1c-9000-15050d000000");
    public static UUID BankId(UUID asset) => UUID.Combine(asset, Space);

    string PathOf(UUID asset) => Path.Combine(_dir, asset + ".ogg");

    /// <summary>The sound shaped and in the bank now, or null.</summary>
    public Shaped? Ready(UUID asset) { lock (_gate) return _ready.TryGetValue(asset, out var s) ? s : null; }

    /// <summary>Its last try to get it failed (and none has worked since).</summary>
    public bool Failed(UUID asset) { lock (_gate) return _failed.Contains(asset); }

    /// <summary>The sound shaped and put in the bank: from its kept copy, else fetched from the grid; null when it can't be
    /// had or played. One try at a time per sound; asking again after a failure tries again. Any thread.</summary>
    public Task<Shaped?> PrepareAsync(UUID asset)
    {
        lock (_gate)
        {
            if (_ready.TryGetValue(asset, out var s)) return Task.FromResult<Shaped?>(s);
            if (_going.TryGetValue(asset, out var t) && !t.IsCompleted) return t;
            return _going[asset] = Task.Run(() => LoadAsync(asset));
        }
    }

    async Task<Shaped?> LoadAsync(UUID asset)
    {
        string why;
        try
        {
            byte[]? ogg = null;
            var path = PathOf(asset);
            if (File.Exists(path))
                try { ogg = await File.ReadAllBytesAsync(path); }
                catch (IOException e) { _log($"im sounds: the kept copy of {asset} couldn't be read ({e.Message}); fetching it"); }
            ogg ??= await FetchAsync(asset);
            if (ogg == null) why = "not fetched from the grid";
            else if (Shape(ogg) is not { } shaped) why = "silent";
            else
            {
                lock (_gate)
                {
                    _audio?.Bank.AddLocal(BankId(asset), shaped.Pcm, shaped.Rate);
                    _ready[asset] = shaped;
                    _failed.Remove(asset);
                }
                return shaped;
            }
        }
        catch (Exception e) { why = e.Message; }
        lock (_gate) _failed.Add(asset);
        _log($"im sounds: {asset} not playable ({why})");
        return null;
    }

    async Task<byte[]?> FetchAsync(UUID asset)
    {
        if (_session() is not { } s) return null;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            var a = await s.World.AssetAsync(s.GridKey, asset, AssetType.Sound, cts.Token);
            return a?.AssetData is { Length: > 0 } d ? d : null;
        }
        catch (OperationCanceledException) { return null; }
    }

    /// <summary>A sound chosen for someone: its asset kept on disk (it was shaped, so it's ready).</summary>
    public void Keep(UUID asset)
    {
        if (Ready(asset) is not { } s || File.Exists(PathOf(asset))) return;
        try
        {
            Directory.CreateDirectory(_dir);
            File.WriteAllBytes(PathOf(asset), s.Ogg);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _log($"im sounds: {asset} not kept on disk ({e.Message})"); }
    }

    /// <summary>The sounds nobody has (<paramref name="inUse"/> are those someone has): let go of in the bank a few seconds
    /// on (one just started may still be on its way to a channel), kept copies deleted. Called as the list closes and as a
    /// sound is given or taken back, so what was only heard in the list goes.</summary>
    public void Tidy(IReadOnlySet<UUID> inUse)
    {
        List<UUID> drop;
        lock (_gate)
        {
            drop = _ready.Keys.Where(a => !inUse.Contains(a)).ToList();
            foreach (var a in drop)
            {
                _ready.Remove(a);
                _going.Remove(a);   // (its done try holds the samples too: every sound heard in the list stayed in memory)
            }
        }
        if (drop.Count > 0)
            _ = Task.Delay(3000).ContinueWith(_ =>
            {
                lock (_gate) foreach (var a in drop) if (!_ready.ContainsKey(a)) _audio?.Bank.RemoveLocal(BankId(a));
            }, TaskScheduler.Default);
        try
        {
            if (!Directory.Exists(_dir)) return;
            foreach (var f in Directory.GetFiles(_dir, "*.ogg"))
                if (UUID.TryParse(Path.GetFileNameWithoutExtension(f), out var a) && !inUse.Contains(a)) File.Delete(f);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _log($"im sounds: tidying the kept copies ({e.Message})"); }
    }

    // --- shaping ---------------------------------------------------------------------------------------------------------

    static readonly Lazy<double> Target = new(() => Loudness.Of(CueSounds.Render(CueSounds.Cue.EarIm), 48000));

    /// <summary>An asset (Ogg Vorbis, as Second Life keeps sounds) shaped for an IM; null when it's silent. Throws when it
    /// isn't a sound.</summary>
    public static Shaped? Shape(byte[] ogg)
    {
        var pcm = SoundBank.Decode(ogg, out int channels, out int rate, out int count);
        var mono = new float[count / channels];
        for (int i = 0; i < mono.Length; i++)
        {
            float sum = 0;
            for (int c = 0; c < channels; c++) sum += pcm[i * channels + c];
            mono[i] = sum / channels;
        }
        return Shape(mono, rate, ogg);
    }

    /// <summary>For tools: <see cref="Shape(byte[])"/> by its own name, to call by reflection.</summary>
    public static Shaped? ShapeFile(byte[] ogg) => Shape(ogg);

    static Shaped? Shape(float[] mono, int rate, byte[] ogg)
    {
        float peak = 0;
        foreach (var x in mono) peak = Math.Max(peak, Math.Abs(x));
        if (peak < 1e-4f) return null;
        // the silences before and after: below 40 dB under its peak, keeping 10 ms before and 30 ms after
        float floor = peak * 0.01f;
        int first = Array.FindIndex(mono, x => Math.Abs(x) > floor), last = Array.FindLastIndex(mono, x => Math.Abs(x) > floor);
        int start = Math.Max(0, first - rate / 100), end = Math.Min(mono.Length, last + 1 + rate * 3 / 100);
        int length = end - start, max = (int)(MaxSeconds * rate);
        bool cut = length > max;
        var o = new float[Math.Min(length, max)];
        Array.Copy(mono, start, o, 0, o.Length);
        // no click where it starts mid-sound; a fade where it's cut, a short one where it ends
        int inN = start > 0 ? rate / 500 : 0, outN = cut ? (int)(FadeOut * rate) : Math.Min(o.Length, rate / 200);
        for (int i = 0; i < inN && i < o.Length; i++) o[i] *= i / (float)inN;
        for (int i = 0; i < outN; i++) o[o.Length - 1 - i] *= (float)Math.Pow(Math.Sin(Math.PI / 2 * i / outN), 2);
        // as loud as the IM's bells, short of clipping (and at most 36 dB up, so a near-silent one stays near silent)
        double gain = Math.Pow(10, (Target.Value - Loudness.Of(o, rate)) / 20);
        float now = 0;
        foreach (var x in o) now = Math.Max(now, Math.Abs(x));
        gain = Math.Min(gain, Math.Min(0.9 / now, 63));
        for (int i = 0; i < o.Length; i++) o[i] = (float)(o[i] * gain);
        return new Shaped(o, rate, length / (double)rate, cut, ogg);
    }
}
