using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using LibreMetaverse;

namespace Sojourn.Access.Walk;

/// <summary>
/// A route's drive and its pace (docs/access-app.md > Walk mode > Recording a route > A drive > Going down, Off the pace), after
/// the blind tester's drives of one day (38 km in seven vehicles; `local/analyses/one day-route-9-drives.md`):
/// - Going down: where the track ahead goes down, Up is let go sooner, by what the slope would add to the speed meanwhile. A
///   climb recorded played backwards is a descent asked at the climb's pace, and the drive held Up to it, then braked: on what
///   were the forward drive's climbs her cars pressed Down 2.5 times as often backwards (12-29's bike, 3 times).
/// - Off the pace: a vehicle well under the route's pace with Up held, or well over it, for about 20 s, said once, with its gear
///   where it has said one ("Gear 2", as hers do in chat): her car in fourth went 13.8 m/s where 7.8 was asked and was braked
///   104 times a km, and the bus, the pickup and a car in a low gear kept to 55-65% of the pace for minutes, and nothing said so.
/// - How it coasts: for the log, how much it gains with Up let go and no Down, on the flat and going down (whether letting go of
///   Up slows it at all is what the first says).
/// Claude Opus 5.5.
/// </summary>
public sealed partial class WalkMode
{
    // Going down: the track's fall over the next RouteDownAhead seconds at her speed (RouteDownOver metres at least) on the
    // ground; past RouteDownFrom, Up is let go sooner by what the slope's pull adds over RouteDownFor seconds beyond that
    // (9.8 m/s² a fall of 1 in 1; the 3% stands in for friction), at most RouteDownMost and a third of the pace asked. The
    // track's heights are whole metres, so over 30 m a flat road near a half metre can read as 3.3%: a hair (0.05 m/s).
    // Offline (--route-pace-check over Route 9's heights from her log, driven backwards) a made-up car that rolls freely pressed
    // Down 28 times a km going down where it had 34; one that rolls half as freely, no fewer. The slope's pull has to be braked
    // off whatever Up does, and forwards the climb slows it by itself, which is most of why the climbs braked less
    const float RouteDownFrom = 0.03f, RouteDownFor = 1.5f, RouteDownMost = 4f, RouteDownOver = 30f, RouteDownAhead = 2f;
    const float Gravity = 9.8f;

    /// <summary>How steeply the track goes down ahead of <paramref name="along"/> (fall over run; below 0 climbing), over
    /// RouteDownAhead seconds at <paramref name="speed"/> and RouteDownOver metres at least, on the ground: 0 for a track kept
    /// without heights, with a jump's arc in it, or too near its end to say.</summary>
    static float TrackFalls(RouteRun r, float along, float speed)
    {
        float to = MathF.Min(r.S[^1], along + MathF.Max(RouteDownOver, speed * RouteDownAhead));
        if (to - along < RouteDownOver / 2 || r.Z(along) is not { } z0 || r.Z(to) is not { } z1) return 0;
        for (float s = along; s <= to; s += 2.5f) if (r.AirAt(s)) return 0;
        return (z0 - z1) / (to - along);
    }

    /// <summary>How far under the pace asked Up is let go where the track ahead <paramref name="falls"/> so steeply (m/s; 0 on
    /// the flat or climbing). Not in flight nor to a card's waypoints (their pace is theirs); the caller leaves it out coming to
    /// a jump, in the air and climbing.</summary>
    static float RouteEarly(RouteRun r, float falls, float target) => r.Fly != null || r.Leg != null || target <= 0 || falls <= RouteDownFrom ? 0
        : MathF.Min(MathF.Min(RouteDownMost, target / 3), Gravity * MathF.Max(0, falls - RouteDownFrom) * RouteDownFor);

    /// <summary>The seconds of a stop on the way from its point <paramref name="w"/>, with those within RouteWaitWithin after it
    /// that it waits next (one crept on from is kept as two, a few metres apart): said once, as their total.</summary>
    static int WaitsFrom(RouteRun r, int w)
    {
        int secs = 0;
        for (int i = w; i < r.P.Length && r.S[i] <= r.S[w] + RouteWaitWithin; i++) secs += r.Track.Points[i].Wait;
        return secs;
    }

