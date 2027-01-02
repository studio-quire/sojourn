using LibreMetaverse;

namespace Sojourn.Core.Agents;

/// <summary>
/// Whether I may rez objects on a parcel, as the viewer decides it (LLViewerParcelMgr::allowAgentBuild: the parcel's
/// allowModifyBy with the active group, or isParcelOwnedByAgent with GP_LAND_ALLOW_CREATE): public land, my own, open to
/// everyone (PF_CREATE_OBJECTS), open to its group (PF_CREATE_GROUP_OBJECTS) with that group's tag on, or land a group of
/// mine owns where my role lets me (the "Always allow Create Objects" power, no tag needed). A group's land open to its
/// group, where I'm in the group but wear another tag or none, is told apart: I may once I wear its tag, which the viewer
/// asks for and Second Life goes by. Estate managers aren't known from here, as the viewer doesn't count them either.
/// Written by Claude Opus 5.5, 2026-12-31.
/// </summary>
public static class RezRights
{
    public enum Who { None, Everyone, Group, GroupPower, Owner }

    /// <summary>Who lets me: nobody, everyone, the parcel's group (<see cref="TagNeeded"/>: once I wear its tag), a group
    /// of mine that owns it by my role in it, or it's mine. <see cref="Group"/>: that group, else zero.</summary>
    public readonly record struct Right(Who Who, UUID Group, bool TagNeeded)
    {
        /// <summary>I may rez there, now or once I wear the group's tag.</summary>
        public bool May => Who != Who.None;
        /// <summary>I may rez there as things stand.</summary>
        public bool Now => May && !TagNeeded;
        /// <summary>For the log and the agent API: "everyone", "group", "group, its tag needed", "group's land", "owner", "none".</summary>
        public string Word => Who switch
        {
            Who.Everyone => "everyone",
            Who.Group => TagNeeded ? "group, its tag needed" : "group",
            Who.GroupPower => "group's land",
            Who.Owner => "owner",
            _ => "none",
        };
    }

    /// <param name="me">My agent id.</param>
    /// <param name="activeGroup">The group whose tag I wear (zero: none).</param>
    /// <param name="groups">The groups I'm in, with my powers in each.</param>
    public static Right Of(Parcel p, UUID me, UUID activeGroup, IReadOnlyDictionary<UUID, Group> groups) =>
        Of(p.OwnerID, p.GroupID, p.Flags, me, activeGroup, id => groups.TryGetValue(id, out var g) ? (GroupPowers?)g.Powers : null);

    /// <param name="powers">My powers in a group, or null where I'm not in it.</param>
    public static Right Of(UUID owner, UUID group, ParcelFlags flags, UUID me, UUID activeGroup, Func<UUID, GroupPowers?> powers)
    {
        if (me == UUID.Zero) return default;
        if (owner == UUID.Zero) return new(Who.Everyone, UUID.Zero, false);   // (public land: LLParcel::isPublic)
        if (owner == me) return new(Who.Owner, UUID.Zero, false);
        if ((flags & ParcelFlags.CreateObjects) != 0) return new(Who.Everyone, UUID.Zero, false);
        bool groupBuild = (flags & ParcelFlags.CreateGroupObjects) != 0 && group != UUID.Zero;
        if (groupBuild && activeGroup == group) return new(Who.Group, group, false);
        // (a group's land: its owner is the group; isParcelOwnedByAgent asks my powers in it, whatever tag I wear)
        if (powers(owner) is { } mine && (mine & GroupPowers.AllowRez) != 0) return new(Who.GroupPower, owner, false);
        if (groupBuild && powers(group) != null) return new(Who.Group, group, true);
        return default;
    }

    /// <summary>The same right over the same land: moving between two such parcels tells her nothing new about what she may do.</summary>
    public static bool Same(Right a, Right b) => a.Who == b.Who && a.Group == b.Group && a.TagNeeded == b.TagNeeded;

    // --- the region's parcels, from its overlay -----------------------------------------------------------------------

    const byte WestLine = 0x40, SouthLine = 0x80;   // llparcelflags.h PARCEL_WEST_LINE, PARCEL_SOUTH_LINE

    /// <summary>
    /// The region's land in pieces as its parcel overlay draws it (the ParcelOverlay message: a byte per 4 m cell, row by
    /// row from the south-west, with a property line on a cell's west or south edge where the land beside it is another
    /// parcel's): each cell's piece, numbered from 0 in the order the cells come, the pieces being cells joined without a
    /// line between them. Every piece is one parcel's; a parcel in two places is two pieces. Null where no overlay has
    /// come (all its bytes 0: a region's has lines at least along its own edges).
    /// </summary>
    public static int[]? Pieces(byte[]? overlay, int per, out int count)
    {
        count = 0;
        if (overlay is null || per <= 0 || overlay.Length < per * per || !overlay.AsSpan(0, per * per).ContainsAnyExcept((byte)0)) return null;
        var piece = new int[per * per];
        Array.Fill(piece, -1);
        var todo = new Stack<int>();
        for (int start = 0; start < piece.Length; start++)
        {
            if (piece[start] >= 0) continue;
            int n = count++;
            piece[start] = n;
            todo.Push(start);
            while (todo.Count > 0)
            {
                int i = todo.Pop(), x = i % per, y = i / per;
                // east and north: joined unless that cell has a line on its west or south edge; west and south by this one's
                if (x + 1 < per && piece[i + 1] < 0 && (overlay[i + 1] & WestLine) == 0) { piece[i + 1] = n; todo.Push(i + 1); }
                if (y + 1 < per && piece[i + per] < 0 && (overlay[i + per] & SouthLine) == 0) { piece[i + per] = n; todo.Push(i + per); }
                if (x > 0 && piece[i - 1] < 0 && (overlay[i] & WestLine) == 0) { piece[i - 1] = n; todo.Push(i - 1); }
                if (y > 0 && piece[i - per] < 0 && (overlay[i] & SouthLine) == 0) { piece[i - per] = n; todo.Push(i - per); }
            }
        }
        return piece;
    }

    /// <summary>Whether a parcel's cells (its bitmap: a bit per 4 m cell, row by row from the south-west) are exactly some
    /// of the pieces, whole: so its description still fits the land as the overlay draws it now (no division or join since).
    /// The pieces it covers go into <paramref name="covers"/>.</summary>
    public static bool Fits(byte[]? bitmap, int[] pieces, int[] sizes, HashSet<int> covers)
    {
        covers.Clear();
        if (bitmap is not { Length: > 0 }) return false;
        int cells = 0;
        for (int i = 0; i < pieces.Length && i / 8 < bitmap.Length; i++)
            if ((bitmap[i / 8] & (1 << (i % 8))) != 0) { cells++; covers.Add(pieces[i]); }
        return cells > 0 && covers.Sum(c => sizes[c]) == cells;
    }

    /// <summary>Whether a parcel's bitmap has the cell at a point of the region (metres), <paramref name="per"/> cells a side.</summary>
    public static bool Has(byte[]? bitmap, float x, float y, int per = 64)
    {
        if (bitmap is not { Length: > 0 }) return false;
        int cx = Math.Clamp((int)(x / 4), 0, per - 1), cy = Math.Clamp((int)(y / 4), 0, per - 1), i = cy * per + cx;
        return i / 8 < bitmap.Length && (bitmap[i / 8] & (1 << (i % 8))) != 0;
    }
}
