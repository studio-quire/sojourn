using LibreMetaverse;
using Microsoft.Extensions.Logging;

namespace Sojourn.Access.Walk;

/// <summary>
/// Turning a vehicle she drives a step a tap (docs/access-app.md > Walk mode > Turning a vehicle a step): a tap of Left or
/// Right holds its turn for her until the seat faces the next point that far round the compass (walk_drive_turn_step,
/// 22.5 degrees by default, 45 the other choice), as walking's taps land on the compass's points; lets go a little before,
/// by how long this vehicle has gone on turning after a let-go (learned as she drives); and once it has settled says where
/// it faces, as H says it. Taps add up; a key held past a tap turns it while it's down, as before. A vehicle's turn is a
/// rate that depends on its speed and its own script, and a sighted driver closes the loop by eye; she had only H after a
/// pause. On her motorbike (a region): standing still, twenty Lefts left it facing north (it turns only while
/// it moves, as most vehicles do); rolling under 1 m/s, Lefts swung it 50 degrees and it swung back 40 by itself; at 4 m/s
/// the Lefts she'd pressed turned it 225 degrees in 3 s. Only on a seat whose script keeps the turn and drive keys, not on
/// rails or a throttle (what's driven there isn't steered), nor while a drive steers for her. Standing still on one that
/// doesn't turn there, the turn is let go of within about a second and that's said, and at once after that.
/// The let-go doesn't wait on the window's thread, held for seconds on her PC (Driving after someone > The window's thread
/// held): each tick leaves the turn held only until a time it sets (the let-go it predicts between ticks, or a little past
/// the next tick's due), and a thread of its own lets go then. Written by Claude Opus 5.5.
/// </summary>
public sealed partial class WalkMode
{
    const long TurnTapHeld = 450;        // a press of Left or Right longer than this turns it while it's down, as walking's
    const long TurnPressLeast = 100;     // long enough to reach the vehicle's script
    // the most a tick leaves the turn held without the next tick (a busy window's ticks come late by less: the convoy's
    // guard waits 300 ms); a stall of the window's thread past it turns her at most this long more
    const long TurnLease = 250;
    const long TurnNoProgress = 1200, TurnHoldMost = 8000;
    const long TurnSettleLeast = 300, TurnSettleMost = 2500;
    const double TurnProgress = 2, TurnMoved = 4, TurnWrongWay = 10;   // degrees
    // seconds a vehicle goes on turning after a let-go at the rate it was turning then (the network both ways, and its turn
    // running down): a first guess, then the median of the last few seen on that seat at about that speed (standing, under
    // 2 m/s, faster: the test's kart went on 0.7-1.1 s standing and 0.5 moving, 2026-12-14), else at any speed
    const double TurnFirstCoast = 0.25, TurnCoastMost = 1.0;
    const int TurnCoastsKept = 6;
    const long TurnFit = 350;            // ms of the seat's facings its turning is fitted over

    static int TurnBand(float speed) => speed < 0.3f ? 0 : speed < 2f ? 1 : 2;
    static readonly string[] TurnBands = { "standing", "under 2 m/s", "at 2 m/s or more" };

    /// <summary>What a seat's turning has shown, kept by its name for the session.</summary>
    sealed class TurnLearned
    {
        public readonly List<double>[] Coasts = { new(), new(), new() };
        public bool? TurnsStill;

        public double Coast(int band) => Median(Coasts[band].Count > 0 ? Coasts[band] : Coasts.SelectMany(c => c).ToList()) ?? TurnFirstCoast;

        public string CoastFrom(int band) => Coasts[band].Count > 0 ? $"from {Coasts[band].Count} {TurnBands[band]}"
            : Coasts.Any(c => c.Count > 0) ? $"from {Coasts.Sum(c => c.Count)} at other speeds" : "a first guess";

        static double? Median(List<double> xs) => xs.Count == 0 ? null : xs.Order().ElementAt(xs.Count / 2);
    }

    readonly Dictionary<string, TurnLearned> _turnLearned = new();

