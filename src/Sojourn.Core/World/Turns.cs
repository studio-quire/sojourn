using LibreMetaverse;

namespace Sojourn.Core.World;

/// <summary>
/// The order rotations go together in. LibreMetaverse's a * b turns by b first and then by a (Hamilton's product), the
/// other way round from LSL's and the viewer's: a child's rotation in the region is root * child, never child * root. The
/// two agree while everything turns about the vertical, so the wrong one went unseen here until 2026-12-26, and
/// LibreMetaverse's own SimRotation has it for a seated avatar (3.5.0): on a seat whose root lies on its side, as a
/// cylinder's does, the facing it gives is a different way altogether.
/// </summary>
public static class Turns
{
    /// <summary>A rotation relative to a frame, in the region's.</summary>
    public static Quaternion In(this Quaternion local, Quaternion frame) => frame * local;

    /// <summary>A region's rotation, relative to a frame.</summary>
    public static Quaternion From(this Quaternion region, Quaternion frame) => Quaternion.Conjugate(frame) * region;

    /// <summary>How the avatar is turned in its region, seated or not: for SimRotation. A seat that's a part of something (a
    /// pillion, a sofa's cushion) is turned relative to its root, as RegionWorld.RegionRotation has it.</summary>
    public static Quaternion Turned(this AgentManager self, GridClient c)
    {
        if (self.SittingOn == 0 || c.Network.CurrentSim is not { } sim || !sim.ObjectsPrimitives.TryGetValue(self.SittingOn, out var seat)) return self.SimRotation;
        var rot = self.RelativeRotation.In(seat.Rotation);
        for (int depth = 0; seat.ParentID != 0 && depth < 8 && sim.ObjectsPrimitives.TryGetValue(seat.ParentID, out var parent); depth++)
            (rot, seat) = (rot.In(parent.Rotation), parent);
        return rot;
    }
}
