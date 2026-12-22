namespace Sojourn.Access.Walk;

/// <summary>
/// The seat's hold on her keys, said: a vehicle that lets go of them while she stays on it, and the arrows pressed while
/// nothing has them. Nothing else told her the arrows had stopped driving: on 0.1.0.1240 another person
/// boarding his train had its script let go of her keys (the region's ScriptControlChange, in the same second as the
/// train's "has boarded!"; a script holds one avatar's permissions at a time, so asking his let hers go, on any viewer),
/// and she logged in again to get them back, where sitting on it again would have done. And a seat's script starting over
/// just after a border, letting go of her keys and taking them in the same moment as if she'd just sat on it, and the
/// seat stopping: her train did at one border of twenty one day ("we can't tell why"), another person's at two on
/// 11-26, each with its own "Stopped" and its sitting greeting, and nothing said why.
/// </summary>
public sealed partial class WalkMode
{
    /// <summary>A crossing lets go and takes again within a second or two; a seat's script takes them a moment after the sit.</summary>
    const long KeysGoneFor = 2000, KeysAfterSit = 3000, KeysAfterCrossing = 10_000;
    /// <summary>An arrow pressed with nothing holding the keys is said at most this often.</summary>
    const long KeysPressedEvery = 20_000;

    // _keysTold: this letting go is dealt with (said, or driving after someone's to say); _keysSpoke: said here, so their
    // coming back is said too; _keysDrove: what it held had Forward or Back, as anything driven does. A dance ball that
    // took Left, Right, Up and Down as she sat (for nudging the pose) and let go 10 s on was said to have let go of her
    // keys "so the arrows don't drive it now" (her M Pose Ball, 0.1.0.1488)
    bool _keysHeld, _keysTold, _keysSpoke, _keysDrove;
    long _keysGoneAt, _keysSatAt, _keysCrossedAt = long.MinValue / 2, _keysSaidAt = long.MinValue / 2;
    string? _keysSeat, _keysRegion;

    /// <summary>The movement keys taken and not passed on, as a vehicle takes them. A HUD that takes them passed on (a
    /// group drive's, an AO's) neither stands for the seat nor hides its letting go (the review of 2026-11-27).</summary>
    bool KeysKept => (S.ControlsKept & MoveKeys) != 0;
    /// <summary>Anything holding them, passed on or not: where the arrows go somewhere, "hasn't taken your keys" isn't said.</summary>
    bool KeysAny => (S.ControlsTaken & MoveKeys) != 0;

    long _standAskedAt = long.MinValue / 2;

    // takes and releases seen (AgentSession.ControlChanges): a let-go and a take in one moment leave the keys held at
    // every tick
    int _keysTakesSeen = -1, _keysReleasesSeen = -1;
    long _keysReleasedAt = long.MinValue / 2, _keysMovingAt = long.MinValue / 2;
    // a seat's script that took her keys afresh just after a border, waiting to see whether the seat stops
    long _restartAt, _restartStillSince;
    long _seatPressedAt = long.MinValue / 2;   // an arrow or Space pressed seated (WalkMode.Keys, Stop)

    /// <summary>A key of hers on what she sits on: a stop after it is hers.</summary>
    void SeatKeyPressed() => _seatPressedAt = Environment.TickCount64;
    string? _restartRegion;

    /// <summary>She asked to stand (Commands): the seat letting go of her keys as she does isn't news.</summary>
    public void StandAsked() => _standAskedAt = Environment.TickCount64;

