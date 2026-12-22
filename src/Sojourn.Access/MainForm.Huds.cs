using System.Globalization;
using System.Text.Json.Nodes;
using LibreMetaverse;
using Sojourn.Core;
using Sojourn.Session.Hud;

namespace Sojourn.Access;

/// <summary>
/// HUDs out of sight (docs/access-app.md > Parts and faces, HUDs): the renderer out of sight places the person's HUDs on a
/// 16:9 screen when something asks (Sojourn.Session's Hud/, OffscreenRenderer.Hud.cs), so a HUD part's faces are listed
/// as they show and pressed in their middle, and a HUD that is one picture of buttons (a train's driver panel, a game,
/// a fishing HUD: one prim, the script telling buttons apart by where it's touched) has its buttons read off its picture
/// by the assistant, named and placed, kept for that look of the HUD (HudButtons), and listed after its parts: "Brake,
/// button 2 of 9, at the top left". Enter presses one where it is, as a click there would. The last line of a HUD's
/// parts reads them (again). `//touch brake` finds a read button when nothing nearby has the name.
/// A thing in the world that takes touches (a contest board, a vendor, a teleport panel) has the same (Session's Buttons/,
/// SojournButtons, whose ops go by the same names): its buttons outlast what it shows changing, and one whose spot shows
/// something else than when it was read says it may have changed.
/// </summary>
public sealed partial class MainForm
{
    /// <summary>A button read off the picture of a HUD or a thing in the world, in its parts list.</summary>
    sealed record ReadButton(UUID Thing, string ThingName, bool Hud, int Number, string Name);
    /// <summary>The last line of its parts list: its buttons read from its picture by the assistant.</summary>
    sealed record ReadButtonsItem(UUID Thing, string ThingName, bool Hud, bool Again);
    /// <summary>A HUD part's face as it shows on the screen.</summary>
    sealed record HudFaceItem(Linkset.Part Part, int Face, string Words);

    UUID _readingButtonsOf;   // what the assistant was last asked to read the buttons of (its parts list shows them when they come)
    bool _readButtonsWired;

    /// <summary>The API with a HUD's read buttons or a thing's, and what it's named by there.</summary>
    static (string Pump, string Key) ButtonsOf(bool hud) => hud ? ("SojournHud", "hud") : ("SojournButtons", "id");