    // --- off the pace ----------------------------------------------------------------------------------------------------
    // Over its last PaceOverFor of driving counted (not setting off, its first PaceFrom or PaceAfterWait after a stop; not waiting
    // or slowing for a stop, in the air, at a crossing, backing off, going down or climbing steeper than PaceClimb; nor steering
    // PaceAim or more off, PaceOff off the track or crawling under PaceCrawl, which are the way's trouble, not the gear's; nor a
    // pace asked under PaceFloor), within the last PaceWithin, and over the later half of that too (a slow
    // spell that's over isn't said): its speed came to under PaceUnder of the pace asked with Up held at least PaceUpShare of
    // the time and no more than PaceDownsMost Downs meanwhile (slow from the drive's own braking isn't the gear: her car in
    // second on Route 9 went at 0.62 of the pace over 20 s, a Down taking 9-13 m/s off every 2 s), or over PaceOver of it.
    // Her second-gear cars on Route 9 came to 0.86-0.95 over whole drives; the bus and a car in second 0.59-0.6, the pickup
    // in first 0.53, her car in fourth about 1.7. Replayed roughly over her logs of 12-29 to 12-31 (their 2 s lines), it would
    // have spoken for the pickup in first twice, the bus and two cars in first or second, and her bike twice, once in second
    // on her sky track, and for nothing else (her horse moves in steps, which this leaves out; the fourth gear lasted 22 s).
    const long PaceOverFor = 20_000, PaceWithin = 30_000, PaceTick = 200, PaceAfterWait = 3000, PaceAfterCrossing = 3000;
    const float PaceFloor = 3f, PaceUnder = 0.7f, PaceOver = 1.4f, PaceUpShare = 0.85f, PaceFrom = 30f, PaceClimb = 0.05f;
    const float PaceAim = 0.5f, PaceOff = 3f, PaceCrawl = 1.5f;
    const int PaceDownsMost = 2;

    /// <summary>A drive's speed against its pace asked over its last while of driving (OffPace.Verdict).</summary>
    internal sealed class OffPace
    {
        readonly List<(long T, long W, float Fwd, float Target, bool Up)> _at = new();
        readonly List<long> _downs = new();
        long _last;
        public int? Gear;   // the gear the seat said as this was measured (a change starts it again)

        public void Clear() { _at.Clear(); _downs.Clear(); _last = 0; }

        /// <summary>A Down the drive pressed, counted or not.</summary>
        public void Down(long now)
        {
            _downs.Add(now);
            while (_downs.Count > 0 && now - _downs[0] > PaceWithin) _downs.RemoveAt(0);
        }

        /// <summary>A moment of driving counted: its speed, the pace asked, and whether Up was held.</summary>
        public void Add(long now, float fwd, float target, bool up)
        {
            long w = _last == 0 ? 0 : Math.Min(PaceTick, now - _last);
            _last = now;
            _at.Add((now, w, fwd, target, up));
            int old = _at.FindIndex(x => now - x.T <= PaceWithin);
            if (old > 0) _at.RemoveRange(0, old);
        }

        /// <summary>A moment not counted: the next counted one weighs nothing (what's between isn't driving at the pace).</summary>
        public void Skip() => _last = 0;

        /// <summary>-1 well under the pace with Up held, 1 well over it, else 0; its speed and the pace asked, on average, and the
        /// Downs meanwhile.</summary>
        public (int Sign, float Speed, float Asked, int Downs) Verdict()
        {
            long w = 0, up = 0, from = 0;
            double fwd = 0, target = 0, halfFwd = 0, halfTarget = 0;
            for (int i = _at.Count - 1; i >= 0 && w < PaceOverFor; i--)
            {
                var x = _at[i];
                (w, fwd, target, from) = (w + x.W, fwd + x.Fwd * x.W, target + x.Target * x.W, x.T);
                if (x.Up) up += x.W;
                if (w <= PaceOverFor / 2) (halfFwd, halfTarget) = (fwd, target);
            }
            if (w < PaceOverFor || target <= 0 || halfTarget <= 0) return (0, 0, 0, 0);
            float speed = (float)(fwd / w), asked = (float)(target / w), ratio = speed / asked, half = (float)(halfFwd / halfTarget);
            int downs = _downs.Count(t => t >= from);
            int sign = ratio < PaceUnder && half < PaceUnder && up >= PaceUpShare * w && downs <= PaceDownsMost ? -1
                : ratio > PaceOver && half > PaceOver ? 1 : 0;
            return (sign, speed, asked, downs);
        }
    }

