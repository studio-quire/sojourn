using System.Text;
using System.Text.Json.Nodes;
using LibreMetaverse;
using Microsoft.Extensions.Logging;
using Sojourn.Core.World;

namespace Sojourn.Core.Agents;

/// <summary>
/// Protocol events -> the events the viewer would post (LLChat, LLTeleport, ClaudeNotify, TesselEvents), with the
/// same shapes (see the per-pump notes in docs/api.md), plus the per-agent state the APIs read.
/// </summary>
public sealed partial class AgentSession
{
    string? _groupsSaid;   // the groups and powers last logged
    public NameCache Names => World.Names(GridKey);
    public RegionWorld? Region => Client?.Network.CurrentSim is { } sim ? World.Region(GridKey, sim.Handle) : null;
    public Notifications Notify => State.Notify;

    /// <summary>LibreMetaverse's own animesh players (3.5.0) let go of: nothing here uses them (the renderer hears
    /// ObjectAnimation itself), and each such packet had them fetch every animation again, its cached file opened on the pool
    /// (24 of the 73 threads held in the blind tester's log of one day), decode it, and keep it for the session.</summary>
    void DropAnimeshManager(GridClient c)
    {
        try { c.Objects.ObjectAnimation -= (EventHandler<ObjectAnimationEventArgs>)Delegate.CreateDelegate(typeof(EventHandler<ObjectAnimationEventArgs>), c.Animesh, "OnObjectAnimation"); }
        catch (ArgumentException e) { Log.LogWarning("LibreMetaverse's animesh manager is still listening: {Error}", e.Message); }
    }

    /// <summary>The region worlds this session sees: its own region first, then neighbours it's connected to.</summary>
    public IEnumerable<RegionWorld> VisibleRegions()
    {
        var c = Client;
        if (c?.Network.CurrentSim is not { } cur) yield break;
        if (World.Region(GridKey, cur.Handle) is { } mine) yield return mine;
        foreach (var sim in c.Network.Simulators.ToArray())
            if (sim.Handle != cur.Handle && sim.Connected && World.Region(GridKey, sim.Handle) is { } w) yield return w;
    }

    /// <summary>Whether a region in view is the agent's own or touches it at an edge or a corner. A region a teleport left
    /// behind stays connected a while, so VisibleRegions has it, but it isn't beside her: the blind tester's horse was
    /// rezzed back there from a row of the Objects list 18 s after she'd teleported away.</summary>
    public bool Beside(RegionWorld w)
    {
        if (Region is not { } here) return false;
        if (w.Handle == here.Handle) return true;
        Utils.LongToUInts(w.Handle, out var wx, out var wy);
        Utils.LongToUInts(here.Handle, out var hx, out var hy);
        return wx <= hx + here.SizeX && hx <= wx + w.SizeX && wy <= hy + here.SizeY && hy <= wy + w.SizeY;
    }

    /// <summary>Add to a position in <paramref name="w"/>'s frame to get it in the agent's region frame.</summary>
    public Vector3 FrameOffset(RegionWorld w)
    {
        var cur = Client?.Network.CurrentSim;
        if (cur is null || cur.Handle == w.Handle) return Vector3.Zero;
        Utils.LongToUInts(w.Handle, out var wx, out var wy);
        Utils.LongToUInts(cur.Handle, out var cx, out var cy);
        return new Vector3((float)((double)wx - cx), (float)((double)wy - cy), 0);
    }


    /// <summary>A script taking and letting go of the keys, counted in the order the regions sent it, as the viewer counts
    /// (LLAgent's controls-taken counts): a release then a take, as a script takes them again, counted the other way
    /// round leaves them untaken. LibreMetaverse registers its own handler for the packet as async, and its packet events
    /// run every handler of a type async if any one is, each packet a work item of its own, in any order: on 2026-11-08 a
    /// kart's take, sent after two releases, was counted first, so it read as not driven, and a vehicle's keys reading as
    /// let go at a crossing on Second Life may have been the same. So its handler goes and comes back in order, ours too.</summary>
    void WireScriptControls(GridClient c)
    {
        var type = global::LibreMetaverse.Packets.PacketType.ScriptControlChange;
        EventHandler<PacketReceivedEventArgs>? theirs = null;
        try
        {
            if (typeof(AgentManager).GetMethod("ScriptControlChangeHandler", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic) is { } m)
            {
                theirs = (EventHandler<PacketReceivedEventArgs>)Delegate.CreateDelegate(typeof(EventHandler<PacketReceivedEventArgs>), c.Self, m);
                c.Network.UnregisterCallback(type, theirs);
            }
        }
        catch (Exception e) { theirs = null; Log.LogWarning("controls: LibreMetaverse's own handler not found ({Error}): a script's keys may be counted out of order", e.Message); }
        if (theirs == null) Log.LogWarning("controls: LibreMetaverse's own handler not found: a script's keys may be counted out of order");
        c.Network.RegisterCallback(type, (_, e) => Guard("controls", () => OnScriptControl(e)), false);
        if (theirs != null) c.Network.RegisterCallback(type, theirs, false);
    }

    long _sitAskedAt = long.MinValue / 2;

    /// <summary>A sit we've asked a region for (AgentRequestSit): its AvatarSitResponse may be answered.</summary>
    internal void SitAsked() => _sitAskedAt = Environment.TickCount64;

    /// <summary>A region's AvatarSitResponse answered with AgentSit only as the viewer does (process_avatar_sit_response:
    /// only where the region asks for autopilot, the object is known and she isn't on it already; near_sit_object sends
    /// it once the walk there ends, which here goes at once), and only for a sit asked for. Until lately every one
    /// was answered, so one a region sent as a seated crossing moved her in (if they do: the viewer's "Received sit approval
    /// for unknown object" would be one) had AgentSit go to a region that had her seated already: the likeliest reason the blind tester's
    /// train started over as if just sat on at some borders, where another person's own viewer never does (#417). One not
    /// answered is logged, so her logs show whether regions send them as she crosses. OpenSim always says autopilot and
    /// seats her itself, ignoring an AgentSit from someone seated, so the local grid shows nothing either way.</summary>
    void OnSitResponse(GridClient c, AvatarSitResponseEventArgs e)
    {
        bool asked = Environment.TickCount64 - _sitAskedAt < 15_000;
        var p = Region?.PrimById(e.ObjectID);
        bool onIt = p != null && c.Self.SittingOn != 0 && Region is { } w && w.Prims.TryGetValue(c.Self.SittingOn, out var seat)
                    && Objects.RootOf(w, seat).ID == Objects.RootOf(w, p).ID;
        if (asked && e.Autopilot && p != null && !onIt)
        {
            c.Self.Sit();
            return;
        }
        string why = !asked ? "not a sit asked for" : p == null ? "an object not known here" : onIt ? "already on it" : "no autopilot asked";
        var level = asked ? LogLevel.Debug : LogLevel.Information;
        Log.Log(level, "sit: {Region}'s sit response for {Obj} (autopilot {Auto}) not answered: {Why}, as the viewer does{Crossing}",
            c.Network.CurrentSim?.Name, p is { } q ? $"{Objects.RootOf(Region!, q).Properties?.Name ?? "an object"}" : e.ObjectID.ToString(),
            e.Autopilot, why, c.Self.IsCrossing() ? "; mid-crossing" : "");
    }

