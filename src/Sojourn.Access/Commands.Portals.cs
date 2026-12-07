using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LibreMetaverse;
using Sojourn.Core;
using Sojourn.Core.World;

namespace Sojourn.Access;

/// <summary>
/// Walking into a portal (Claude Opus 5.5, 2026-12-04). A walk to a thing stops 1.5 m short of it, or beside it where
/// it's solid ("as near as the way goes"), which suits a door or a chair; but a portal that sends people on when they
/// walk into it is then never touched. The blind tester reached them only by walking at them again and again; at a
/// Christmas region's portal (solid, its left click touch) three walks each ended 2 m short. So a walk to a portal goes
/// on into it until it sends her, and says so plainly:
/// - What counts (PortalOf): a name that says so (portal, teleport, teleporter, TP, stargate; not a sign, a board, a
///   HUD, a vendor or a menu named for one), or volume detect, which is what marks a thing made to be walked into; and
///   no more than 6 m across from its middle (bigger is a building or a place, not a doorway). Whether a portal sends
///   people on by walking in or by a touch can't be told from outside: scripts' collision handlers show no flag, and a
///   touch handler can be there either way. So stepping in comes first, as it's harmless, and the touch is left to her.
/// - How: the walk there as any walk, its opening line "Walking 12 metres into X." and its own end not said; then a
///   step in, the region's autopilot straight at its middle at her height (at least 1.4 m out from her: from a standstill
///   Second Life's autopilot doesn't move her for less), pressed for 2 s once she's at its middle or held against it,
///   let go, and waited for 3 s more. A teleport heard meanwhile (any, not her own: TeleportWatch.LastHeard) ends it
///   quietly, and the arrival is said as for any teleport ("Arrived in Bay City."); so does a question or a menu from it
///   (Second Life's walk-in portals teleport by an experience, which asks the first time), which is then read out.
///   Nothing: "Walked into X, but it didn't send you anywhere. Touch is worth a try." (or sitting on it, by its left
///   click; neither when nothing of it takes touches). Touching it isn't done for her: a touch is a second action on
///   someone's thing, with what it does varying (a menu, a landmark, a pay window, a group invite), and she has it a key
///   away in the same menu as Walk to.
/// Walk into (2026-12-06), asked for by name: Walk into on a thing, `//go into NAME`, the assistant's go with how "into",
/// the same step into anything up to 6 m across (a candycane at a club breaks when walked into, and the blind tester's
/// walks and the assistant's each stopped 2 m short of it). It ends saying she walked into it, or that it's gone, with
/// nothing of being sent anywhere unless its name says portal.
/// Every walk, a portal's or not, ends quietly on a teleport that isn't its own (WatchAway): until then one on the way
/// (a portal not known for one) or an offer taken meanwhile left the walk going on from wherever she landed, and
/// OpenSim's autopilot with it (StopWhereLandedAsync).
/// </summary>
public sealed partial class Commands
{
    /// <summary>A thing a walk goes into, not stopping beside it: its parts (whose question or menu ends the walk), the
    /// middle of its box seen from above, how far across it goes from that, its bottom and top, whether any of it takes
    /// touches, whether its left click sits, whether its name says portal, and why it counts (for the log).</summary>
    sealed record Portal(UUID Id, string Name, IReadOnlySet<UUID> Parts, Vector3 Middle, float Reach, float Low, float High,
        bool Touch, bool Sit, bool Named, string Why);

