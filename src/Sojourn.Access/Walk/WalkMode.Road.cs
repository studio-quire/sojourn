namespace Sojourn.Access.Walk;

public sealed partial class WalkMode
{
    /// <summary>The body as the window's tick last had it, seated (null standing or out of a region), for the road's log
    /// on its own thread (RoadLog.cs): when, whether the seat runs on rails or shows a throttle (a train), and whether
    /// its script holds her keys (she drives it) or not (riding).</summary>
    public sealed record SeatSeen(Body Body, long At, bool Rails, bool Driving);

    volatile SeatSeen? _seatSeen;
    public SeatSeen? Seated => _seatSeen;
}