    void SeatKeysTick(Body b, long now)
    {
        if (_keysRegion != null && b.RegionName != _keysRegion) _keysCrossedAt = now;
        _keysRegion = b.RegionName;
        // a crossing's moment, the seat not sent yet: as it was, and the takes and releases meanwhile left to be read once
        // it's known (her train's start-over at Region 32 came a second into the crossing, in that moment; read then and set
        // aside, it was never judged: 1265)
        if (!b.Sitting && SeatInDoubt(b)) return;
        var (takes, releases) = S.ControlChanges;
        bool tookNow = _keysTakesSeen >= 0 && takes != _keysTakesSeen;
        if (_keysReleasesSeen >= 0 && releases != _keysReleasesSeen) _keysReleasedAt = now;
        (_keysTakesSeen, _keysReleasesSeen) = (takes, releases);
        if (!b.Sitting)
        {
            _keysSeat = null;
            _keysHeld = _keysTold = _keysSpoke = _keysDrove = false;
            _keysGoneAt = _keysSatAt = _restartAt = 0;
            return;
        }
        string seat = b.SeatName ?? _seatName ?? "Your seat";
        if (_keysSeat != seat) { _keysSeat = seat; _keysSatAt = now; _keysHeld = _keysTold = _keysSpoke = _keysDrove = false; _keysGoneAt = _restartAt = 0; }
        if (Speed(b) > 2f) _keysMovingAt = now;
        RestartTick(b, seat, now);
        if (KeysKept)
        {
            // taken afresh, let go a moment before, while it was moving just after a border: its script starting over
            if (tookNow && _keysHeld && now - _keysReleasedAt < 3000 && now - _keysCrossedAt < KeysAfterCrossing && now - _keysMovingAt < 6000)
            {
                (_restartAt, _restartStillSince, _restartRegion) = (now, 0, b.RegionName);
                Log($"{seat} took the keys afresh {now - _keysCrossedAt} ms after crossing into {b.RegionName}, as at a sit: watching whether it stops");
            }
            if (_keysSpoke)
            {
                Log($"{seat} took the keys again, {now - _keysGoneAt} ms after letting go");
                if (_set.WalkText("vehicle")) Line($"{seat} has your keys again.");
            }
            _keysHeld = true;
            _keysDrove |= (S.ControlsKept & (LibreMetaverse.ScriptControlChange.Forward | LibreMetaverse.ScriptControlChange.Back)) != 0;
            _keysTold = _keysSpoke = false;
            _keysGoneAt = 0;
            return;
        }
        if (!_keysHeld) return;
        if (!_keysDrove)
        {
            Log($"{seat} let go of the keys it held, none of them Forward or Back (not a vehicle's): not said");
            _keysHeld = false;
            return;
        }
        if (_keysGoneAt == 0) _keysGoneAt = now;
        // driving after someone says it in its own words as it lets go (WalkMode.Convoy.cs), after its own wait at a
        // crossing; nothing more here, then or just after it ends
        if (_convoy != null || now - _convoyEndedAt < 3000) { if (_convoy == null) _keysTold = true; return; }
        if (_keysTold || now - _keysGoneAt < KeysGoneFor || now - _keysCrossedAt < KeysAfterCrossing || now - _standAskedAt < 10_000) return;
        _keysTold = _keysSpoke = true;
        _keysSaidAt = now;
        Log($"said {seat} let go of the keys, {now - _keysGoneAt} ms on");
        if (_set.WalkText("vehicle")) Line(KeysGone(seat));
    }

    /// <summary>After a seat's script took her keys afresh at a border: said once the seat has stood still for a second,
    /// within 10 s; one that drives on was only taking them again, and isn't.</summary>
    void RestartTick(Body b, string seat, long now)
    {
        if (_restartAt == 0) return;
        // her own keys on it since (a train slowing at a station after a border, Zephyr taking them again at every one):
        // her stop, not its script's
        if (_seatPressedAt > _restartAt)
        {
            Log($"{seat} took the keys afresh at the border into {_restartRegion}, and she pressed its keys after: not said");
            _restartAt = 0;
            ThrottleUnknown();
            return;
        }
        if (Speed(b) >= 0.5f) _restartStillSince = 0;
        else if (_restartStillSince == 0) _restartStillSince = now;
        if (_restartStillSince != 0 && now - _restartStillSince >= 1000)
        {
            Log($"said {seat} started over at the border into {_restartRegion}, {now - _restartAt} ms after taking the keys afresh");
            if (_set.WalkText("vehicle"))
                Line($"{seat}'s script started over as you crossed into {_restartRegion}, as if you'd just sat on it, so it's stopped."
                     + (KeysKept ? " It has your keys." : ""));
            _restartAt = 0;
            ThrottleUnknown();
        }
        else if (now - _restartAt > 10_000)
        {
            Log($"{seat} took the keys afresh at the border into {_restartRegion} and drove on: not said");
            _restartAt = 0;
        }
    }

    static string KeysGone(string seat) => $"{seat} let go of your keys, so the arrows don't drive it now. Sitting on it again usually gives them back.";

    /// <summary>An arrow pressed seated (KeyDown): with nothing keeping the keys, said why nothing moves. (Page Up and Down
    /// aren't asked about: a lift may take only those, and these keys say nothing of them.)</summary>
    void KeysPressed(Body b, long now)
    {
        if (!b.Sitting || KeysKept || _convoy != null || now - _keysSatAt < KeysAfterSit || now - _keysCrossedAt < KeysAfterCrossing
            || now - _keysSaidAt < KeysPressedEvery) return;
        string seat = b.SeatName ?? _seatName ?? "Your seat";
        if (_keysHeld && _keysDrove)
        {
            // said now, not again by the tick
            _keysTold = _keysSpoke = true;
            if (_keysGoneAt == 0) _keysGoneAt = now;
            _keysSaidAt = now;
            Line(KeysGone(seat));
        }
        else if (!KeysAny)
        {
            _keysSaidAt = now;
            Line($"{seat} hasn't taken your keys, so the arrows don't move it.");
        }
    }
}