    static readonly Regex PortalWords = new(@"\b(portals?|portail|teleport\w*|t[eé]l[eé]port\w*|tp|stargate)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    /// <summary>A board, a sign or a HUD named for portals: touched, never walked into.</summary>
    static readonly Regex NotPortalWords = new(@"\b(signs?|boards?|huds?|vendors?|kiosks?|menus?|maps?|givers?|info|notecards?|landmarks?|posters?)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    /// <summary>Further across than this from its middle, it's a building or a place, walked to as a thing.</summary>
    const float PortalReach = 6f;

    /// <summary>The thing with this id as a portal, or null: its name says so (not a board or a sign) or it's volume
    /// detect, and it's no more than <see cref="PortalReach"/> across. <paramref name="note"/>: a thing named for one
    /// but too big is logged. <paramref name="asked"/>: she asked to walk into it, so anything counts.</summary>
    Portal? PortalOf(UUID thing, string name, bool note = false, bool asked = false)
    {
        if (_s.Region is not { } w || w.PrimById(thing) is not { } root || root.ParentID != 0) return null;
        var parts = new List<Primitive> { root };
        foreach (var (_, p) in w.Prims) if (p.ParentID == root.LocalID && !w.Avatars.ContainsKey(p.LocalID)) parts.Add(p);
        PrimFlags flags = 0;
        foreach (var p in parts) flags |= _s.State.PrimFlagsOf(p);
        bool vd = (flags & Sojourn.Session.Control.PhysicsShapes.VolumeDetect) != 0;
        bool named = PortalWords.IsMatch(name) && !NotPortalWords.IsMatch(name);
        if (!vd && !named && !asked) return null;
        if (BoxOf(w, parts) is not var (min, max)) return null;
        var middle = new Vector3((min.X + max.X) / 2, (min.Y + max.Y) / 2, (min.Z + max.Z) / 2);
        float reach = new Vector2((max.X - min.X) / 2, (max.Y - min.Y) / 2).Length();
        if (reach > PortalReach)
        {
            if (note) WalkNote(string.Create(CultureInfo.InvariantCulture, $"go: {name} counts as a portal by {(asked ? "her asking" : named ? "its name" : "its volume detect")}, but at {reach:0.0} m across from its middle it's walked to as a thing"));
            return null;
        }
        var ids = parts.Select(p => p.ID).ToHashSet();
        return new Portal(thing, name, ids, middle, reach, min.Z, max.Z, (flags & PrimFlags.Touch) != 0, root.ClickAction == ClickAction.Sit, named,
            asked && !named ? "her asking to walk into it" : named && vd ? "its name and volume detect" : named ? "its name" : "volume detect");
    }

    /// <summary>The box a linked set fills, along the region's axes (each part's box as its rotation turns it, as
    /// FootOf reckons them); null when no part can be placed.</summary>
    static (Vector3 Min, Vector3 Max)? BoxOf(RegionWorld w, List<Primitive> parts)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var p in parts)
        {
            if (!w.TryRegionPosition(p, out var at)) continue;
            var q = w.RegionRotation(p);
            float Half(float a, float b, float c) => 0.5f * (Math.Abs(a) * p.Scale.X + Math.Abs(b) * p.Scale.Y + Math.Abs(c) * p.Scale.Z);
            var half = new Vector3(
                Half(1 - 2 * (q.Y * q.Y + q.Z * q.Z), 2 * (q.X * q.Y - q.W * q.Z), 2 * (q.X * q.Z + q.W * q.Y)),
                Half(2 * (q.X * q.Y + q.W * q.Z), 1 - 2 * (q.X * q.X + q.Z * q.Z), 2 * (q.Y * q.Z - q.W * q.X)),
                Half(2 * (q.X * q.Z - q.W * q.Y), 2 * (q.Y * q.Z + q.W * q.X), 1 - 2 * (q.X * q.X + q.Y * q.Y)));
            min = Vector3.Min(min, at - half);
            max = Vector3.Max(max, at + half);
        }
        return min.X <= max.X ? (min, max) : null;
    }

    /// <summary>What took a walk away before its end, as WatchAway saw it.</summary>
    sealed class Away
    {
        /// <summary>A teleport not the walk's own was heard: it's under way or done, or refused (said by its notice).</summary>
        public volatile bool Sent;
        /// <summary>The portal walked into asked a question or sent a menu (read out as it comes).</summary>
        public volatile bool Asked;
        /// <summary>The walk has ended: the watch stops.</summary>
        public volatile bool Over;
    }

