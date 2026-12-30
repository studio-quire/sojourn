using System.Text.Json.Nodes;
using LibreMetaverse;
using Sojourn.Core;
using Sojourn.Core.Agents;

namespace Sojourn.Access;

/// <summary>
/// Placing things by words (docs/access.md > M2): an object from the inventory rezzed where the person says ("a metre to
/// my left", "here", "2 m ahead and half a metre up"), and one of theirs in the world moved the same way, or by an
/// amount from where it is ("by 20 cm to the left"). It rests with its bottom on what's under that spot: the surface the
/// renderer out of sight knows there (a table, a floor), else the ground or the floor the person stands on; up and down
/// raise or lower it from there; "facing west" turns it. PlaceWords.cs reads the words.
/// </summary>
public sealed partial class MainForm
{
    /// <summary>An inventory object rezzed where the person says.</summary>
    async Task RezAtAsync(InventoryItem item)
    {
        var words = Dialogs.Ask(this, $"Rez {item.Name} where?", "Where", "2 metres ahead");
        if (words == null) { Reader?.Answer("Not rezzed.", keep: false); return; }
        var (rest, facing, unknown) = PlaceWords.TakeFacing(words, _ops.Me()?.Heading ?? 0);
        if (unknown != null) { Answer(unknown); return; }
        var (spot, error) = rest.Length == 0 && facing != null ? (PlaceWords.TwoAhead, null) : PlaceWords.Parse(rest);
        if (spot == null) { Answer(error!); return; }
        if (spot.Relative) { Answer("By is for moving something already out; for rezzing, say where from you: 2 metres ahead."); return; }
        if (!spot.Horizontal) spot = spot with { Ahead = 2 };
        if (await SpotAsync(spot, null) is not { } at) { Answer("Not in a region yet."); return; }
        var r = await _ops.DoAsync("TesselBuild", "rez", new JsonObject { ["item_id"] = item.UUID.ToString(), ["pos"] = Xyz(at.X, at.Y, at.Z + 0.5) });
        if (PersonOps.Error(r) is { } e || !UUID.TryParse(r.Str("id"), out var id)) { Answer($"Couldn't rez {item.Name}: {PersonOps.Error(r) ?? "no object came"}"); return; }
        await SetDownAsync(id, at, spot.Up, facing);
        Answer($"Rezzed {item.Name}, {PlaceWords.Say(spot)}{OnWhat(at)}{FacingWords(facing)}.");
        RefreshInventory(item.ParentUUID);
    }

