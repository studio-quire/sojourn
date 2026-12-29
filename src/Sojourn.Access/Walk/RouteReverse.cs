using System.Globalization;
using System.Text.RegularExpressions;
using LibreMetaverse;

namespace Sojourn.Access.Walk;

/// <summary>
/// A route played backwards (docs/access-app.md > Walk mode > Recording a route > Played backwards; the blind tester's
/// ask of one day, to drive back down a sky track she'd recorded going up): the route's lines turned into the lines
/// of the way back, which `//route back NAME` plays as any route, so resuming, skipping and the frames across borders work
/// as they do going forward. A route is read as places and the moves between them (a walk, a teleport, a drive), with
/// what's done at each place (notes, waits, touches, sitting, standing); backwards it's the places from the last to the
/// first, each move turned round and what was done at each place kept there:
/// - positions are made whole across borders by following the frames as the player does (each line in the frame of the
///   region the step before ended in, 256 m regions, the old routes' edge points read as Commands.InFrameBefore and
///   NearerInFrameBefore read them), then written again in the frame of the region the step before ends in going back;
/// - heights as the route carries them (its start, the Zs written, a teleport's, a drive's): a Z where that changes by
///   over a metre going back, as the recorder writes them; only an estimate, as sub-metre steps never wrote one;
/// - sitting and standing at a place: what's done there split at each sit and stand, the pieces in reverse order, each
///   sit turned into standing up and each stand into sitting on what it stood up from; so a chair sat on and left comes
///   out as it was, and sitting on a vehicle, its drive and standing up come out as sitting on it at the far end, the
///   drive back and standing up at the near end. Ended seated, it begins on that seat; begun seated, it ends seated;
/// - a touch made standing, before walking on (a door, most likely), is done going back 5 m along the way on the far
///   side of it, before walking back through (a point is added there); one before a teleport is left out (the teleport
///   turned round goes back by itself);
/// - a walk back to a seat's own place (where a drive ended, or the route's start begun seated) stops 2 m short of it;
/// - a teleport goes back to where it left from: within the region by `//go tp xyz`, to another by `//tp` and an
///   SLurl, which needs that region's name (the route's start or a teleport's own, else asked of the map);
/// - a drive's points in reverse, each with its speed, wait, air mark and height: so a jump is taken from the side it
///   landed on, and a climb's speeds are the pace coming down.
/// A ride, a `//tp` by landmark and any line it can't turn round are refused, said with the step.
/// Written by Claude Opus 5.5.
/// </summary>
public static class RouteReverse
{
    /// <summary>The grid's metres where a route's first region is taken to be (and each region a teleport goes to):
    /// far from 0, so a route's frames never go below it.</summary>
    public const uint Corner = 1u << 30;
    const double Size = 256;
    const double TouchBack = 5;        // a touch done going back this far along the way past where it was touched
    const double SeatShort = 2;        // a walk back to a seat's own place stops this short of it ...
    const double SeatNear = 3;         // ... and none goes when it's nearer than this

    /// <summary>The name of the region <paramref name="east"/> and <paramref name="north"/> regions from the one called
    /// <paramref name="region"/>, as the map has it; null when it can't say.</summary>
    public delegate Task<string?> RegionNamer(string region, int east, int north);

    /// <summary>The way back (Lines), or why there's none (Why, words for the person, after "NAME can't be played
    /// backwards: "); Jumps, how many jumps its drives take from their landing side; Moved and LeftOut, the touches done
    /// further back along the way and those left out (the log).</summary>
    public sealed record Result(List<string>? Lines, string? Why, int Jumps = 0, int Moved = 0, int LeftOut = 0, int Shortened = 0);

    public enum By { Start, Walk, Teleport, Drive }
    public enum Do { Note, Pause, Touch, Sit, Stand }

    /// <summary>Something done at a place: its line (a touch's pause after it in After; a stand's sit, the line of the sit
    /// it stood up from); Seated, done seated; First, the route's first line (begun seated).</summary>
    public sealed record Thing(Do Kind, string Line, string? After = null, string? SitLine = null, bool Seated = false, bool First = false);

