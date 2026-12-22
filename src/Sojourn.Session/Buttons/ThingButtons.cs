using System.Text.Json;
using System.Text.Json.Serialization;
using LibreMetaverse;
using Sojourn.Session.Hud;

namespace Sojourn.Session.Buttons;

/// <summary>
/// Buttons read off a picture of a thing in the world (docs/access-app.md > Parts and faces): a contest board, a vendor, a
/// teleport panel, whose parts have no names or which is one face of painted buttons. HudButtons' counterpart, kept another
/// way: a board changes what it shows (names, scores, a product) while its buttons stay, so nothing here depends on the
/// whole of its look. Each button is a spot on a part's face, in that part's own frame, so it holds wherever the thing
/// stands and whatever stands before it, with what that face showed when it was read: a face showing something else now
/// says the button may have changed (<see cref="Found.Changed"/>), and the rest are still as they were. A thing keeps a
/// few readings (a panel's pages); one never read borrows another's when it's a copy of it (the same parts, each read face
/// showing the same: a wall of one maker's vendors). Claude Opus 5.6, 2026-12-21.
/// </summary>
public sealed class ThingButtons
{
    /// <summary>A button: its box on the picture (0-1 from the left and the top, for its place among the others), the part
    /// it's on (its id, and for a copy of the thing its number and shape), the spot and normal in the part's frame (0.5 a
    /// side), the face and what it showed.</summary>
    public sealed record Button(HudButtons.Button Box, UUID Part, int Number, string Shape, int Face, string Look, float[] Spot, float[] Normal);

    /// <summary>One reading of a thing: how many parts it had, who read it and when.</summary>
    public sealed record Entry(UUID Thing, int Parts, string By, DateTime At, List<Button> Buttons)
    {
        /// <summary>The incognito spell it was read in (0: none): gone with it, and never written.</summary>
        [JsonIgnore] public int Spell { get; init; }
    }

    /// <summary>A button as it is on a thing now; Changed: its face shows something else than when it was read.</summary>
    public readonly record struct Found(Button Button, Primitive Part, bool Changed);

    readonly string _path;
    readonly Func<int> _spell;
    readonly Action<string>? _log;
    readonly List<Entry> _entries = new();   // oldest first
    const int MaxEntries = 600, PagesEach = 6;

    static readonly JsonSerializerOptions Json = new() { Converters = { new UuidText() } };

    sealed class UuidText : JsonConverter<UUID>
    {
        public override UUID Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o) => UUID.TryParse(r.GetString(), out var id) ? id : UUID.Zero;
        public override void Write(Utf8JsonWriter w, UUID id, JsonSerializerOptions o) => w.WriteStringValue(id.ToString());
    }

    /// <summary>A thing's buttons were saved.</summary>
    public event Action<UUID>? Saved;

    /// <param name="spell">the incognito spell now, 0 outside one</param>
    public ThingButtons(string path, Func<int> spell, Action<string>? log = null)
    {
        (_path, _spell, _log) = (path, spell, log);
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(path), Json) is { } list) _entries.AddRange(list);
        }
        catch (Exception e) { _log?.Invoke($"buttons of things: {path} unreadable ({e.Message}); starting afresh"); }
    }

    static string Look(Primitive p, int face) => p.Textures?.GetFace((uint)Math.Max(0, face)) is { } f ? HudButtons.Face(f) : "";

    public static Button Make(HudButtons.Button box, IReadOnlyList<Primitive> parts, Primitive part, int face, System.Numerics.Vector3 spot, System.Numerics.Vector3 normal)
    {
        int n = parts.TakeWhile(p => p.ID != part.ID).Count();
        return new(box, part.ID, n + 1, HudButtons.Shape(part, n == 0), face, Look(part, face), [spot.X, spot.Y, spot.Z], [normal.X, normal.Y, normal.Z]);
    }

    /// <summary>The buttons read for a thing that are still on it, by the reading that fits best what it shows now; empty when
    /// none has been. parts: its parts, root first then by local id, as they're listed.</summary>
    public (Entry? Entry, List<Found> Buttons) For(IReadOnlyList<Primitive> parts)
    {
        lock (_entries)
        {
            var best = Mine(parts).OrderByDescending(x => Same(x.Buttons)).ThenByDescending(x => x.Entry.At).FirstOrDefault();
            if (best.Buttons is { Count: > 0 }) return (best.Entry, best.Buttons);
            // a copy of a thing read before: every button's part there, showing just what it showed
            foreach (var e in Enumerable.Reverse(_entries))
            {
                if (!Current(e) || e.Parts != parts.Count) continue;
                if (e.Buttons.All(b => b.Number <= parts.Count && parts[b.Number - 1] is var p && HudButtons.Shape(p, b.Number == 1) == b.Shape && Look(p, b.Face) == b.Look))
                    return (e, e.Buttons.Select(b => new Found(b, parts[b.Number - 1], false)).ToList());
            }
            return (null, new());
        }
    }

    bool Current(Entry e) => e.Buttons.Count > 0 && (e.Spell == 0 || e.Spell == _spell());

    IEnumerable<(Entry Entry, List<Found> Buttons)> Mine(IReadOnlyList<Primitive> parts) =>
        _entries.Where(e => Current(e) && e.Thing == parts[0].ID).Select(e => (e, e.Buttons
            .Select(b => (B: b, P: parts.FirstOrDefault(p => p.ID == b.Part))).Where(x => x.P != null)
            .Select(x => new Found(x.B, x.P!, Look(x.P!, x.B.Face) != x.B.Look)).ToList()));

    /// <summary>How much of a reading still shows, 0 to 1.</summary>
    static double Same(List<Found> buttons) => buttons.Count == 0 ? -1 : buttons.Count(b => !b.Changed) / (double)buttons.Count;

    /// <summary>A reading kept, in place of earlier ones of what the thing shows now (half their buttons or more as they
    /// were); its other pages stay.</summary>
    public void Save(IReadOnlyList<Primitive> parts, string by, List<Button> buttons)
    {
        var id = parts[0].ID;
        lock (_entries)
        {
            foreach (var old in Mine(parts).Where(x => Same(x.Buttons) is < 0 or >= 0.5).Select(x => x.Entry).ToList()) _entries.Remove(old);
            foreach (var old in _entries.Where(e => e.Thing == id).Reverse().Skip(PagesEach - 1).ToList()) _entries.Remove(old);
            _entries.Add(new Entry(id, parts.Count, by, DateTime.Now, buttons) { Spell = _spell() });
            if (_entries.Count > MaxEntries) _entries.RemoveRange(0, _entries.Count - MaxEntries);
        }
        Write();
        Saved?.Invoke(id);
    }

    void Write()
    {
        try
        {
            string text;
            lock (_entries)
            {
                _entries.RemoveAll(e => e.Spell != 0 && e.Spell != _spell());
                text = JsonSerializer.Serialize(_entries.Where(e => e.Spell == 0).ToList(), Json);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, text);
            File.Move(tmp, _path, overwrite: true);
        }
        catch (Exception x) { _log?.Invoke($"buttons of things: couldn't keep them ({x.Message})"); }
    }
}
