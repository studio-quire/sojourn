using System.Text.Json.Nodes;
using LibreMetaverse;
using SkiaSharp;
using Sojourn.Core;
using Sojourn.Core.Agents;
using Sojourn.Core.Leap;
using Sojourn.Core.World;
using Sojourn.Render.World;
using Sojourn.Session.Assistant;
using Sojourn.Session.Hud;
using Sojourn.Session.Offscreen;
using Vector3 = System.Numerics.Vector3;

namespace Sojourn.Session.Buttons;

/// <summary>
/// SojournButtons (docs/access-app.md > Parts and faces): what can be pressed on a thing in the world, read off its picture.
/// Contest boards, vendors, rental boxes and teleport panels are mostly unnamed parts, or one face of painted buttons a
/// script tells apart by where it's touched: a sighted person reads the picture and clicks. look draws the thing face-on
/// with where its parts are, the assistant names the controls on it, save_buttons keeps each as a spot on a part
/// (<see cref="ThingButtons"/>), and press clicks there, whatever stands before it. SojournHud does the same for HUDs. The
/// person's own press runs at once; another caller's on a thing that isn't theirs waits for them, as any touch does
/// (<see cref="Confirmation"/>). Claude Opus 5.6, 2026-12-21.
/// </summary>
public sealed class ButtonsApi : LeapApi
{
    readonly OffscreenRenderer _view;
    readonly ThingButtons _buttons;
    readonly object _lock = new();
    readonly List<ThingPicture> _pictures = new();
    int _pictureCount;

    public override string Name => "SojournButtons";
    public override string Desc => "what can be pressed on a thing in the world (a board, a vendor, a panel), read off its picture: the picture, the buttons kept, pressing one";

    public ButtonsApi(AgentSession s, OffscreenRenderer view, ThingButtons buttons) : base(s)
    {
        _view = view;
        _buttons = buttons;
        Op("look", "{id} -> {picture, width, height, png (base64), object: {id, name, desc?, text?}, parts: [{n, name?, desc?, text?, rect, touch?, unseen?}], look?}: "
            + "a thing straight at the side with its writing, nothing in front of it in the way; its parts by their number in its parts list and where "
            + "they are on the picture (rect: [x, y, w, h]; touch: false on one that takes none; unseen: nothing of it shows, but it can take the touch)", LookAsync);
        Op("buttons", "{id} -> {object, buttons: [{n, name, where, changed?}], parts?: [{id, name}], read_by?, read_at?}: the buttons read off it before (changed: "
            + "that spot shows something else now), and its parts that have names of their own (LLAgent requestTouch by id)", ButtonsAsync);
        Op("save_buttons", "{id, picture?: number, buttons: [{name, rect: [x, y, w, h], part?: n}], by?} -> {saved, buttons, dropped, no_touch}: the buttons seen "
            + "on a picture of it (the last by default), kept for it; dropped: not on it; no_touch: on a part that takes no touches", SaveButtonsAsync);
        Op("press", "{id, button: number or words} | {name: words, within: metres}, hold?: seconds -> {touched, name, object, face, st, held?, changed?}: a click on a button "
            + "read before, on that thing or on the nearest that has one so named", PressAsync);
    }

    RegionWorld W => S.Region ?? throw new LeapError("not in a region");

    /// <summary>The thing an id is (or is part of): its parts, root first then by local id, as Access lists them.</summary>
    List<Primitive> Thing(RegionWorld w, UUID id)
    {
        if (w.PrimById(id) is not { } p) throw new LeapError("it isn't here any more");
        if (S.Objects.IsAttachment(w, p, out _, out _)) throw new LeapError("that's worn, not a thing in the world");
        var root = S.Objects.RootOf(w, p);
        return [root, .. S.Objects.Linkset(w, root).Where(q => q.LocalID != root.LocalID).OrderBy(q => q.LocalID)];
    }

    List<Primitive> Thing(JsonObject a) => Thing(W, a.Uuid("id") ?? throw new LeapError("id: a thing's id"));

    /// <summary>A part or its root takes touches (a script in the root hears every part's).</summary>
    Func<Primitive, bool> Touchable(IReadOnlyList<Primitive> parts)
    {
        bool root = Touch(parts[0]);
        return p => root || Touch(p);
    }

    bool Touch(Primitive p) => (S.State.PrimFlagsOf(p) & PrimFlags.Touch) != 0;

