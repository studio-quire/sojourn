using System.Text.Json.Nodes;
using LibreMetaverse;
using Sojourn.Core.World;
using Microsoft.Extensions.Logging;

namespace Sojourn.Core.Agents;

public sealed partial class AgentSession
{
    UploadOps? _uploads;
    public UploadOps Uploads => _uploads ??= new UploadOps(this);

    /// <summary>Teleport by region name (a local teleport if it's this region): whether it arrived, and the reason if
    /// not. Progress arrives as LLTeleport events; a failure reaches the person as CouldNotTeleportReason, including
    /// one the grid never reports itself (a region name it doesn't know), once it's known that it didn't arrive;
    /// <paramref name="told"/>: the caller tells the person itself.</summary>
    public async Task<(bool Ok, string Reason)> TeleportAsync(string region, Vector3 pos, bool told = false)
    {
        var c = Client;
        if (c is null) return (false, "not connected");
        if (RlvActive && RlvRefused(RlvTeleport(c, region, pos)) is { } rlv) return (false, rlv);
        var asked = DateTime.UtcNow;
        var from = c.Network.CurrentSim;
        bool begun = false;
        using var quietly = Teleports.Quietly();   // (what the grid says on the way is told here, at the end, if it's true)
        try
        {
            if (TeleportOrder.Unstick(c)) Log.LogInformation("teleport: the last one's progress came after its end, so LibreMetaverse thought it still going: put right");
            else if (TeleportOrder.Going(c)) return (false, "another teleport is still on its way");
            begun = true;
            if (await c.Self.TeleportAsync(region, pos))
            {
                await ArrivedAsync(c, from);
                return (true, "");
            }
            // (its progress handled just after its end has it answer false for one that worked)
            if (!ReferenceEquals(c.Network.CurrentSim, from) && string.Equals(c.Network.CurrentSim?.Name, region, StringComparison.OrdinalIgnoreCase))
            {
                Log.LogInformation("teleport to {Region} reported failed ({Msg}) but arrived there", region, c.Self.TeleportMessage);
                await ArrivedAsync(c, from);
                return (true, "");
            }
            // LibreMetaverse sometimes reports a local teleport failed ("Teleport started", "Teleport finished") as it
            // arrives (seen on the local grid): in that region, at the place asked within 3 s, it arrived.
            // Unless the grid said no, looked at first: "could not teleport closer" comes where she's already near the
            // place, and was taken for arriving within 5 m. Its message is handled on a thread of its own, so it can
            // come a moment after LibreMetaverse's answer: a look only after the first 100 ms.
            if (string.Equals(from?.Name, region, StringComparison.OrdinalIgnoreCase))
                for (int i = 0; i < 30; i++)
                {
                    await Task.Delay(100);
                    if (Teleports.RefusedSince(asked) != null) break;   // (the grid said no: nothing on its way)
                    if (ReferenceEquals(c.Network.CurrentSim, from)
                        && Vector2.Distance(new Vector2(c.Self.SimPosition.X, c.Self.SimPosition.Y), new Vector2(pos.X, pos.Y)) < 5)
                    {
                        Log.LogInformation("teleport to {Region} reported failed ({Msg}) but arrived", region, c.Self.TeleportMessage);
                        Places.TeleportArrived(c);   // (no Finished comes for these, which is what the history records by)
                        return (true, "");
                    }
                }
            var why = Teleports.RefusedSince(asked)
                ?? (string.IsNullOrWhiteSpace(c.Self.TeleportMessage) ? $"couldn't reach {region}" : TeleportWatch.Plain(c.Self.TeleportMessage));
            Log.LogInformation("teleport to {Region} failed: {Msg}", region, why);
            if (!told) TeleportFailed(why);
            return (false, why);
        }
        catch (Exception e)
        {
            Log.LogWarning(e, "teleport");
            if (!told) TeleportFailed(e.Message);
            return (false, e.Message);
        }
        finally { if (begun) TeleportOrder.Done(c); }
    }

