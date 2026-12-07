using System.Text.RegularExpressions;
using LibreMetaverse;

namespace Sojourn.Access;

/// <summary>
/// Sat down where someone already is, said: "You're sitting right where Kestrel is." A tester's friend was sat on a
/// performer's piano stool and on a DJ (2026-12-06), and each time learned it from someone's IM. Looked at once, 2.5 s after
/// sitting (the seat's pose placed by then), whoever chose the seat. Someone on the same seat is a couple's pose or a
/// bench, and two seats both named for posing or dancing (a couple's two pose balls) are a pair: nothing said. Nor on a
/// moving seat, where a crossing can read as sitting down again. Claude Opus 5.5.
/// </summary>
public sealed partial class Commands
{
    /// <summary>Their middles this near across and up is one avatar in another: an avatar is about 0.6 m wide.</summary>
    const float SameSpot = 0.6f, SameHeight = 1.2f;

    static readonly Regex PosingWords = new(@"\b(pose\w*|\w*balls?|couples?|cuddl\w*|hugs?|kiss\w*)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public async Task SatDownAsync()
    {
        await Task.Delay(2500);
        if (_s.Region is not { } w || _ops.Client is not { } c || w.AvatarById(c.Self.AgentID) is not { ParentID: not 0 } me
            || !w.Prims.TryGetValue(me.ParentID, out var on) || !w.TryRegionPosition(me, out var at)) return;
        var seat = _s.Objects.RootOf(w, on);
        if (seat.Velocity.Length() > 0.5f) return;
        var near = Others(UUID.Zero).Where(o => Flat(o.Pos, at) < SameSpot && Math.Abs(o.Pos.Z - at.Z) < SameHeight).OrderBy(o => Flat(o.Pos, at));
        foreach (var o in near)
        {
            if (w.AvatarById(o.Id) is { ParentID: not 0 } av && w.Prims.TryGetValue(av.ParentID, out var theirs))
            {
                var root = _s.Objects.RootOf(w, theirs);
                if (root.LocalID == seat.LocalID || Posing(root) && Posing(seat)) continue;
            }
            if ((await _ops.PeopleAsync(10)).FirstOrDefault(p => p.Id == o.Id) is not { } person) continue;
            After?.Invoke($"You're sitting right where {person.Name} is.");
            return;
        }

        bool Posing(Primitive p) => (p.Properties?.Name ?? "") is var name && (PosingWords.IsMatch(name) || DanceWords.IsMatch(name));
    }
}