    /// <summary>A step turn under way: held, then settling. Degrees are Second Life's (0 east, counter-clockwise),
    /// unwrapped as _facings has them.</summary>
    sealed class SeatTurn(string seat, TurnLearned learned)
    {
        public readonly string Seat = seat;
        public readonly TurnLearned Learned = learned;
        public int Dir;                          // 1 left, -1 right
        public int Taps;
        public double Start, Target, Facing, Rate;
        public long PressAt, ProgressAt, LetGoAt;
        public double PressFrom, Best;           // the facing as this press began, the furthest it has turned since
        public float PressSpeed;
        public int Band;                         // TurnBand at the press
        public double LetGoFacing, LetGoRate;
        public bool Learnable;                   // let go where it was judged to (not a stall, nor a turn that stopped)
        public volatile bool Holding;            // (changed under _controlsLock)
        public long Until, LapsedAt;             // (Volatile) the hold's end unless a tick moves it; when the thread let go
        public long UntilSetAt;
        public long GuardLate;                   // (Volatile) the longest its own thread went without looking, ms: the whole app held
        public bool UntilFinal;                  // Until is the let-go predicted, not only the next tick's due
        public double UntilFacing, UntilRate;
    }

    SeatTurn? _seatTurn;
    bool _seatTurnKey;   // the turn key last pressed is a vehicle's step: Down() reads the step's hold, not the key

    // the seat's facings as the region sent them, unwrapped (on past 360 as it turns), each when a tick first saw it
    readonly List<(long T, double Deg)> _facings = new();
    float _facingRaw;
    string? _facingSeat;

    void TurnLog(string line)
    {
        Log($"seat turn: {line}");
        S.Log.LogInformation("seat turn: {Line}", line);
    }

    static string FacingLine(double compass) => $"Facing {Bearings.Point(compass)}, {Bearings.ToSl(compass)} degrees.";
    static string SlDeg(double sl) => $"{Math.Round(Bearings.Norm(sl), 1) % 360:0.#}";
    static string StillLine(string seat) => $"{seat} doesn't turn standing still: drive it forward a little, then turn.";

    /// <summary>A seat a tap turns a step: one she drives, whose script keeps the turn keys and the drive keys.</summary>
    bool SeatSteps(Body b) => _set.WalkDriveTurnStep > 0 && b.Sitting && _convoy == null && _railTrack == null && Throttle == null
        && (S.ControlsKept & (ScriptControlChange.RotateLeft | ScriptControlChange.RotateRight)) != 0
        && (S.ControlsKept & (ScriptControlChange.Forward | ScriptControlChange.Back)) != 0;

    bool SeatTurnDown(K k) => _turnSmooth && _k[(int)k] || _seatTurn is { Holding: true } t && (t.Dir > 0) == (k == K.TurnL);

    void FacingTick(Body b, long now)
    {
        if (!b.Sitting)
        {
            if (!SeatInDoubt(b)) { _facings.Clear(); _facingSeat = null; }
            return;
        }
        string seat = b.SeatName ?? _seatName ?? "Your seat";
        if (seat != _facingSeat) { _facings.Clear(); _facingSeat = seat; }
        if (_facings.Count > 0 && b.Yaw == _facingRaw) return;
        double deg = _facings.Count == 0 ? b.Yaw * 180 / Math.PI : _facings[^1].Deg + Wrap(b.Yaw - _facingRaw) * 180 / Math.PI;
        _facingRaw = b.Yaw;
        _facings.Add((now, deg));
        while (_facings.Count > 2 && now - _facings[0].T > 2000) _facings.RemoveAt(0);
    }

    /// <summary>Where the seat faces now and how fast it's turning (degrees a second, plus to the left): a line fitted to its
    /// facings over the last TurnFit before the newest (her motorbike's wobbled at a crawl), carried on from there a little;
    /// no news for a quarter second (a seat that isn't moving isn't sent) is not turning.</summary>
    (double Deg, double Rate) FacingNow(long now)
    {
        if (_facings.Count == 0) return (double.NaN, 0);
        var (tn, dn) = _facings[^1];
        if (now - tn > 250 || _facings.Count < 2) return (dn, 0);
        int from = _facings.Count - 1;
        while (from > 0 && tn - _facings[from - 1].T <= TurnFit) from--;
        if (from == _facings.Count - 1) from--;   // the one before however old: the first news after standing
        int n = _facings.Count - from;
        double mt = 0, md = 0;
        for (int i = from; i < _facings.Count; i++) { mt += (_facings[i].T - tn) / 1000.0; md += _facings[i].Deg; }
        (mt, md) = (mt / n, md / n);
        double sxx = 0, sxy = 0;
        for (int i = from; i < _facings.Count; i++)
        {
            double x = (_facings[i].T - tn) / 1000.0 - mt;
            sxx += x * x;
            sxy += x * (_facings[i].Deg - md);
        }
        double rate = sxx > 1e-9 ? sxy / sxx : 0;
        return (md - rate * mt + rate * Math.Min(now - tn, 150) / 1000.0, rate);
    }