    /// <summary>LibreMetaverse finishes a teleport to another region on TeleportFinish, before the new region's
    /// AgentMovementComplete gives the agent its position there; until then Self.SimPosition is the old region's (or
    /// whatever an update in between said: "MagnetiS 80,85,2006" once read back as [-0.9, 212.7, 15.6]). Wait for it,
    /// so whoever asked reads where the agent actually is.</summary>
    static async Task ArrivedAsync(GridClient c, Simulator? from)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var sim = c.Network.CurrentSim;
            if (sim is null || ReferenceEquals(sim, from))
            {
                // a local teleport: its reply carried the position, but seated, Self.SimPosition reads it against the seat
                // until the update standing her comes ("Arrived in Atelier, at 446, 148, 55." for 226, 74, 24 off a kart
                // in Sojourn Access's test)
                for (int i = 0; i < 40 && c.Self.SittingOn != 0 && DateTime.UtcNow < deadline; i++) await Task.Delay(50);
                return;
            }
            if (sim.AgentMovementComplete) return;
            await Task.Delay(50);
        }
    }

    readonly object _teleportFailLock = new();
    DateTime _teleportFailNoticed;

    TeleportWatch? _teleports;
    /// <summary>Teleports read from the protocol: each step logged, refusals noticed, requests awaited, stalled
    /// arrivals found (TeleportWatch).</summary>
    public TeleportWatch Teleports => _teleports ??= new TeleportWatch(this);

    /// <summary>The grid's refusal, heard of from its message (TeleportWatch) and from LibreMetaverse's event for the same one, in
    /// either order and on threads of their own: one notice (both raised one, and the blind tester heard a landmark's refusal three
    /// times over with the command's own answer), and none where someone else is telling the person
    /// (<see cref="TeleportWatch.Quietly"/>).</summary>
    internal void TeleportRefused(string why)
    {
        lock (_teleportFailLock)
        {
            bool heard = DateTime.UtcNow - _teleportFailNoticed < TimeSpan.FromSeconds(5);
            _teleportFailNoticed = DateTime.UtcNow;
            if (heard || Teleports.Quiet) return;
        }
        TeleportFailed(why);
    }

    internal void TeleportFailed(string why)
    {
        lock (_teleportFailLock) _teleportFailNoticed = DateTime.UtcNow;
        Events.Log("LLTeleport", new JsonObject { ["success"] = false });
        Notify.Add("CouldNotTeleportReason", "alertmodal", $"Teleport failed.\n{why}", Notifications.Ok,
            substitutions: new JsonObject { ["REASON"] = why });
    }

    /// <summary>Avatars hidden by TesselAgent hideAvatars right now, in every region in view.</summary>
    public IEnumerable<UUID> HiddenAvatars()
    {
        var st = State.Settings;
        var mode = st.TryGetValue("_hide_mode", out var m) ? m!.GetValue<string>() : "off";
        if (mode == "off") return Array.Empty<UUID>();
        static HashSet<UUID> Ids(JsonNode? n) =>
            (n as JsonArray)?.Select(x => UUID.TryParse(x?.GetValue<string>(), out var id) ? id : UUID.Zero).ToHashSet() ?? new();
        var ids = Ids(st.TryGetValue("_hide_ids", out var i) ? i : null);
        ids.Remove(AgentId);   // one's own body is the view's own business (first person, the headset's body setting)
        if (mode == "list") return ids;
        var except = Ids(st.TryGetValue("_hide_except", out var e) ? e : null);
        return VisibleRegions().SelectMany(w => w.Avatars.Values).Select(a => a.ID)
            .Where(id => id != AgentId && !except.Contains(id)).Distinct().ToList();
    }

    /// <summary>Who the person's view leaves out this frame: their own avatar when it isn't drawn (first person, or no
    /// body in the headset) and anyone hidden by hideAvatars. Null when that's nobody.</summary>
    public IReadOnlyCollection<UUID>? HiddenInView(bool hideSelf)
    {
        var hidden = HiddenAvatars();
        if (hideSelf && Client is { } c) hidden = hidden.Append(c.Self.AgentID);
        var set = hidden.ToHashSet();
        return set.Count == 0 ? null : set;
    }
}