    /// <summary>Watches a walk, ten times a second, for a teleport that isn't its own (its fallback's is: one of the app's
    /// under way or ended within 1.5 s, the late TeleportStart OpenSim sends beside a TeleportLocal among it; not
    /// TeleportingSelf's 4 s, inside which a portal on the way sent her right after the test's own teleport) and, walking
    /// into a portal, a question or a menu from it: either ends the walk at once, quietly, by its token, so nothing goes
    /// on from where she lands (no let-go, which is a step forward; the region's autopilot point forgotten, so nothing
    /// sends it again). OpenSim's autopilot carries on after a teleport within the region (2026-12-04: sent by the
    /// portal, she walked back into it and was sent again; taking an offer mid-walk, she walked on 12 m from where she
    /// landed), so once she has landed it's sent to where she stands (StopWhereLanded). A question or a menu lets go of
    /// the region's autopilot, which would otherwise push her on against it.</summary>
    Away WatchAway(CancellationTokenSource walk, Portal? portal)
    {
        var away = new Away();
        var teleports = _s.Teleports;
        var seen = teleports.LastHeard;
        long version = _s.Notify.Version;
        var before = portal != null ? _s.Notify.All.Select(n => n.Str("id")).OfType<string>().ToHashSet() : null;
        _ = Task.Run(async () =>
        {
            try
            {
                while (!away.Over && !walk.IsCancellationRequested)
                {
                    await Task.Delay(100, CancellationToken.None);
                    var heard = teleports.LastHeard;
                    if (heard > seen)
                    {
                        var prior = seen;
                        seen = heard;
                        if (OwnTeleport || Environment.TickCount64 - Interlocked.Read(ref _ownEndedAt) < 1500) continue;
                        ulong region = _ops.Client?.Network.CurrentSim?.Handle ?? 0;
                        lock (_pilotLock) _aim = null;
                        away.Sent = true;
                        WalkNote($"go: a teleport heard mid-walk{(portal != null ? $" into {portal.Name}" : "")}, not the walk's own: the walk ends there");
                        walk.Cancel();
                        await StopWhereLandedAsync(region, prior);
                        return;
                    }
                    if (portal == null || _s.Notify.Version == version) continue;
                    version = _s.Notify.Version;
                    if (AskedBy(portal, before!) is not { } kind) continue;
                    away.Asked = true;
                    WalkNote($"go: {portal.Name} sent a {kind}: the walk into it ends there");
                    walk.Cancel();
                    CancelAutoPilot();
                    return;
                }
            }
            catch (Exception e) { WalkNote($"go: watching for a teleport: {e.GetType().Name}: {e.Message}"); }
        });
        return away;
    }

    /// <summary>After a teleport ended a walk: the region's autopilot sent to where she landed in the region she was in (the
    /// TeleportLocal's own position; or, 5 s on with none, where she stands: a refusal leaves her where she was, pushed on
    /// against the portal), which ends it without the step a let-go is (CancelAutoPilot), and brings her back to the
    /// landing if it has walked her on meanwhile. On OpenSim it had (sent where she stood half a second after the
    /// landing, she was 3.6 m on toward the portal; sent to the first position heard 2 m from the portal, that was
    /// carried on from before the jump, 7 m short of the landing, and she walked back to it). Not where a walk since has
    /// sent it, nor after a teleport to another region, which doesn't carry the old one's autopilot on. Whether Second
    /// Life's carries on over a teleport isn't known; there it's a point she's at already, which its autopilot doesn't
    /// move her for. <paramref name="since"/>: the watch's last teleport news before this one (UTC).</summary>
    async Task StopWhereLandedAsync(ulong region, DateTime since)
    {
        if (_ops.Client is not { } c) return;
        var teleports = _s.Teleports;
        Vector3? landed = null;
        long until = Environment.TickCount64 + 5000;
        while (landed == null && Environment.TickCount64 < until)
        {
            if (c.Network.CurrentSim?.Handle != region || teleports.LastFinish.At > since) return;
            if (teleports.LastLocal is { } l && l.At > since) landed = l.Pos;
            else await Task.Delay(50, CancellationToken.None);
        }
        if (c.Network.CurrentSim is not { } sim || sim.Handle != region || c.Self.SittingOn != 0) return;
        var to = landed ?? c.Self.SimPosition;
        lock (_pilotLock)
        {
            if (_aim != null) return;
            Utils.LongToUInts(sim.Handle, out var rx, out var ry);
            c.Self.AutoPilot(rx + (double)to.X, ry + (double)to.Y, to.Z);
        }
        WalkNote(string.Create(CultureInfo.InvariantCulture, $"go: after the teleport, the region's autopilot sent to {(landed != null ? "where it landed her" : "where she stands, no landing heard")} ({to.X:0.00},{to.Y:0.00},{to.Z:0.00}); she's {Flat(c.Self.SimPosition, to):0.0} m from it"));
    }

