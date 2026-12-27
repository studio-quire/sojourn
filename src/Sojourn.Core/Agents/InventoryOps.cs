using System.Text;
using System.Text.Json.Nodes;
using LibreMetaverse;
using LibreMetaverse.Assets;
using LibreMetaverse.StructuredData;
using Microsoft.Extensions.Logging;
using Sojourn.Core.Leap;

namespace Sojourn.Core.Agents;

/// <summary>
/// Inventory management the viewer does through its inventory window (sojourn's TesselInventory API): folders,
/// moving, renaming, permissions, trash, copying (the Library too), notecards and landmarks. Written by Claude Opus 5.5,
/// 2026-10-16. Protocol paths: LibreMetaverse picks AIS on Second Life and the UDP messages on OpenSim, except where
/// it doesn't wait for AIS's answer: moves, renames and gives are ours (InventoryOps.Service.cs, InventoryOps.Gives.cs).
/// </summary>
public sealed partial class InventoryOps
{
    readonly AgentSession _s;
    public InventoryOps(AgentSession s) => _s = s;
    GridClient C => _s.Client ?? throw new NotConnected("viewer not connected");

    // ---------- the Library ----------

    public UUID LibraryRoot => C.Inventory.Store?.LibraryFolder?.UUID ?? UUID.Zero;
    public UUID LibraryOwner => C.Network.LoginResponseData?.LibraryOwner ?? UUID.Zero;

    /// <summary>True when the node sits under the Library root (walks parents in the store).</summary>
    public bool InLibrary(UUID id)
    {
        var store = C.Inventory.Store;
        var lib = LibraryRoot;
        if (store is null || lib == UUID.Zero) return false;
        for (var i = 0; i < 64 && id != UUID.Zero; i++)
        {
            if (id == lib) return true;
            if (!store.TryGetValue(id, out var n)) return false;
            id = n.ParentUUID;
        }
        return false;
    }

    public JsonObject Library() => new()
    {
        ["root_id"] = LibraryRoot.ToString(),
        ["owner_id"] = LibraryOwner.ToString(),
    };

    // ---------- lookups ----------

    public async Task<InventoryItem> ItemAsync(JsonObject a, CancellationToken ct, string key = "item_id")
    {
        var id = a.Uuid(key) ?? a.Uuid("id") ?? throw new LeapError($"need {key}");
        var item = await _s.Inventory.ItemAsync(id, ct) ?? throw new LeapError($"no inventory item {id}");
        if (item.AssetType == AssetType.Link && _s.Inventory.Node(item.AssetUUID) is InventoryItem target) return target;
        return item;
    }

    InventoryBase NodeOf(UUID id) => _s.Inventory.Node(id) ?? throw new LeapError($"no inventory item or folder {id}");

    static readonly FolderType[] Protected =
    {
        FolderType.Root, FolderType.Trash, FolderType.LostAndFound, FolderType.CurrentOutfit, FolderType.MyOutfits,
        FolderType.Texture, FolderType.Sound, FolderType.CallingCard, FolderType.Landmark, FolderType.Clothing,
        FolderType.Object, FolderType.Notecard, FolderType.LSLText, FolderType.BodyPart, FolderType.Snapshot,
        FolderType.Animation, FolderType.Gesture, FolderType.Favorites, FolderType.Mesh, FolderType.Inbox,
        FolderType.Outbox, FolderType.Settings, FolderType.Material,
    };

    static bool IsSystem(InventoryFolder f) => Array.IndexOf(Protected, f.PreferredType) >= 0;

    // ---------- protected folders (Firestorm's FSProtectedFolders and LockAOFolders) ----------

    /// <summary>The folders the person protected (Firestorm's "Protect folder"): they can't be deleted, moved or renamed
    /// until unprotected. Kept per account.</summary>
    public HashSet<UUID> ProtectedFolders() => _s.InventoryStore.Ids("protected_folders");

    /// <summary>Why a node can't be moved, renamed or deleted (null: it can): a system folder, a protected folder, or a
    /// part of the AO's folder while it's locked.</summary>
    public string? Locked(InventoryBase n)
    {
        if (n is InventoryFolder f && IsSystem(f)) return $"{f.Name} is a system folder";
        if (n is InventoryFolder pf && ProtectedFolders().Contains(pf.UUID))
            return $"{pf.Name} is protected (SojournInventory unprotect lets it be changed)";
        if (_s.Ao.Protects(n.UUID))
            return $"{n.Name} is part of the AO's folder, locked as Firestorm locks it (the AO's own ops change it; the ao_lock_folders setting unlocks it)";
        return null;
    }

    /// <summary>Why a node can't be deleted (null: it can): as <see cref="Locked"/>, or for what a folder holds, which would
    /// go with it: a folder the person protected, or the AO's while it's locked.</summary>
    string? LockedFromDelete(InventoryBase n)
    {
        if (Locked(n) is { } why) return why;
        if (n is not InventoryFolder f) return null;
        foreach (var id in ProtectedFolders())
            if (IsUnder(id, f.UUID)) return $"{f.Name} holds {_s.Inventory.Node(id)?.Name ?? "a folder"}, which is protected (SojournInventory unprotect lets it be changed)";
        if (_s.Ao.Protects(_s.Ao.Folder) && IsUnder(_s.Ao.Folder, f.UUID))
            return $"{f.Name} holds the AO's folder, locked as Firestorm locks it (the ao_lock_folders setting unlocks it)";
        return null;
    }

    /// <summary>For the confirmation gate: why TesselInventory's delete, move or rename would refuse these (so the
    /// person isn't asked first), or null.</summary>
    public string? Refusal(string op, JsonObject a)
    {
        if (_s.Client is null) return null;
        var ids = op switch
        {
            "delete" or "move" => a.UuidList("ids").Concat(a.Uuid("id") is { } one ? new[] { one } : Array.Empty<UUID>()).ToList(),
            "update" when a.Has("name") => (a.Uuid("id") ?? a.Uuid("item_id") ?? a.Uuid("folder_id")) is { } u ? new List<UUID> { u } : new(),
            _ => new List<UUID>(),
        };
        bool gone = op == "delete" || op == "move" && a.Uuid("folder_id") == _s.Inventory.FolderFor(FolderType.Trash);
        foreach (var id in ids)
            if (_s.Inventory.Node(id) is { } n && (gone ? LockedFromDelete(n) : Locked(n)) is { } why)
                return $"{why}; nothing was " + (op == "delete" ? "deleted" : op == "move" ? "moved" : "renamed");
        if (op == "delete" && WornRefusal(Worn(ids)) is { } worn) return $"{worn}; nothing was deleted";
        return null;
    }

    /// <summary>The items worn now: attached in this region (by the region's word), or linked from the outfit.</summary>
    HashSet<UUID> WornIds()
    {
        var c = C;
        var worn = new HashSet<UUID>();
        if (_s.Region is { } w && w.Avatars.Values.FirstOrDefault(a => a.ID == c.Self.AgentID) is { } me)
            foreach (var p in w.Prims.Values)
                if (p.ParentID == me.LocalID && AgentInventory.AttachItemId(p) is var aid && aid != UUID.Zero) worn.Add(aid);
        var cof = c.Inventory.FindFolderForType(FolderType.CurrentOutfit);
        if (c.Inventory.Store is { } store && cof != UUID.Zero)
            foreach (var l in store.GetContents(cof).OfType<InventoryItem>()) worn.Add(l.AssetUUID);
        return worn;
    }