    void WireEvents(GridClient c)
    {
        c.Self.ChatFromSimulator += (_, e) => Guard("chat", () => OnChat(c, e));
        c.Self.IM += (_, e) => Guard("im", () => OnIM(c, e.IM));
        c.Self.ScriptDialog += (_, e) => Guard("dialog", () => OnScriptDialog(c, e));
        // from the packet, not LibreMetaverse's ScriptQuestion event: that drops the experience a question comes from
        c.Network.RegisterCallback(global::LibreMetaverse.Packets.PacketType.ScriptQuestion, (_, e) => Guard("question", () => OnScriptQuestion(c, e)));
        WireScriptControls(c);
        c.Self.LoadURL += (_, e) => Guard("loadurl", () => OnLoadUrl(e));
        c.Self.AlertMessage += (_, e) => Guard("alert", () => OnAlert(c, e));
        c.Self.TeleportProgress += (_, e) => Guard("teleport", () => { if (!TeleportOrder.Late(c, e)) OnTeleport(e); });
        c.Self.MoneyBalanceReply += (_, e) => Guard("money", () => OnMoney(c, e));
        c.Self.MoneyBalance += (_, e) => Guard("balance", () => _balanceKnown = true);
        c.Self.AvatarSitResponse += (_, e) => Guard("sit", () => OnSitResponse(c, e));
        c.Groups.CurrentGroups += (_, e) => Guard("groups", () =>
        {
            State.Groups.Clear();
            foreach (var (id, g) in e.Groups) State.Groups[id] = g;
            // (each group's powers as the grid sent them, when they change: late in a full test run, the group
            // steps found her powers in her own group stale, though they pass alone, and nothing in the log said why)
            var said = string.Join("; ", e.Groups.Values.OrderBy(g => g.Name).Select(g => $"{g.Name} {(ulong)g.Powers:x}"));
            if (said != _groupsSaid) { _groupsSaid = said; Log.LogInformation("groups: {Count} from the grid, with my powers: {Groups}", e.Groups.Count, said); }
            foreach (var s in State.Ims.Values) if (s.Type == "p2p" && IsMyGroup(s.Id)) Retype(s);
        });
        c.Self.GroupChatJoined += (_, e) => Guard("groupchat", () => OnGroupChatJoined(e));
        c.Objects.ObjectDataBlockUpdate += (_, e) => Guard("block", () =>
        {
            State.Flags[(e.Simulator.Handle, e.Prim.LocalID)] = (PrimFlags)e.Block.UpdateFlags;
        });
        // compressed updates carry the flags too (OpenSim and SL send most changes this way; phantom, scripted, touch
        // set after the first full update never reached State.Flags), but raise no block event: read them here
        c.Network.RegisterCallback(global::LibreMetaverse.Packets.PacketType.ObjectUpdateCompressed, (_, e) => Guard("compressed", () =>
        {
            foreach (var b in ((global::LibreMetaverse.Packets.ObjectUpdateCompressedPacket)e.Packet).ObjectData)
                if (b.Data is { Length: >= 20 })
                    State.Flags[(e.Simulator.Handle, Utils.BytesToUInt(b.Data, 16))] = (PrimFlags)b.UpdateFlags;
        }), false);
        c.Objects.ObjectUpdate += (_, e) => Guard("objupdate", () => OnObjectUpdate(c, e));
        c.Objects.KillObject += (_, e) => Guard("kill", () => State.Flags.TryRemove((e.Simulator.Handle, e.ObjectLocalID), out PrimFlags _));
        c.Objects.ObjectProperties += (_, e) => Guard("props", () => OnProperties(e.Simulator, e.Properties, full: true));
        c.Objects.ObjectPropertiesFamily += (_, e) => Guard("propsfamily", () => OnProperties(e.Simulator, e.Properties, full: false));
        c.Friends.FriendOnline += (_, e) => Guard("friend", () => FriendNotice(e.Friend, true));
        c.Friends.FriendOffline += (_, e) => Guard("friend", () => FriendNotice(e.Friend, false));
        c.Friends.FriendRightsUpdate += (_, e) => Guard("friendrights", () => People.OnRights(e.Friend));
        c.Network.SimChanged += (_, e) => Guard("simchanged", () => OnRegionChanged(c, e));
        c.Self.MuteListUpdated += (_, _) => Guard("mutelist", () => Mutes.Merge(c));
        Ears.Wire(c);
        Look.Wire(c);
        Anims.Wire(c);
        Pointing.Wire(c);
        Safety.Wire(c);
        SeatWatch.Wire(c);
        CrossingGuard.Attach(c, Log, msg => Notify.Add("CrossingFailed", "notify", msg, Notifications.None));
        SelfUpdateGuard.Attach(c, Log);
        ChildCapsGuard.Attach(c, Log);
        DropAnimeshManager(c);
        RegionTeardown.Attach(c, Log, sim => World.Drop(c, sim));
        CircuitGuard.Attach(c, Log);
        SelfTrace.Attach(c, Log);
        Teleports.Wire(c);
        WirePeople(c);
    }

    bool _balanceKnown;
    public bool BalanceKnown => _balanceKnown;

    void OnLoggedIn(GridClient c)
    {
        State.ResetForLogin();
        Ears.Reset();
        _balanceKnown = false;
        ResetControlsTaken();
        ReadMaturity(c);
        Names.SetLegacy(c.Self.AgentID, $"{Config.First} {Config.Last}");
        c.Self.RequestBalance();
        c.Groups.RequestCurrentGroups();
        c.Self.RequestMuteList();
        StartBackgroundWork(c);
        Look.OnLoggedIn(c);
        PeopleLoggedIn(c);
        RlvLoggedIn(c);
    }

    void OnLoggedOut()
    {
        RlvLoggedOut();
        StopBackgroundWork();
    }

    static string AgentSlurl(UUID id) => $"secondlife:///app/agent/{id}/about";

    // ---------- chat ----------

    /// <summary>Firestorm's own worn LSL bridge talking to its viewer by llOwnerSay (its URL, its auth key...):
    /// Firestorm keeps that out of chat, and so does everything here that shows, reads or logs chat (it showed on the
    /// feed one day, and in Sojourn Access's session log, the one testers may share).</summary>
    public static bool IsBridgeTalk(ChatEventArgs e) =>
        e.Type == ChatType.OwnerSay && (e.FromName ?? "").StartsWith("#Firestorm LSL Bridge", StringComparison.Ordinal);

    void OnChat(GridClient c, ChatEventArgs e)
    {
        if (e.Type is ChatType.StartTyping or ChatType.StopTyping) return;
        if (Ao.TakeOwnerSay(c, e)) return;   // a worn relay switching the AO (Agents/AoDriver.cs), kept out of chat
        if (RlvTakeCommand(c, e)) return;    // RLV commands from the person's own objects (AgentSession.Rlv.cs)
        if (IsBridgeTalk(e)) return;
        if (e.AudibleLevel != ChatAudibleLevel.Fully) return;
        // what RLV leaves of it (@recvchat, @recvemote, @shownames), before anything reads it
        var text = e.Message ?? "";
        string? rlvFrom = null;
        if (RlvActive && e.Type != ChatType.Debug)
        {
            var (heard, shownFrom, anonym) = RlvHeard(c, e, text, e.FromName ?? "");
            if (heard == null) return;
            text = heard;
            if (anonym || shownFrom != e.FromName) rlvFrom = shownFrom;
        }
        if (e.SourceType == ChatSourceType.Agent) Private.WordsFrom?.Invoke(e.SourceID, "chat");
        var msg = text.Replace("\t", "    ");
        var style = 0;
        if (msg.StartsWith("/me ") || msg.StartsWith("/me'"))
        {
            style = 1;
            msg = msg[3..];
        }
        else if (e.Type == ChatType.Whisper) msg = "whispers: " + msg;
        else if (e.Type == ChatType.Shout) msg = "shouts: " + msg;
        if (e.SourceID != c.Self.AgentID && e.OwnerID != c.Self.AgentID && Mutes.IsMuted(e.SourceID, e.FromName, e.OwnerID)) return;
        // antispam (Agents/Safety.Antispam.cs): an object by its id, a resident by theirs, a long message by its owner
        if (e.Type != ChatType.Debug && (Safety.Spam(Safety.Queue.Chat, e.SourceID, e.FromName, mine: e.OwnerID == c.Self.AgentID)
            || Safety.NewlineFlood(e.SourceType == ChatSourceType.Object ? e.OwnerID : e.SourceID, e.FromName, msg, mine: e.OwnerID == c.Self.AgentID))) return;
        // script errors (DEBUG_CHANNEL): the server sends them to everyone in range, and viewers show only the ones
        // from objects you own. OpenSim's reach is wider still (both regions heard one anklet). Unknown owner: keep it.
        if (e.Type == ChatType.Debug && e.SourceType == ChatSourceType.Object
            && e.OwnerID != UUID.Zero && e.OwnerID != c.Self.AgentID) return;
        var from = rlvFrom ?? (e.SourceType == ChatSourceType.Agent ? Names.Complete(e.SourceID, e.FromName) : e.FromName);
        var chat = new JsonObject
        {
            ["message"] = msg,
            ["from"] = from,
            ["from_id"] = e.SourceID.ToString(),
            ["time"] = Math.Round(State.Clock.Elapsed.TotalSeconds, 3),
            ["source"] = (int)e.SourceType,
            ["chat_type"] = (int)e.Type,
            ["chat_style"] = style,
            ["sender_slurl"] = e.SourceType == ChatSourceType.Agent ? AgentSlurl(e.SourceID) : "",
            ["owner_id"] = e.OwnerID.ToString(),
            ["position"] = Json.Arr(e.Position),
        };
        if (rlvFrom != null && e.SourceType == ChatSourceType.Agent) chat["rlv_anonym"] = true;   // (RLV's @shownames)
        Events.Log("LLChat", chat);
        if (e.SourceID == c.Self.AgentID && e.Type is ChatType.Normal or ChatType.Whisper or ChatType.Shout)
            State.LastWords = e.Message;
        if (e.Type == ChatType.Debug && e.SourceType == ChatSourceType.Object)
            Scripts.OnDebugChat(e);
    }

