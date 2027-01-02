using Microsoft.Extensions.Logging;
using LibreMetaverse;
using LQuaternion = LibreMetaverse.Quaternion;
using LVector3 = LibreMetaverse.Vector3;

namespace Sojourn.Access.Walk;

/// <summary>Walk mode's keys and what they send: held keys become the agent's control flags (as Sojourn.Client's desktop
/// Pilot sends them), turning is the body's rotation (a tap a step, held smooth), and letting go brakes with the
/// viewer's STOP flag (docs/vr.md > Braking) so the avatar doesn't coast on past where the person stopped.</summary>
public sealed partial class WalkMode
{
    enum K { Fwd, Back, TurnL, TurnR, SideL, SideR, Up, Down }
    readonly bool[] _k = new bool[8];
    // a tap counts as held a moment at least, so it reaches the region (a key down and up between two ticks would
    // send nothing): a short step walking, a nudge of a vehicle's steering
    readonly long[] _until = new long[8];
    readonly Dictionary<Keys, K> _pressedAs = new();
    bool Down(K k) => (k is K.TurnL or K.TurnR && _seatTurnKey ? SeatTurnDown(k) : Hers(k, Environment.TickCount64))
        || (k == K.Back && StopHolding) || (k == K.Fwd && StopHoldingUp) || ConvoyDown(k);
    bool Held => Enumerable.Range(0, 8).Any(i => Down((K)i));
    bool HeldMove => Down(K.Fwd) || Down(K.Back) || Down(K.SideL) || Down(K.SideR);
    /// <summary>Her own press of the key (a tap counting a moment, and F counting for both Page keys), not a drive's.</summary>
    bool Hers(K k, long now) => _k[(int)k] || now < _until[(int)k] || k is K.Up or K.Down && now < _bothUntil;
    bool _bothSent;
    // F: Page Up and Page Down together in one press, held this long: over the tap's 200 ms, about a deliberate press of both,
    // so a script that looks at its keys on a timer (a horse moved four times a second) sees them too
    const Keys BothKey = Keys.F;
    const long BothFor = 500;
    long _bothUntil;
    int Get(K k) => Down(k) ? 1 : 0;

    float _yaw;
    bool _wasHeld, _ranSet, _turnSmooth, _toldBlocked;
    long _turnSince, _moveSince, _brakeUntil, _brakeFrom, _sentAt;
    long _drivenAt;   // the last tick's Drive (under _controlsLock)
    uint _lastControls;

    const ScriptControlChange MoveKeys = ScriptControlChange.Forward | ScriptControlChange.Back | ScriptControlChange.Left |
        ScriptControlChange.Right | ScriptControlChange.RotateLeft | ScriptControlChange.RotateRight;

    /// <summary>Seated, or a script keeps the movement keys: the arrows drive (CONTROL_FWD, ROT_LEFT ...) instead of walking.
    /// A seat in doubt over a crossing counts: a walk's "Blocked." was said as her scooter crossed into Region 6, the
    /// region not having sent her avatar yet (0.1.0.996).</summary>
    bool Driving(Body b) => b.Sitting || (S.ControlsKept & MoveKeys) != 0 || SeatInDoubt(b);