    /// <summary>What deleting these would take that's worn, by the official viewer's and Firestorm's rule: the worn
    /// items among them and in their folders (the Trash aside); links don't count (deleting one takes nothing off),
    /// except the Current Outfit's own, which are what's worn.</summary>
    public (List<InventoryItem> BodyParts, List<InventoryItem> Others, List<InventoryItem> OutfitLinks) Worn(IEnumerable<UUID> ids)
    {
        var c = C;
        var store = c.Inventory.Store;
        var cof = c.Inventory.FindFolderForType(FolderType.CurrentOutfit);
        var trash = c.Inventory.FindFolderForType(FolderType.Trash);
        var worn = WornIds();

        var (body, others, links) = (new List<InventoryItem>(), new List<InventoryItem>(), new List<InventoryItem>());
        var seen = new HashSet<UUID>();
        void Visit(InventoryBase n, int depth)
        {
            if (!seen.Add(n.UUID) || depth > 64) return;
            if (n is InventoryFolder f)
            {
                if (store is null || f.UUID == trash || f.UUID == cof) return;
                foreach (var k in store.GetContents(f.UUID)) Visit(k, depth + 1);
            }
            else if (n is InventoryItem it)
            {
                if (it.AssetType is AssetType.Link or AssetType.LinkFolder)
                {
                    if (it.ParentUUID == cof && worn.Contains(it.AssetUUID)) links.Add(it);
                }
                else if (worn.Contains(it.UUID)) (it.AssetType == AssetType.Bodypart ? body : others).Add(it);
            }
        }
        foreach (var id in ids)
            if (_s.Inventory.Node(id) is { } n) Visit(n, 0);
        return (body, others, links);
    }

    /// <summary>Why worn things stop a delete (null: they don't): worn body parts are always replaced, never deleted
    /// (an avatar always wears a shape, skin, hair and eyes), and the Current Outfit's links come off by taking them
    /// off. Other worn items are taken off first.</summary>
    static string? WornRefusal((List<InventoryItem> BodyParts, List<InventoryItem> Others, List<InventoryItem> OutfitLinks) w)
    {
        if (w.BodyParts.Count > 0)
            return w.BodyParts.Count == 1
                ? $"{w.BodyParts[0].Name} is a body part you're wearing (you always wear a shape, skin, hair and eyes): wear other {Appearance.Slots.TypeName((WearableType)(w.BodyParts[0].Flags & 0xFF))} first"
                : $"{string.Join(", ", w.BodyParts.Select(b => b.Name))} are body parts you're wearing (you always wear a shape, skin, hair and eyes): wear others first";
        if (w.OutfitLinks.Count > 0)
            return $"{w.OutfitLinks[0].Name} is in your Current Outfit, worn: take it off instead";
        return null;
    }

    /// <summary>For a delete's confirmation: the worn items it takes off first, or null.</summary>
    public string? WornNote(JsonObject a)
    {
        if (_s.Client is null) return null;
        var ids = a.UuidList("ids");
        if (a.Uuid("id") is { } one) ids.Add(one);
        var others = Worn(ids).Others;
        if (others.Count == 0) return null;
        var names = others.Count <= 3 ? string.Join(", ", others.Select(o => o.Name)) : $"{others.Count} items";
        return $"Worn: {names}. Taken off first.";
    }

    public JsonObject Protect(JsonObject a, bool on)
    {
        var id = a.Uuid("folder_id") ?? a.Uuid("id") ?? throw new LeapError("need folder_id");
        if (NodeOf(id) is not InventoryFolder f) throw new LeapError($"{id} isn't a folder");
        RequireMine(id, on ? "protect" : "unprotect");
        if (on && IsSystem(f)) throw new LeapError($"{f.Name} is a system folder: always protected");
        var set = ProtectedFolders();
        if (on) set.Add(id); else set.Remove(id);
        _s.InventoryStore.SetIds("protected_folders", set);
        return ProtectedJson();
    }

    public JsonObject ProtectedJson()
    {
        var arr = new JsonArray();
        foreach (var id in ProtectedFolders())
            arr.Add(new JsonObject { ["id"] = id.ToString(), ["name"] = (_s.Inventory.Node(id) as InventoryFolder)?.Name ?? "(not loaded or gone)" });
        return new JsonObject { ["protected"] = arr };
    }

    public static FolderType FolderForAsset(AssetType t) => t switch
    {
        AssetType.Texture => FolderType.Texture,
        AssetType.Sound => FolderType.Sound,
        AssetType.CallingCard => FolderType.CallingCard,
        AssetType.Landmark => FolderType.Landmark,
        AssetType.Clothing => FolderType.Clothing,
        AssetType.Object => FolderType.Object,
        AssetType.Notecard => FolderType.Notecard,
        AssetType.LSLText or AssetType.LSLBytecode => FolderType.LSLText,
        AssetType.Bodypart => FolderType.BodyPart,
        AssetType.Animation => FolderType.Animation,
        AssetType.Gesture => FolderType.Gesture,
        AssetType.Mesh => FolderType.Mesh,
        AssetType.Settings => FolderType.Settings,
        AssetType.Material => FolderType.Material,
        _ => FolderType.Root,
    };

    void RequireMine(UUID id, string what)
    {
        if (InLibrary(id)) throw new LeapError($"{what}: that's in the Library, which is read-only; copy it first (TesselInventory copy)");
    }

    // ---------- folders and items ----------

    public JsonObject CreateFolder(JsonObject a)
    {
        var c = C;
        var name = a.Str("name");
        if (string.IsNullOrWhiteSpace(name)) throw new LeapError("need name");
        var parent = a.Uuid("parent_id") ?? _s.Inventory.FolderFor(FolderType.Root);
        if (NodeOf(parent) is not InventoryFolder) throw new LeapError("parent_id isn't a folder");
        RequireMine(parent, "createFolder");
        var id = c.Inventory.CreateFolder(parent, name.Trim());
        return new JsonObject { ["folder_id"] = id.ToString(), ["name"] = name.Trim(), ["parent_id"] = parent.ToString() };
    }