    // ---------- IMs and the offers that travel as IMs ----------

    void OnIM(GridClient c, InstantMessage im)
    {
        var me = c.Self.AgentID;
        // blocked: their IMs, offers, teleport and friendship requests don't reach me (the viewer drops them too)
        if (im.FromAgentID != me && im.FromAgentID != UUID.Zero && Mutes.IsMuted(im.FromAgentID, im.FromAgentName)) return;
        if (im.Dialog is InstantMessageDialog.MessageFromObject or InstantMessageDialog.TaskInventoryOffered && Mutes.IsMuted(im.IMSessionID)) return;
        // antispam: everything that travels as an IM counts against the resident it's from (offline ones and typing don't)
        if (im.Dialog is not (InstantMessageDialog.StartTyping or InstantMessageDialog.StopTyping) && im.Offline != InstantMessageOnline.Offline
            && (Safety.Spam(Safety.Queue.Im, im.FromAgentID, im.FromAgentName) || Safety.NewlineFlood(im.FromAgentID, im.FromAgentName, im.Message))) return;
        if (Presence.Holds(c, im)) return;   // Do Not Disturb turns some away (Agents/Presence.cs)
        if (PeopleTake(c, im)) return;       // the person's switches: rejects, friends only, a group's chat snoozed or off
        switch (im.Dialog)
        {
            case InstantMessageDialog.MessageFromAgent:
            case InstantMessageDialog.BusyAutoResponse:
            case InstantMessageDialog.SessionSend:
                if (im.FromAgentID == me) return;     // our own group lines echoed back: the "out" event covered them
                if (string.IsNullOrEmpty(im.Message)) return;
                Private.WordsFrom?.Invoke(im.FromAgentID, im.Dialog == InstantMessageDialog.SessionSend ? "group" : "im");
                if (im.Dialog == InstantMessageDialog.MessageFromAgent) im.Message = RlvImIn(c, im);   // @recvim
                ImIn(c, im);
                return;
            case InstantMessageDialog.MessageFromObject:
                Events.Log("TesselEvents", new JsonObject
                {
                    ["event"] = "object_im",
                    ["object_id"] = im.IMSessionID.ToString(),
                    ["owner_id"] = im.FromAgentID.ToString(),
                    ["from"] = im.FromAgentName,
                    ["message"] = im.Message,
                    ["slurl"] = BucketString(im.BinaryBucket),
                    ["timestamp"] = Unix(im.Timestamp),
                });
                return;
            case InstantMessageDialog.MessageBox:
                Notify.Add("SystemMessage", "notify", im.Message, Notifications.Ok,
                    substitutions: new JsonObject { ["MESSAGE"] = im.Message });
                return;
            case InstantMessageDialog.InventoryOffered:
            case InstantMessageDialog.TaskInventoryOffered:
                InventoryOffer(c, im);
                return;
            case InstantMessageDialog.InventoryAccepted:
            case InstantMessageDialog.InventoryDeclined:
            {
                var name = im.Dialog == InstantMessageDialog.InventoryAccepted ? "InventoryAccepted" : "InventoryDeclined";
                var verb = im.Dialog == InstantMessageDialog.InventoryAccepted ? "received" : "declined";
                Notify.Add(name, "notifytip", $"{im.FromAgentName} {verb} your inventory offer.", Notifications.None,
                    substitutions: new JsonObject { ["NAME"] = im.FromAgentName });
                return;
            }
            case InstantMessageDialog.FriendshipOffered:
                FriendshipOffer(c, im);
                return;
            case InstantMessageDialog.FriendshipAccepted:
            case InstantMessageDialog.FriendshipDeclined:
            {
                var ok = im.Dialog == InstantMessageDialog.FriendshipAccepted;
                Notify.Add(ok ? "FriendshipAccepted" : "FriendshipDeclined", "notify",
                    $"{im.FromAgentName} {(ok ? "accepted" : "declined")} your friendship offer.", Notifications.Ok,
                    payload: new JsonObject { ["from_id"] = im.FromAgentID.ToString() },
                    substitutions: new JsonObject { ["NAME"] = im.FromAgentName });
                return;
            }
            case InstantMessageDialog.RequestTeleport:
            case InstantMessageDialog.GodLikeRequestTeleport:
                if (im.Dialog == InstantMessageDialog.RequestTeleport && RlvLure(c, im)) return;   // @tplure, @accepttp
                TeleportOffer(c, im);
                return;
            case InstantMessageDialog.RequestLure:
                if (RlvTeleportRequest(c, im)) return;   // @tprequest, @accepttprequest
                TeleportRequest(c, im);
                return;
            case InstantMessageDialog.GroupInvitation:
                GroupInvite(c, im);
                return;
            case InstantMessageDialog.GroupNotice:
            {
                var parts = (im.Message ?? "").Split('|', 2);
                var subject = parts[0];
                var body = parts.Length > 1 ? parts[1] : "";
                var payload = new JsonObject { ["group_id"] = im.FromAgentID.ToString(), ["sender_name"] = im.FromAgentName };
                var subs = new JsonObject { ["SUBJECT"] = subject, ["MESSAGE"] = body, ["SENDER"] = im.FromAgentName };
                if (GroupOps.NoticeAttachment(im.BinaryBucket) is not { } att)
                {
                    Notify.Add("GroupNotice", "groupnotify", $"Topic: {subject}, Message: {body}", Notifications.Ok, payload: payload, substitutions: subs);
                    return;
                }
                // what's attached waits for Keep, as the viewer's notice offers it (unkept, it stays in the group's archive)
                var typeName = AgentInventory.AssetTypeLabel(att.Type);
                payload["notice_id"] = im.IMSessionID.ToString();
                payload["attachment"] = att.Name;
                payload["attachment_type"] = typeName;
                subs["ATTACHMENT"] = att.Name;
                Notify.Add("GroupNotice", "groupnotify", $"Topic: {subject}, Message: {body}\nAttached: {att.Name} ({typeName})",
                    new[] { new NotifyButton("Keep", "Keep", 0), new NotifyButton("OK", "OK", 1) }, payload: payload, substitutions: subs,
                    respond: (button, _) =>
                    {
                        if (button == "Keep") AgentInventory.AnswerOffer(c, im, att.Type, UUID.Zero, keep: true);
                        return Task.CompletedTask;
                    });
                return;
            }
            case InstantMessageDialog.GotoUrl:
            {
                var url = BucketString(im.BinaryBucket);
                Notify.Add("GotoURL", "notify", $"{im.Message}\n\n{url}",
                    new[] { new NotifyButton("Later", "Later", 0), new NotifyButton("GoNow...", "Go now...", 1) },
                    payload: new JsonObject { ["url"] = url },
                    substitutions: new JsonObject { ["MESSAGE"] = im.Message, ["URL"] = url },
                    respond: (_, _) => Task.CompletedTask);
                return;
            }
            case InstantMessageDialog.FromTaskAsAlert:
                Notify.Add("ObjectMessage", "notifytip", $"{im.FromAgentName}: {im.Message}", Notifications.None,
                    substitutions: new JsonObject { ["NAME"] = im.FromAgentName, ["MESSAGE"] = im.Message });
                return;
            case InstantMessageDialog.SessionAdd:
            case InstantMessageDialog.SessionGroupStart:
            case InstantMessageDialog.SessionCardlessStart:
                if (im.FromAgentID != me && !string.IsNullOrEmpty(im.Message)) ImIn(c, im);
                return;
            default:
                return;
        }
    }