    /// <summary>F1 in walk mode: its keys, one a line under short headings (shown in a window to read, MainForm.ShowKeys).</summary>
    public const string Help = """
        Moving
        Up and Down arrows: walk forward and back
        Shift with Up or Down: run (//run outside walk mode: always run)
        Left and Right: turn, a tap a step, held smoothly
        Shift with Left or Right: step sideways
        Page Up and Page Down: up and down (flying, or jump and crouch)
        Home: fly or land
        Space: stop; seated on something moving, stop it by its controls (also //stop)
        Seated on a vehicle, the arrows drive it: to the vehicle, Up and Down are W and S, Left and Right are A and D, Page Up and Page Down are E and C
        Seated, Page Up and Page Down held together reach it as both at once (a riding horse that says to press both to stop flying: hold Page Up, then press Page Down)
        F: seated, Page Up and Page Down together in one press, held for half a second (the same, easier where the Page keys need Fn)
        Driving it, a tap of Left or Right turns it a step, then says where it faces; held, it turns while the key is down (the step: Alt+0, Driving and trains)
        A HUD or anything else that has taken keys gets them here the same way (a HUD that says to press Page Down or C: Page Down)
        Enter: the mouse button, for a vehicle or weapon that takes clicks, held as long as Enter is

        Asking
        H: your heading
        V: your speed; seated, the vehicle's, and what it shows as floating text
        Shift+V: only what the vehicle shows
        L: where you are
        A: what's ahead
        S: the sonar sweep
        D: a door or opening nearby
        O: doors, seats and touchable things around, each sounding from where it is
        B: where the beacon is
        Shift+B: take the beacon off
        M: how far you walked, and where you began counting
        Shift+M: count from here
        After you walk and pause, how far is said

        Doing
        T: touch what's ahead

        Rail switches
        W: the next switch and how it's set
        Shift+W: throw it

        Driving along roads
        Shift+E: the app steers along the road and you set the pace: Up and Down faster and slower, Left and Right the way at a junction, Shift+E again to take the wheel, Space to stop
        E: where you are on the road, and the next bend and junction (with road warnings on: Alt+0, Driving and trains)

        Riding to a card's waypoints (a group drive's notecard, played as a route)
        E: how it's going, the next point and how far
        Shift+E: the app drives to them where it can, straight in the air and on the water, or along the road, and you set the pace with Up and Down; Shift+E again to take the wheel. On foot, it walks you from one to the next
        B: where the next point is; Shift+B: its beacon off or on

        Recording a route
        R: start recording; while recording, how it's going
        N: a note here, read out where the route is played (left empty, just a point)
        Shift+N: the assistant's last answer as a note here, to change or keep (describe a place first, for a tour)
        Shift+P: a wait in the route here, as many seconds as you say (the played route stands still that long)
        Backspace: take back the last point, note or wait
        P: pause recording, or go on; going on where you paused, the route waits there as long as you were paused
        Shift+R: stop, name it and save it as a notecard in Routes

        Recording a ride
        C: start recording a ride: a picture every few seconds and what's around, kept on this PC until you ask; C again stops (it stops by itself when you stand up after the ride, and goes on through stops while you stay on)
        Shift+C: the ride told by the assistant; again for more

        Leaving
        Escape or F3: leave walk mode
        Slash: leave walk mode for the Say box, the slash typed there (a channel command, //go)
        """;

    /// <summary>The walk pad got the focus.</summary>
    public void Enter()
    {
        On = true;
        _toldSurface = null;
        Sounds.Play(CueSounds.Cue.ModeOn, 0.45f, null);
    }

    /// <summary>The walk pad lost the focus: everything let go.</summary>
    public void Leave()
    {
        if (!On) return;
        On = false;
        ReleaseAll();
        Sounds.Play(CueSounds.Cue.ModeOff, 0.45f, null);
    }

    public void ReleaseAll()
    {
        bool moving = HeldMove;
        Array.Clear(_k);
        Array.Clear(_until);
        _bothUntil = 0;
        _pressedAs.Clear();
        _turnSmooth = false;
        if (_seatTurn is { } turn) TurnEnd(turn, "every key let go (walk mode left, the window, or a stop)");
        foreach (var p in _seatedPressed.Values) SeatedLetGo(p, " with every key (walk mode left, the window, or a stop)");
        _seatedPressed.Clear();
        if (_click) Click(false);
        if (moving) StartBrake();
    }