    static string? Said(string? s, int max) => string.IsNullOrWhiteSpace(s) || s is "(No Description)" or "Object" or "Primitive" ? null
        : s.Length <= max ? s.Trim() : s[..max].Trim() + "...";

    static string NameOf(IReadOnlyList<Primitive> parts) => Said(parts[0].Properties?.Name, 80) ?? "the object";

    JsonObject Words(Primitive p, string? except)
    {
        var o = new JsonObject();
        if (Said(p.Properties?.Name, 80) is { } name && name != except) o["name"] = name;
        if (Said(p.Properties?.Description, 120) is { } desc) o["desc"] = desc;
        if (Said(p.Text, 200) is { } text) o["text"] = text;
        return o;
    }

    async Task<JsonNode?> LookAsync(JsonObject a, CancellationToken ct)
    {
        var w = W;
        var parts = Thing(a);
        await Known(w, parts, ct);
        // (once more if the GPU was lost under it)
        var (pic, taken) = await ShootAsync(w, parts, ct) ?? await ShootAsync(w, parts, ct) ?? throw new LeapError("its picture couldn't be drawn just now");
        lock (_lock)
        {
            _pictures.Add(pic);
            if (_pictures.Count > 8) _pictures.RemoveAt(0);
        }
        var o = new JsonObject
        {
            ["picture"] = pic.Number, ["width"] = taken.Width, ["height"] = taken.Height, ["png"] = Png(taken.Rgba, taken.Width, taken.Height),
        };
        var about = Words(parts[0], null);
        about["id"] = parts[0].ID.ToString();
        o["object"] = about;
        o["parts"] = await PartsOnAsync(w, pic, parts, about.Str("name"), ct);
        if (taken.Loads.TryGetValue(parts[0].ID, out var load) && load.Parts.Sum(p => p.Loading + p.Missing) is > 0 and var grey)
            o["look"] = $"{grey} of its {load.Faces} surfaces hadn't loaded, and are plain grey in the picture";
        return o;
    }

    async Task<(ThingPicture Picture, Shot Taken)?> ShootAsync(RegionWorld w, List<Primitive> parts, CancellationToken ct)
    {
        // (a view starting again after a lost GPU is back in a few seconds)
        for (int i = 0; i < 40 && !_view.Running && !_view.NeverRan; i++) await Task.Delay(250, ct);
        if (!_view.Running) throw new LeapError("it can't be seen just now (the view isn't running: try again in a moment)");
        // its shapes in, for which way it faces: nothing draws between pictures on the processor, so the view glances at it
        for (long until = Environment.TickCount64 + 6000; Environment.TickCount64 < until;)
        {
            var missing = await _view.OnWorld<(UUID Id, int N)>(r => parts.Where(p => !r.HasTriangles(w.Handle, p.LocalID)).ToList() is [var first, ..] some ? (first.ID, some.Count) : (UUID.Zero, 0),
                TimeSpan.FromSeconds(3), ct);
            if (missing is not { N: > 0 } next) break;
            await _view.FacesAsync(next.Id, ct);
        }
        ThingPicture? picture = null;
        var batch = await _view.ShootAsync((r, sim) =>
        {
            if (sim.Handle != w.Handle) return null;
            var me = S.Motion.Position(sim.Client);
            (picture, var shot) = ThingPicture.Plan(r, w, parts, new Vector3(me.X, me.Y, me.Z + 0.7f), Interlocked.Increment(ref _pictureCount));
            return [shot];
        }, _view.SettleSeconds, ct);
        return picture is { } pic && batch is { Shots: [{ Pending: >= 0 } taken, ..] } ? (pic, taken) : null;
    }

    /// <summary>Every part's own name, which comes only when it's selected (as the parts list asks).</summary>
    async Task Known(RegionWorld w, List<Primitive> parts, CancellationToken ct)
    {
        var missing = parts.Where(p => p.Properties == null).ToList();
        if (missing.Count == 0) return;
        try { await S.Objects.FetchFullAsync(w, missing, TimeSpan.FromSeconds(3), ct); } catch (LeapError) { }
    }

