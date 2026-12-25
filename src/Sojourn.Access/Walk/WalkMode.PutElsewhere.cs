using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

namespace Sojourn.Access.Walk;

/// <summary>
/// A train put somewhere else or turned round where it stands, by its own script (docs/access-app.md > Walk mode > Rail
/// switches > Put elsewhere). The blind tester's train lost its rails at a switch in Region 37; its "rerail"
/// put it 32 m off on another line, facing west where it had faced north, and said only "All Aboard!", so she drove off
/// the wrong way. Written by Claude Opus 5.6.
/// </summary>
public sealed partial class WalkMode
{
    const float PutStill = 0.5f;          // standing: the region's word on its pace under this
    const float PutStep = 3f;             // from one tick to the next: put there (a creep's steps are centimetres)
    const float PutTurn = 60 * MathF.PI / 180;
    const long PutSettled = 700;          // said once it has stayed so (a script may move it, then turn it)
    const long PutRails = 300_000;        // the seat seen on rails this lately (derailed, it follows none)

    (string Seat, long At)? _putRails;
    /// <summary>Where it stood before it was put (null: not put), as it is now, and since when it's been so.</summary>
    (Vector3 Pos, float Yaw)? _putFrom;
    (ulong Region, Vector3 Pos, float Yaw, long Since)? _putNow;

    void PutTick(Body b, long now)
    {
        if (_railTrack != null && b.SeatName is { } on) _putRails = (on, now);
        if (!b.Sitting || _putRails is not { } r || r.Seat != b.SeatName || now - r.At > PutRails
            || _crossed != null || _putNow is { } p && p.Region != b.Region)
        {
            (_putFrom, _putNow) = (null, null);
            return;
        }
        if (Speed(b) >= PutStill)
        {
            // (started within a moment of it: said now, before it's gone far)
            if (_putFrom != null) PutSaid(b);
            (_putFrom, _putNow) = (null, null);
            return;
        }
        if (_putNow is not { } was) { _putNow = (b.Region, b.Pos, b.Yaw, now); return; }
        bool stepped = Vector3.Distance(was.Pos, b.Pos) >= PutStep, turned = MathF.Abs(Wrap(b.Yaw - was.Yaw)) >= PutTurn;
        if (stepped || turned)
        {
            _putFrom ??= (was.Pos, was.Yaw);
            _putNow = (b.Region, b.Pos, b.Yaw, now);
            return;
        }
        _putNow = was with { Pos = b.Pos };
        if (_putFrom != null && now - was.Since >= PutSettled) { PutSaid(b); _putFrom = null; }
    }

    void PutSaid(Body b)
    {
        if (_putFrom is not { } from) return;
        float metres = Vector2.Distance(new(from.Pos.X, from.Pos.Y), new(b.Pos.X, b.Pos.Y));
        bool moved = metres >= PutStep, turned = MathF.Abs(Wrap(b.Yaw - from.Yaw)) >= PutTurn;
        if (!moved && !turned) return;   // (there and back)
        string seat = b.SeatName ?? "The train", way = Bearings.Point(Compass(b.Yaw)), before = Bearings.Point(Compass(from.Yaw));
        Log($"{seat} put elsewhere standing: {metres:0.0} m, from {before} to {way}, now at {b.Pos.X:0},{b.Pos.Y:0}");
        ByItself(!moved ? $"{seat} now faces {way}."
            : $"{seat} has been moved {Bearings.Metres(metres)}, and {(turned ? $"now faces {way}; it faced {before}" : $"still faces {way}")}.");
    }
}
