using LibreMetaverse;
using Vector3 = System.Numerics.Vector3;

namespace Sojourn.Access.Walk;

public sealed partial class WalkMode
{
    /// <summary>The body as the window's tick last had it, seated (null standing or out of a region), for the road's log
    /// on its own thread (RoadLog.cs): when, whether the seat runs on rails or shows a throttle (a train), and whether
    /// its script holds her keys (she drives it) or not (riding).</summary>
    public sealed record SeatSeen(Body Body, long At, bool Rails, bool Driving);

    volatile SeatSeen? _seatSeen;
    public SeatSeen? Seated => _seatSeen;

    /// <summary>Where she is on the road, in words (RoadWarnings.WhereWords), for E.</summary>
    public Func<string>? RoadWhere { get; set; }

    /// <summary>E: where she is on the road; steering along it, how that's going (WalkMode.RoadDrive.cs).</summary>
    void RoadLine()
    {
        if (_leg != null) { LegLine(); return; }
        if (RouteLine() is { } route) { Line(route, history: false); return; }
        Line(_convoy is { Road: { } r } c && Me() is { } b ? RoadDriveWords(c, r, b)
        : RoadWhere?.Invoke() ?? "The road isn't known here.", history: false);
    }

    /// <summary>A road warning (RoadWarnings, from its own thread) by the road cue's setting: its sound from the side
    /// (side -1 left, 1 right, 0 ahead) a few metres off, and its words: urgent ones (the edge, off the road and back) at
    /// once, the rest (bends, junctions) once what's being heard by itself has been.</summary>
    internal void RoadCue(CueSounds.Cue sound, Body b, int side, string? text, bool urgent)
    {
        if (_set.WalkSound("road"))
        {
            float yaw = Speed(b) > 0.5f ? MathF.Atan2(b.Vel.Y, b.Vel.X) : b.Yaw;
            var ahead = new Vector3(MathF.Cos(yaw), MathF.Sin(yaw), 0);
            var right = new Vector3(ahead.Y, -ahead.X, 0);
            var at = b.Pos + ahead * 2f + right * (3f * side) + new Vector3(0, 0, 0.7f);
            Utils.LongToUInts(b.Region, out var gx, out var gy);
            Sounds.Play(sound, _set.WalkLevel("road"), new Vector3d(gx + at.X, gy + at.Y, at.Z));
        }
        if (text == null || !_set.WalkText("road")) return;
        if (urgent) Line(text, history: false);
        else ByItself(text, history: false);
    }
}