    /// <summary>A place in the route: the grid's metres (Island: which teleport to another region it's after, as places
    /// before and after one aren't known relative to each other), its height as far as the route says, how it was
    /// reached and the step that did; Seat, its position is a seat's own place.</summary>
    public sealed class Place
    {
        public int Island;
        public double X, Y;
        public float? Z;
        public By By;
        public bool Known = true;   // (the start, without a "Starts in" line, isn't)
        public bool Seat;
        public DriveTrack? Track;
        public int Step;
        public readonly List<Thing> Things = new();
        /// <summary>Touches done here going back, after what's done here: their own place was just through a door.</summary>
        public readonly List<Thing> Back = new();
        public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{By} {Island}:{X - Corner:0.0},{Y - Corner:0.0},{Z:0.0}");
    }

    /// <summary>A route read: its places (the first where it begins), each island's first region's name where it's
    /// written, the sit it ends on (its line; null: it ends standing), the notes before its first line (a heading, kept
    /// first going back too), or why it can't be turned round.</summary>
    public sealed record Parsed(List<Place> Places, List<string?> Islands, string? EndSeat, List<string> Heading, string? Why);

    /// <summary>RouteRecorder's first line: "Starts in REGION, at X, Y[, Z]." (Commands.ToStartAsync reads it too.)</summary>
    internal static readonly Regex StartsLine = new(@"^Starts in (.+), at (-?\d+(?:\.\d+)?), (-?\d+(?:\.\d+)?)(?:, (-?\d+(?:\.\d+)?))?\.$", RegexOptions.CultureInvariant);
    static readonly Regex RideNote = new(@"^Riding (.+) for about .+; the route waits as long, then stands up\.$", RegexOptions.CultureInvariant);

    // --- reading ---------------------------------------------------------------------------------------------------