    public async Task<JsonObject> MoveAsync(JsonObject a, CancellationToken ct)
    {
        var dest = a.Uuid("folder_id") ?? throw new LeapError("need folder_id (where to)");
        if (NodeOf(dest) is not InventoryFolder) throw new LeapError("folder_id isn't a folder");
        RequireMine(dest, "move");
        var ids = a.UuidList("ids");
        if (a.Uuid("id") is { } one && !ids.Contains(one)) ids.Add(one);
        if (ids.Count == 0) throw new LeapError("need id or ids");
        // every refusal before anything moves, then all sent at once and waited for together (MoveAllAsync)
        var nodes = new List<InventoryBase>();
        bool binning = dest == _s.Inventory.FolderFor(FolderType.Trash);
        foreach (var id in ids)
        {
            RequireMine(id, "move");
            switch (NodeOf(id))
            {
                case InventoryFolder f:
                    if ((binning ? LockedFromDelete(f) : Locked(f)) is { } why) throw new LeapError($"{why}; it stays where it is, and nothing was moved");
                    if (id == dest || IsUnder(dest, id)) throw new LeapError($"can't move {f.Name} into itself; nothing was moved");
                    nodes.Add(f);
                    break;
                case InventoryItem it:
                    if (Locked(it) is { } whyItem) throw new LeapError($"{whyItem}; it stays where it is, and nothing was moved");
                    nodes.Add(it);
                    break;
                default:
                    throw new LeapError($"no item or folder {id} in my inventory; nothing was moved");
            }
        }
        await MoveAllAsync(nodes, dest, "moved", ct);
        return new JsonObject { ["moved"] = new JsonArray(ids.Select(i => (JsonNode)i.ToString()).ToArray()), ["folder_id"] = dest.ToString() };
    }

    static string Before(int done, string verb) => done > 0 ? $" (the {done} before it were {verb})" : "";

    bool IsUnder(UUID node, UUID ancestor)
    {
        var store = C.Inventory.Store;
        for (var i = 0; i < 64 && node != UUID.Zero && store is not null; i++)
        {
            if (!store.TryGetValue(node, out var n)) return false;
            if (n.ParentUUID == ancestor) return true;
            node = n.ParentUUID;
        }
        return false;
    }

    /// <summary>Rename / redescribe an item or folder; set an item's next-owner (and everyone/group) permissions.</summary>
    public async Task<JsonObject> UpdateAsync(JsonObject a, CancellationToken ct)
    {
        var c = C;
        var id = a.Uuid("id") ?? a.Uuid("item_id") ?? a.Uuid("folder_id") ?? throw new LeapError("need id");
        RequireMine(id, "update");
        if (NodeOf(id) is InventoryFolder f)
        {
            if (a.Has("name") && Locked(f) is { } why) throw new LeapError($"{why}; it keeps its name");
            var name = a.Str("name") ?? throw new LeapError("a folder only has a name to change");
            await RenameFolderAsync(f, name, ct);
            return new JsonObject { ["folder_id"] = id.ToString(), ["name"] = name };
        }
        var item = await _s.Inventory.ItemAsync(id, ct) ?? throw new LeapError($"no inventory item {id}");
        if (a.Has("name") && _s.Ao.Protects(item.UUID) && Locked(item) is { } whyItem) throw new LeapError($"{whyItem}; it keeps its name");
        var (wasName, wasDesc, wasPerms) = (item.Name, item.Description, item.Permissions);
        // the official viewer's Item Properties (LLSidepanelItemInfo, LLPermissions): its name and description with modify
        // rights; the next owner's with transfer rights, up to the item's base rights, and a next owner who can't copy
        // can always transfer; anyone can copy with copy and transfer; landmarks and calling cards keep theirs
        var p = item.Permissions;
        var owner = p.OwnerMask;
        bool restrictable = item.InventoryType is not (InventoryType.Landmark or InventoryType.CallingCard);
        if ((a.Has("name") || a.Has("desc")) && (owner & PermissionMask.Modify) == 0)
            throw new LeapError($"{item.Name} is no-modify, so its name and description stay as they are");
        if (a.Str("name") is { } n) item.Name = n;
        if (a.Str("desc") is { } d) item.Description = d;
        PermissionMask Clip(PermissionMask m) => m & owner;  // can't give more than I have
        if (a.Str("next_perms") is { } np)
        {
            if (!restrictable) throw new LeapError("a landmark or calling card always goes with every right");
            if ((owner & PermissionMask.Transfer) == 0) throw new LeapError($"{item.Name} is no-transfer, so there's no next owner to set rights for");
            var next = (ObjectViews.PermMask(np) & p.BaseMask) | PermissionMask.Move;
            if ((next & PermissionMask.Copy) == 0) next |= PermissionMask.Transfer;
            p.NextOwnerMask = next;
        }
        if (a.Bool("everyone_copy") is { } ec)
        {
            if (ec && (owner & (PermissionMask.Copy | PermissionMask.Transfer)) != (PermissionMask.Copy | PermissionMask.Transfer))
                throw new LeapError("anyone can copy only what you can copy and transfer yourself");
            p.EveryoneMask = ec ? p.EveryoneMask | PermissionMask.Copy : p.EveryoneMask & ~PermissionMask.Copy;
        }
        if (a.Str("group_perms") is { } gp) p.GroupMask = Clip(ObjectViews.PermMask(gp));
        item.Permissions = p;
        await UpdateItemOnGridAsync(item, () => (item.Name, item.Description, item.Permissions) = (wasName, wasDesc, wasPerms), ct);
        await Task.Delay(300, ct);
        return new JsonObject
        {
            ["item_id"] = item.UUID.ToString(), ["name"] = item.Name, ["desc"] = item.Description,
            ["perms"] = PermsJson(item.Permissions),
        };
    }

    public static JsonObject PermsJson(Permissions p) => new()
    {
        ["base"] = ObjectViews.PermLetters(p.BaseMask), ["owner"] = ObjectViews.PermLetters(p.OwnerMask),
        ["group"] = ObjectViews.PermLetters(p.GroupMask), ["everyone"] = ObjectViews.PermLetters(p.EveryoneMask),
        ["next"] = ObjectViews.PermLetters(p.NextOwnerMask),
    };

    /// <summary>Delete = to Trash (as the viewer does); purge = gone for good.</summary>
    public async Task<JsonObject> DeleteAsync(JsonObject a, CancellationToken ct)
    {
        var c = C;
        var ids = a.UuidList("ids");
        if (a.Uuid("id") is { } one && !ids.Contains(one)) ids.Add(one);
        if (ids.Count == 0) throw new LeapError("need id or ids");
        var purge = a.Bool("purge", false);
        var trash = purge ? UUID.Zero : _s.Inventory.TrashToUse();
        // every refusal before anything changes (taking off included)
        foreach (var id in ids)
        {
            RequireMine(id, "delete");
            if (LockedFromDelete(NodeOf(id)) is { } why) throw new LeapError($"{why}; it can't be deleted");
        }
        // worn things as the official viewer has them: body parts refused, other worn items taken off first
        var worn = Worn(ids);
        if (WornRefusal(worn) is { } wornWhy) throw new LeapError($"{wornWhy}; nothing was deleted");
        if (worn.Others.Count > 0) await _s.Wardrobe.TakeOffAsync(c, worn.Others.Select(i => i.UUID), ct);
        var done = new JsonArray();
        if (!purge)
        {
            // into the Trash all at once (what's locked was refused above), waited for together (MoveAllAsync)
            await MoveAllAsync(ids.Select(NodeOf).ToList(), trash, "deleted", ct);
            foreach (var id in ids) done.Add(id.ToString());
            return new JsonObject { ["trashed"] = done };
        }
        foreach (var id in ids)
        {
            switch (NodeOf(id))
            {
                case InventoryFolder f:
                    if (Locked(f) is { } why) throw new LeapError($"{why}; it can't be deleted" + Before(done.Count, "deleted"));
                    await Purged(f, c.Inventory.RemoveFolderAsync(id, ct), done.Count);
                    break;
                case InventoryItem it:
                    if (Locked(it) is { } whyItem) throw new LeapError($"{whyItem}; it can't be deleted" + Before(done.Count, "deleted"));
                    await Purged(it, c.Inventory.RemoveItemAsync(id, ct), done.Count);
                    break;
                default:
                    throw new LeapError($"no item or folder {id} in my inventory" + (done.Count > 0 ? $" (the {done.Count} before it were deleted)" : ""));
            }
            done.Add(id.ToString());
        }
        return new JsonObject { ["purged"] = done };
    }