    /// <summary>The parts a click on the picture can reach, with where they are on it: found by a grid of clicks, and one at
    /// each part's middle for those smaller than the grid.</summary>
    async Task<JsonArray> PartsOnAsync(RegionWorld w, ThingPicture pic, List<Primitive> parts, string? rootName, CancellationToken ct)
    {
        const int most = 80, step = 16;
        var list = new JsonArray();
        if (parts.Count == 1) return list;
        var byId = parts.ToDictionary(p => p.ID);
        var touchable = Touchable(parts);
        var reached = await _view.OnWorld<(Dictionary<UUID, int> Clicks, int N)>(r =>
        {
            var clicks = new Dictionary<UUID, int>();
            void Click(float x, float y) { if (pic.Click(r, byId, touchable, x, y) is { } h) clicks[h.Id] = clicks.GetValueOrDefault(h.Id) + 1; }
            for (float y = step / 2; y < pic.Height; y += step)
                for (float x = step / 2; x < pic.Width; x += step) Click(x, y);
            foreach (var p in parts)
                if (!clicks.ContainsKey(p.ID) && pic.Rect(w, p) is { } b) Click(b.X + b.W / 2f, b.Y + b.H / 2f);
            return (clicks, clicks.Count);
        }, TimeSpan.FromSeconds(5), ct);
        if (reached is not var (at, _)) return list;
        // the ones with something to tell first, when there are too many (letters each a part of their own)
        var shown = parts.Select((p, i) => (P: p, N: i + 1)).Where(x => at.ContainsKey(x.P.ID))
            .OrderByDescending(x => Touch(x.P)).ThenByDescending(x => at[x.P.ID]).Take(most).OrderBy(x => x.N);
        foreach (var (p, n) in shown)
        {
            if (pic.Rect(w, p) is not { } b) continue;
            var o = n == 1 ? new JsonObject() : Words(p, rootName);
            o["n"] = n;
            o["rect"] = new JsonArray(b.X, b.Y, b.W, b.H);
            if (!touchable(p)) o["touch"] = false;
            if (ThingPicture.Unseen(p)) o["unseen"] = true;
            list.Add(o);
        }
        return list;
    }

    static string Png(byte[] rgba, int w, int h)
    {
        for (int i = 3; i < rgba.Length; i += 4) rgba[i] = 255;   // (the frame's alpha is the scene's, not a picture's)
        return Convert.ToBase64String(Sojourn.Render.ImageCodec.EncodePng(rgba, w, h));
    }

    async Task<JsonNode?> SaveButtonsAsync(JsonObject a, CancellationToken ct)
    {
        var w = W;
        var parts = Thing(a);
        var root = parts[0];
        ThingPicture? pic;
        lock (_lock) pic = a.Has("picture") ? _pictures.LastOrDefault(p => p.Number == a.Int("picture", 0)) : _pictures.LastOrDefault(p => p.Thing == root.ID);
        if (pic == null || pic.Thing != root.ID || pic.Region != w.Handle) throw new LeapError("no picture of it: look first");
        if (a["buttons"] is not JsonArray given) throw new LeapError("buttons: [{name, rect: [x, y, w, h], part?}]");
        var wanted = given.OfType<JsonObject>().Select(n => (Name: (n.Str("name") ?? "").Trim(), Rect: n.Nums("rect"), Part: n.Int("part", 0)))
            .Where(b => b.Name.Length > 0 && b.Rect is { Length: 4 }).ToList();
        if (wanted.Count == 0) throw new LeapError("no buttons given");
        var byId = parts.ToDictionary(p => p.ID);
        var touchable = Touchable(parts);
        var landed = await _view.OnWorld<(List<ThingButtons.Button?> Spots, int N)>(r =>
        {
            var spots = wanted.Select(b => Spot(r, w, pic, parts, byId, touchable, b.Name, b.Rect!, b.Part)).ToList();
            return (spots, spots.Count);
        }, TimeSpan.FromSeconds(5), ct) ?? throw new LeapError("it can't be seen just now (the view isn't running: try again in a moment)");
        var kept = landed.Spots.OfType<ThingButtons.Button>().Where(b => touchable(byId[b.Part])).ToList();
        kept = HudButtons.InReadingOrder(kept, b => b.Box);
        if (kept.Count > 0) _buttons.Save(parts, a.Str("by") ?? "the assistant", kept);
        JsonArray Names(Func<ThingButtons.Button?, bool> which) => new(wanted.Where((_, i) => which(landed.Spots[i])).Select(b => (JsonNode)b.Name).ToArray());
        return new JsonObject
        {
            ["saved"] = kept.Count, ["buttons"] = new JsonArray(kept.Select(b => (JsonNode)b.Box.Name).ToArray()),
            ["dropped"] = Names(b => b == null), ["no_touch"] = Names(b => b != null && !touchable(byId[b.Part])),
        };
    }