    /// <summary>A route's lines read as places, its first region's corner at (<paramref name="cornerX"/>,
    /// <paramref name="cornerY"/>) in the grid's metres. A part's lines saying which part goes on from it or comes before
    /// (RouteParts) aren't notes of a place. <paramref name="lenient"/> (where a route in parts is cut): nothing refused,
    /// a ride read as its sit, waits and stand, and a move it can't follow (to someone, by landmark) leaving the places
    /// after it in a region nobody can name.</summary>
    public static Parsed Parse(IReadOnlyList<string> lines, double cornerX = Corner, double cornerY = Corner, bool lenient = false)
    {
        var places = new List<Place>();
        var islands = new List<string?> { null };
        var heading = new List<string>();
        var start = new Place { By = By.Start, X = cornerX + Size / 2, Y = cornerY + Size / 2, Known = false };
        places.Add(start);
        var cur = start;
        (int I, double X, double Y) frame = (0, cornerX, cornerY);
        (int I, double X, double Y)? before = null;
        float? z = null;
        Thing? openSit = null;
        int step = 0;
        bool any = false, touchLast = false;
        bool oldEdges = Commands.OldEdgePoints(lines);
        Parsed Refused(string why) => new(places, islands, null, heading, why);

        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0) continue;
            if (!Commands.IsCommand(line))
            {
                if (RouteParts.Marker(lines, i)) continue;
                if (!any && RouteLoops.Starts.Match(line) is { Success: true } s)
                {
                    islands[0] = s.Groups[1].Value;
                    start.X = cornerX + D(s.Groups[2].Value);
                    start.Y = cornerY + D(s.Groups[3].Value);
                    start.Z = z = s.Groups[4].Success ? (float)D(s.Groups[4].Value) : null;
                    start.Known = true;
                    continue;
                }
                if (!lenient && RideNote.Match(line) is { Success: true } r)
                    return Refused($"step {step + 1} is a ride on {r.Groups[1].Value}, which goes only where its seat takes it.");
                if (!any) heading.Add(line);
                else cur.Things.Add(new Thing(Do.Note, line));
                continue;
            }
            step++;
            var body = line[2..].TrimStart('/').Trim();
            var words = body.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var verb = words.Length == 0 ? "" : words[0].ToLowerInvariant().TrimEnd(':');
            var rest = words.Length == 0 ? "" : body[words[0].Length..].Trim();
            var at = frame;
            bool touch = false;
            switch (verb)
            {
                case "pause":
                    // (the recorder's pause after a touch, for a door to swing, goes where the touch goes)
                    if (touchLast && cur.Things.Count > 0 && cur.Things[^1] is { Kind: Do.Touch, After: null } t) cur.Things[^1] = t with { After = line };
                    else cur.Things.Add(new Thing(Do.Pause, line));
                    break;
                case "touch":
                    cur.Things.Add(new Thing(Do.Touch, line, Seated: openSit != null));
                    touch = true;
                    break;
                case "sit":
                    openSit = new Thing(Do.Sit, line, First: !any);
                    cur.Things.Add(openSit);
                    if (!any) cur.Seat = true;   // (begun seated: the start is the seat's own place)
                    break;
                case "stand" or "unsit":
                    cur.Things.Add(new Thing(Do.Stand, line, SitLine: openSit?.Line));
                    openSit = null;
                    break;
                case "go" when GoTarget(words) is { } g:
                    // (an old route's point after one kept just past a border, or one the 1527 recorder wrote in the frame
                    // of the region she'd left as she walked along its edge: in the frame before, as the player reads them)
                    if (!g.Tp && before is { } b && b != at && (ReadBefore(g.X, g.Y, at, b) || oldEdges && NearerBefore(g.X, g.Y, at, b, cur))) at = b;
                    cur = new Place { Island = at.I, X = at.X + g.X, Y = at.Y + g.Y, Z = g.Z ?? z, By = g.Tp ? By.Teleport : By.Walk, Step = step };
                    places.Add(cur);
                    frame = (at.I, Region(cur.X), Region(cur.Y));
                    break;
                case "tp" when Places.Parse(rest) is { } to:
                    islands.Add(to.Region);
                    cur = new Place { Island = islands.Count - 1, X = cornerX + to.X, Y = cornerY + to.Y, Z = (float)to.Z, By = By.Teleport, Step = step };
                    places.Add(cur);
                    frame = (cur.Island, Region(cur.X), Region(cur.Y));
                    break;
                case "drive" or "go" or "tp" or "follow" when lenient && (verb != "drive" || DriveTrack.Parse(words.Skip(1), Handle(at)) == null):
                    // (somewhere it can't follow: what comes after is in a region it can't name)
                    islands.Add(null);
                    cur = new Place { Island = islands.Count - 1, X = cornerX + Size / 2, Y = cornerY + Size / 2, Known = false, By = By.Walk, Step = step };
                    places.Add(cur);
                    frame = (cur.Island, cornerX, cornerY);
                    break;
                case "drive":
                    if (DriveTrack.Parse(words.Skip(1), Handle(at)) is not { } track) return Refused($"step {step}, a drive with no way written, can't be turned round.");
                    var end = track.Points[^1];
                    cur = new Place { Island = at.I, X = end.X, Y = end.Y, Z = end.Z ?? z, By = By.Drive, Track = track, Seat = true, Step = step };
                    places.Add(cur);
                    frame = (at.I, Region(cur.X), Region(cur.Y));
                    break;
                case "route" or "record":
                    break;   // (the player passes over them)
                default:
                    if (lenient) break;   // (a line done where she is)
                    return Refused($"step {step}, {Short(line)}, can't be turned round.");
            }
            z = cur.Z ?? z;
            before = at;
            any = true;
            touchLast = touch;
        }
        return new Parsed(places, islands, openSit?.Line, heading, null);
    }

    /// <summary>A `//go` line's point: `//go [tp] [xyz] X,Y[,Z]` (or the numbers apart), as GoAsync reads them; null for
    /// any other `//go` (to someone, a thing, a distance).</summary>
    static (double X, double Y, float? Z, bool Tp)? GoTarget(string[] words)
    {
        int i = 1;
        bool tp = i < words.Length && words[i].Equals("tp", StringComparison.OrdinalIgnoreCase);
        if (tp) i++;
        bool xyz = i < words.Length && words[i].Equals("xyz", StringComparison.OrdinalIgnoreCase);
        if (xyz) i++;
        var nums = string.Join(",", words.Skip(i)).Split(',', StringSplitOptions.RemoveEmptyEntries);
        if (nums.Length is < 2 or > 3) return null;
        var v = new double[nums.Length];
        for (int k = 0; k < nums.Length; k++)
            if (!double.TryParse(nums[k], NumberStyles.Float, CultureInfo.InvariantCulture, out v[k])) return null;
        return (v[0], v[1], v.Length > 2 ? (float)v[2] : null, tp);
    }

    /// <summary>Commands.InFrameBefore's rule: read in the frame she's in, the point is outside that region, and read in
    /// the frame before, inside it.</summary>
    static bool ReadBefore(double x, double y, (int I, double X, double Y) at, (int I, double X, double Y) before)
    {
        if (at.I != before.I) return false;
        static bool Inside(double a, double b) => a >= 0 && a < Size && b >= 0 && b < Size;
        return !Inside(x, y) && Inside(x + before.X - at.X, y + before.Y - at.Y);
    }

    /// <summary>Commands.NearerInFrameBefore's rule, for a route OldEdgePoints says the 1527 recorder wrote: read in the
    /// frame she's in, the point is over 128 m from where the step before ended (<paramref name="last"/>, standing in for
    /// where she is), and read in the frame before, within 10 m of it. Without it her club route's steps 77 to 79, along
    /// Region 21's edge with Region 18 in Region 21's metres, put every place after them a region east, and played
    /// backwards it started in Region 3 instead of Region 2 and walked the club's coordinates there.</summary>
    static bool NearerBefore(double x, double y, (int I, double X, double Y) at, (int I, double X, double Y) before, Place last)
    {
        if (at.I != before.I || !last.Known) return false;
        static double Off(double px, double py, Place q) => Math.Sqrt((px - q.X) * (px - q.X) + (py - q.Y) * (py - q.Y));
        return Off(at.X + x, at.Y + y, last) > 128 && Off(before.X + x, before.Y + y, last) <= 10;
    }

    // --- turning round -----------------------------------------------------------------------------------------------

    /// <summary>The route's lines backwards (see the class), or why it can't be.</summary>
    public static async Task<Result> ReverseAsync(IReadOnlyList<string> lines, RegionNamer nameOf)
    {
        var parsed = Parse(lines);
        if (parsed.Why != null) return new Result(null, parsed.Why);
        var places = parsed.Places;
        var (moved, leftOut) = MoveTouches(places);
        var names = new Dictionary<(int, double, double), string?>();
        async Task<string?> Name(int island, double cx, double cy)
        {
            if (parsed.Islands[island] is not { } first) return null;
            int east = (int)Math.Round((cx - Corner) / Size), north = (int)Math.Round((cy - Corner) / Size);
            if (east == 0 && north == 0) return first;
            if (!names.TryGetValue((island, cx, cy), out var name)) names[(island, cx, cy)] = name = await nameOf(first, east, north);
            return name;
        }

        var o = new List<string>();
        var end = places[^1];
        (int I, double X, double Y) frame = (end.Island, Region(end.X), Region(end.Y));
        if (end.Known && end.By != By.Start && await Name(end.Island, frame.X, frame.Y) is { } startName)
            o.Add(Inv($"Starts in {startName}, at {Math.Round(end.X - frame.X):0}, {Math.Round(end.Y - frame.Y):0}") + (end.Z is { } ez ? Inv($", {Math.Round(ez):0}.") : "."));
        o.AddRange(parsed.Heading);
        float? zWas = end.Z;
        // ended seated, it begins on that seat; else at the place it ended, as a recorded route begins (not a seat's own
        // place, which nobody standing beside it can walk onto)
        if (parsed.EndSeat is { } seat) o.Add(seat);
        else if (end.By is By.Walk or By.Teleport) o.Add($"//go xyz {N(end.X - frame.X)},{N(end.Y - frame.Y)}");

        int jumps = 0, shortened = 0;
        for (int k = places.Count - 1; k >= 0; k--)
        {
            var p = places[k];
            foreach (var t in Reversed(p.Things)) Emit(o, t);
            foreach (var t in p.Back) Emit(o, t);
            if (k == 0) break;
            var to = places[k - 1];
            switch (p.By)
            {
                case By.Walk:
                {
                    // (where it was begun from isn't a place of the route's: a recorded route walks to its start first)
                    if (to.By == By.Start && !(to.Known && (to.Seat || Dist(p, to) > 2))) break;
                    double x = to.X, y = to.Y;
                    if (to.Seat)
                    {
                        double d = Dist(p, to);
                        shortened++;
                        if (d < SeatNear) break;
                        (x, y) = (to.X + (p.X - to.X) * SeatShort / d, to.Y + (p.Y - to.Y) * SeatShort / d);
                    }
                    bool withZ = to.Z is { } tz && zWas is { } zw && Math.Abs(tz - zw) > 1;
                    o.Add(withZ ? $"//go xyz {N(x - frame.X)},{N(y - frame.Y)},{N(to.Z!.Value)}" : $"//go xyz {N(x - frame.X)},{N(y - frame.Y)}");
                    frame = (to.Island, Region(x), Region(y));
                    zWas = to.Z ?? zWas;
                    break;
                }
                case By.Teleport:
                {
                    if (to.By == By.Start && !to.Known) break;
                    double cx = Region(to.X), cy = Region(to.Y), lx = to.X - cx, ly = to.Y - cy;
                    if (to.Island == frame.I && cx == frame.X && cy == frame.Y)
                        o.Add(Inv($"//go tp xyz {Math.Round(lx):0},{Math.Round(ly):0}") + (to.Z is { } tz ? Inv($",{Math.Round(tz):0}") : ""));
                    else if (await Name(to.Island, cx, cy) is { } region)
                        o.Add($"//tp {Slurl(region, lx, ly, to.Z)}");
                    else
                        return new Result(null, parsed.Islands[to.Island] == null && to.Island == 0
                            ? $"it doesn't say which region it starts in, and going back, the teleport at step {p.Step} needs that."
                            : $"the map can't name the region the teleport at step {p.Step} leaves from, so there's no teleport back to it.");
                    frame = (to.Island, cx, cy);
                    zWas = to.Z ?? zWas;
                    break;
                }
                case By.Drive:
                {
                    var back = new DriveTrack(p.Track!.Points.Reverse().ToList());
                    o.Add(back.Line(Handle(frame)));
                    if (!back.Flown) jumps += back.Points.Where((q, i) => q.Air && (i == 0 || !back.Points[i - 1].Air)).Count();
                    var last = back.Points[^1];
                    frame = (frame.I, Region(last.X), Region(last.Y));
                    zWas = to.Z ?? last.Z ?? zWas;
                    break;
                }
            }
        }
        return new Result(o, null, jumps, moved, leftOut, shortened);
    }

    /// <summary>What's done at a place, backwards: the pieces between sitting and standing in reverse order, each sit
    /// turned into standing up and each stand into sitting on what it stood up from (one that stood up from nothing named
    /// is left out, and so is standing up from the seat the route began on, as it ends seated).</summary>
    public static List<Thing> Reversed(List<Thing> things)
    {
        var pieces = new List<List<Thing>> { new() };
        var seats = new List<Thing>();
        foreach (var t in things)
        {
            if (t.Kind is Do.Sit or Do.Stand) { seats.Add(t); pieces.Add(new()); }
            else pieces[^1].Add(t);
        }
        var o = new List<Thing>();
        for (int b = pieces.Count - 1; b >= 0; b--)
        {
            o.AddRange(pieces[b]);
            if (b == 0) break;
            var s = seats[b - 1];
            if (s.Kind == Do.Sit) { if (!s.First) o.Add(new Thing(Do.Stand, "//stand")); }
            else if (s.SitLine != null) o.Add(new Thing(Do.Sit, s.SitLine));
        }
        return o;
    }

    /// <summary>Touches made standing, with nothing but notes, waits and touches after them before walking on: done going
    /// back TouchBack along the way past where they were touched (a door to open before walking back through it), at the
    /// place there or a point added there, or at the last the walks reach. Before a teleport instead: left out. How many
    /// of each.</summary>
    static (int Moved, int LeftOut) MoveTouches(List<Place> places)
    {
        int moved = 0, leftOut = 0;
        for (int k = places.Count - 2; k >= 0; k--)
        {
            var p = places[k];
            var next = places[k + 1];
            int lastSeat = p.Things.FindLastIndex(t => t.Kind is Do.Sit or Do.Stand);
            var which = Enumerable.Range(0, p.Things.Count).Where(i => i > lastSeat && p.Things[i] is { Kind: Do.Touch, Seated: false }).ToList();
            if (which.Count == 0 || next.By is not (By.Walk or By.Teleport)) continue;
            var touches = which.Select(i => p.Things[i]).ToList();
            for (int i = which.Count - 1; i >= 0; i--) p.Things.RemoveAt(which[i]);
            if (next.By == By.Teleport) { leftOut += touches.Count; continue; }
            moved += touches.Count;
            double along = 0, px = p.X, py = p.Y;
            float? z = p.Z;
            Place at = next;
            // (from a start whose place isn't written, the way's length from it isn't known: done at the first point)
            for (int j = k + 1; p.Known && j < places.Count && places[j].By == By.Walk; j++)
            {
                var q = places[j];
                double seg = Math.Sqrt((q.X - px) * (q.X - px) + (q.Y - py) * (q.Y - py));
                at = q;
                if (along + seg >= TouchBack)
                {
                    if (along + seg - TouchBack > 1)
                    {
                        double f = (TouchBack - along) / seg;
                        at = new Place { Island = q.Island, X = px + (q.X - px) * f, Y = py + (q.Y - py) * f, Z = z, By = By.Walk, Step = q.Step };
                        places.Insert(j, at);
                    }
                    break;
                }
                along += seg;
                (px, py, z) = (q.X, q.Y, q.Z ?? z);
            }
            at.Back.AddRange(touches);
        }
        return (moved, leftOut);
    }

    static void Emit(List<string> o, Thing t)
    {
        o.Add(t.Kind == Do.Stand ? "//stand" : t.Line);
        if (t.After != null) o.Add(t.After);
    }

    // --- small things ------------------------------------------------------------------------------------------------

    internal static double Region(double v) => Math.Floor(v / Size) * Size;
    internal static ulong Handle((int I, double X, double Y) frame) => Utils.UIntsToLong((uint)frame.X, (uint)frame.Y);
    static double Dist(Place a, Place b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
    static double D(string s) => double.Parse(s, CultureInfo.InvariantCulture);
    static string N(double v) => Math.Round(v, 1).ToString("0.#", CultureInfo.InvariantCulture);
    static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
    static string Short(string line) => line.Length <= 40 ? line : line[..37].TrimEnd() + "...";

    /// <summary>An SLurl as the recorder writes them (RouteRecorder.Slurl); without a height where none is known.</summary>
    static string Slurl(string region, double x, double y, float? z) =>
        Inv($"http://maps.secondlife.com/secondlife/{Uri.EscapeDataString(region)}/{Math.Round(x):0}/{Math.Round(y):0}") + (z is { } h ? Inv($"/{Math.Round(h):0}") : "");
}