    // each said once a drive (its track), a vehicle (its seat) and a gear, and which way off: not again at each resume
    readonly HashSet<string> _paceTold = new();

    /// <summary>Each tick of a route's drive, once its keys are decided: whether it's off the pace (said), and how it coasts.</summary>
    void RoutePaceTick(Convoy c, RouteRun r, Body b, long now, float fwd, float target, float falls, float err, bool waiting, bool air, bool backing, float? rise)
    {
        RouteCoast(c, r, now, fwd, waiting, air, backing, rise);
        var p = r.Pace;
        int? gear = GearOf(b);
        if (gear != p.Gear) { p.Clear(); p.Gear = gear; }
        if (c.Back) p.Down(now);
        bool counted = r.Leg == null && r.Fly == null && !c.Learned.Stepping && !waiting && !air && !backing && r.StopAt < 0 && r.Along - r.Began > PaceFrom
            && r.BackOffSince == 0 && _vstop == null && target >= PaceFloor && fwd >= PaceCrawl && MathF.Abs(err) < PaceAim && r.Off < PaceOff
            && falls <= RouteDownFrom && falls >= -PaceClimb && (rise ?? 0) > -RouteDownFrom && (rise ?? 0) < PaceClimb
            && now - r.WaitOverAt > PaceAfterWait && now - c.CrossedAt > PaceAfterCrossing;
        if (!counted) { p.Skip(); return; }
        p.Add(now, fwd, target, c.Fwd);
        var (sign, speed, asked, downs) = p.Verdict();
        if (sign == 0) return;
        p.Clear();
        string key = $"{b.SeatName}|{r.Track.Points.Count}:{r.S[^1]:0}|{sign}|{gear}";
        if (!_paceTold.Add(key)) return;
        ConvoyLog(Inv($"route: {(sign < 0 ? "under" : "over")} the pace for 20 s: {speed:0.0} m/s where {asked:0.0} is asked, {downs} of Down, at {r.Along:0} m along")
            + (gear is { } g0 ? $", in gear {g0} (the seat says)" : ", no gear said"));
        string hint = gear is { } g
            ? sign < 0 ? $" A gear higher than {g} may let it keep up." : $" A gear lower than {g} may hold it steadier."
            : SaysPageUpFlies(b) ? "" : sign < 0 ? " If it has gears, a higher one may let it keep up." : " If it has gears, a lower one may hold it steadier.";
        // (not "going well under": it can be heard as praise)
        string who = b.SeatName ?? "The vehicle";
        string text = (sign < 0
            ? $"{who} is going slower than the route: about {SpeedWords(speed)}, where the route goes at {MathF.Round(asked):0}."
            : $"{who} is going faster than the route: about {SpeedWords(speed)}, where the route goes at {MathF.Round(asked):0}{(downs > PaceDownsMost ? ", so I keep braking" : "")}.") + hint;
        if (InTurn is { } turn) { Kept(text, recent: false); turn(text); } else ByItself(text);
    }

    // --- the gear the seat says --------------------------------------------------------------------------------------------
    // "Gear 2", "gear: 3", "Shifted to gear 4": her cars, bus, pickup and bike say theirs in chat as it changes and as she sits