    /// <summary>A question or a menu from the portal (any of its parts, or by its name) since <paramref name="before"/>:
    /// "question" or "menu", or null.</summary>
    string? AskedBy(Portal p, HashSet<string> before)
    {
        foreach (var n in _s.Notify.All)
        {
            if (n.Str("id") is not { } id || before.Contains(id)) continue;
            var kind = n.Str("name") switch
            {
                "ScriptQuestion" or "ScriptQuestionExperience" => "question",
                "ScriptDialog" or "ScriptDialogGroup" => "menu",
                _ => null,
            };
            if (kind == null || n["payload"] is not JsonObject pl) continue;
            if (UUID.TryParse(pl.Str("sender") ?? "", out var from) && p.Parts.Contains(from) || pl.Str("object_name") == p.Name) return kind;
        }
        return null;
    }

    /// <summary>The flow a portal's approach runs in holds back the lines this returns true for (the constructor's
    /// _say): only its own, as an AsyncLocal flows into what it awaits and starts, and not out.</summary>
    readonly AsyncLocal<Func<string, bool>?> _hold = new();

    /// <summary>A walk into a portal: there as any walk (RouteAsync, said "Walking 12 metres into X."), its own end held
    /// back, then stepped into where it ended near enough (StepInAsync); a walk that ended far from it (a portal up on a
    /// stage with no steps, something in the way) says its end as any walk does. True once a teleport has taken her.</summary>
    async Task<bool> IntoAsync(Portal p, Vector3 target, string what, double stop, string tpHint, CancellationToken ct,
        (float Z, float Reach)? foot, Away away)
    {
        ulong origin = _ops.Client?.Network.CurrentSim?.Handle ?? 0;
        WalkNote(string.Create(CultureInfo.InvariantCulture,
            $"go: into {what}, {(p.Named ? "a portal " : "")}by {p.Why}: its middle {p.Middle.X:0.00},{p.Middle.Y:0.00}, {p.Reach:0.0} m across from it, from {p.Low:0.00} to {p.High:0.00} high{(p.Touch ? "; takes touches" : "")}{(p.Sit ? "; its left click sits" : "")}"));
        string? held = null;
        var was = _hold.Value;
        _hold.Value = line => line.StartsWith("Finished walking", StringComparison.Ordinal) && (held = line) != null;
        bool reached;
        try { reached = await RouteAsync(target, what, stop, tpHint, ct, foot: foot, into: true); }
        finally { _hold.Value = was; }
        if (away.Sent) return true;
        if (away.Asked || ct.IsCancellationRequested) return false;
        // near enough to step in: across, within its reach and a couple of metres; up and down, her middle between just
        // under its bottom and a little over its top
        if (!reached || MeIn(origin) is not { } here || Flat(here, p.Middle) > p.Reach + 2.5f || here.Z < p.Low + 0.3f || here.Z > p.High + 1.5f)
        {
            if (MeIn(origin) is { } at)
                WalkNote(string.Create(CultureInfo.InvariantCulture, $"go: into {what}: not stepped into, the walk {(reached ? "ended" : "ended short")} at {at.X:0.00},{at.Y:0.00},{at.Z:0.00}, {Flat(at, p.Middle):0.0} m from its middle"));
            if (held != null) _say(held);
            return false;
        }
        // someone between her and it (arrivals stand in front of a hub's portals): not pushed through, as no walk goes
        // through people (Commands.WalkPeople.cs)
        if (HeedPeople && Others(UUID.Zero).Where(o => Math.Abs(o.Pos.Z - here.Z) < 2 && ToLine(here, p.Middle, o.Pos) < o.R + 0.3f)
                .OrderBy(o => Flat(o.Pos, here)).FirstOrDefault() is { Id: var someone } && someone != UUID.Zero)
        {
            WalkNote($"go: into {what}: not stepped into, someone between her and it");
            _say($"Stopped short of {what}: {await InWayAsync(someone, p.Middle)}.");
            return false;
        }
        return await StepInAsync(p, what, ct, origin, away);
    }

