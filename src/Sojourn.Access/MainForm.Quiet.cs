using System.Numerics;
using Sojourn.Core.Agents;

namespace Sojourn.Access;

/// <summary>Whether anything is under way that holding every thread for about a second would disturb, for
/// <see cref="HeapReturn"/>, which asks every 5 s from its own thread. Movement of any kind (walking, a seat, a teleport,
/// a border) is read from where she is: a metre from where she last settled counts, so a slow boat does too. Music is
/// decoded on a thread of ours into the native mixer's buffer, and one run dry is silent for a second and a half more;
/// voice and world sounds play on natively.</summary>
public sealed partial class MainForm
{
    const int StillMs = 30_000;
    (ulong Region, Vector3 Pos) _settled;
    long _movedAt = long.MinValue / 2;

    string? UnderWay()
    {
        long now = Environment.TickCount64;
        if (_ended || Host?.Session is not { Status: AgentStatus.Online } s || _walk?.Me() is not { } me)
        {
            _movedAt = now;
            return "not in world";
        }
        if (me.Region != _settled.Region || Vector3.Distance(me.Pos, _settled.Pos) > 1)
            (_settled, _movedAt) = ((me.Region, me.Pos), now);
        return now - _movedAt < StillMs ? "moving in the last half minute"
            : WindowWatch.HeldLately ? "the window held in the last half minute"
            : ThreadStacks.Reading ? "the app's threads being read"
            : _walk.DrivingWords != null ? "driving after someone"
            : _cmd.Following ? "following"
            : _cmd.Heading != null || s.Motion.Moving ? "walking"
            : _cmd.RoutePlaying ? "a route playing"
            : _route is { On: true } ? "a route being recorded"
            : _rides is { On: true } ? "a ride being recorded"
            : Host.Assistant.Panel.Read(p => p.Working) ? "the assistant working"
            : Host.Audio?.Music.AheadMs < 2000 ? "music with under 2 s buffered"
            : null;
    }
}