    /// <summary>A key down on the walk pad; true when it's walk mode's.</summary>
    public bool KeyDown(Keys code, bool shift, bool repeat)
    {
        K? k = code switch
        {
            Keys.Up => K.Fwd, Keys.Down => K.Back, Keys.PageUp => K.Up, Keys.PageDown => K.Down,
            Keys.Left => shift ? K.SideL : K.TurnL, Keys.Right => shift ? K.SideR : K.TurnR,
            _ => null,
        };
        if (k is { } key)
        {
            // steering along the road: Up and Down set her pace, Left and Right pick the way at a junction (nothing sent
            // to the vehicle: the drive holds its keys)
            if (!shift && key is K.Fwd or K.Back or K.TurnL or K.TurnR && _convoy is { Road: { } road } rc)
            {
                if (!repeat) RoadKey(rc, road, key);
                return true;
            }
            // straight to a leg's waypoints: her pace the same way; any other arrow takes the wheel, below
            if (!shift && key is K.Fwd or K.Back && _convoy is { Route: { Leg: not null } straight })
            {
                if (!repeat) LegPaceKey(straight, key);
                return true;
            }
            if (repeat || _pressedAs.ContainsKey(code)) return true;   // held: the key's repeats change nothing
            _pressedAs[code] = key;
            // Page Up and Page Down while a drive holds the vehicle's keys (driving after someone, a route's drive, steering
            // along the road) go to the vehicle and the drive goes on: they're no part of its driving, and on her motorbike
            // they change gear. (They took over whenever the drive held no key that moment, which ended a route's drive four
            // times on her ride of one day, each as she changed gear). So too while a stop brakes it: one meant as a gear
            // change cancelled the stop begun as a drive ran wide, one day
            if (!(key is K.Up or K.Down && (_convoy != null || _vstop != null) && Me() is { Sitting: true }))
            {
                CancelStop();
                TakeOver();
            }
            _k[(int)key] = true;
            long now = Environment.TickCount64;
            _until[(int)key] = now + 200;
            if (key is K.TurnL or K.TurnR)
            {
                _turnSince = now;
                _turnSmooth = _set.WalkTurnStep <= 0;
                _seatTurnKey = false;
                if (!_turnSmooth && Me() is { } b && !Driving(b)) Step(key == K.TurnL ? -1 : +1, b);
            }
            if (key is K.Fwd or K.Back or K.SideL or K.SideR && !HeldMoveBefore(key)) { _moveSince = now; _toldBlocked = false; }
            // (an arrow with Shift too, a step sideways: with the drive holding a key at that moment TakeOver leaves it be, and
            // driving after someone it stops only walks, so the drive went on steering against her)
            if (key is not (K.Up or K.Down) && _convoy is { } convoy) EndConvoy($"The wheel's yours: no longer {convoy.Doing}.");
            if (key is K.Fwd or K.Back && Me() is { Sitting: true }) CountThrottle(key);
            if (Me() is { Sitting: true } on)
            {
                // which of her keys a seat was sent and when, so a log can say whether a vehicle's change was her press
                // (her train idling by itself at a region: its instant idle is Shift+Right), and when it was let
                // go (KeyUp: whether Up was still held as her motorbike rolled to a stop)
                string name = (shift ? "Shift+" : "") + code, seatName = on.SeatName ?? _seatName ?? "a seat";
                S.Log.LogInformation("seated key: {Key} on {Seat}", name, seatName);
                _seatedPressed[code] = (now, name, seatName);
                if (key is K.Up or K.Down) _pageKeyAt = now;
            }
            if (key is not (K.Up or K.Down) && Me() is { Sitting: true } seated) { KeysPressed(seated, now); SeatKeyPressed(); }
            if (key is K.TurnL or K.TurnR && Me() is { } driven && SeatSteps(driven))
            {
                _seatTurnKey = true;
                _turnSmooth = false;
                SeatTurnTap(key == K.TurnL ? 1 : -1, driven, now);
            }
            if (key == K.Fwd) _fwdSince = now;
            return true;
        }
        if (code == Keys.Enter)
        {
            if (!repeat) Click(true);
            return true;
        }
        if (repeat) return code is Keys.Home or Keys.Space or Keys.H or Keys.V or Keys.L or Keys.A or Keys.S or Keys.T or Keys.D or Keys.O or Keys.B or Keys.M
            or Keys.R or Keys.N or Keys.P or Keys.Back or Keys.W or Keys.C or Keys.E or BothKey;
        switch (code)
        {
            case Keys.Home: ToggleFly(); return true;
            case BothKey: BothPageKeys(shift); return true;
            case Keys.Space: StopKey(Me()); return true;
            case Keys.H: Heading(); return true;
            case Keys.V when shift: SeatTextLine(); return true;
            case Keys.V: SpeedLine(); return true;
            case Keys.L: WhereLine(); return true;
            case Keys.A: _ = AheadAsync(); return true;
            case Keys.S: _ = SweepAsync(); return true;
            case Keys.T: _ = TouchAheadAsync(); return true;
            case Keys.D: _ = NearestDoorAsync(); return true;
            case Keys.O: _ = MarksAsync(); return true;
            case Keys.B when shift: BeaconOff(); return true;
            case Keys.B: BeaconLine(); return true;
            case Keys.M when shift: DistanceReset(); return true;
            case Keys.M: DistanceLine(); return true;
            case Keys.W when shift: _ = ThrowSwitchAsync(); return true;
            case Keys.W: _ = SwitchLineAsync(); return true;
            case Keys.E when shift && _leg != null: LegKey(give: true); return true;
            case Keys.E when shift: SteerRoad(fromWalk: true); return true;
            case Keys.E: RoadLine(); return true;
            case Keys.R when shift: RecordKey?.Invoke("save"); return true;
            case Keys.R: RecordKey?.Invoke(""); return true;
            case Keys.N: RecordKey?.Invoke(shift ? "answer" : "note"); return true;
            case Keys.P when shift: RecordKey?.Invoke("wait"); return true;
            case Keys.P: RecordKey?.Invoke("pause"); return true;
            case Keys.Back: RecordKey?.Invoke("undo"); return true;
            case Keys.C when shift: RideKey?.Invoke("describe"); return true;
            case Keys.C: RideKey?.Invoke(""); return true;
        }
        return false;
    }