    static long Unix(DateTime t) =>
        // LibreMetaverse 3.2.0 makes offline messages' times from their Unix seconds as ticks: those are the seconds
        t.Year < 2000 && t.Ticks is > 1_000_000_000 and < 10_000_000_000 ? t.Ticks
        : t == default || t.Year < 2000 ? DateTimeOffset.UtcNow.ToUnixTimeSeconds() : new DateTimeOffset(t.ToUniversalTime()).ToUnixTimeSeconds();

    static string BucketString(byte[]? b) =>
        b is null || b.Length == 0 ? "" : Encoding.UTF8.GetString(b).TrimEnd('\0');

    ImSession SessionFor(GridClient c, InstantMessage im)
    {
        var me = c.Self.AgentID;
        // SL's group chat comes through the event queue as dialog 0 with the group's id as the session: the viewer tells
        // it apart by that id being one of your groups (LLViewerChatterBoxInvitation: gAgent.isInGroup)
        var isGroup = im.Dialog == InstantMessageDialog.SessionSend || im.GroupIM
            || im.Dialog is InstantMessageDialog.SessionGroupStart or InstantMessageDialog.SessionAdd
            || (im.IMSessionID != UUID.Zero && IsMyGroup(im.IMSessionID))
            || ConferenceLine(me, im);
        if (!isGroup)
        {
            var sid = im.IMSessionID != UUID.Zero ? im.IMSessionID : me ^ im.FromAgentID;
            return State.Ims.GetOrAdd(sid, _ => new ImSession
            {
                Id = sid, Type = "p2p", OtherId = im.FromAgentID, Name = Names.DisplayName(im.FromAgentID) ?? im.FromAgentName,
            });
        }
        var groupSid = im.IMSessionID;
        var isMyGroup = IsMyGroup(groupSid);
        var s = State.Ims.GetOrAdd(groupSid, _ => new ImSession
        {
            Id = groupSid, Type = isMyGroup ? "group" : "conference",
            Name = isMyGroup ? GroupName(groupSid) : BucketString(im.BinaryBucket) is { Length: > 0 } n ? n : "Conference",
        });
        if (isMyGroup && s.Type == "p2p") { Retype(s); s.Ready = true; }   // its lines are reaching us: we're in it
        else if (s.Type == "p2p")
        {
            s.Type = "conference";
            s.OtherId = UUID.Zero;
            if (BucketString(im.BinaryBucket) is { Length: > 0 } named) s.Name = named;
        }
        return s;
    }

    /// <summary>A conference's line that came as an ordinary IM: SL's event queue sends them as dialog 0 (so does its
    /// invitation), and only the session says so, not being the one a pair of people share (the viewer's computeSessionID).
    /// An offline IM's session is the grid's transaction, so it's never one.</summary>
    static bool ConferenceLine(UUID me, InstantMessage im) =>
        im.Dialog == InstantMessageDialog.MessageFromAgent && !im.GroupIM && im.Offline != InstantMessageOnline.Offline
        && im.FromAgentID != UUID.Zero && im.FromAgentID != me
        && im.IMSessionID != UUID.Zero && im.IMSessionID != (me ^ im.FromAgentID);

    /// <summary>A session kept as p2p (from history, or before the group list came) whose id is one of your groups: the
    /// group's chat. Sending to it joins the session first, as for any group.</summary>
    void Retype(ImSession s)
    {
        s.Type = "group";
        s.Name = GroupName(s.Id);
        s.OtherId = UUID.Zero;
        s.Ready = false;
    }

    void ImIn(GridClient c, InstantMessage im)
    {
        var s = SessionFor(c, im);
        var ts = Unix(im.Timestamp);
        State.RecordIm(s, new ImLine(im.FromAgentName, im.FromAgentID, im.Message, ts));
        s.Unread++;
        s.Offline |= im.Offline == InstantMessageOnline.Offline;
        Events.Log("TesselEvents", new JsonObject
        {
            ["event"] = "im",
            ["dir"] = "in",
            ["session_id"] = s.Id.ToString(),
            ["session_type"] = s.Type,
            ["session_name"] = s.Name,
            ["from_id"] = im.FromAgentID.ToString(),
            ["from"] = im.FromAgentName,
            ["message"] = im.Message,
            ["offline"] = im.Offline == InstantMessageOnline.Offline,
            ["dialog"] = s.Type == "p2p" ? 0 : 13,
            ["timestamp"] = ts,
        });
    }

    /// <summary>Records and reports an IM we sent (TesselIM send calls this).</summary>
    public void ImOut(ImSession s, UUID toId, string message)
    {
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        State.RecordIm(s, new ImLine(Config.LoginName, AgentId, message, ts));
        State.LastWords = message;
        Events.Log("TesselEvents", new JsonObject
        {
            ["event"] = "im",
            ["dir"] = "out",
            ["session_id"] = s.Id.ToString(),
            ["session_type"] = s.Type,
            ["session_name"] = s.Name,
            ["to_id"] = toId.ToString(),
            ["message"] = message,
            ["dialog"] = s.Type == "p2p" ? 0 : 17,
            ["timestamp"] = ts,
        });
    }

    internal bool IsMyGroup(UUID id) => State.Groups.ContainsKey(id);

    string GroupName(UUID id) => State.Groups.TryGetValue(id, out var g) ? g.Name : id.ToString();

    void OnGroupChatJoined(GroupChatJoinedEventArgs e)
    {
        // a conference we started: the region names its session; lines come under that id, and replies go to it
        if (e.Success && e.SessionID != UUID.Zero && e.SessionID != e.TmpSessionID && State.Ims.TryRemove(e.TmpSessionID, out var asked))
        {
            asked.Id = e.SessionID;
            var there = State.Ims.GetOrAdd(e.SessionID, asked);
            if (there != asked) there.Started = asked.Started;
        }
        if (State.Ims.TryGetValue(e.SessionID, out var s) || State.Ims.TryGetValue(e.TmpSessionID, out s))
        {
            s.Ready = e.Success;
            if (!string.IsNullOrEmpty(e.SessionName)) s.Name = e.SessionName;
            if (e.Success) s.Started?.TrySetResult(); else s.Started?.TrySetException(new Exception("session didn't start"));
        }
    }