    /// <summary>The next point of the step's compass that way, at least gap past from.</summary>
    static double NextPoint(double from, int dir, double gap, double step) =>
        dir > 0 ? Math.Ceiling((from + gap) / step - 1e-9) * step : Math.Floor((from - gap) / step + 1e-9) * step;

    /// <summary>A tap of Left (1) or Right (-1) on a vehicle she drives (SeatSteps): its turn held until it faces the next
    /// point of the step's compass that way, from where the taps before were taking it (taps add up), else at least half a
    /// step on from where it faces. Standing still on one seen not to turn there, said at once, nothing pressed.</summary>
    void SeatTurnTap(int dir, Body b, long now)
    {
        string seat = b.SeatName ?? _seatName ?? "Your seat", key = dir > 0 ? "Left" : "Right";
        double step = _set.WalkDriveTurnStep;
        float speed = Math.Max(Speed(b), SeatSpeed(1000) ?? 0);
        var (facing, rate) = FacingNow(now);
        if (double.IsNaN(facing)) facing = b.Yaw * 180 / Math.PI;
        var t = _seatTurn is { } going && going.Seat == seat ? going : null;
        bool fresh = t == null;
        if (t == null)
        {
            if (_seatTurn is { } other) TurnEnd(other, "another seat");
            if (!_turnLearned.TryGetValue(seat, out var learned)) _turnLearned[seat] = learned = new TurnLearned();
            if (learned.TurnsStill == false && speed < 0.3f && !_k[(int)K.Fwd] && !_k[(int)K.Back])
            {
                TurnLog($"{key} standing still, on a seat seen not to turn standing still: nothing pressed, said");
                Line(StillLine(seat));
                return;
            }
            t = new SeatTurn(seat, learned) { Start = facing };
            _seatTurn = t;
            var mine = t;
            new Thread(() => SeatTurnGuard(mine)) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "seat turn" }.Start();
        }
        double target = NextPoint(fresh ? facing : t.Target, dir, step / 2, step);
        // (one already passed, or about to be: an overshoot past it, or the other way back near where it faces)
        if (!fresh && (target - facing) * dir < step / 4) target = NextPoint(facing, dir, step / 2, step);
        string how = fresh ? "" : !t.Holding ? " again as it settled" : t.Dir == dir ? " again" : ", the other way";
        bool press = !t.Holding || t.Dir != dir;
        (t.Dir, t.Target) = (dir, target);
        t.Taps++;
        if (press)
        {
            (t.PressAt, t.ProgressAt, t.PressFrom, t.Best, t.PressSpeed, t.Band) = (now, now, facing, facing, speed, TurnBand(speed));
            (t.LetGoAt, t.Learnable) = (0, false);
            Volatile.Write(ref t.LapsedAt, 0);
        }
        (t.UntilFinal, t.UntilSetAt) = (false, now);
        Volatile.Write(ref t.Until, Math.Max(now, t.PressAt + TurnPressLeast) + TurnLease);
        lock (_controlsLock)
        {
            t.Holding = true;
            // sent now, as the next Drive would: no wait for the tick (nor a window held just after the tap)
            if (S.Client is { Network.Connected: true } c)
            {
                var mv = c.Self.Movement;
                (mv.YawPos, mv.YawNeg, mv.TurnLeft, mv.TurnRight) = (dir > 0, dir < 0, dir > 0, dir < 0);
                mv.SendUpdate(true);
                (_lastControls, _sentAt) = (mv.AgentControls, now);
            }
        }
        var l = t.Learned;
        TurnLog($"{key}{how}: to {SlDeg(target)}, facing {SlDeg(facing)} ({Math.Abs(target - facing):0} to go), at {speed:0.0} m/s, "
            + $"turning {Math.Abs(rate):0} a second; its coast {l.Coast(t.Band):0.00} s ({l.CoastFrom(t.Band)})");
    }

    /// <summary>Each tick, before Drive: the seat's facing, a key held past a tap turning it smoothly, and a step turn
    /// held or settling.</summary>
    void SeatTurnTick(Body b, long now)
    {
        FacingTick(b, now);
        if (_seatTurnKey && !_turnSmooth && (_k[(int)K.TurnL] || _k[(int)K.TurnR]) && now - _turnSince > TurnTapHeld)
        {
            _turnSmooth = true;
            if (_seatTurn is { } held) TurnEnd(held, "the key held past a tap: turning while it's down");
            return;
        }
        if (_seatTurn is not { } t) return;
        if (!b.Sitting)
        {
            // a crossing's moment, the seat not sent yet: the hold lapses at its time (the guard), and the rest waits
            if (!SeatInDoubt(b)) TurnEnd(t, "off the seat");
            return;
        }
        if ((b.SeatName ?? _seatName ?? "Your seat") != t.Seat) { TurnEnd(t, "on another seat"); return; }
        (t.Facing, t.Rate) = FacingNow(now);
        if (double.IsNaN(t.Facing)) return;
        if (t.Holding) TurnHold(t, b, now); else TurnSettle(t, now);
    }

    void TurnHold(SeatTurn t, Body b, long now)
    {
        double toGo = (t.Target - t.Facing) * t.Dir, towards = t.Rate * t.Dir, moved = (t.Facing - t.PressFrom) * t.Dir;
        if ((t.Facing - t.Best) * t.Dir > TurnProgress) (t.Best, t.ProgressAt) = (t.Facing, now);
        if (moved >= TurnMoved && t.PressSpeed < 0.3f) t.Learned.TurnsStill = true;
        long held = now - t.PressAt;
        if (now - t.ProgressAt >= TurnNoProgress || held >= TurnHoldMost || moved <= -TurnWrongWay && held >= 300)
        {
            TurnStuck(t, b, now, moved);
            return;
        }
        double lead = Math.Max(0, towards) * t.Learned.Coast(t.Band);
        if (held >= TurnPressLeast && toGo <= lead)
        {
            TurnLetGo(t, now, toGo <= 0 ? "past its point" : "its point within its coast");
            return;
        }
        long left = towards > 1 ? (long)((toGo - lead) / towards * 1000) : long.MaxValue;
        long until = Math.Max(t.PressAt + TurnPressLeast, now + Math.Min(left, TurnLease));
        (t.UntilFinal, t.UntilSetAt, t.UntilFacing, t.UntilRate) = (left <= TurnLease, now, t.Facing + t.Rate * (until - now) / 1000, t.Rate);
        Volatile.Write(ref t.Until, until);
    }

    void TurnLetGo(SeatTurn t, long now, string why)
    {
        lock (_controlsLock) t.Holding = false;
        (t.LetGoAt, t.LetGoFacing, t.LetGoRate, t.Learnable) = (now, t.Facing, t.Rate, true);
        double short_ = (t.Target - t.Facing) * t.Dir;
        TurnLog($"let go facing {SlDeg(t.Facing)}, {Math.Abs(short_):0} {(short_ >= 0 ? "short of" : "past")} {SlDeg(t.Target)}, "
            + $"turning {Math.Abs(t.Rate):0} a second, {now - t.PressAt} ms into the press: {why}");
    }

    /// <summary>The guard let go at the hold's time: the let-go predicted between ticks, or no tick since the last renewal
    /// (the window's thread held up).</summary>
    void TurnLapsed(SeatTurn t, long now)
    {
        long at = Volatile.Read(ref t.LapsedAt);
        t.LetGoAt = at == 0 ? now : at;
        if (t.UntilFinal)
        {
            (t.LetGoFacing, t.LetGoRate, t.Learnable) = (t.UntilFacing, t.UntilRate, true);
            TurnLog($"let go between ticks at the time foreseen, facing about {SlDeg(t.UntilFacing)} of {SlDeg(t.Target)}, "
                + $"turning {Math.Abs(t.UntilRate):0} a second, {t.LetGoAt - t.PressAt} ms into the press");
        }
        else
        {
            (t.LetGoFacing, t.LetGoRate, t.Learnable) = (t.Facing, t.Rate, false);
            TurnLog($"no tick for {now - t.UntilSetAt} ms ({(Volatile.Read(ref t.GuardLate) >= ConvoyGuardAfter ? "the whole app held up" : "the window's thread held up")}): the turn let go {t.LetGoAt - t.UntilSetAt} ms "
                + $"after the last, {t.LetGoAt - t.PressAt} ms into the press; facing {SlDeg(t.Facing)} now, of {SlDeg(t.Target)}");
        }
    }

    /// <summary>After the let-go: once it has stopped turning (or nearly: OpenSim lets a turn run down slowly), or 2.5 s on,
    /// where it faces is said, and how far it went on after the let-go is learned.</summary>
    void TurnSettle(SeatTurn t, long now)
    {
        if (t.LetGoAt == 0) TurnLapsed(t, now);
        if (_k[(int)K.TurnL] || _k[(int)K.TurnR]) return;   // (a tap's key still down: up soon, or held on, smoothly)
        long since = now - t.LetGoAt;
        bool still = Math.Abs(t.Rate) < Math.Max(6, 0.15 * Math.Abs(t.LetGoRate));
        if (since < TurnSettleLeast || !still && since < TurnSettleMost) return;
        double final = _facings.Count > 0 ? _facings[^1].Deg : t.Facing;
        double after = (final - t.LetGoFacing) * t.Dir, off = (final - t.Target) * t.Dir, towards = t.LetGoRate * t.Dir;
        var l = t.Learned;
        string learnt = "";
        if (t.Learnable && towards >= 10)
        {
            var coasts = l.Coasts[t.Band];
            coasts.Add(Math.Clamp(after / towards, 0, TurnCoastMost));
            if (coasts.Count > TurnCoastsKept) coasts.RemoveAt(0);
            learnt = $"; its coast {after / towards:0.00} s by that, {l.Coast(t.Band):0.00} now ({l.CoastFrom(t.Band)})";
        }
        TurnLog($"settled facing {SlDeg(final)}, {since} ms after the let-go{(still ? "" : ", still turning")}: {after:+0;-0} after it, "
            + $"{Math.Abs(off):0} {(off >= 0 ? "past" : "short of")} {SlDeg(t.Target)}, {Math.Abs(final - t.Start):0} in all from "
            + $"{t.Taps} tap{(t.Taps == 1 ? "" : "s")}{learnt}");
        _seatTurn = null;
        // (OpenSim's kart, standing, went on turning 10-20 degrees a second for seconds after a let-go: what's said is then
        // only where it faces for now)
        var line = FacingLine(Bearings.Norm(90 - final));
        Cue("turns", CueSounds.Cue.Turn, still ? line : $"{line[..^1]}, still turning.");
    }

    /// <summary>Held without its turning on for a while: let go. Turned some first (slowed to a stop, or it turns only so
    /// far): it settles and where it faces is said. Not turned at all: said why, and a seat that doesn't turn standing
    /// still is known for it.</summary>
    void TurnStuck(SeatTurn t, Body b, long now, double moved)
    {
        lock (_controlsLock) t.Holding = false;
        float speed = Math.Max(Speed(b), SeatSpeed(1000) ?? 0);
        if (moved >= TurnMoved)
        {
            (t.LetGoAt, t.LetGoFacing, t.LetGoRate, t.Learnable) = (now, t.Facing, t.Rate, false);
            TurnLog($"let go facing {SlDeg(t.Facing)} of {SlDeg(t.Target)}, {now - t.PressAt} ms into the press: "
                + (now - t.PressAt >= TurnHoldMost ? "held as long as a step is" : $"it stopped turning on {now - t.ProgressAt} ms before, at {speed:0.0} m/s"));
            return;
        }
        _seatTurn = null;
        string key = t.Dir > 0 ? "Left" : "Right";
        bool still = speed < 0.3f && t.PressSpeed < 0.3f, wrong = moved <= -TurnWrongWay;
        if (still && !wrong) t.Learned.TurnsStill = false;
        TurnLog($"no turn {now - t.PressAt} ms into the press ({moved:+0;-0}), at {speed:0.0} m/s: let go, said");
        Line(wrong ? $"{t.Seat} turned the other way, so I let go of {key}."
            : still ? StillLine(t.Seat) : $"{t.Seat} didn't turn, so I let go of {key}.");
    }

    /// <summary>A step turn ended before its time: its hold let go (the next Drive sends that), nothing said.</summary>
    void TurnEnd(SeatTurn t, string why)
    {
        lock (_controlsLock) t.Holding = false;
        if (_seatTurn == t) _seatTurn = null;
        TurnLog($"ended: {why}");
    }

    /// <summary>A step turn's own thread: lets go of the turn at the hold's time, sending the flags without it at once,
    /// whatever the window's thread is doing.</summary>
    void SeatTurnGuard(SeatTurn t)
    {
        long looked = Environment.TickCount64;
        while (_seatTurn == t)
        {
            long now = Environment.TickCount64;
            if (now - looked > t.GuardLate) Volatile.Write(ref t.GuardLate, now - looked);
            looked = now;
            if (t.Holding && Environment.TickCount64 >= Volatile.Read(ref t.Until))
                lock (_controlsLock)
                {
                    if (t.Holding && _seatTurn == t)
                    {
                        t.Holding = false;
                        Volatile.Write(ref t.LapsedAt, Environment.TickCount64);
                        if (S.Client is { Network.Connected: true } c)
                        {
                            var mv = c.Self.Movement;
                            mv.YawPos = mv.YawNeg = mv.TurnLeft = mv.TurnRight = false;
                            mv.SendUpdate(true);
                            (_lastControls, _sentAt) = (mv.AgentControls, Environment.TickCount64);
                        }
                    }
                }
            Thread.Sleep(5);
        }
    }
}