    bool HeldMoveBefore(K pressed) => Enumerable.Range(0, 8).Any(i => i != (int)pressed && (K)i is K.Fwd or K.Back or K.SideL or K.SideR && _k[i]);

    readonly Dictionary<Keys, (long At, string Name, string Seat)> _seatedPressed = new();
    long _pageKeyAt = long.MinValue / 2;   // her last Page Up or Page Down seated (a gear, on many cars: RouteBackOffTick)

    void SeatedLetGo((long At, string Name, string Seat) p, string how = "") =>
        S.Log.LogInformation("seated key let go: {Key} on {Seat}, held {Secs} s{How}", p.Name, p.Seat,
            ((Environment.TickCount64 - p.At) / 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture), how);

    public void KeyUp(Keys code)
    {
        if (code == Keys.Enter) { if (_click) Click(false); return; }
        if (!_pressedAs.Remove(code, out var k)) return;
        // (its own words, not "seated key: ": tools/ridelog.py reads those as presses, the seat's name to the end)
        if (_seatedPressed.Remove(code, out var p)) SeatedLetGo(p);
        bool wasMoving = _k[(int)K.Fwd] || _k[(int)K.Back] || _k[(int)K.SideL] || _k[(int)K.SideR];
        _k[(int)k] = false;
        if (k == K.Fwd) _fwdHeldFor = Environment.TickCount64 - _fwdSince;
        if (k is K.TurnL or K.TurnR && !_k[(int)K.TurnL] && !_k[(int)K.TurnR])
        {
            if (_turnSmooth && Me() is { } b && !Driving(b)) Turned(b, stepped: false);
            _turnSmooth = false;
        }
        if (wasMoving && !(_k[(int)K.Fwd] || _k[(int)K.Back] || _k[(int)K.SideL] || _k[(int)K.SideR])) StartBrake();
    }