    /// <summary>A purge awaited: LibreMetaverse's RemoveItemAsync and RemoveFolderAsync only log the service's refusal,
    /// leaving the node in the store, so a node still there afterwards is one that wasn't deleted.</summary>
    async Task Purged(InventoryBase n, Task removing, int before)
    {
        await removing;
        if (C.Inventory.Store?.Contains(n.UUID) == true)
            throw new LeapError($"Second Life's inventory service didn't delete {n.Name}; it's still in the Trash" + Before(before, "deleted"));
    }

    /// <summary>The Trash emptied, and any other folder of the Trash's type at the top taken away with what's in it: Second Life
    /// lets an account come to have many (another tester's has 369, made by no code of ours; a viewer only ever uses one), and its
    /// inventory service deletes them as any folder (tried on our own account). They go on after the answer, which
    /// says how many (extra), and ExtraTrashGone says how it ended.</summary>
    public async Task<JsonObject> EmptyTrashAsync(CancellationToken ct)
    {
        var extra = ExtraTrash();
        if (_s.Inventory.FolderFor(FolderType.Trash) == UUID.Zero) return new JsonObject { ["extra"] = 0 };   // (none, so nothing in it)
        var r = await EmptySystemFolderAsync(FolderType.Trash, "Trash", "the Trash", ct);
        r["extra"] = extra.Count;
        if (extra.Count > 0 && Interlocked.Exchange(ref _extraGoing, 1) == 0) _ = Task.Run(() => RemoveExtraTrashAsync(extra), CancellationToken.None);
        return r;
    }

    int _extraGoing;
    /// <summary>The other Trash folders have been taken away: how many went, and how many wouldn't.</summary>
    public event Action<int, int>? ExtraTrashGone;

    /// <summary>The folders of the Trash's type at the top that aren't the one in use. One holding something of the system's or
    /// protected isn't among them.</summary>
    public List<InventoryFolder> ExtraTrash()
    {
        var used = _s.Inventory.FolderFor(FolderType.Trash);
        var guarded = ProtectedFolders().ToList();
        if (_s.Ao.Folder != UUID.Zero) guarded.Add(_s.Ao.Folder);
        if (_s.Inventory.FolderFor(FolderType.CurrentOutfit) is var worn && worn != UUID.Zero) guarded.Add(worn);
        return _s.Inventory.OfType(FolderType.Trash).Where(f => f.UUID != used && f.UUID != UUID.Zero && !guarded.Any(g => g == f.UUID || IsUnder(g, f.UUID))).ToList();
    }