    static readonly Regex GearWords = new(@"\bgear\b\s*:?\s*(-?\d{1,2})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    readonly ConcurrentDictionary<UUID, (string Name, int Gear, long At)> _gearsSaid = new();

    /// <summary>The gear a line says, if it says one.</summary>
    public static int? GearIn(string? text) =>
        text != null && GearWords.Match(text) is { Success: true } m && int.TryParse(m.Groups[1].Value, out var g) ? g : null;

    /// <summary>A line an object said (the network's thread): its gear kept, if it says one.</summary>
    void GearHeard(UUID source, string name, string text)
    {
        if (GearIn(text) is not { } g) return;
        _gearsSaid[source] = (name, g, Environment.TickCount64);
        if (_gearsSaid.Count > 64)
            foreach (var old in _gearsSaid.OrderBy(kv => kv.Value.At).Take(_gearsSaid.Count - 64).ToList()) _gearsSaid.TryRemove(old.Key, out _);
    }

    /// <summary>The gear the seat last said it's in (a part of it, or something speaking under its name), 1 or more; null where
    /// it hasn't said (or said neutral or reverse).</summary>
    int? GearOf(Body b)
    {
        (int Gear, long At)? best = null;
        foreach (var (id, said) in _gearsSaid)
        {
            bool seat = S.Region?.PrimById(id) is { } p && b.Linkset?.Contains(p.LocalID) == true
                || b.SeatName is { } n && said.Name.Trim().Equals(n.Trim(), StringComparison.OrdinalIgnoreCase);
            if (seat && (best is not { } was || said.At > was.At)) best = (said.Gear, said.At);
        }
        return best is { Gear: > 0 } g ? g.Gear : null;
    }

    // --- how it coasts, for the log ------------------------------------------------------------------------------------------
    // With Up let go for CoastAfter and no Down for a second, its gain in speed over each CoastOver, by the slope under it

    const long CoastAfter = 600, CoastOver = 1000;

    /// <summary>A drive's coasting and going down, for its summary line.</summary>
    internal sealed class RouteSlopes
    {
        public long From;                 // a stretch coasting since (0: not), its speed and place then
        public float FromFwd, FromAlong;
        public readonly float[] Gain = new float[3];   // summed gains (m/s²) going down, on the flat, climbing
        public readonly int[] Looks = new int[3];
        public float EarlyFor, DownFor, LastAlong = float.NaN;   // metres it let go early over, and went down steeper than RouteDownFrom
    }

    void RouteCoast(Convoy c, RouteRun r, long now, float fwd, bool waiting, bool air, bool backing, float? rise)
    {
        var k = r.Slopes;
        bool coasting = !c.Fwd && !c.PressUp && now - c.FwdOffAt >= CoastAfter && now - c.BackAt >= 1000 && c.KickAt == 0 && _vstop == null
            && !waiting && !air && !backing && now - c.CrossedAt > 2000 && fwd > 2 && r.BackOffSince == 0 && !c.Learned.Stepping;
        if (!coasting) { k.From = 0; return; }
        if (k.From == 0) { (k.From, k.FromFwd, k.FromAlong) = (now, fwd, r.Along); return; }
        if (now - k.From < CoastOver) return;
        float run = r.Along - k.FromAlong;
        float? grade = run >= 5 && r.Z(k.FromAlong) is { } z0 && r.Z(r.Along) is { } z1 ? (z1 - z0) / run : rise;
        if (grade is { } gr)
        {
            int at = gr < -RouteDownFrom ? 0 : gr > RouteDownFrom ? 2 : 1;
            k.Gain[at] += (fwd - k.FromFwd) * 1000f / (now - k.From);
            k.Looks[at]++;
        }
        (k.From, k.FromFwd, k.FromAlong) = (now, fwd, r.Along);
    }

    /// <summary>At a drive's end, for the log: how far it went down and let go of Up early, and how it gained coasting.</summary>
    void RoutePaceSummary(RouteRun r)
    {
        var k = r.Slopes;
        if (k.DownFor < 1 && k.Looks.Sum() == 0) return;
        string Gain(int i, string where) => k.Looks[i] == 0 ? "" : Inv($"{(k.Gain[i] / k.Looks[i] >= 0 ? "+" : "")}{k.Gain[i] / k.Looks[i]:0.0} m/s a second {where} ({k.Looks[i]} looks), ");
        string coast = Gain(1, "on the flat") + Gain(0, "going down") + Gain(2, "climbing");
        ConvoyLog(Inv($"route: going down on {k.DownFor:0} m of the track, Up let go early on {k.EarlyFor:0} m of it")
            + (coast.Length > 0 ? $"; with Up let go and no Down it went {coast.TrimEnd(',', ' ')}" : ""));
    }

    /// <summary>Each tick, for the log: how it goes down now (the 2 s line), and the metres since the last tick going down and
    /// let go of early (the summary).</summary>
    static void RouteSlopeCount(RouteRun r, float early, float falls)
    {
        var k = r.Slopes;
        (r.Early, r.Falls) = (early, falls);
        float d = float.IsNaN(k.LastAlong) ? 0 : Math.Clamp(r.Along - k.LastAlong, 0, 30);
        k.LastAlong = r.Along;
        if (falls > RouteDownFrom) k.DownFor += d;
        if (early > 0) k.EarlyFor += d;
    }
}