    void InventoryOffer(GridClient c, InstantMessage im)
    {
        var fromTask = im.Dialog == InstantMessageDialog.TaskInventoryOffered;
        var type = im.BinaryBucket is { Length: > 0 } b ? (AssetType)b[0] : AssetType.Unknown;
        var objectId = !fromTask && im.BinaryBucket is { Length: >= 17 } bb ? new UUID(bb, 1) : UUID.Zero;
        var typeName = AgentInventory.AssetTypeLabel(type);
        var itemName = im.Message ?? "";
        // an object's offer says "'<name>'. (<object> is located at ...)" (SL and OpenSim): the item's name is the quoted part
        if (fromTask && itemName.StartsWith('\''))
        {
            int close = itemName.LastIndexOf("'.", StringComparison.Ordinal);
            if (close < 1) close = itemName.LastIndexOf("' ", StringComparison.Ordinal);
            if (close < 1 && itemName.EndsWith('\'')) close = itemName.Length - 1;
            if (close > 1) itemName = itemName[1..close];
        }
        var mine = fromTask && Region?.PrimById(im.FromAgentID) is { } src && (State.PrimFlagsOf(src) & PrimFlags.ObjectYouOwner) != 0;
        string name, msg;
        IEnumerable<NotifyButton> buttons;
        var subs = new JsonObject
        {
            ["OBJECTFROMNAME"] = im.FromAgentName, ["OBJECTTYPE"] = typeName,
            ["NAME_SLURL"] = AgentSlurl(im.FromAgentID), ["ITEM_SLURL"] = itemName,
        };
        if (fromTask)
        {
            name = mine ? "OwnObjectGiveItem" : "ObjectGiveItem";
            msg = mine
                ? $"Your object named <nolink>{im.FromAgentName}</nolink> has given you this {typeName}: <nolink>{itemName}</nolink>"
                : $"An object named <nolink>{im.FromAgentName}</nolink> has given you this {typeName}: <nolink>{itemName}</nolink>";
            buttons = mine
                ? new[] { new NotifyButton("Keep", "Keep", 0), new NotifyButton("Discard", "Discard", 1) }
                : new[] { new NotifyButton("Keep", "Keep", 0), new NotifyButton("Discard", "Discard", 1), new NotifyButton("Mute", "Block", 2) };
        }
        else
        {
            name = "UserGiveItem";
            msg = $"{AgentSlurl(im.FromAgentID)} has given you this {typeName}: {itemName}";
            buttons = new[] { new NotifyButton("Show", "Keep", 3), new NotifyButton("Discard", "Discard", 1), new NotifyButton("Mute", "Block", 2) };
        }
        Notify.Add(name, "offer", msg, buttons,
            payload: new JsonObject
            {
                ["from_id"] = im.FromAgentID.ToString(), ["from_name"] = im.FromAgentName, ["object_id"] = objectId.ToString(),
                ["session_id"] = im.IMSessionID.ToString(), ["type"] = (int)type, ["item_name"] = itemName, ["from_task"] = fromTask,
            },
            substitutions: subs,
            respond: (button, _) =>
            {
                var keep = button is "Keep" or "Show";
                if (button == "Mute") Mutes.Add(fromTask ? im.IMSessionID : im.FromAgentID, im.FromAgentName, fromTask ? "object" : "resident", c);
                AgentInventory.AnswerOffer(c, im, type, objectId, keep);
                return Task.CompletedTask;
            });
    }

    void FriendshipOffer(GridClient c, InstantMessage im)
    {
        var hasMsg = !string.IsNullOrWhiteSpace(im.Message);
        Notify.Add(hasMsg ? "OfferFriendship" : "OfferFriendshipNoMessage", hasMsg ? "offer" : "notify",
            $"{AgentSlurl(im.FromAgentID)} is offering friendship.\n\n{im.Message}\n\n(By default, you will be able to see each other's online status.)",
            new[] { new NotifyButton("Accept", "Accept", 0), new NotifyButton("Decline", "Decline", 1) },
            payload: new JsonObject
            {
                ["from_id"] = im.FromAgentID.ToString(), ["session_id"] = im.IMSessionID.ToString(),
                ["online"] = im.Offline == InstantMessageOnline.Online, ["sender"] = im.FromAgentName,
            },
            substitutions: new JsonObject { ["NAME_SLURL"] = AgentSlurl(im.FromAgentID), ["MESSAGE"] = im.Message, ["NAME"] = im.FromAgentName },
            respond: (button, _) =>
            {
                if (button == "Accept") c.Friends.AcceptFriendship(im.FromAgentID, im.IMSessionID);
                else if (button == "Decline") c.Friends.DeclineFriendship(im.FromAgentID, im.IMSessionID);
                return Task.CompletedTask;
            });
    }

    void TeleportOffer(GridClient c, InstantMessage im)
    {
        Notify.Add("TeleportOffered", "offer",
            $"{AgentSlurl(im.FromAgentID)} has offered to teleport you to their location:\n\n“{im.Message}”",
            new[] { new NotifyButton("Teleport", "Teleport", 0), new NotifyButton("Cancel", "Cancel", 1) },
            payload: new JsonObject
            {
                ["from_id"] = im.FromAgentID.ToString(), ["lure_id"] = im.IMSessionID.ToString(),
                ["godlike"] = im.Dialog == InstantMessageDialog.GodLikeRequestTeleport, ["region_maturity"] = 0,
            },
            substitutions: new JsonObject { ["NAME_SLURL"] = AgentSlurl(im.FromAgentID), ["MESSAGE"] = im.Message, ["NAME"] = im.FromAgentName },
            respond: (button, _) =>
            {
                // a restriction that came after the offer still holds when it's answered (RLV's @tplure)
                if (button == "Teleport" && RlvActive && RlvRefused(Rlv.CanAcceptTeleportOffer(im.FromAgentID)) != null) return Task.CompletedTask;
                c.Self.TeleportLureRespond(im.FromAgentID, im.IMSessionID, button == "Teleport");
                if (button == "Teleport") LureTaken?.Invoke(im.FromAgentID, im.FromAgentName);
                return Task.CompletedTask;
            });
    }

    /// <summary>A teleport offer taken by its Teleport key (the person's, or the assistant's for them): who offered it and
    /// their name. Sojourn Access looks at where it lands her (Commands.Audience.cs). Not one RLV's @accepttp takes.</summary>
    public event Action<UUID, string>? LureTaken;

    void TeleportRequest(GridClient c, InstantMessage im)
    {
        Notify.Add("TeleportRequest", "offer",
            $"{AgentSlurl(im.FromAgentID)} is requesting to be teleported to your location.\n{im.Message}\n\nOffer a teleport?",
            new[] { new NotifyButton("Yes", "Yes", 0), new NotifyButton("No", "No", 1) },
            payload: new JsonObject { ["from_id"] = im.FromAgentID.ToString(), ["lure_id"] = im.IMSessionID.ToString() },
            substitutions: new JsonObject { ["NAME_SLURL"] = AgentSlurl(im.FromAgentID), ["MESSAGE"] = im.Message, ["NAME"] = im.FromAgentName },
            respond: (button, resp) =>
            {
                if (button == "Yes" && RlvActive && RlvRefused(Rlv.CanAcceptTeleportRequest(im.FromAgentID)) != null) return Task.CompletedTask;
                if (button == "Yes") c.Self.SendTeleportLure(im.FromAgentID, resp.Str("message") ?? "Join me");
                return Task.CompletedTask;
            });
    }