    async Task RemoveExtraTrashAsync(List<InventoryFolder> extra)
    {
        int gone = 0;
        long start = Environment.TickCount64;
        try
        {
            var c = C;
            await Parallel.ForEachAsync(extra, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (f, ct) =>
            {
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                    await c.Inventory.RemoveFolderAsync(f.UUID, cts.Token);
                    if (c.Inventory.Store?.Contains(f.UUID) == false) Interlocked.Increment(ref gone);
                }
                catch (Exception e) { _s.Log.LogInformation("inventory: an extra Trash folder {Id} not removed: {Why}", f.UUID, e.Message); }
            });
        }
        catch (Exception e) { _s.Log.LogWarning(e, "extra Trash folders"); }
        finally { Interlocked.Exchange(ref _extraGoing, 0); }
        _s.Log.LogInformation("inventory: {Gone} of {All} extra Trash folders removed in {Ms} ms", gone, extra.Count, Environment.TickCount64 - start);
        ExtraTrashGone?.Invoke(gone, extra.Count - gone);
    }

    /// <summary>Lost and Found emptied for good, as the viewer's Empty Lost and Found (what's returned from the world lands
    /// there).</summary>
    public Task<JsonObject> EmptyLostAndFoundAsync(CancellationToken ct) => EmptySystemFolderAsync(FolderType.LostAndFound, "Lost and Found", "Lost and Found", ct);

    async Task<JsonObject> EmptySystemFolderAsync(FolderType type, string name, string what, CancellationToken ct)
    {
        // not LibreMetaverse's EmptyTrash or EmptyLostAndFound: without the inventory service they name every item in one
        // packet, which throws on a folder of any size, and with the service a failure is only logged. This asks for the
        // folder's descendants to go and looks at what's left, so one that didn't empty isn't said to have. Having
        // succeeded, LibreMetaverse drops the folder itself from the store too, after which looking for it by type finds
        // the root (and, for the Trash, everything is taken to be in it), so it's put back
        var c = C;
        var id = _s.Inventory.FolderFor(type);
        var store = c.Inventory.Store ?? throw new LeapError("the inventory isn't loaded yet");
        if (!store.TryGetValue<InventoryFolder>(id, out var folder) || folder.PreferredType != type) throw new LeapError($"the {name} folder isn't known yet");
        await c.Inventory.RemoveDescendantsAsync(id, ct);
        if (store.Contains(id))
        {
            if (store.GetContents(id).Count > 0) throw new LeapError($"the grid didn't empty {what}");
        }
        else store.UpdateNodeFor(folder);
        return new JsonObject();
    }

    /// <summary>Copy an item or a whole folder (mine or the Library's) into my inventory.</summary>
    public async Task<JsonObject> CopyAsync(JsonObject a, CancellationToken ct)
    {
        var c = C;
        var id = a.Uuid("id") ?? a.Uuid("item_id") ?? a.Uuid("folder_id") ?? throw new LeapError("need id");
        await _s.Inventory.EnsureParentLoadedAsync(id, ct);
        var node = NodeOf(id);
        var dest = a.Uuid("dest_id");
        if (dest is { } d) { if (NodeOf(d) is not InventoryFolder) throw new LeapError("dest_id isn't a folder"); RequireMine(d, "copy"); }
        if (node is InventoryFolder f)
        {
            var into = dest ?? _s.Inventory.FolderFor(FolderType.Root);
            var (folderId, count) = await CopyFolderAsync(f, into, a.Str("name") ?? f.Name, 0, UUID.Zero, ct);
            return new JsonObject { ["folder_id"] = folderId.ToString(), ["items"] = count };
        }
        var item = (InventoryItem)node;
        if ((item.Permissions.OwnerMask & PermissionMask.Copy) == 0 && !InLibrary(id))
            throw new LeapError($"{item.Name} is no-copy; move it instead");
        var folder = dest ?? _s.Inventory.FolderFor(FolderForAsset(item.AssetType));
        var copy = await CopyItemAsync(item, folder, a.Str("name") ?? item.Name, ct);
        var j = _s.Inventory.ItemJson(copy);
        j["item_id"] = copy.UUID.ToString();
        return j;
    }

    async Task<InventoryItem> CopyItemAsync(InventoryItem item, UUID folder, string name, CancellationToken ct)
    {
        var c = C;
        var owner = InLibrary(item.UUID) ? LibraryOwner : c.Self.AgentID;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        var made = await c.Inventory.CopyItemAsync(item.UUID, folder, name, owner, cts.Token);
        return made as InventoryItem ?? throw new LeapError($"the copy of {item.Name} didn't arrive");
    }

    /// <param name="top">The copy being made, left out where it's met on the way: a folder copied into itself, or into one
    /// inside it, would copy its own copy again, folder in folder (the viewer's copy_inventory_category skips its root
    /// copy the same way).</param>
    async Task<(UUID, int)> CopyFolderAsync(InventoryFolder src, UUID into, string name, int depth, UUID top, CancellationToken ct)
    {
        if (depth > 16) throw new LeapError("folders nested too deep");
        var c = C;
        await _s.Inventory.EnsureLoadedAsync(src.UUID, ct);
        var made = c.Inventory.CreateFolder(into, name);
        if (depth == 0) top = made;
        var count = 0;
        foreach (var n in c.Inventory.Store!.GetContents(src.UUID).ToList())
        {
            if (n.UUID == top) continue;
            if (n is InventoryFolder sub) count += (await CopyFolderAsync(sub, made, sub.Name, depth + 1, top, ct)).Item2;
            else if (n is InventoryItem it && (InLibrary(it.UUID) || (it.Permissions.OwnerMask & PermissionMask.Copy) != 0))
            {
                if (it.AssetType is AssetType.Link or AssetType.LinkFolder) continue;
                await CopyItemAsync(it, made, it.Name, ct);
                count++;
            }
        }
        return (made, count);
    }

    // ---------- notecards ----------

    public async Task<JsonObject> CreateNotecardAsync(JsonObject a, CancellationToken ct)
    {
        var c = C;
        var name = a.Str("name") ?? "New Note";
        var folder = a.Uuid("folder_id") ?? _s.Inventory.FolderFor(FolderType.Notecard);
        RequireMine(folder, "createNotecard");
        // without next_perms, the person's Default Permissions for notecards (SojournBuild setDefaultPerms)
        var next = a.Str("next_perms") is { } np ? PermissionMask.Move | ObjectViews.PermMask(np) : _s.Ownership.DefaultsFor("notecards").NextMask;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        var item = await c.Inventory.CreateItemAsync(folder, name, a.Str("desc") ?? "", AssetType.Notecard, UUID.Zero,
            InventoryType.Notecard, next, cts.Token) ?? throw new LeapError("the notecard item wasn't created");
        var text = a.Str("text") ?? "";
        UUID asset;
        try { asset = await SaveNotecardAsync(item, NotecardFile.Asset(text), cts.Token); }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // the item was made before its text could be saved: an empty notecard left behind is only in the way (a route
            // saved again after a failure came out as "NAME 2" beside an empty "NAME")
            try { await c.Inventory.RemoveItemAsync(item.UUID, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)); }
            catch (Exception) { /* left, as before */ }
            throw;
        }
        var j = _s.Inventory.ItemJson(item);
        j["asset_id"] = asset.ToString();
        j["item_id"] = item.UUID.ToString();
        return j;
    }

    /// <summary>A notecard's asset saved to the item, as the viewer saves one: UpdateNotecardAgentInventory asked where to
    /// upload, then the asset sent there; its new asset. LibreMetaverse's RequestUploadNotecardAssetAsync does the same
    /// but hands back only the message of whatever it caught, and the blind tester's long route, refused when she saved
    /// it on Second Life, said only "An error occurred while sending the request.": here a failure is logged
    /// with its step, the bytes sent, the HTTP status and the exceptions inside, and said as what happened. A connection
    /// that broke off is tried once more, 2 s on.</summary>
    async Task<UUID> SaveNotecardAsync(InventoryItem item, byte[] content, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                var asset = await UploadNotecardAsync(item, content, ct);
                if (asset != UUID.Zero) item.AssetUUID = asset;
                return asset;
            }
            catch (UploadFailed f) when (f.BrokeOff && attempt == 1)
            {
                _s.Log.LogInformation("notecard: saving {Name} again in 2 s", item.Name);
                await Task.Delay(2000, ct);
            }
            catch (UploadFailed f) { throw new LeapError($"saving the notecard failed: {f.Message}"); }
        }
    }

    sealed class UploadFailed(string said, bool brokeOff) : Exception(said)
    {
        public bool BrokeOff { get; } = brokeOff;
    }

    async Task<UUID> UploadNotecardAsync(InventoryItem item, byte[] content, CancellationToken ct)
    {
        var c = C;
        var cap = c.Network.CurrentSim?.Caps?.CapabilityURI("UpdateNotecardAgentInventory");
        if (cap == null)
        {
            _s.Log.LogWarning("notecard: {Name} not saved: the region has no UpdateNotecardAgentInventory", item.Name);
            throw new UploadFailed("this region doesn't take notecards just now", false);
        }
        var where = await PostAsync("asking where to upload", cap, "application/llsd+xml",
            OSDParser.SerializeLLSDXmlBytes(new OSDMap { ["item_id"] = OSD.FromUUID(item.UUID) }));        if (where["state"].AsString() != "upload" || where["uploader"].AsUri() is not { } uploader)
            throw Refused("asking where to upload", where);
        var done = await PostAsync("uploading", uploader, "application/octet-stream", content);
        if (done["state"].AsString() != "complete" || !done.ContainsKey("new_asset")) throw Refused("uploading", done);
        c.Inventory.RequestFetchInventory(item.UUID, c.Self.AgentID);
        return done["new_asset"].AsUUID();

        UploadFailed Refused(string step, OSDMap m)
        {
            var message = m["message"].AsString() is { Length: > 0 } said ? said : m["error"] is OSDMap e && e["message"].AsString() is { Length: > 0 } em ? em : "";
            _s.Log.LogWarning("notecard: {Name} not saved {Step} ({Bytes} bytes): the region answered {Answer}", item.Name, step, content.Length,
                Clip(OSDParser.SerializeJsonString(m)));
            return new UploadFailed(message.Length > 0 ? $"the grid said: {message}" : "the grid didn't take it", false);
        }

        async Task<OSDMap> PostAsync(string step, Uri uri, string type, byte[] body)
        {
            HttpResponseMessage resp;
            byte[] data;
            try { (resp, data) = await c.HttpCapsClient.PostAsync(uri, type, body, ct); }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // (the exceptions inside are what say why: "An error occurred while sending the request." is only the outside)
                var chain = new List<string>();
                for (var x = e; x != null; x = x.InnerException) chain.Add($"{x.GetType().Name}: {x.Message}");
                _s.Log.LogWarning("notecard: {Name} not saved {Step} ({Bytes} bytes to {Host}): {Chain}", item.Name, step, body.Length, uri.Host,
                    string.Join(" < ", chain));
                throw e is OperationCanceledException ? new UploadFailed("the grid didn't answer in time", false)
                    : new UploadFailed("the grid broke off the connection", true);
            }
            if (!resp.IsSuccessStatusCode)
            {
                _s.Log.LogWarning("notecard: {Name} not saved {Step} ({Bytes} bytes to {Host}): HTTP {Status} {Reason}: {Body}", item.Name, step,
                    body.Length, uri.Host, (int)resp.StatusCode, resp.ReasonPhrase, Clip(Encoding.UTF8.GetString(data ?? [])));
                throw new UploadFailed($"the grid refused it (HTTP {(int)resp.StatusCode})", false);
            }
            try { if (OSDParser.Deserialize(data) is OSDMap m) return m; }
            catch (Exception) { }
            _s.Log.LogWarning("notecard: {Name} not saved {Step} ({Bytes} bytes to {Host}): an answer that isn't LLSD: {Body}", item.Name, step,
                body.Length, uri.Host, Clip(Encoding.UTF8.GetString(data ?? [])));
            throw new UploadFailed("the grid's answer made no sense", false);
        }

        static string Clip(string s) => s.Length <= 300 ? s : s[..300] + "...";
    }

    public async Task<JsonObject> WriteNotecardAsync(JsonObject a, CancellationToken ct)
    {
        var item = await ItemAsync(a, ct);
        RequireMine(item.UUID, "writeNotecard");
        if (item.AssetType != AssetType.Notecard) throw new LeapError($"{item.Name} isn't a notecard");
        if ((item.Permissions.OwnerMask & PermissionMask.Modify) == 0) throw new LeapError($"{item.Name} is no-modify");
        var text = a.Str("text") ?? throw new LeapError("need text");
        // read first, so what's embedded stays; if the card can't be read nothing is saved, rather than risk losing it
        NotecardFile was;
        try { was = item.AssetUUID == UUID.Zero ? NotecardFile.Empty : await ReadFileAsync(item, ct); }
        catch (Exception e) when (e is LeapError or OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new LeapError($"couldn't read {item.Name} just now, and saving over it unread could lose what's embedded in it");
        }
        if (a.Bool("append", false)) text = was.RawText + text;
        var remove = a.UuidList("remove");
        var add = await EmbeddingAsync(a, item.UUID, ct);
        byte[] bytes;
        List<string> moved, removed;
        try { bytes = was.Saved(text, remove, add, out moved, out removed); }
        catch (InvalidOperationException e) { throw new LeapError(e.Message); }
        var asset = await SaveNotecardAsync(item, bytes, ct);
        var o = new JsonObject { ["item_id"] = item.UUID.ToString(), ["asset_id"] = asset.ToString(), ["length"] = text.Length };
        int kept = was.Items.Count - removed.Count;
        if (kept > 0) o["embedded_kept"] = kept;
        if (moved.Count > 0) o["moved_to_end"] = new JsonArray(moved.Select(m => (JsonNode)m).ToArray());
        if (removed.Count > 0) o["removed"] = new JsonArray(removed.Select(m => (JsonNode)m).ToArray());
        if (add.Count > 0) o["added"] = new JsonArray(add.Select(m => (JsonNode)m.Item.Name).ToArray());
        return o;
    }

    /// <summary>A save's `add`: [{item_id, marker}], items of my inventory to put in the card, each where the marker's words
    /// are in the text. Refused as the viewer refuses a drop: only what the next owner may copy, modify and pass on.</summary>
    internal async Task<List<(InventoryItem Item, string Marker)>> EmbeddingAsync(JsonObject a, UUID card, CancellationToken ct)
    {
        var add = new List<(InventoryItem, string)>();
        foreach (var e in (a["add"] as JsonArray ?? new()).OfType<JsonObject>())
        {
            var id = e.Uuid("item_id") ?? throw new LeapError("add: each needs item_id (from my inventory)");
            var it = await _s.Inventory.ItemAsync(id, ct) ?? throw new LeapError($"add: no inventory item {id}");
            if (it.AssetType == AssetType.Link && await _s.Inventory.ItemAsync(it.AssetUUID, ct) is { } target) it = target;
            if (it.AssetType is AssetType.Link or AssetType.LinkFolder) throw new LeapError($"{it.Name} is a link to something missing");
            if (it.UUID == card) throw new LeapError("a notecard can't hold itself");
            if (!NotecardFile.CanEmbed(it)) throw new LeapError($"{it.Name} can't go in a notecard: only things the next owner may copy, modify and transfer can, as in the viewer");
            if (it.AssetUUID == UUID.Zero) throw new LeapError($"{it.Name} can't go in a notecard yet: the grid hasn't said what it holds (a notecard never saved, say)");
            add.Add((it, e.Str("marker") ?? ""));
        }
        return add;
    }

    /// <summary>What a card holds, as readNotecard and object.content.get list it.</summary>
    public static JsonArray EmbeddedJson(NotecardFile file)
    {
        var arr = new JsonArray();
        for (int i = 0; i < file.Items.Count; i++)
        {
            var e = file.Items[i];
            arr.Add(new JsonObject { ["item_id"] = e.UUID.ToString(), ["name"] = e.Name, ["type"] = AgentInventory.AssetName(e.AssetType), ["kind"] = AgentInventory.AssetTypeLabel(e.AssetType), ["marker"] = file.Marker(i) });
        }
        return arr;
    }

    public async Task<JsonObject> ReadNotecardAsync(JsonObject a, CancellationToken ct)
    {
        var item = await ItemAsync(a, ct);
        if (item.AssetType != AssetType.Notecard) throw new LeapError($"{item.Name} isn't a notecard");
        var file = await ReadFileAsync(item, ct);
        var o = new JsonObject { ["item_id"] = item.UUID.ToString(), ["name"] = item.Name, ["text"] = file.Readable };
        if (file.Items.Count > 0) o["embedded"] = EmbeddedJson(file);
        return o;
    }

    /// <summary>Copies an item embedded in a notecard (a landmark in a welcome card, say) into my inventory; with
    /// object_id, a card in that object's contents (item_id its item there), as the viewer copies from a card opened from
    /// an object.</summary>
    public async Task<JsonObject> CopyFromNotecardAsync(JsonObject a, CancellationToken ct)
    {
        var c = C;
        var objectId = a.Uuid("object_id") ?? UUID.Zero;
        InventoryItem card;
        List<InventoryItem> embedded;
        if (objectId != UUID.Zero)
        {
            NotecardFile file;
            try { (card, file) = await _s.Scripts.TaskNotecardAsync(objectId, a.Uuid("item_id") ?? throw new LeapError("need item_id (the card in the object)"), ct); }
            catch (Sojourn.Core.Scripts.ScriptEditor.RpcFail e) { throw new LeapError(e.Message); }
            embedded = file.Items;
        }
        else
        {
            card = await ItemAsync(a, ct);
            if (card.AssetType != AssetType.Notecard) throw new LeapError($"{card.Name} isn't a notecard");
            embedded = (await ReadFileAsync(card, ct)).Items;
        }
        var want = a.Uuid("embedded_id");
        var name = a.Str("name");
        var item = embedded.FirstOrDefault(e => e.UUID == want || (want is null && name is not null && string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)))
                   ?? throw new LeapError(embedded.Count == 0 ? $"{card.Name} has nothing embedded" : "no such embedded item (readNotecard lists them)");
        var folder = a.Uuid("folder_id") ?? _s.Inventory.FolderFor(FolderForAsset(item.AssetType));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        // the capability as the viewer posts it: LibreMetaverse 3.2.0's call posts an empty body (its map, turned into a
        // string), which fails, then falls back on a UDP packet regions may not handle
        await _s.Inventory.EnsureLoadedAsync(folder, cts.Token);
        InventoryItem? New(IEnumerable<UUID> had) => c.Inventory.Store!.GetContents(folder).OfType<InventoryItem>()
            .FirstOrDefault(i => i.AssetType == item.AssetType && i.Name == item.Name && !had.Contains(i.UUID));
        var had = c.Inventory.Store!.GetContents(folder).Select(n => n.UUID).ToHashSet();
        InventoryItem? made = null;
        try
        {
            if (c.Network.CurrentSim?.Caps?.CapabilityURI("CopyInventoryFromNotecard") is { } cap)
            {
                var (resp, _) = await c.HttpCapsClient.PostAsync(cap, OSDFormat.Xml, new OSDMap
                {
                    ["notecard-id"] = OSD.FromUUID(card.UUID), ["object-id"] = OSD.FromUUID(objectId), ["item-id"] = OSD.FromUUID(item.UUID),
                    ["folder-id"] = OSD.FromUUID(folder), ["callback-id"] = OSD.FromInteger(0),
                }, cts.Token);
                if (!resp.IsSuccessStatusCode) throw new LeapError($"{item.Name} didn't copy: the grid refused it (it needs copy and transfer rights)");
            }
            else _ = c.Inventory.RequestCopyItemFromNotecardAsync(objectId, card.UUID, folder, item.UUID, cts.Token);
            // it lands by BulkUpdateInventory, by UDP or the event queue, and only the store hears of both
            while ((made = New(had)) == null) await Task.Delay(200, cts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new LeapError($"{item.Name} didn't arrive (it needs copy and transfer rights)"); }
        var j = _s.Inventory.ItemJson(made);
        j["item_id"] = made.UUID.ToString();
        return j;
    }

    /// <summary>A notecard's text by its item (or a link to it): for the AO's ZHAO-II notecards.</summary>
    public async Task<(string Text, List<InventoryItem> Embedded)> NotecardTextAsync(UUID id, CancellationToken ct)
    {
        var item = await _s.Inventory.ItemAsync(id, ct) ?? throw new LeapError($"no inventory item {id}");
        if (item.AssetType == AssetType.Link && await _s.Inventory.ItemAsync(item.AssetUUID, ct) is { } target) item = target;
        if (item.AssetType != AssetType.Notecard) throw new LeapError($"{item.Name} isn't a notecard");
        var file = await ReadFileAsync(item, ct);
        return (file.Readable, file.Items);
    }

    async Task<NotecardFile> ReadFileAsync(InventoryItem item, CancellationToken ct) =>
        NotecardFile.Parse(await TextAssetAsync(item, AssetType.Notecard, "notecard", ct));

    /// <summary>A notecard's or script's bytes from the region, through TextAssets (its zero-id guard and log line).</summary>
    async Task<byte[]> TextAssetAsync(InventoryItem item, AssetType type, string kind, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        var owner = InLibrary(item.UUID) ? LibraryOwner : item.OwnerID;
        TextAssets.Read read;
        try { read = await TextAssets.FetchAsync(_s, item, item.AssetUUID, UUID.Zero, owner, type, kind, "", cts.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new LeapError($"the {kind}'s text didn't arrive: try again"); }
        if (!read.Arrived) throw new LeapError($"the {kind}'s text didn't arrive");
        if (read.NotText) throw new LeapError($"Second Life sent something that isn't the {kind}'s text");
        return read.Data!;
    }

    // ---------- scripts in my inventory ----------

    public async Task<JsonObject> CreateScriptAsync(JsonObject a, CancellationToken ct)
    {
        var c = C;
        var name = a.Str("name") ?? "New Script";
        var folder = a.Uuid("folder_id") ?? _s.Inventory.FolderFor(FolderType.LSLText);
        RequireMine(folder, "createScript");
        var next = a.Str("next_perms") is { } np ? PermissionMask.Move | ObjectViews.PermMask(np) : _s.Ownership.DefaultsFor("scripts").NextMask;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(60));
        var item = await c.Inventory.CreateItemAsync(folder, name, a.Str("desc") ?? "", AssetType.LSLText, UUID.Zero,
            InventoryType.LSL, next, cts.Token) ?? throw new LeapError("the script item wasn't created");
        var o = new JsonObject { ["item_id"] = item.UUID.ToString(), ["name"] = item.Name };
        if (a.Str("text") is { } text) foreach (var (k, v) in await SaveScriptAsync(item, text, a.Str("target") ?? "mono", cts.Token)) o[k] = v?.DeepClone();
        return o;
    }

    public async Task<JsonObject> WriteScriptAsync(JsonObject a, CancellationToken ct)
    {
        var item = await ItemAsync(a, ct);
        RequireMine(item.UUID, "writeScript");
        if (item.AssetType != AssetType.LSLText) throw new LeapError($"{item.Name} isn't a script");
        if ((item.Permissions.OwnerMask & PermissionMask.Modify) == 0) throw new LeapError($"{item.Name} is no-modify");
        var o = await SaveScriptAsync(item, a.Str("text") ?? throw new LeapError("need text"), a.Str("target") ?? "mono", ct);
        o["item_id"] = item.UUID.ToString();
        return o;
    }

    async Task<JsonObject> SaveScriptAsync(InventoryItem item, string text, string target, CancellationToken ct)
    {
        var c = C;
        if (target is "luau" or "lsl-luau")
        {
            // LibreMetaverse's save takes only Mono or LSL2: Lua's targets go through the editor's own (B6)
            try
            {
                var (ok, diags, asset) = await _s.Scripts.CompileAgentAsync(item.UUID, text, target, ct);
                if (asset != UUID.Zero) item.AssetUUID = asset;
                return new JsonObject { ["asset_id"] = asset.ToString(), ["compiled"] = ok, ["errors"] = diags, ["target"] = target };
            }
            catch (Sojourn.Core.Scripts.ScriptEditor.RpcFail e) { throw new LeapError($"saving the script failed: {e.Message}"); }
        }
        var r = await c.Inventory.RequestUpdateScriptAgentInventoryAsync(Encoding.UTF8.GetBytes(text), item.UUID, target != "lsl2", ct);
        if (!r.uploadSuccess) throw new LeapError($"saving the script failed: {r.uploadStatus}");
        if (r.assetID != UUID.Zero) item.AssetUUID = r.assetID;
        var errors = new JsonArray();
        foreach (var m in r.compileMessages ?? new List<string>()) if (!string.IsNullOrWhiteSpace(m)) errors.Add(m.Trim());
        // agent-inventory scripts only compile on some grids (OpenSim stores them; they compile once inside an object)
        var o = new JsonObject { ["asset_id"] = r.assetID.ToString(), ["compiled"] = r.compileSuccess, ["errors"] = errors };
        if (!r.compileSuccess && errors.Count == 0) o["note"] = "saved; this grid doesn't compile scripts in inventory, they compile once put into an object";
        return o;
    }

    public async Task<JsonObject> ReadScriptAsync(JsonObject a, CancellationToken ct)
    {
        var c = C;
        var item = await ItemAsync(a, ct);
        if (item.AssetType != AssetType.LSLText) throw new LeapError($"{item.Name} isn't a script");
        if ((item.Permissions.OwnerMask & (PermissionMask.Modify | PermissionMask.Copy)) != (PermissionMask.Modify | PermissionMask.Copy) && !InLibrary(item.UUID))
            throw new LeapError($"{item.Name}: reading a script needs modify and copy rights");
        var data = await TextAssetAsync(item, AssetType.LSLText, "script", ct);
        return new JsonObject
        {
            ["item_id"] = item.UUID.ToString(), ["name"] = item.Name,
            ["text"] = Encoding.UTF8.GetString(data).TrimEnd((char)0),
        };
    }

    // ---------- landmarks ----------

    /// <summary>A landmark of where I stand (the region makes the asset from my position, as for the viewer's
    /// Create Landmark). Named like the viewer: the parcel's name, else the region's.</summary>
    public async Task<JsonObject> CreateLandmarkAsync(JsonObject a, CancellationToken ct)
    {
        var c = C;
        var sim = c.Network.CurrentSim ?? throw new LeapError("no region");
        var pos = c.Self.SimPosition;
        var where = $"{sim.Name} ({(int)pos.X}, {(int)pos.Y}, {(int)pos.Z})";
        var local = c.Parcels.GetParcelLocalID(sim, pos);
        var parcel = local != 0 && sim.Parcels.TryGetValue(local, out var known) ? known.Name : null;
        var name = a.Str("name") ?? (string.IsNullOrWhiteSpace(parcel) ? sim.Name : parcel);
        var folder = a.Uuid("folder_id") ?? _s.Inventory.FolderFor(FolderType.Landmark);
        RequireMine(folder, "createLandmark");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        var item = await c.Inventory.CreateItemAsync(folder, name, a.Str("desc") ?? where, AssetType.Landmark, UUID.Zero,
            InventoryType.Landmark, PermissionMask.All, cts.Token) ?? throw new LeapError("the landmark wasn't created");
        var j = _s.Inventory.ItemJson(item);
        j["item_id"] = item.UUID.ToString();
        j["region"] = sim.Name;
        j["pos"] = Json.Arr(pos);
        return j;
    }

    /// <summary>Where a landmark points: region (name when the grid tells us), region-local position.</summary>
    public async Task<JsonObject> LandmarkAsync(JsonObject a, CancellationToken ct)
    {
        var c = C;
        var item = await ItemAsync(a, ct);
        if (item.AssetType != AssetType.Landmark) throw new LeapError($"{item.Name} isn't a landmark");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        var owner = InLibrary(item.UUID) ? LibraryOwner : item.OwnerID;
        TextAssets.Read read;
        try { read = await TextAssets.FetchAsync(_s, item, item.AssetUUID, UUID.Zero, owner, AssetType.Landmark, "landmark", "", cts.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new LeapError("the landmark didn't arrive: try again"); }
        if (!read.Arrived) throw new LeapError("the landmark didn't arrive");
        var (regionId, pos, handle) = ParseLandmark(Encoding.UTF8.GetString(read.Data!))
                                      ?? throw new LeapError("the landmark couldn't be read");
        var o = new JsonObject
        {
            ["item_id"] = item.UUID.ToString(), ["name"] = item.Name, ["region_id"] = regionId.ToString(),
            ["pos"] = Json.Arr(pos), ["asset_id"] = item.AssetUUID.ToString(),
        };
        if (handle != 0) o["region_handle"] = handle.ToString();
        if (await RegionNameAsync(regionId, cts.Token) is { } rn) { o["region"] = rn.Name; o["region_handle"] = rn.Handle.ToString(); }
        return o;
    }

    /// <summary>"Landmark version 2" text: region_id, local_pos, and (OpenSim, Second Life) region_handle, gatekeeper.</summary>
    public static (UUID Region, Vector3 Pos, ulong Handle)? ParseLandmark(string text)
    {
        if (!text.StartsWith("Landmark version", StringComparison.OrdinalIgnoreCase)) return null;
        UUID region = UUID.Zero;
        var pos = Vector3.Zero;
        ulong handle = 0;
        var gotPos = false;
        foreach (var line in text.Split('\n'))
        {
            var parts = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            switch (parts[0])
            {
                case "region_id": UUID.TryParse(parts[1], out region); break;
                case "region_handle": ulong.TryParse(parts[1], out handle); break;
                case "local_pos" when parts.Length >= 4
                    && float.TryParse(parts[1], System.Globalization.NumberStyles.Float, inv, out var x)
                    && float.TryParse(parts[2], System.Globalization.NumberStyles.Float, inv, out var y)
                    && float.TryParse(parts[3], System.Globalization.NumberStyles.Float, inv, out var z):
                    pos = new Vector3(x, y, z);
                    gotPos = true;
                    break;
            }
        }
        return region != UUID.Zero && gotPos ? (region, pos, handle) : null;
    }

    async Task<(string Name, ulong Handle)?> RegionNameAsync(UUID regionId, CancellationToken ct)
    {
        var c = C;
        foreach (var sim in c.Network.Simulators.ToArray())
            if (sim.ID == regionId) return (sim.Name, sim.Handle);
        var tcs = new TaskCompletionSource<ulong>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnReply(object? _, RegionHandleReplyEventArgs e) { if (e.RegionID == regionId) tcs.TrySetResult(e.RegionHandle); }
        c.Grid.RegionHandleReply += OnReply;
        try
        {
            c.Grid.RequestRegionHandle(regionId);
            var handle = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            var region = await c.Grid.GetGridRegionAsync(handle, GridLayerType.Objects, ct);
            return (region?.Name ?? "", handle);
        }
        catch (TimeoutException) { return null; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        finally { c.Grid.RegionHandleReply -= OnReply; }
    }

    /// <summary>Teleport by landmark, as the viewer's Teleport button on a landmark (TeleportLandmarkRequest).
    /// Progress and the outcome arrive as LLTeleport events, failures as CouldNotTeleportReason.</summary>
    public async Task<JsonObject> TeleportLandmarkAsync(JsonObject a, CancellationToken ct)
    {
        var c = C;
        UUID asset;
        if (a.Uuid("asset_id") is { } aid) asset = aid;
        else
        {
            var item = await ItemAsync(a, ct);
            if (item.AssetType != AssetType.Landmark) throw new LeapError($"{item.Name} isn't a landmark");
            asset = item.AssetUUID;
        }
        c.Self.RequestTeleport(asset);
        return new JsonObject { ["requested"] = true, ["asset_id"] = asset.ToString() };
    }
}