    bool _click;

    /// <summary>Enter: the left mouse button for a script that has taken it (CONTROL_LBUTTON, or the mouselook one when
    /// that's all it took: Access has no mouselook), as the viewer sends a click in the world while controls are taken:
    /// down while held, up once. Nothing taking clicks, it's said, since a click in the world would only touch.</summary>
    void Click(bool down)
    {
        if (S.Client is not { Network.Connected: true } c) return;
        var mv = c.Self.Movement;
        if (down)
        {
            // (passed on too, as the viewer's leftButtonGrabbed counts them: the script hears the click either way)
            var held = S.ControlsTaken;
            if ((held & (ScriptControlChange.LeftButton | ScriptControlChange.MouseLookLeftButton)) == 0)
            {
                Line("Nothing here takes clicks. T touches what's ahead.");
                return;
            }
            _click = true;
            lock (_controlsLock)
            {
                if ((held & ScriptControlChange.LeftButton) != 0) mv.LButtonDown = true; else mv.MLButtonDown = true;
                mv.SendUpdate(true);
                _sentAt = Environment.TickCount64;
            }
            Sounds.Play(CueSounds.Cue.Turn, 0.35f, null);
            return;
        }
        _click = false;
        lock (_controlsLock)
        {
            bool ml = mv.MLButtonDown;
            mv.LButtonDown = mv.MLButtonDown = false;
            if (ml) mv.MLButtonUp = true; else mv.LButtonUp = true;
            mv.SendUpdate(true);
            mv.LButtonUp = mv.MLButtonUp = false;
            _sentAt = Environment.TickCount64;
        }
    }

    /// <summary>The person moves by hand: a walk, follow or route the app was doing stops, and the autopilot lets go.</summary>
    void TakeOver()
    {
        if (Held) return;
        OthersStop();
        if (S.Client is { } c && S.Motion.Moving) { S.Motion.StopAutoPilot(c, false); S.Motion.Stop(c); }
        // from the body as it is now (the tick follows it, but a //face or the autopilot may have turned it since)
        if (!_wasHeld && Me() is { } b && !Driving(b)) _yaw = b.Yaw;
    }

    /// <summary>A tap of Left or Right: the facing moves to the next multiple of the step that way (so steps of 22.5
    /// land on the compass's sixteen points).</summary>
    void Step(int dir, Body b)
    {
        double step = _set.WalkTurnStep, compass = Compass(_wasHeld || Held ? _yaw : b.Yaw);
        double next = dir > 0 ? (Math.Floor(compass / step + 1e-6) + 1) * step : (Math.Ceiling(compass / step - 1e-6) - 1) * step;
        _yaw = (float)((90 - Bearings.Norm(next)) * Math.PI / 180);
        SendBody();
        Turned(b with { Yaw = _yaw }, stepped: true);
    }

    void Turned(Body b, bool stepped)
    {
        double compass = Compass(_yaw);
        double step = _set.WalkTurnStep;
        bool onPoint = stepped && step > 0 && Math.Abs(Math.IEEERemainder(step, 22.5)) < 1e-6;
        Cue("turns", CueSounds.Cue.Turn, onPoint ? $"{Bearings.Point(compass)}." : $"{Bearings.Point(compass)}, {Bearings.ToSl(compass)} degrees.");
    }

    void SendBody()
    {
        if (S.Client is not { } c) return;
        var body = LQuaternion.CreateFromAxisAngle(LVector3.UnitZ, _yaw);
        c.Self.Movement.BodyRotation = c.Self.Movement.HeadRotation = body;
        c.Self.Movement.SendUpdate(true);
        _sentAt = Environment.TickCount64;
    }

