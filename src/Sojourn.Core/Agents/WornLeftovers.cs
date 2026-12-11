using LibreMetaverse;
using Microsoft.Extensions.Logging;

namespace Sojourn.Core.Agents;

/// <summary>
/// When something I wear comes off (taken off, detached by its own script, a sled or a tour's thing that had attached
/// itself), what it left playing on me is stopped after a short grace, as <see cref="SeatLeftovers"/> does for a seat. The
/// viewer means to (LLVOAvatarSelf::detachObject's stopMotionFromSource), though it looks the thing itself up by its
/// inventory item's id where animations are listed by the object's, so in practice only its child prims' are. A snow sled
/// that had attached itself to a blind tester left its pose on her when it came off, through a teleport and a seat
/// (2026-12-10). Nothing is revoked: what's off has no permissions left, and one thought off wrongly (an AO) keeps its own.
/// Claude Opus 5.5, 2026-12-10.
/// </summary>
public sealed class WornLeftovers(AgentSession s)
{
    /// <summary>Things that stop their own animations as they come off do it within this.</summary>
    static readonly TimeSpan Grace = TimeSpan.FromSeconds(1.5);
    const int Tries = 2;

    /// <summary>A prim worn by me that animates me: what it's part of, the region it was last seen worn in, since when it's
    /// been off (null: worn, or not known here), and how often what it left has been stopped.</summary>
    sealed record Worn(string Name, ulong Region, DateTime? Off = null, int Stopped = 0);

    readonly Dictionary<UUID, Worn> _worn = new();
    double _acc;

    /// <summary>On the session's clock (10 Hz); looks four times a second.</summary>
    public void Tick(GridClient c, double dt)
    {
        _acc += dt;
        if (_acc < 0.25) return;
        _acc = 0;
        var me = c.Self.AgentID;
        if (s.Region is not { } w || w.AvatarById(me) is null || !s.Anims.KnowsSources()) return;
        // (leaving a region takes what I wear from it, and the next one sends it again a while after me: there, a thing is
        // off only once it's been seen on)
        bool leaving = c.Self.IsCrossing() || Environment.TickCount64 - s.TeleportSeenAt < 15_000;
        var t = DateTime.UtcNow;
        var playing = s.Anims.Now().Where(p => p.Source != UUID.Zero && p.Source != me).ToLookup(p => p.Source, p => p.Id);
        foreach (var gone in _worn.Keys.Where(k => !playing.Contains(k)).ToList()) _worn.Remove(gone);
        foreach (var from in playing)
        {
            var known = _worn.GetValueOrDefault(from.Key);
            if (w.PrimById(from.Key) is { } prim && SelfAnimations.WornByMe(w, prim, me))
            {
                var name = s.Objects.RootOf(w, prim).Properties?.Name is { Length: > 0 } n ? n : known?.Name ?? "";
                if (known is not { Off: null, Stopped: 0 } || known.Region != w.Handle || known.Name != name) _worn[from.Key] = new(name, w.Handle);
                continue;
            }
            if (known == null || known.Region != w.Handle || known.Stopped >= Tries) continue;
            if (leaving || known.Off == null) { _worn[from.Key] = known with { Off = leaving ? null : t }; continue; }
            if (t - known.Off < Grace) continue;
            var ids = from.Distinct().ToList();
            c.Self.Animate(ids.ToDictionary(x => x, _ => false), true);
            _worn[from.Key] = known with { Off = t, Stopped = known.Stopped + 1 };
            s.Log.LogInformation("{Thing} came off: stopped the {N} animation{S} it left on me{Again}", known.Name.Length > 0 ? known.Name : "something worn",
                ids.Count, ids.Count == 1 ? "" : "s", known.Stopped > 0 ? ", again" : "");
        }
    }
}