    /// <summary>The spot a button's box on the picture means: its middle; but one that's a part of its own (its box is the
    /// part's, or the reader said which part and its middle missed it) is pressed in that part's middle, since a box read
    /// off a picture can be a little out. Render thread.</summary>
    static ThingButtons.Button? Spot(Sojourn.Render.Realtime.FrameRenderer r, RegionWorld w, ThingPicture pic, List<Primitive> parts,
        IReadOnlyDictionary<UUID, Primitive> byId, Func<Primitive, bool> touchable, string name, double[] rect, int part)
    {
        float bx = (float)rect[0], by = (float)rect[1], bw = MathF.Max(1, (float)rect[2]), bh = MathF.Max(1, (float)rect[3]);
        PickHit? On(float x, float y, float width, float height)
        {
            foreach (var (u, v) in new[] { (0.5f, 0.5f), (0.35f, 0.5f), (0.65f, 0.5f), (0.5f, 0.35f), (0.5f, 0.65f) })
                if (pic.Click(r, byId, touchable, x + u * width, y + v * height) is { Surface: not null } hit) return hit;
            return null;
        }
        var hit = On(bx, by, bw, bh);
        var said = part >= 1 && part <= parts.Count ? parts[part - 1] : null;
        foreach (var p in new[] { said, hit is { } h0 ? byId[h0.Id] : null })
        {
            if (p == null || pic.Rect(w, p) is not { } b) continue;
            float across = MathF.Min(bx + bw, b.X + b.W) - MathF.Max(bx, b.X), down = MathF.Min(by + bh, b.Y + b.H) - MathF.Max(by, b.Y);
            float both = MathF.Max(0, across) * MathF.Max(0, down), either = bw * bh + b.W * b.H - both;
            bool same = both > 0.5f * either, near = p == said && both > 0 && hit?.Id != p.ID && b.W * b.H < 4 * bw * bh;
            if ((same || near) && On(b.X, b.Y, b.W, b.H) is { } mid && mid.Id == p.ID) { hit = mid; break; }
        }
        if (hit is not { Surface: { } s } at) return null;
        var prim = byId[at.Id];
        var q = w.RegionRotation(prim);
        var inv = System.Numerics.Quaternion.Conjugate(new(q.X, q.Y, q.Z, q.W));
        var c = r.DrawnPosition(w.Handle, prim.LocalID) ?? V(w.RegionPosition(prim));
        var spot = Vector3.Transform(at.Point - c, inv) / V(prim.Scale);
        var box = new HudButtons.Button(name, (bx + bw / 2) / pic.Width, (by + bh / 2) / pic.Height, bw / pic.Width, bh / pic.Height);
        return ThingButtons.Make(box, parts, prim, s.Face, spot, Vector3.Transform(s.Normal, inv));
    }

    static Vector3 V(LibreMetaverse.Vector3 v) => new(v.X, v.Y, v.Z);

    async Task<JsonNode?> ButtonsAsync(JsonObject a, CancellationToken ct)
    {
        var w = W;
        var parts = Thing(a);
        if (a.Bool("parts", true)) await Known(w, parts, ct);
        var (entry, buttons) = _buttons.For(parts);
        string name = NameOf(parts);
        var o = new JsonObject { ["object"] = name };
        var where = HudButtons.Places(buttons.Select(b => b.Button.Box).ToList());
        var list = new JsonArray();
        for (int i = 0; i < buttons.Count; i++)
        {
            var b = new JsonObject { ["n"] = i + 1, ["name"] = buttons[i].Button.Box.Name, ["where"] = where[i] };
            if (buttons[i].Changed) b["changed"] = true;
            list.Add(b);
        }
        o["buttons"] = list;
        if (entry != null) (o["read_by"], o["read_at"]) = (entry.By, entry.At.ToString("yyyy-MM-dd HH:mm"));
        var named = parts.Skip(1).Where(p => Said(p.Properties?.Name, 80) is { } n && n != name).Take(60)
            .Select(p => (JsonNode)new JsonObject { ["id"] = p.ID.ToString(), ["name"] = Said(p.Properties!.Name, 80) }).ToArray();
        if (named.Length > 0) o["parts"] = new JsonArray(named);
        return o;
    }