    void GroupInvite(GridClient c, InstantMessage im)
    {
        var groupId = im.FromAgentID;
        var fee = im.BinaryBucket is { Length: >= 4 } b ? (b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]) : 0;
        Notify.Add("JoinGroup", "offer", im.Message ?? "",
            new[] { new NotifyButton("Join", "Join", 0), new NotifyButton("Decline", "Decline", 1), new NotifyButton("Info", "Info", 2) },
            payload: new JsonObject
            {
                ["transaction_id"] = im.IMSessionID.ToString(), ["group_id"] = groupId.ToString(), ["name"] = im.FromAgentName,
                ["message"] = im.Message, ["fee"] = fee, ["use_offline_cap"] = false,
            },
            substitutions: new JsonObject { ["MESSAGE"] = im.Message },
            respond: (button, _) =>
            {
                if (button == "Join" && fee > 0)
                    ConfirmInviteFee(c, groupId, im.IMSessionID, fee);   // the viewer asks again before paying
                else if (button is "Join" or "Decline")
                    c.Self.GroupInviteRespond(groupId, im.IMSessionID, button == "Join");
                return Task.CompletedTask;
            });
    }

    /// <summary>The viewer's send_join_group_response for an invitation with a fee: JoinGroupCanAfford, then accept
    /// (Join) or decline (Cancel).</summary>
    void ConfirmInviteFee(GridClient c, UUID groupId, UUID sessionId, int fee)
    {
        Notify.Add("JoinGroupCanAfford", "alertmodal", $"Joining this group costs L${fee}.\nDo you wish to proceed?",
            new[] { new NotifyButton("OK_okcancelbuttons", "Join", 0, true), new NotifyButton("Cancel_okcancelbuttons", "Cancel", 1) },
            payload: new JsonObject { ["group_id"] = groupId.ToString(), ["transaction_id"] = sessionId.ToString(), ["fee"] = 0 },
            substitutions: new JsonObject { ["COST"] = fee.ToString() },
            respond: (button, _) =>
            {
                c.Self.GroupInviteRespond(groupId, sessionId, button == "OK_okcancelbuttons");
                return Task.CompletedTask;
            });
    }

    void FriendNotice(FriendInfo f, bool online)
    {
        // at login the friends list's names can still be empty: "is online" with no one before it (2026-10-27). Ask for
        // the name first, briefly; a notice a moment late beats one that doesn't say who.
        if (string.IsNullOrWhiteSpace(f.Name) && Names.DisplayName(f.UUID) is null && Client is { } c)
        {
            _ = Task.Run(async () =>
            {
                try { await Names.ResolveAsync(c, new[] { f.UUID }, TimeSpan.FromSeconds(4)); }
                catch (Exception e) { Log.LogDebug(e, "friend's name"); }
                PostFriendNotice(f, online);
            });
            return;
        }
        PostFriendNotice(f, online);
    }

    void PostFriendNotice(FriendInfo f, bool online)
    {
        var name = Names.DisplayName(f.UUID) is { Length: > 0 } dn ? dn
            : !string.IsNullOrWhiteSpace(f.Name) ? f.Name : "A friend";
        Notify.Add("FriendOnlineOffline", "notifytip", $"<nolink>{name}</nolink> is {(online ? "Online" : "Offline")}", Notifications.None,
            payload: new JsonObject { ["FROM_ID"] = f.UUID.ToString() },
            substitutions: new JsonObject { ["NAME"] = name, ["STATUS"] = online ? "Online" : "Offline" });
    }

    // ---------- dialogs, questions, urls, alerts ----------

    void OnScriptDialog(GridClient c, ScriptDialogEventArgs e)
    {
        if (Mutes.IsMuted(e.ObjectID, e.ObjectName, e.OwnerID)) return;
        var group = string.IsNullOrEmpty(e.FirstName);
        var owner = group ? e.LastName : $"{e.FirstName} {e.LastName}".Trim();
        // antispam: by the object, and by its owner (a linkset of prims each sending one counts together)
        bool mineDialog = e.OwnerID == c.Self.AgentID;
        if (Safety.Spam(Safety.Queue.Dialog, e.ObjectID, e.ObjectName, mineDialog) || Safety.Spam(Safety.Queue.Dialog, e.OwnerID, owner, mineDialog)) return;
        var buttons = new List<NotifyButton>
        {
            new("Client_Side_Mute", "Block", -2), new("Client_Side_Ignore", "Ignore", -1),
        };
        var labels = e.ButtonLabels.Count == 0 ? new List<string> { "OK" } : e.ButtonLabels;
        for (var i = 0; i < labels.Count; i++) buttons.Add(new NotifyButton(labels[i], labels[i], i, Dynamic: true));
        var message = group
            ? $"<nolink>{owner}</nolink>'s '<nolink>{e.ObjectName}</nolink>'\n{e.Message}"
            : $"{owner}'s '<nolink>{e.ObjectName}</nolink>'\n{e.Message}";
        var payload = new JsonObject
        {
            ["sender"] = e.ObjectID.ToString(), ["object_id"] = e.ObjectID.ToString(),
            ["chat_channel"] = e.Channel, ["object_name"] = e.ObjectName, ["owner_id"] = e.OwnerID.ToString(),
        };
        // ours, beside the viewer's payload: the buttons as viewers show them (the form keeps the script's order, whose
        // first three are the bottom row), so a caller can speak of the menu as the person sees or hears it
        if (labels is not ["!!llTextBox!!"])
            payload["rows"] = new JsonArray(ScriptMenus.Rows(labels.Count)
                .Select(r => (JsonNode)new JsonArray(r.Select(i => (JsonNode)labels[i]).ToArray())).ToArray());
        Notify.Add(group ? "ScriptDialogGroup" : "ScriptDialog", "notify", message, buttons,
            payload: payload,
            substitutions: new JsonObject
            {
                ["TITLE"] = e.ObjectName, ["MESSAGE"] = e.Message, [group ? "GROUPNAME" : "NAME"] = owner,
            },
            key: "dialog:" + e.ObjectID,
            respond: (button, resp) =>
            {
                if (button is null or "Client_Side_Ignore") return Task.CompletedTask;
                if (button == "Client_Side_Mute")
                {
                    Mutes.Add(e.ObjectID, e.ObjectName, "object", c);
                    return Task.CompletedTask;
                }
                var index = labels.IndexOf(button);
                var text = button;
                if (button == "!!llTextBox!!")
                    text = resp[button] is JsonValue v && v.TryGetValue<string>(out var typed) ? typed : "";
                c.Self.ReplyToScriptDialog(e.Channel, Math.Max(0, index), text, e.ObjectID);
                return Task.CompletedTask;
            });
    }

    /// <summary>A script asks for permissions (process_script_question). One from an experience (the packet's
    /// Experience block) is the viewer's ScriptQuestionExperience: yes joins the experience (the region records it, and
    /// its scripts ask no more where it runs), and it can be blocked outright.</summary>
    void OnScriptQuestion(GridClient c, PacketReceivedEventArgs pe)
    {
        if (pe.Packet is not global::LibreMetaverse.Packets.ScriptQuestionPacket p) return;
        var sim = pe.Simulator;
        var taskId = p.Data.TaskID;
        var itemId = p.Data.ItemID;
        var objectName = Utils.BytesToString(p.Data.ObjectName);
        var ownerName = Utils.BytesToString(p.Data.ObjectOwner);
        var asked = (ScriptPermission)p.Data.Questions;
        var experience = p.Experience?.ExperienceID ?? UUID.Zero;
        // OpenSim has no experiences: SOJOURN_TEST_EXPERIENCE=<id> makes its questions come from one (tests only)
        if (experience == UUID.Zero && UUID.TryParse(Environment.GetEnvironmentVariable("SOJOURN_TEST_EXPERIENCE") ?? "", out var testExperience))
            experience = testExperience;
        if (Mutes.IsMuted(taskId, objectName)) return;
        if (Safety.Spam(Safety.Queue.Dialog, taskId, objectName)) return;   // antispam (the question names no owner id)
        // what will animate me named, for when it does (someone else's HUD never comes into view)
        if ((asked & ScriptPermission.TriggerAnimation) != 0) Anims.Asked(taskId, objectName, ownerName);
        // RLV: attach and teleport taken out while locked; everything granted at once under @acceptpermission
        var (rlvLeft, rlvGranted) = RlvQuestion(c, sim, itemId, taskId, asked, objectName);
        if (rlvGranted) return;
        if (rlvLeft != asked && rlvLeft == ScriptPermission.None) { c.Self.ScriptQuestionReply(sim, itemId, taskId, ScriptPermission.None); return; }
        asked = rlvLeft;
        // the same script asking the same again while its question waits (a ski ball's attach asked three times over its
        // menu, and the tester's number keys went to the wrong one): the one waiting answers it
        var questionKey = $"question:{taskId}:{itemId}:{(int)asked}";
        if (Notify.Waiting(questionKey)) return;
        var questions = string.Join("\n", PermissionLines(asked));
        var payload = new JsonObject
        {
            ["task_id"] = taskId.ToString(), ["item_id"] = itemId.ToString(), ["sender"] = taskId.ToString(),
            ["questions"] = (int)asked, ["object_name"] = objectName, ["owner_name"] = ownerName,
        };
        var subs = new JsonObject { ["OBJECTNAME"] = objectName, ["NAME"] = ownerName, ["QUESTIONS"] = questions };
        Task Respond(string? button, JsonObject response)
        {
            var grant = button == "Yes" ? asked : ScriptPermission.None;
            c.Self.ScriptQuestionReply(sim, itemId, taskId, grant);
            if (button == "Mute") c.Self.UpdateMuteListEntry(MuteType.Object, taskId, objectName);
            if (button == "BlockExperience" && experience != UUID.Zero)
                _ = c.Self.SetExperiencePermissionAsync(experience, "Block").ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            return Task.CompletedTask;
        }
        // only animating, and the person has said yes to that by itself (Rejects.AutoGrantAnimation): granted, and said
        if (experience == UUID.Zero && asked == ScriptPermission.TriggerAnimation && Rejects.AutoGrantAnimation)
        {
            c.Self.ScriptQuestionReply(sim, itemId, taskId, asked);
            Notify.Add("ScriptQuestionAutoGranted", "notifytip",
                $"'<nolink>{objectName}</nolink>', an object owned by '{ownerName}', may animate you: animation permission is given by itself.",
                Notifications.None, payload: payload, substitutions: subs);
            return;
        }
        if (experience == UUID.Zero)
        {
            Notify.Add("ScriptQuestion", "notify",
                $"'<nolink>{objectName}</nolink>', an object owned by '{ownerName}', would like to:\n\n{questions}\nIs this OK?",
                new[] { new NotifyButton("Yes", "Yes", 0), new NotifyButton("No", "No", 1), new NotifyButton("Mute", "Block", 2) },
                payload: payload, substitutions: subs, respond: Respond, key: questionKey);
            return;
        }
        // the experience's name first, as the viewer does (LLExperienceCache), briefly
        _ = Task.Run(async () =>
        {
            string? name = null;
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var info = await c.Self.GetExperienceInfoAsync(new[] { experience }, cts.Token);
                if (info?.Experiences?.FirstOrDefault(x => x.PublicID == experience || x.ExperienceID == experience) is { Name: { Length: > 0 } n }) name = n;
            }
            catch { }
            payload["experience"] = experience.ToString();
            payload["experience_name"] = name ?? "";
            subs["EXPERIENCE"] = name ?? "an experience";
            Guard("question", () => Notify.Add("ScriptQuestionExperience", "notify",
                $"'<nolink>{objectName}</nolink>', an object owned by '{ownerName}', requests your participation in the experience:\n\n{name ?? "(its name didn't come)"}\n\n" +
                "Once permission is granted you will not see this message again for this experience unless it is revoked from the experience profile.\n\n" +
                $"Scripts associated with this experience will be able to do the following on regions where the experience is active:\n\n{questions}\nIs this OK?",
                new[]
                {
                    new NotifyButton("Yes", "Yes", 0), new NotifyButton("No", "No", 1),
                    new NotifyButton("BlockExperience", "Block experience", 3), new NotifyButton("Mute", "Block object", 2),
                },
                payload: payload, substitutions: subs, respond: Respond, key: questionKey));
        });
    }

    static IEnumerable<string> PermissionLines(ScriptPermission p)
    {
        var lines = new (ScriptPermission Flag, string Text)[]
        {
            (ScriptPermission.Debit, "Take Linden dollars (L$) from you"),
            (ScriptPermission.TakeControls, "Act on your control inputs"),
            (ScriptPermission.RemapControls, "Remap your control inputs"),
            (ScriptPermission.TriggerAnimation, "Animate your avatar"),
            (ScriptPermission.Attach, "Attach to your avatar"),
            (ScriptPermission.ReleaseOwnership, "Release ownership and become public"),
            (ScriptPermission.ChangeLinks, "Link and delink from other objects"),
            (ScriptPermission.ChangeJoints, "Add and remove joints with other objects"),
            (ScriptPermission.ChangePermissions, "Change its permissions"),
            (ScriptPermission.TrackCamera, "Track your camera"),
            (ScriptPermission.ControlCamera, "Control your camera"),
            (ScriptPermission.Teleport, "Teleport you"),
        };
        foreach (var (flag, text) in lines) if ((p & flag) != 0) yield return text;
    }

    void OnLoadUrl(LoadUrlEventArgs e)
    {
        // blocked objects and their owners offer no pages (process_load_url), and antispam counts them as menus
        if (Mutes.IsMuted(e.ObjectID, e.ObjectName, e.OwnerIsGroup ? UUID.Zero : e.OwnerID)) return;
        bool mine = e.OwnerID == AgentId;
        if (Safety.Spam(Safety.Queue.Dialog, e.ObjectID, e.ObjectName, mine) || Safety.Spam(Safety.Queue.Dialog, e.OwnerID, e.ObjectName, mine)) return;
        Notify.Add("LoadWebPage", "notify",
            $"Load web page {e.URL} ?\n\n{e.Message}\n\nFrom object: <nolink>{e.ObjectName}</nolink>, owner: {AgentSlurl(e.OwnerID)}",
            new[] { new NotifyButton("Gotopage", "Go to page", 0), new NotifyButton("Cancel", "Cancel", 1) },
            payload: new JsonObject
            {
                ["object_id"] = e.ObjectID.ToString(), ["owner_id"] = e.OwnerID.ToString(), ["owner_is_group"] = e.OwnerIsGroup,
                ["object_name"] = e.ObjectName, ["message"] = e.Message, ["url"] = e.URL,
            },
            substitutions: new JsonObject { ["URL"] = e.URL, ["MESSAGE"] = e.Message, ["OBJECTNAME"] = e.ObjectName },
            // "Go to page" opens it in the client's own page view when it has one (OpenWebPage); a headless resident has
            // no browser, and the URL is in the payload
            respond: (button, _) =>
            {
                if (button == "Gotopage") OpenWebPage?.Invoke(new WebPageOffer(e.URL, e.ObjectID, e.ObjectName, e.OwnerID, e.OwnerIsGroup, e.Message));
                return Task.CompletedTask;
            });
    }

    /// <summary>A web page an object offered (llLoadURL) that the person chose to open: the client shows it.</summary>
    public Action<WebPageOffer>? OpenWebPage { get; set; }

    /// <summary>Set by an op that waits for the region's answer as an alert (setHome).</summary>
    internal TaskCompletionSource<string>? LastAlert;

    volatile Func<string, bool>[] _alertClaims = [];

    /// <summary>Something of the host's that may answer a region notice itself (true: it did, and the notice stays
    /// off the feed): building by hand takes the refusals that answer its own drag.</summary>
    public void ClaimAlerts(Func<string, bool> claim)
    {
        lock (_alertClaimsLock) _alertClaims = [.. _alertClaims, claim];
    }

    readonly object _alertClaimsLock = new();

    void OnAlert(GridClient c, AlertMessageEventArgs e)
    {
        var msg = e.Message ?? "";
        State.LastAlert = (DateTime.UtcNow, msg);
        if (msg.StartsWith("RESTART_X_MINUTES") || msg.StartsWith("RESTART_X_SECONDS"))
        {
            var minutes = msg.StartsWith("RESTART_X_MINUTES");
            var n = e.ExtraParams is { } x && x.ContainsKey(minutes ? "MINUTES" : "SECONDS") ? x[minutes ? "MINUTES" : "SECONDS"].AsString() : "?";
            var region = c.Network.CurrentSim?.Name ?? "";
            Notify.Add(minutes ? "RegionRestartMinutes" : "RegionRestartSeconds", "notify",
                $"The region \"{region}\" will restart in {n} {(minutes ? "minutes" : "seconds")}. If you stay in this region you will be logged out.",
                Notifications.Ok, substitutions: new JsonObject { ["NAME"] = region, [minutes ? "MINUTES" : "SECONDS"] = n });
            return;
        }
        // the region's word that its autopilot stopped: our own walks cancel it as they arrive or go round (a press of
        // forward), and Second Life answers each with this, named, in the person's language (the blind tester heard
        // "Autopilot canceled" after nearly every walk); OpenSim's comes as the bare key
        if (msg == "AUTOPILOT_CANCELED" || e.NotificationId == "AutopilotCanceled")
        {
            Log.LogInformation("the region's autopilot stopped (its notice not shown)");
            return;
        }
        if (msg.StartsWith('/')) msg = msg[1..];  // the viewer shows these without the slash
        LastAlert?.TrySetResult(msg);
        foreach (var claim in _alertClaims)
            if (claim(msg)) return;
        var name = string.IsNullOrEmpty(e.NotificationId) ? "SystemMessageTip" : e.NotificationId!;
        Notify.Add(name, "notifytip", msg, Notifications.None, substitutions: new JsonObject { ["MESSAGE"] = msg });
    }

    // ---------- teleports, region changes ----------

    /// <summary>When a teleport last started or went on (TeleportStart/Progress), Environment.TickCount64: the region
    /// stands a seated avatar up before it moves her (Sojourn Access's "You're off ..." waits it out).</summary>
    public long TeleportSeenAt => Interlocked.Read(ref _teleportSeenAt);
    long _teleportSeenAt = long.MinValue / 2;

    void OnTeleport(TeleportEventArgs e)
    {
        if (e.Status is TeleportStatus.Start or TeleportStatus.Progress) Interlocked.Exchange(ref _teleportSeenAt, Environment.TickCount64);
        switch (e.Status)
        {
            case TeleportStatus.Finished:
                // what scripts hold isn't forgotten here: an attachment's take travels with her and no region sends it
                // again (the blind tester's tour HUDs), and the viewer zeroes its counts only at
                // its start (LLAgent's constructor); a seat's take ends as it stands her up for the teleport. A reset
                // here had a worn weapon's or golf club's click refused by walk mode's Enter after any teleport
                LogControlsKept();
                Events.Log("LLTeleport", new JsonObject { ["success"] = true });
                break;
            case TeleportStatus.Failed:
            case TeleportStatus.Cancelled:
                // a refusal from the grid was noticed already, from the message itself (TeleportWatch); this event
                // still covers LibreMetaverse's own failures (a region name it couldn't look up, a lost connection)
                TeleportRefused(TeleportWatch.Plain(e.Message));
                break;
        }
    }

    /// <summary>When she came into the region she's in, by login, teleport or crossing (Environment.TickCount64): what's in
    /// it goes on arriving for a while after.</summary>
    public long RegionSince => Interlocked.Read(ref _regionSince);
    long _regionSince = long.MinValue / 2;

    void OnRegionChanged(GridClient c, SimChangedEventArgs e)
    {
        Interlocked.Exchange(ref _regionSince, Environment.TickCount64);
        Ears.Arrived();
        Log.LogInformation("now in {Region}", c.Network.CurrentSim?.Name);
        if (c.Network.CurrentSim is { } sim) Camera.ResetFor(sim);
    }

    // ---------- money ----------

    void OnMoney(GridClient c, MoneyBalanceReplyEventArgs e)
    {
        _balanceKnown = true;
        var ti = e.TransactionInfo;
        var amount = ti?.Amount ?? 0;
        if (amount == 0 && (e.TransactionID == UUID.Zero || string.IsNullOrEmpty(e.Description))) return;
        var ev = new JsonObject
        {
            ["event"] = "money",
            ["balance"] = e.Balance,
            ["transaction_id"] = e.TransactionID.ToString(),
            ["desc"] = e.Description,
        };
        if (ti is not null)
        {
            var me = c.Self.AgentID;
            ev["type"] = ti.TransactionType;
            ev["amount"] = ti.Amount;
            ev["source_id"] = ti.SourceID.ToString();
            ev["dest_id"] = ti.DestID.ToString();
            ev["source_group"] = ti.IsSourceGroup;
            ev["dest_group"] = ti.IsDestGroup;
            ev["item"] = ti.ItemDescription;
            ev["dir"] = ti.DestID == me ? "in" : ti.SourceID == me ? "out" : "";
        }
        Events.Log("TesselEvents", ev);
    }

    // ---------- objects: properties, created objects ----------

    /// <summary>Names an object, and leaves its name to be asked again. The region doesn't tell the one naming it, and an
    /// answer already on its way has the name before: a box just made and named stayed "Object" in Access's Objects for five
    /// minutes, F5 or not, when its name happened to be asked in between (2026-12-21).</summary>
    public void SetObjectName(Simulator sim, Primitive p, string name)
    {
        if (Client is not { } c) return;
        if (World.Region(GridKey, sim.Handle) is { } world)
        {
            var meta = world.PropsMeta.GetOrAdd(p.ID, _ => new PropsMeta());
            meta.Named = name;
            meta.FetchedAt = meta.RequestedAt = DateTime.MinValue;
        }
        c.Objects.SetName(sim, p.LocalID, name);
    }

    void OnProperties(Simulator sim, Primitive.ObjectProperties props, bool full)
    {
        var world = World.Region(GridKey, sim.Handle);
        if (world is not null)
        {
            var meta = world.PropsMeta.GetOrAdd(props.ObjectID, _ => new PropsMeta());
            // an answer from before we named it: asked once more (once, as a name can be refused or cut short)
            bool before = meta.Named is { } named && props.Name != named;
            meta.Named = null;
            if (before) Client?.Objects.RequestObjectPropertiesFamily(sim, props.ObjectID);
            else meta.FetchedAt = DateTime.UtcNow;
            if (full) meta.Full = true;
        }
        if (State.PropsRequested.TryRemove(props.ObjectID, out _))
        {
            PropsMeta? m = null;
            var known = world?.PropsMeta.TryGetValue(props.ObjectID, out m) ?? false;
            var ev = ObjectViews.PropsJson(props, known && m!.Full, m?.Created ?? 0);
            ev["event"] = "object_properties";
            ev["id"] = props.ObjectID.ToString();
            Events.Log("TesselEvents", ev);
        }
    }

    void OnObjectUpdate(GridClient c, PrimEventArgs e)
    {
        var p = e.Prim;
        // Full updates set this agent's flags in the block event (synchronously, before the shared prim can be
        // rewritten by another session); this event can run later on another thread, so only fill in a gap here.
        State.Flags.TryAdd((e.Simulator.Handle, p.LocalID), p.Flags);
        var flags = State.PrimFlagsOf(p);
        // (ObjectUpdate's OwnerID is only filled for objects with a sound; ownership is in this agent's flags)
        if ((flags & PrimFlags.CreateSelected) != 0 && (flags & PrimFlags.ObjectYouOwner) != 0 && p.ParentID == 0 && !e.IsAttachment)
            Build.OnCreateSelected(c, p);
    }
}

/// <summary>A web page offered by an object (llLoadURL): what it is and who offered it.</summary>
public sealed record WebPageOffer(string Url, UUID ObjectId, string ObjectName, UUID OwnerId, bool OwnerIsGroup, string Message);