    /// <summary>//rez NAME, //rez NAME facing WAY: an object in the inventory by its name, 2 metres ahead, facing the way the
    /// person does unless they say another: the blind tester turned to the west before she rezzed her scooter a second time,
    /// and then typed //rez. The menu's Rez on the ground leaves a thing as it was taken, as the viewer's does.</summary>
    async Task RezWordsAsync(string words)
    {
        words = words.Trim();
        if (words.Length == 0) { Answer("Rez what? //rez and the name of something in your inventory, and which way it faces if not yours: //rez red car facing west."); return; }
        if (_ops.Me() is not { } me || Store is not { RootFolder: { } root } store) { Answer("Not in a region yet."); return; }
        double facing = me.Heading;
        var found = await Named(words);
        if (found.Count == 0 && PlaceWords.TakeFacing(words, me.Heading) is { Compass: not null } or { Error: not null })
        {
            var (name, way, unknown) = PlaceWords.TakeFacing(words, me.Heading);
            if (unknown != null) { Answer(unknown); return; }
            (words, facing) = (name, way!.Value);
            found = await Named(words);
        }
        if (found.Count == 0) { Answer($"No object called {words} in your inventory."); return; }
        var names = found.Select(i => i.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (names.Count > 1)
        {
            Answer($"{names.Count} things are called something like that: {string.Join(", ", names.Take(5))}{(names.Count > 5 ? " and more" : "")}. Say more of its name.");
            return;
        }
        var worn = Worn();
        if (found.FirstOrDefault(i => !worn.Ids.Contains(i.UUID)) is not { } item) { Answer($"You're wearing {found[0].Name}: take it off first."); return; }
        await RezAsync(item, facing);

        // the whole name, else what starts with the words, else what has them; the Trash left out
        async Task<List<InventoryItem>> Named(string w)
        {
            if (w.Length == 0) return new();
            var trash = _ops.Session.Inventory.FolderFor(FolderType.Trash);
            var objects = await Task.Run(() =>
            {
                var all = new List<InventoryItem>();
                Walk(store, root.UUID, "", trash, CancellationToken.None, (n, _) =>
                {
                    if (n is InventoryItem { AssetType: AssetType.Object } i && i.Name.Contains(w, StringComparison.OrdinalIgnoreCase)) all.Add(i);
                    return true;
                });
                return all;
            });
            var whole = objects.Where(i => i.Name.Trim().Equals(w, StringComparison.OrdinalIgnoreCase)).ToList();
            if (whole.Count > 0) return whole;
            var starts = objects.Where(i => i.Name.StartsWith(w, StringComparison.OrdinalIgnoreCase)).ToList();
            return starts.Count > 0 ? starts : objects;
        }
    }

    /// <summary>//take NAME: something of the person's own put away, the nearest called that within 30 metres: the blind tester's
    /// carpet, from the last line of the route it flies (a script in it that went as she stood up would have gone each
    /// time a border unseated her). One she can copy, made by someone else, whose original (the same name and maker) is still in the
    /// inventory goes in the Trash, or each flight would leave another copy there; hers by making, it may be work she'd lose with the
    /// next emptying, so it's kept. A long time into a route no press of hers is behind it any more, and the Trash would wait on a
    /// confirmation nobody expects: kept too. //delete NAME: into the Trash whatever it is, once she's confirmed (her wish too).</summary>
    async Task TakeWordsAsync(string words, bool delete = false)
    {
        words = words.Trim();
        if (words.Length == 0) { Answer(delete ? "Delete what? //delete and the name of something of yours that's out here." : "Take what? //take and the name of something of yours that's out here."); return; }
        if (_ops.Me() == null || Store is not { RootFolder: { } root } store) { Answer("Not in a region yet."); return; }
        var called = (await _ops.ObjectsAsync(30, 200)).Where(t => t.Name.Contains(words, StringComparison.OrdinalIgnoreCase)).ToList();
        var whole = called.Where(t => t.Name.Trim().Equals(words, StringComparison.OrdinalIgnoreCase)).ToList();
        if (whole.Count > 0) called = whole;
        if (called.Where(t => t.Mine).MinBy(t => t.Dist) is not { } thing)
        {
            _cmd.SelfFailed = true;
            Answer(called.Count == 0 ? $"Nothing called {words} within 30 metres." : $"{Cap(Theirs(called[0].Name))} isn't yours to {(delete ? "delete" : "take")}.");
            return;
        }
        if (_ops.Client is { } c && Host?.Session.Region is { } w && c.Self.SittingOn != 0 && w.PrimById(thing.Id) is { } prim
            && w.Prims.TryGetValue(c.Self.SittingOn, out var seat) && _ops.Session.Objects.RootOf(w, seat).ID == _ops.Session.Objects.RootOf(w, prim).ID)
        {
            _cmd.SelfFailed = true;   // (in a route, paused there: it's still out)
            Answer($"You're sitting on {thing.Name}: //stand first.");
            return;
        }
        if (delete)
        {
            // (declined or refused, a route pauses there, as for anything else of hers not done)
            if (await ConfirmedAsync("TesselBuild", "delete", new JsonObject { ["ids"] = new JsonArray(thing.Id.ToString()) }) is not { } d) { _cmd.SelfFailed = true; return; }
            var no = PersonOps.Error(d);
            _cmd.SelfFailed = no != null;
            Answer(no != null ? $"{Cap(thing.Name)} not deleted: {Theirs(no)}" : $"Deleted {thing.Name} (in the Trash).");
            return;
        }
        var trash = _ops.Session.Inventory.FolderFor(FolderType.Trash);
        var maker = Host?.Session.Region?.PrimById(thing.Id)?.Properties?.CreatorID ?? UUID.Zero;
        // (a copy of someone else's that she may have changed out here goes in the Trash too, Neon's audit of one day thought
        // wrong: weighed, and kept. Nothing tells a changed copy from one that wasn't, she's told it's in the Trash, and it's there
        // till that's emptied; taken into Objects, each flight of a route ending in //take leaves another copy)
        // (in a Trash anywhere above it: the Trash itself is left out of the walk, and a second folder of the Trash's kind can
        // have folders in it)
        bool InATrash(InventoryItem i)
        {
            var p = i.ParentUUID;
            for (int up = 0; up < 64 && p != UUID.Zero && store.Contains(p) && store[p] is InventoryFolder f; up++, p = f.ParentUUID)
                if (f.PreferredType == FolderType.Trash) return true;
            return false;
        }
        bool kept = thing.MayCopy && trash != UUID.Zero && RealInput.Acting && maker != UUID.Zero && maker != _ops.Client?.Self.AgentID && await Task.Run(() =>
        {
            bool any = false;
            Walk(store, root.UUID, "", trash, CancellationToken.None, (n, _) => !(any |= n is InventoryItem { AssetType: AssetType.Object } i && i.CreatorID == maker && !InATrash(i) && i.Name.Trim().Equals(thing.Name.Trim(), StringComparison.OrdinalIgnoreCase)));
            return any;
        });
        var args = new JsonObject { ["ids"] = new JsonArray(thing.Id.ToString()) };
        if (kept) args["folder_id"] = trash.ToString();
        var r = await _ops.DoAsync("TesselBuild", "take", args);
        if (PersonOps.Error(r) is { } e) { _cmd.SelfFailed = true; Answer($"{Cap(thing.Name)} not taken: {Theirs(e)}"); return; }
        Answer(kept ? $"Put away {thing.Name}: yours is still in your inventory, and this copy is in the Trash." : $"Took {thing.Name} into your inventory.");
    }

    /// <summary>A thing just rezzed set with its lowest part on the surface at a spot, or this far over it, turned to face a
    /// way if one's given.</summary>
    async Task SetDownAsync(UUID id, SpotPoint at, double up, double? facing = null)
    {
        await Task.Delay(300);   // (its other parts come after its root)
        var bottom = await BottomAsync(id);
        var args = new JsonObject { ["id"] = id.ToString(), ["pos"] = Xyz(at.X, at.Y, at.Z + up + bottom) };
        if (facing is { } way && Turned(id, way) is { } rot) args["rot"] = rot;
        await _ops.DoAsync("TesselBuild", "modify", args);
    }

    /// <summary>A thing's rotation once it's turned about the vertical to face a way, its tilt kept (so its lowest part stays
    /// as low). Its front is taken as its own X, as Second Life's vehicles have it: something rezzes as it was when it was
    /// taken, always the same way (the blind tester's scooter always faced east). One whose driver faces
    /// another way is put right from its seat by //face (Commands.FaceSeat.cs), which goes by the seat.</summary>
    JsonArray? Turned(UUID id, double compass)
    {
        if (Host?.Session.Region is not { } w || w.PrimById(id) is not { } prim) return null;
        var q = w.RegionRotation(prim);
        var front = Vector3.UnitX * q;
        return Commands.TurnedBy(q, Bearings.Compass(0, 0, front.X, front.Y) - compass);
    }

    static string FacingWords(double? compass) => compass is { } c ? $", facing {Bearings.Point(c)}" : "";

    /// <summary>One of the person's things in the world moved where they say (the objects list's Move...).</summary>
    async Task MoveByWordsAsync(PersonOps.Thing t)
    {
        if (Host?.Session.Region is not { } w || w.PrimById(t.Id) is not { } prim) { Answer($"{t.Name} isn't here any more."); return; }
        var flags = Host.Session.State.PrimFlagsOf(prim);
        if ((flags & (PrimFlags.ObjectMove | PrimFlags.ObjectYouOwner)) == 0) { Answer($"{t.Name} isn't yours to move."); return; }
        var words = Dialogs.Ask(this, $"Move {t.Name} where?", "Where", "");
        if (words == null) { Reader?.Answer("Not moved.", keep: false); return; }
        var (rest, facing, unknown) = PlaceWords.TakeFacing(words, _ops.Me()?.Heading ?? 0);
        if (unknown != null) { Answer(unknown); return; }
        var rot = facing is { } way ? Turned(prim.ID, way) : null;
        if (rest.Length == 0 && rot != null)
        {
            var turned = await _ops.DoAsync("TesselBuild", "modify", new JsonObject { ["id"] = t.Id.ToString(), ["rot"] = rot });
            Answer(PersonOps.Error(turned) is { } te ? $"Not turned: {te}" : $"{t.Name} turned{FacingWords(facing)}.");
            return;
        }
        var (spot, error) = PlaceWords.Parse(rest);
        if (spot == null) { Answer(error!); return; }
        var now = w.RegionPosition(prim);
        double x, y, z;
        string said;
        if (spot.Relative || !spot.Horizontal)
        {
            // from where it is: by the person's directions (their left is still their left), up and down as said
            var heading = _ops.Me()?.Heading ?? 0;
            var (dx, dy) = spot.Offset(heading);
            (x, y, z) = (now.X + dx, now.Y + dy, now.Z + spot.Up);
            said = $"{t.Name} moved {PlaceWords.Say(spot with { Relative = false })}";
        }
        else
        {
            if (await SpotAsync(spot, prim) is not { } at) { Answer("Not in a region yet."); return; }
            var bottom = await BottomAsync(t.Id);
            (x, y, z) = (at.X, at.Y, at.Z + spot.Up + bottom);
            said = $"{t.Name} moved {PlaceWords.Say(spot)}{OnWhat(at)}";
        }
        var args = new JsonObject { ["id"] = t.Id.ToString(), ["pos"] = Xyz(x, y, z) };
        if (rot != null) args["rot"] = rot;
        var r = await _ops.DoAsync("TesselBuild", "modify", args);
        Answer(PersonOps.Error(r) is { } e ? $"Not moved: {e}" : $"{said}{FacingWords(facing)}.");
    }

    /// <summary>A point on the surface under the spot the words give (region frame), and what it's on.</summary>
    sealed record SpotPoint(double X, double Y, double Z, string? On);

    async Task<SpotPoint?> SpotAsync(PlaceWords.Spot spot, Primitive? moving)
    {
        if (_ops.Me() is not { } me) return null;
        var (dx, dy) = spot.Offset(me.Heading);
        double x = me.Pos.X + dx, y = me.Pos.Y + dy;
        float feet = _walk?.Me()?.Feet ?? me.Pos.Z - 0.9f;
        // the collision model: the first solid surface down from head height (a table, a floor), the thing being moved
        // left out
        if (_rays != null && Host?.Session.Region is { } w)
        {
            var passable = moving == null ? null : Host.Session.Objects.Linkset(w, Host.Session.Objects.RootOf(w, moving)).Select(p => p.LocalID).ToHashSet();
            var from = new System.Numerics.Vector3((float)x, (float)y, feet + 2.2f);
            var rays = new[] { (from, -System.Numerics.Vector3.UnitZ, 30f) };
            if (await _rays.CollideManyAsync(rays, passable) is { } batch && batch.Hits[0] is { } hit)
            {
                var name = hit.LocalId != 0 && w.Prims.TryGetValue(hit.LocalId, out var on) ? Host.Session.Objects.RootOf(w, on).Properties?.Name : null;
                return new SpotPoint(x, y, from.Z - hit.Distance, hit.LocalId == 0 ? null : name);
            }
        }
        // else the ground there, or the floor the person stands on when that's well above it
        double ground = feet;
        var r = await _ops.ReadAsync("TesselAgent", "ground", new JsonObject { ["points"] = new JsonArray(new JsonArray(x, y)) });
        if ((r["heights"] as JsonArray)?.FirstOrDefault() is JsonValue hv && hv.TryGetValue<double>(out var terrain) && feet - terrain < 1.5)
            ground = terrain;
        return new SpotPoint(x, y, ground, null);
    }

    static string OnWhat(SpotPoint at) => at.On is { Length: > 0 } on && on is not ("Object" or "Primitive") ? $", on {on}" : "";

    /// <summary>How far an object's lowest point is below its root's middle (its whole linkset, turned as it is), so it
    /// can rest on a surface.</summary>
    async Task<double> BottomAsync(UUID root)
    {
        await _ops.ReadAsync("TesselObjects", "get", new JsonObject { ["ids"] = new JsonArray(root.ToString()), ["children"] = true, ["timeout"] = 3 });
        if (Host?.Session.Region is not { } w || w.PrimById(root) is not { } prim) return 0.25;
        var rootZ = w.RegionPosition(prim).Z;
        double lowest = 0;
        foreach (var p in Host.Session.Objects.Linkset(w, prim))
        {
            var q = w.RegionRotation(p);
            var rot = new System.Numerics.Quaternion(q.X, q.Y, q.Z, q.W);
            // the box's half height as turned: each axis's half length times how much of it points up
            double half = 0;
            foreach (var (axis, len) in new[] { (System.Numerics.Vector3.UnitX, p.Scale.X), (System.Numerics.Vector3.UnitY, p.Scale.Y), (System.Numerics.Vector3.UnitZ, p.Scale.Z) })
                half += Math.Abs(System.Numerics.Vector3.Transform(axis, rot).Z) * len / 2;
            lowest = Math.Max(lowest, rootZ - (w.RegionPosition(p).Z - half));
        }
        return lowest;
    }
}