    /// <summary>The button a press means: on the thing given, by its number or the words that fit it best; or, by name alone,
    /// on the nearest thing within so many metres that has one with those words in its name.</summary>
    (List<Primitive> Parts, ThingButtons.Found Button) Which(JsonObject a)
    {
        var w = W;
        if (a.Uuid("id") is { } id)
        {
            var parts = Thing(w, id);
            var (_, buttons) = _buttons.For(parts);
            if (buttons.Count == 0) throw new LeapError("no buttons have been read on it");
            var spec = a["button"]?.ToString() ?? throw new LeapError("button: its number or name");
            if (int.TryParse(spec, out int n)) return (parts, n >= 1 && n <= buttons.Count ? buttons[n - 1] : throw new LeapError($"it has {buttons.Count} buttons"));
            var best = buttons.Select(b => (B: b, Fit: HudApi.Fit(b.Button.Box.Name, spec))).MaxBy(x => x.Fit);
            return (parts, best.Fit >= 0.45 ? best.B : throw new LeapError($"no button read on it is called {spec}"));
        }
        if (a.Str("name") is not { Length: > 0 } words || S.Client is not { } c) throw new LeapError("press needs id and button, or name");
        var me = S.Motion.Position(c);
        float within = (float)Math.Clamp(a.Num("within", 10), 1, 64);
        foreach (var root in w.Prims.Values.Where(p => p.ParentID == 0 && p.PrimData.PCode == PCode.Prim && LibreMetaverse.Vector3.Distance(w.RegionPosition(p), me) <= within)
                     .OrderBy(p => LibreMetaverse.Vector3.Distance(w.RegionPosition(p), me)))
        {
            var parts = Thing(w, root.ID);
            foreach (var b in _buttons.For(parts).Buttons)
                if (b.Button.Box.Name.Contains(words, StringComparison.OrdinalIgnoreCase)) return (parts, b);
        }
        throw new LeapError($"no button read on anything near is called {words}");
    }

    async Task<JsonNode?> PressAsync(JsonObject a, CancellationToken ct)
    {
        // (taken first: a key let go while the spot is looked for is a tap, one held is held as long)
        var press = a.Bool("until_key_up", false) ? S.CurrentTouchPress : null;
        double hold = Math.Clamp(a.Num("hold", 0), 0, 10);
        var (parts, found) = Which(a);
        var (b, part, changed) = found;
        if (S.RlvActive && S.RlvRefused(S.RlvTouch(part.ID)) is { } rlv) throw new LeapError(rlv);
        var at = await _view.FindSpotAsync(part.ID, new(b.Spot[0], b.Spot[1], b.Spot[2]), new(b.Normal[0], b.Normal[1], b.Normal[2]), b.Face, ct)
            // the part's shape has changed under it, or the view isn't up: a click on that part's middle is still the button
            // where the part is all button, and nowhere near it where it's one of several, so only the first is sent
            ?? (_buttons.For(parts).Buttons.Count(x => x.Part.ID == part.ID) == 1 ? await _view.FindTouchAsync(part.ID, null, ct) : null)
            ?? throw new LeapError(_view.Running ? "that spot isn't there any more: read its buttons again" : "the view isn't running: try again in a moment");
        double held = await S.ClickAsync(at, press, hold).ConfigureAwait(false);
        var o = new JsonObject { ["touched"] = at.Id.ToString(), ["name"] = b.Box.Name, ["object"] = NameOf(parts) };
        if (press != null || hold > 0) o["held"] = Math.Round(held, 1);
        if (at.Surface.Face >= 0)
        {
            o["face"] = at.Surface.Face;
            o["st"] = new JsonArray(Math.Round(at.Surface.ST.X, 3), Math.Round(at.Surface.ST.Y, 3));
        }
        if (changed) o["changed"] = true;
        return o;
    }

    /// <summary>The touch rule for a press that isn't the person's own: on a thing they don't own it waits for them, naming the
    /// button, which is settled then.</summary>
    public Confirmations.Case Confirmation(Confirmations c) => new(
        (pump, op, a) => pump == Name && op == "press" && c.ConfirmTouches() && !(a.Uuid("id") is { } id && S.Region is { } w && w.PrimById(id) is { } p
            && !S.Objects.IsAttachment(w, p, out _, out _) && c.OwnedByMe(S.Objects.RootOf(w, p).ID)) ? "touch" : null,
        (_, _, a) =>
        {
            try
            {
                var (parts, b) = Which(a);
                a["id"] = parts[0].ID.ToString();
                a["button"] = _buttons.For(parts).Buttons.IndexOf(b) + 1;
                return Task.FromResult(($"Press {b.Button.Box.Name} on {NameOf(parts)}", Confirmations.TouchRisk));
            }
            catch (LeapError) { return Task.FromResult(("Press a button on an object", Confirmations.TouchRisk)); }
        });
}