    /// <summary>How near its middle she's in it (a volume detect one, walked through), how long no nearer once going is
    /// held against it (a solid one), how long she's pressed in before being let go, and how long from getting in a
    /// teleport is waited for. Its script answers a touch of it at once; a teleport by an experience starts within a
    /// second or two on a busy region.</summary>
    const float InMiddle = 0.35f;
    const int HeldAgainst = 1000, PressFor = 2000, SendWait = 5000;

    /// <summary>The step in: the region's autopilot straight at its middle (AimFor's 1.4 m at least, the same line),
    /// at her height, until she's in it or held against it, then pressed and waited on (the constants above); a
    /// teleport (true) or its question ends it quietly; otherwise said. Something not named a portal isn't waited on once
    /// she's let go, and walking into it, or its going as she did (what breaks), is done (true).</summary>
    async Task<bool> StepInAsync(Portal p, string what, CancellationToken ct, ulong origin, Away away)
    {
        if (_ops.Client is not { } c || MeIn(origin) is not { } from) return false;
        var line = new Vector2(p.Middle.X - from.X, p.Middle.Y - from.Y);
        float first = line.Length();
        var aim = first >= AimAtLeast ? new Vector3(p.Middle.X, p.Middle.Y, from.Z)
            : first < 0.05f ? from : new Vector3(from.X + line.X * (AimAtLeast / first), from.Y + line.Y * (AimAtLeast / first), from.Z);
        var g = GlobalIn(aim, origin);
        AutoPilotTo(c, g.X, g.Y, g.Z, ct);
        long start = Environment.TickCount64, nearerAt = start, inAt = 0;
        long giveUp = start + 3000 + (long)(Math.Min(first, 8) * 1000);   // (getting to it, at a slow walk)
        double best = first;
        bool letGo = false, moved = false;
        string how = "";
        bool Gone() => _s.Region is { } w && w.Handle == origin && w.PrimById(p.Id) == null;
        while (true)
        {
            await Task.Delay(100, CancellationToken.None);
            if (away.Sent) return true;
            if (away.Asked || ct.IsCancellationRequested) return false;
            if (MeIn(origin) is not { } pos) continue;   // (between regions a moment)
            long now = Environment.TickCount64;
            double off = Flat(pos, p.Middle);
            if (off < best - 0.1) { best = off; nearerAt = now; moved = true; }
            if (inAt == 0)
            {
                // in it: at its middle; held against it, no nearer a second once going (from a standstill the region's
                // autopilot may wait a moment)
                if (off < InMiddle) how = "at its middle";
                else if (moved && now - nearerAt > HeldAgainst || !moved && now - start > 2500) how = "held";
                if (how.Length > 0) inAt = now;
                else if (now > giveUp) { how = "still going"; break; }
                continue;
            }
            if (!letGo && now - inAt > PressFor) { letGo = true; CancelAutoPilot(); }
            if (now - inAt > (p.Named ? SendWait : PressFor)) break;
            if (!p.Named && Gone()) break;
        }
        if (!letGo) CancelAutoPilot();
        await Task.Delay(300, CancellationToken.None);
        if (away.Sent) return true;
        if (away.Asked) return false;
        var end = MeIn(origin) ?? from;
        float at = Flat(end, p.Middle);
        // against it, or short of it with something else in the way
        bool against = at <= Math.Max(p.Reach, 0.5f) + 0.7f;
        WalkNote(string.Create(CultureInfo.InvariantCulture,
            $"go: into {what}: {(Gone() ? "gone from the region" : "not sent")}; {how} after {(inAt > 0 ? inAt - start : Environment.TickCount64 - start) / 1000.0:0.0} s, at {end.X:0.00},{end.Y:0.00},{end.Z:0.00}, {at:0.0} m from its middle ({(against ? "at it" : "short of it")}), from {first:0.0} m"));
        if (!p.Named && (against || Gone()))
        {
            _say(Gone() ? $"Walked into {what}; it's gone now." : $"Walked into {what}.");
            return true;
        }
        var tryNext = !p.Named ? "" : p.Sit ? " Sitting on it is worth a try." : p.Touch ? " Touch is worth a try." : "";
        _say(against ? $"Walked into {what}, but it didn't send you anywhere.{tryNext}"
            : $"Couldn't get into {what}: something's in the way. {what} is {_ops.Where(p.Middle) ?? Bearings.Metres(at)}.{tryNext}");
        return false;
    }
}