    void StartBrake()
    {
        long now = Environment.TickCount64;
        _brakeFrom = now;
        _brakeUntil = now + 1000;
    }

    /// <summary>Home in walk mode, and the menu bar's Fly: flying, or landing.</summary>
    public void ToggleFly()
    {
        if (S.Client is not { } c || Me() is not { } b) return;
        if (b.Sitting) { Line("Seated: stand first (//stand)."); return; }
        bool fly = !c.Self.Movement.Fly;
        c.Self.Fly(fly);
        c.Self.Movement.Fly = fly;
        Line(fly ? "Flying." : "Not flying: landing.");
    }

    /// <summary>F in walk mode: Page Up and Page Down together for BothFor, as if she held both (DriveFlags sends each), for a
    /// riding horse's "press PgUp and PgDn at once to stop flying" where holding both is awkward: the blind tester's Page keys
    /// are Fn with the arrows, and she asked for a key of its own. Both let go at once, too, as fingers may not:
    /// Page Down let go first leaves Page Up held, which may fly that horse again. A drive going on is ended first, as an arrow
    /// ends it (her Page keys alone go to the vehicle and the drive goes on, a gear change, but a flight would press Page Up
    /// again straight after); a vehicle's stop goes on, as under her Page keys.</summary>
    void BothPageKeys(bool shift)
    {
        if (Me() is not { } b) return;
        if (!Driving(b))
        {
            Line($"You're not seated. On a seat, {BothKey} presses Page Up and Page Down together, for a riding horse that says to press both to stop flying."
                + (b.Flying ? " Flying yourself, Home lands." : ""));
            return;
        }
        if (_convoy is { } convoy) EndConvoy($"Page Up and Page Down together, and the wheel's yours: no longer {convoy.Doing}.");
        else
        {
            if (_vstop == null) { CancelStop(); TakeOver(); }
            Line("Page Up and Page Down together.");
        }
        _bothUntil = Environment.TickCount64 + BothFor;
        if (b.Sitting) S.Log.LogInformation("seated key: {Key} on {Seat}", (shift ? "Shift+" : "") + BothKey, b.SeatName ?? _seatName ?? "a seat");
    }

    void StopAll(string line = "Stopped.")
    {
        OthersStop();
        if (S.Client is { } c && S.Motion.Moving) { S.Motion.StopAutoPilot(c, false); S.Motion.Stop(c); }
        ReleaseAll();
        StartBrake();
        Line(line);
    }

    /// <summary>Held keys to the region, every tick (the flags are sent at least every 100 ms while held, as the
    /// desktop pilot does); nothing is touched while no key is held and nothing is braking, so the autopilot and the
    /// assistant's moves have the flags to themselves.</summary>
    void Drive(Body b, double dt, long now)
    {
        // a vehicle stop's own thread lets go of its press with these flags (WalkMode.Stop.cs > Watch), and a convoy's of
        // every key it holds once these ticks stop coming (WalkMode.Convoy.cs > ConvoyGuard)
        lock (_controlsLock)
        {
            _drivenAt = Environment.TickCount64;
            DriveFlags(b, dt, now);
        }
    }