    /// <summary>The read buttons of a worn HUD or a thing in the world and the line that reads them, for its parts list.</summary>
    async Task<List<(string Text, string Key, object Tag)>> ReadButtonItemsAsync(UUID thing, string thingName, bool hud)
    {
        WireReadButtons();
        var items = new List<(string, string, object)>();
        if (_view == null) return items;   // (no renderer: nothing placed, nothing read)
        var (pump, key) = ButtonsOf(hud);
        var r = await _ops.ReadAsync(pump, "buttons", new JsonObject { [key] = thing.ToString(), ["parts"] = false });
        if (PersonOps.Error(r) != null) return items;
        var list = (r["buttons"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new();
        foreach (var b in list)
        {
            int n = b.Int("n", 0);
            string name = b.Str("name") ?? "", where = b.Str("where") ?? "";
            var changed = b.Bool("changed", false) ? ", may have changed since it was read" : "";
            items.Add(($"{name}, button {n} of {list.Count}, at {where}{changed}", $"button:{n}", new ReadButton(thing, thingName, hud, n, name)));
        }
        items.Add(list.Count == 0
            ? ("Read its buttons from its picture, with the assistant", "read", new ReadButtonsItem(thing, thingName, hud, false))
            : ("Read its buttons again, with the assistant", "read", new ReadButtonsItem(thing, thingName, hud, true)));
        return items;
    }

    /// <summary>When the assistant saves the buttons of a HUD or a thing, its parts list (if showing it) shows them.</summary>
    void WireReadButtons()
    {
        if (_readButtonsWired || Host is not { HudButtons: { } huds, ThingButtons: { } things }) return;
        _readButtonsWired = true;
        huds.Saved += key => BeginInvoke(() =>
        {
            // (a look forgotten to be read again says nothing: its new buttons will)
            if (huds.For(key) is not { Buttons.Count: > 0 }) return;
            if (Host?.Session is { Region: { } w } s && w.PrimById(_readingButtonsOf) is { } root && HudButtons.LookKey(s, root) == key) _ = ShowReadButtonsAsync();
        });
        things.Saved += id => BeginInvoke(() => { if (id == _readingButtonsOf) _ = ShowReadButtonsAsync(); });
    }

    async Task ShowReadButtonsAsync()
    {
        if (_readingButtonsOf == UUID.Zero || _partsOf != _readingButtonsOf || IsDisposed) return;
        if (_objects.Items.Cast<ListViewItem>().FirstOrDefault(i => i.Tag is PersonOps.Thing t && t.Id == _readingButtonsOf)?.Tag is not PersonOps.Thing thing) return;
        _readingButtonsOf = UUID.Zero;
        bool wasIn = _parts.Focused;
        await RefreshPartsAsync(thing);
        if (wasIn && _parts.Items.Cast<ListViewItem>().FirstOrDefault(i => i.Tag is ReadButton) is { } first)
        {
            first.Selected = true;
            first.Focused = true;
            ReaderList.MakeCurrent(first);
        }
    }

    /// <summary>Enter on a read button: pressed where it is, as a click there.</summary>
    async Task PressButtonAsync(ReadButton b, bool keyHeld = false, double holdFor = 0)
    {
        var (pump, key) = ButtonsOf(b.Hud);
        var args = new JsonObject { [key] = b.Thing.ToString(), ["button"] = b.Number };
        if (keyHeld) args["until_key_up"] = true;
        else if (holdFor > 0) args["hold"] = holdFor;
        var recording = !b.Hud && _route is { On: true, Paused: false } ? " The route you're recording leaves it out." : "";
        var r = await _ops.DoAsync(pump, "press", args);
        Answer(PersonOps.Error(r) is { } e ? $"Didn't press {b.Name}: {e}" : r.Str("note") is { } note ? $"{b.Name}: {note}." : Pressed(b.Name, r) + recording);
    }

    static string Pressed(string name, JsonObject r) =>
        (r.Num("held", 0) is >= 0.5 and var held ? $"Pressed {name}, held {held:0.0} seconds." : $"Pressed {name}.")
        + (r.Bool("changed", false) ? " It may have changed since its buttons were read." : "");

    /// <summary>Enter on the reading line: the assistant looks at the HUD or the thing and saves what buttons it sees, by
    /// name and place (brain.py's describe key with of=buttons or of=thingbuttons: one lean call; or its session, through
    /// its tools). A HUD's old ones are forgotten first; a thing's are kept until new ones come.</summary>
    async void ReadButtons(ReadButtonsItem r)
    {
        _readingButtonsOf = r.Thing;
        if (r.Again && r.Hud) _ = _ops.ReadAsync("SojournHud", "forget_buttons", new JsonObject { ["hud"] = r.Thing.ToString() });
        var slow = !r.Hud && _view?.Preparing == true ? " Still preparing the 3D view: the first one after logging in takes longer on this PC." : "";
        long before = Host?.Assistant.Panel.RepliesVersion ?? 0;
        Ask($"Read the buttons on {(r.Hud ? "my HUD " : "")}{r.ThingName} and save them [describe key: subject={r.Thing}, of={(r.Hud ? "buttons" : "thingbuttons")}, detail=brief]",
            shown: $"Read the buttons on {r.ThingName}.", said: $"Reading the buttons on {r.ThingName}.{slow}");
        // (its picture and the reading take some seconds, more on a slow PC: a long silence is said once)
        if (r.Hud || slow.Length > 0) return;
        await Task.Delay(TimeSpan.FromSeconds(12));
        if (IsDisposed || Host?.Assistant.Panel is not { } panel || panel.RepliesVersion != before || !panel.Read(p => p.Working)) return;
        Reader?.Answer("Still reading them.", keep: false);
    }

    /// <summary>A HUD part's faces as they show on the screen ("The front, face 4"; on a part whose faces share its
    /// front, each with where and how much: "Face 2, at the top left, about a third of it").</summary>
    async Task<List<(string Text, string Key, object Tag)>?> HudFacesAsync(Linkset.Part p)
    {
        var r = await _ops.ReadAsync("SojournHud", "faces", new JsonObject { ["part"] = p.Id.ToString() });
        if (PersonOps.Error(r) != null) return null;
        var faces = (r["faces"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new();
        return faces.Select(f =>
        {
            int face = f.Int("face", 0);
            double share = f.Num("share", 0);
            string where = f.Str("where") ?? "";
            string words = faces.Count == 1 || share >= 0.8
                ? string.Create(CultureInfo.InvariantCulture, $"The front, face {face}")
                : string.Create(CultureInfo.InvariantCulture, $"Face {face}, at {where}, {Amount(share)}");
            return (words, face.ToString(CultureInfo.InvariantCulture), (object)new HudFaceItem(p, face, words));
        }).ToList();
    }

    static string Amount(double share) => share > 0.6 ? "most of it" : share > 0.4 ? "about half of it" : share > 0.25 ? "about a third of it"
        : share > 0.1 ? "a little of it" : "a sliver of it";

    async Task TouchHudFaceAsync(HudFaceItem f, bool keyHeld = false, double holdFor = 0)
    {
        var args = new JsonObject { ["part"] = f.Part.Id.ToString(), ["face"] = f.Face };
        if (keyHeld) args["until_key_up"] = true;
        else if (holdFor > 0) args["hold"] = holdFor;
        var r = await _ops.DoAsync("SojournHud", "press", args);
        var what = $"{PartName(f.Part)}, {f.Words.Split(", at ")[0].ToLowerInvariant()}";
        Answer(PersonOps.Error(r) is { } e ? $"Didn't touch {what}: {e}" : r.Str("note") is { } note ? $"{what}: {note}." : Touched(what, r));
    }

    /// <summary>`//touch NAME` when nothing nearby has the name: a part or read button of a HUD worn.</summary>
    async Task<(bool Pressed, string? Idle)> TouchHudWordsAsync(string words)
    {
        if (_view == null) return (false, null);
        var r = await _ops.DoAsync("SojournHud", "press", new JsonObject { ["name"] = words });
        if (PersonOps.Error(r) != null) return (false, null);
        if (r.Str("note") != null) return (false, r.Str("name") ?? words);   // (nothing scripted listens there: nothing was pressed)
        Answer($"Pressed {r.Str("name") ?? words}.");
        return (true, null);
    }

    /// <summary>`//touch NAME` when no thing or part nearby has the name: a button read on one of them.</summary>
    async Task<bool> TouchReadWordsAsync(string words)
    {
        if (_view == null) return false;
        var r = await _ops.DoAsync("SojournButtons", "press", new JsonObject { ["name"] = words, ["within"] = 10 });
        if (r["error"] is JsonValue v && v.TryGetValue<string>(out var why) && why.StartsWith("no button read")) return false;
        Answer(PersonOps.Error(r) is { } e ? $"Didn't press {words}: {e}" : Pressed($"{r.Str("name")} on {r.Str("object")}", r));
        return true;
    }
}
