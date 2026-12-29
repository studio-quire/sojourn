using System.Reflection;
using System.Runtime.CompilerServices;
using LibreMetaverse;

namespace Sojourn.Core.World;

/// <summary>
/// A teleport's words in the order they happened. LibreMetaverse raises each on whichever pool thread is free, so on a busy PC
/// its "started" and "progress" can be handled after its "finished": whoever goes quiet at the one and comes back at the
/// other then stayed quiet till the next teleport. A tester's world went silent so for a whole route, only the app's own
/// sounds left, and music and voice chat had the same in them. The library itself is left thinking one is going, and refuses
/// every teleport by region after it without sending anything (Unstick). Written by Claude Opus 5.6.
/// </summary>
public static class TeleportOrder
{
    /// <summary>A word that comes this soon after the end is the last teleport's (ms). A real one begun that soon is only not
    /// gone quiet for.</summary>
    const long LateFor = 4000;
    /// <summary>The longest anything stays quiet for a teleport whose end never comes.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromSeconds(90);

    sealed class Ended { public long At = long.MinValue / 2, GoingAt = long.MinValue / 2; }
    static readonly ConditionalWeakTable<GridClient, Ended> _ended = new();

    /// <summary>True for a start or progress that belongs to a teleport already over: leave it. Every handler asks this
    /// first, for its ends too, which it takes note of.</summary>
    public static bool Late(GridClient c, TeleportEventArgs e)
    {
        var ended = _ended.GetOrCreateValue(c);
        if (e.Status is TeleportStatus.Start or TeleportStatus.Progress)
        {
            long now = Environment.TickCount64;
            if (now - Volatile.Read(ref ended.At) < LateFor) return true;
            Volatile.Write(ref ended.GoingAt, now);
            return false;
        }
        if (e.Status is TeleportStatus.Finished or TeleportStatus.Failed or TeleportStatus.Cancelled) Volatile.Write(ref ended.At, Environment.TickCount64);
        return false;
    }

    /// <summary>A teleport of ours is over, however it ended: some end with no word of it (a local one reported failed as it
    /// arrives, a call that threw), and every teleport after was refused as "still on its way" for Longest.</summary>
    public static void Done(GridClient c) => Volatile.Write(ref _ended.GetOrCreateValue(c).At, Environment.TickCount64);

    /// <summary>Whether a teleport is on its way: begun, and no end heard of it in Longest.</summary>
    public static bool Going(GridClient c) => _ended.TryGetValue(c, out var ended) && Volatile.Read(ref ended.GoingAt) is var going
        && going > Volatile.Read(ref ended.At) && Environment.TickCount64 - going < Longest.TotalMilliseconds;

    static readonly FieldInfo? Status = typeof(AgentManager).GetField("teleportStatus", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>LibreMetaverse keeps the last word handled as where the teleport stands, and while that's "progress" its
    /// TeleportAsync by region name answers false at once, nothing sent, with the last teleport's message. A progress handled
    /// after the end leaves it there until she logs in again: the same tester's "//go tp 1" did nothing, and a walk's
    /// teleport failed with "sending_landmark" 17 minutes after the one that said it. Before a teleport of ours: that word
    /// taken back where none is going. True when it was stuck.</summary>
    public static bool Unstick(GridClient c)
    {
        if (Going(c) || Status?.GetValue(c.Self) is not TeleportStatus.Progress) return false;
        Status.SetValue(c.Self, TeleportStatus.None);
        return true;
    }
}
