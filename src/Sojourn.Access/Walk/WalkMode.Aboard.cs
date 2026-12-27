using LibreMetaverse;
using Vector2 = System.Numerics.Vector2;

namespace Sojourn.Access.Walk;

/// <summary>
/// Who's with her on what she rides, for a route being recorded (docs/access-app.md > Recording a route > Riding with
/// someone): a ride someone else drives is kept as a drive she can drive herself, and a stop she made only because the one
/// she drove after had stopped close ahead isn't kept as a stop. Written by Claude Opus 5.5, after the blind
/// tester asked whether she could record a route riding behind another person on his bike, and found her recorded drive
/// full of the stops he'd made so she could catch up.
/// </summary>
public sealed partial class WalkMode
{
    /// <summary>Someone else seated on the vehicle she's on (not hers to drive), driving it as far as can be told: its owner
    /// is aboard (another person's own bike), or someone sits on its root prim, the driver's seat on nearly every vehicle, where
    /// the region says which prim each sits on (it has her on one that isn't the root; a region that names the root for
    /// everyone aboard says nothing here). Their name, or null; with someone aboard and nobody driving by these, Aboard
    /// says who's there.</summary>
    public (string? Driver, string? Aboard) WhoDrives(Body b)
    {
        if (!b.Sitting || b.Linkset is not { } set || S.Client is not { } c || S.Region is not { } w) return (null, null);
        var me = w.AvatarById(c.Self.AgentID);
        uint seatId = me is { ParentID: not 0 } ? me.ParentID : c.Self.SittingOn;
        if (seatId == 0 || !w.Prims.TryGetValue(seatId, out var seat)) return (null, null);
        var root = S.Objects.RootOf(w, seat);
        var owner = root.Properties?.OwnerID is { } po && po != UUID.Zero ? po : root.OwnerID;
        bool rootSaid = seatId != root.LocalID;
        Avatar? driver = null, other = null;
        foreach (var av in w.Avatars.Values)
        {
            if (av.ID == c.Self.AgentID || av.ParentID == 0 || !set.Contains(av.ParentID)) continue;
            other ??= av;
            // (her own vehicle with someone else aboard: they're driving it, as hers doesn't run by itself)
            if (av.ID == owner || owner == c.Self.AgentID || rootSaid && av.ParentID == root.LocalID) { driver = av; break; }
        }
        return (driver != null ? NameOf(driver) : null, other != null ? NameOf(other) : null);

        string NameOf(Avatar av) => S.Names.DisplayName(av.ID) ?? (av.Name is { Length: > 0 } n ? n : "someone");
    }

    /// <summary>What she's seated on runs on rails or shows a throttle: a ride, whoever drives it (a route's drive can't
    /// drive either).</summary>
    /// <summary>The app has the wheel: a drive, driving after someone, steering along a road.</summary>
    public bool SteersNow => _convoy != null;

    public bool SeatRunsItsOwnWay => _railTrack != null || Throttle != null;

    /// <summary>Driving after someone in sight within the gap it keeps and 15 m more: their name (a stop she makes now is
    /// theirs, waited behind them), else null.</summary>
    public string? HeldBehind => _convoy is { Route: null, Road: null, Lost: null, Seen: { } them, LastMe: { } me } c
        && Vector2.Distance(them, me) <= c.Gap + 15f ? c.Name : null;
}