    void DriveFlags(Body b, double dt, long now)
    {
        if (S.Client is not { Network.Connected: true } c) return;
        var mv = c.Self.Movement;
        bool driving = Driving(b);
        bool held = Held;
        int fwd = Get(K.Fwd) - Get(K.Back), side = Get(K.SideR) - Get(K.SideL), up = Get(K.Up) - Get(K.Down), turn = Get(K.TurnL) - Get(K.TurnR);
        if (!driving)
        {
            // the facing follows the body (a //face, the autopilot) whenever no key here moves or turns it. (Following only
            // a body unlike the one last sent here missed a turn back to that same rotation: //face north after an
            // autopilot had turned it, and the next held Up walked on at the autopilot's heading.)
            if (!held && !_wasHeld) _yaw = b.Yaw;
            if (_k[(int)K.TurnL] || _k[(int)K.TurnR]) { if (!_turnSmooth && _set.WalkTurnStep > 0 && now - _turnSince > 450) _turnSmooth = true; }
            else turn = 0;   // a tap turned its step already
            if (turn != 0 && _turnSmooth) _yaw += (float)(turn * _set.WalkTurnRate * Math.PI / 180 * dt);
        }
        bool braking = now < _brakeUntil && !held && !driving && !b.Flying;
        if (braking && now - _brakeFrom > 150 && Speed(b) < 0.1f) { _brakeUntil = 0; braking = false; }
        if (!held && !_wasHeld && !braking && !mv.Stop) return;

        mv.AtPos = fwd > 0; mv.AtNeg = fwd < 0; mv.FastAt = fwd != 0;
        mv.LeftPos = side < 0; mv.LeftNeg = side > 0; mv.FastLeft = side != 0;
        // her own Page Up and Page Down both down, on something she drives: each flag sent, as the viewer sends them (each
        // key sets its own), for a riding horse's "press PgUp and PgDn at once to stop flying": sent as their difference, they
        // sent nothing, and the blind tester's Teegle stayed 32 m up under 70 Page Downs. Anything else is as it
        // was: one key, or hers against a drive's own press (a flight's, which lets go while she holds either). F is both (BothPageKeys)
        bool both = driving && Hers(K.Up, now) && Hers(K.Down, now);
        if (both != _bothSent)
        {
            _bothSent = both;
            if (both && now < _bothUntil) S.Log.LogInformation("seated: Page Up and Page Down together by {Key}, both sent for {Ms} ms", BothKey, BothFor);
            else if (both) S.Log.LogInformation("seated: Page Up and Page Down held together, both sent");
        }
        mv.UpPos = up > 0 || both; mv.UpNeg = up < 0 || both; mv.FastUp = up != 0 || both;
        mv.NudgeAtPos = mv.NudgeAtNeg = mv.NudgeLeftPos = mv.NudgeLeftNeg = mv.NudgeUpPos = mv.NudgeUpNeg = false;
        if (driving) { mv.YawPos = turn > 0; mv.YawNeg = turn < 0; mv.TurnLeft = turn > 0; mv.TurnRight = turn < 0; }
        else mv.YawPos = mv.YawNeg = mv.TurnLeft = mv.TurnRight = false;
        mv.Stop = braking;
        bool rotated = false;
        if (!driving && (held || _wasHeld))
        {
            var body = LQuaternion.CreateFromAxisAngle(LVector3.UnitZ, _yaw);
            rotated = body != mv.BodyRotation;
            mv.BodyRotation = mv.HeadRotation = body;
        }
        bool run = !driving && (_set.WalkAlwaysRun || fwd != 0 && (Control.ModifierKeys & Keys.Shift) != 0);
        if (run != _ranSet) { mv.AlwaysRun = run; _ranSet = run; }

        // blocked: walking into something the region stops the avatar at
        if (HeldMove && !driving && !b.Flying && now - _moveSince > 700 && Speed(b) < 0.15f && !_toldBlocked)
        {
            _toldBlocked = true;
            float yaw = _yaw + (fwd < 0 ? MathF.PI : 0) + (side != 0 && fwd == 0 ? -side * MathF.PI / 2 : 0);
            Cue("walls", CueSounds.Cue.Blocked, "Blocked.", b, yaw);
        }
        _wasHeld = held;
        uint controls = mv.AgentControls;
        if (controls != _lastControls || (rotated && now - _sentAt > 50) || ((held || braking) && now - _sentAt > 100))
        {
            mv.SendUpdate(controls != _lastControls);
            _lastControls = controls;
            _sentAt = now;
        }
    }
}
