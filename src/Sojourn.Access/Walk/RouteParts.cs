using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Sojourn.Access.Walk;

/// <summary>
/// A route too long for one notecard, saved as parts that play on into each other (docs/access-app.md > Walk mode >
/// Recording a route > In parts). A Second Life notecard holds 65,536 bytes of text (the viewer's LLNotecard::MAX_SIZE,
/// where its editor stops), and the blind tester's evening of driving, 390 steps, failed to save. Cut
/// between steps, every line as it was, each part at most MostBytes:
/// - where she stands, before any step but a wait (a touch keeps its pause, a ride its waits), as far on as fits;
///   failing that, or where that leaves a part under half full, between two drives she sits for, the part after
///   beginning with the seat's `//sit` as a route begun seated does. A drive too long for a part by itself is cut into
///   drives first, each at its slowest place on the ground near where the part is full (a stop, often): played, the
///   vehicle stops there a moment;
/// - a part after the first begins with a "Starts in" line for where the one before ended, as a recorded route does,
///   so played on from there its lines are read in that region's metres (each `//go xyz` is in the frame of the region
///   the step before ended in), and played by itself from elsewhere it goes there first (Commands.ToStartAsync). The
///   region's name is the route's where it gives one, else the map's; with neither, the line is left out;
/// - "Comes after NAME part 1." before a part's first step and "Goes on in NAME part 3." as its last line: Commands
///   plays the next part on as one finishes (backwards, the part before), and older builds read them out as notes.
/// Written by Claude Opus 5.5.
/// </summary>
public static class RouteParts
{
    /// <summary>What a Second Life notecard holds: its text in UTF-8 bytes (LLNotecard::MAX_SIZE; the wiki's Limits).</summary>
    public const int NotecardBytes = 65_536;
    /// <summary>The most a route's notecard is given, a little under that.</summary>
    public const int MostBytes = 64_000;
    const int StartsAtMost = 160;   // a part's "Starts in" line, at most (a region's name is 35 characters at most in SL)

    static readonly Regex GoesOnLine = new(@"^Goes on in (.+?)(, backwards)?(, on foot)?\.$", RegexOptions.CultureInvariant);
    static readonly Regex ComesAfterLine = new(@"^Comes after (.+)\.$", RegexOptions.CultureInvariant);

    public static string PartName(string name, int k) => $"{name} part {k}";

    /// <summary>The line a route ends with to go on in <paramref name="card"/> when it finishes (backwards: that card's
    /// route played backwards; on foot: walked, as `//route NAME, on foot` plays it, written only into lines being played so).</summary>
    public static string GoesOn(string card, bool backwards = false, bool onFoot = false) =>
        $"Goes on in {card}{(backwards ? ", backwards" : "")}{(onFoot ? ", on foot" : "")}.";

    /// <summary>The lines played on foot (Commands.PlayOnFootAsync): their last line, where it says where they go on, says that's
    /// walked too, so the next part isn't played as written, its drive with her standing (a joined route's new piece, ridden as
    /// it was recorded). In the lines, so a pause and a resume keep it.</summary>
    public static List<string> OnFoot(List<string> lines)
    {
        if (GoesOnFrom(lines) is not { Back: false, OnFoot: false } on) return lines;
        var o = new List<string>(lines);
        o[o.FindLastIndex(l => l.Trim().Length > 0)] = GoesOn(on.Card, onFoot: true);
        return o;
    }

    /// <summary>Line i is a part's line saying where it goes on (the route's last) or which part comes before it (before
    /// its first step): not a note to read out.</summary>
    public static bool Marker(IReadOnlyList<string> lines, int i)
    {
        var t = lines[i].Trim();
        if (GoesOnLine.IsMatch(t))
        {
            for (int j = i + 1; j < lines.Count; j++) if (lines[j].Trim().Length > 0) return false;
            return true;
        }
        if (ComesAfterLine.IsMatch(t))
        {
            for (int j = 0; j < i; j++) if (Commands.IsCommand(lines[j])) return false;
            return true;
        }
        return false;
    }

    /// <summary>The notecard a route goes on in when it finishes (its last line), and whether backwards, or on foot; null for none.</summary>
    public static (string Card, bool Back, bool OnFoot)? GoesOnFrom(IReadOnlyList<string> lines)
    {
        for (int i = lines.Count - 1; i >= 0; i--)
        {
            var t = lines[i].Trim();
            if (t.Length == 0) continue;
            return GoesOnLine.Match(t) is { Success: true } m ? (m.Groups[1].Value, m.Groups[2].Success, m.Groups[3].Success) : null;
        }
        return null;
    }

    /// <summary>The notecard a part comes after (its "Comes after" line before its first step), or null.</summary>
    public static string? ComesAfterOf(IReadOnlyList<string> lines)
    {
        foreach (var l in lines)
        {
            var t = l.Trim();
            if (Commands.IsCommand(t)) break;
            if (ComesAfterLine.Match(t) is { Success: true } m) return m.Groups[1].Value;
        }
        return null;
    }

    /// <summary>A route as parts: each part's lines (one part, the route as it was, when it fits), and how many of its
    /// drives were cut into pieces to fit.</summary>
    public sealed record Split(List<List<string>> Parts, int DrivesCut);

    /// <summary>The route's lines as parts named <paramref name="name"/> part 1, part 2 and so on (see the class), each at
    /// most <paramref name="most"/> bytes. Throws when a step alone is longer than a part (only a note could be).</summary>
    public static async Task<Split> SplitAsync(IReadOnlyList<string> route, string name, RouteReverse.RegionNamer regionOf, int most = MostBytes)
    {
        var lines = route.Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (Bytes(lines) <= most) return new Split([lines], 0);
        var (bounds, drivesCut) = Cuts(lines, name, most);
        var seats = Seats(lines);
        var names = new Dictionary<(int, double, double), string?>();
        var parts = new List<List<string>>();
        for (int k = 1; k < bounds.Count; k++)
        {
            int from = bounds[k - 1], to = bounds[k];
            var part = new List<string>();
            if (k > 1)
            {
                if (await StartsAsync(lines, from, regionOf, names) is { } starts) part.Add(starts);
                part.Add($"Comes after {PartName(name, k - 1)}.");
                if (seats[from].Seated && seats[from].Sit is { } sit) part.Add(sit);
            }
            part.AddRange(lines.GetRange(from, to - from));
            if (k < bounds.Count - 1) part.Add(GoesOn(PartName(name, k + 1)));
            if (Bytes(part) > most) throw new InvalidOperationException($"part {k} came out at {Bytes(part)} bytes");   // (StartsAtMost is too little)
            parts.Add(part);
        }
        return new Split(parts, drivesCut);
    }

    /// <summary>Text's bytes as a notecard counts them: its lines joined by newlines, in UTF-8.</summary>
    public static int Bytes(IReadOnlyList<string> lines) => lines.Sum(l => Encoding.UTF8.GetByteCount(l)) + Math.Max(0, lines.Count - 1);

    static int LineBytes(string l) => Encoding.UTF8.GetByteCount(l) + 1;

    /// <summary>At each line, before it: whether she's seated (since a sit or a drive, until she stands, walks or
    /// teleports), and the `//sit` she sat by, if it had one.</summary>
    static (bool Seated, string? Sit)[] Seats(List<string> lines)
    {
        var o = new (bool, string?)[lines.Count + 1];
        bool seated = false;
        string? sit = null;
        for (int i = 0; i < lines.Count; i++)
        {
            o[i] = (seated, sit);
            switch (Verb(lines[i]))
            {
                case "sit": (seated, sit) = (true, lines[i]); break;
                case "drive": seated = true; break;
                case "stand" or "unsit" or "go" or "tp": (seated, sit) = (false, null); break;
            }
        }
        o[lines.Count] = (seated, sit);
        return o;
    }

    /// <summary>Where each part begins (0 first) and the route's end last, and how many drives were cut: each part as far
    /// on as fits, cut where she stands before any step but a wait, else between two drives she sits for (the part after
    /// then begins with her sit). A cut is after a step, so the notes after one go with the part after, read where it
    /// begins. A drive too long for a part by itself, or one that can't move to the next part, is cut into two drives
    /// where the part is full (Cut), in <paramref name="lines"/> itself, so a drive is only ever cut where a part ends.</summary>
    static (List<int> Bounds, int DrivesCut) Cuts(List<string> lines, string name, int most)
    {
        var bounds = new List<int> { 0 };
        int start = 0, drivesCut = 0;
        string? rest = null;   // the rest of the drive cut last
        for (int k = 1; ; k++)
        {
            int n = lines.Count;
            var seats = Seats(lines);
            var at = new long[n + 1];   // the bytes of the lines before each
            for (int i = 0; i < n; i++) at[i + 1] = at[i] + LineBytes(lines[i]);
            long head = k == 1 ? 0 : Head(PartName(name, k - 1), seats[start]);
            if (head + at[n] - at[start] <= most) break;
            long tail = LineBytes(GoesOn(PartName(name, k + 1)));
            // where it can be cut: 2 where she stands (not before a wait), 1 between two drives she sits for
            int stands = -1, seated = -1, b = start + 1;
            for (; b < n && head + at[b] - at[start] + tail <= most; b++)
            {
                int c = b - 1;
                if (!Commands.IsCommand(lines[c]) || NextCommand(lines, b) is not { } next) continue;
                if (!seats[b].Seated) { if (Verb(lines[next]) != "pause") stands = b; }
                else if (Verb(lines[c]) == "drive" && Verb(lines[next]) == "drive") seated = b;
            }
            int over = b - 1;   // the line that doesn't fit
            // where she stands, unless that leaves the part under half full and a cut between drives goes further
            int cut = stands > 0 && !(seated > stands && head + at[stands] - at[start] < most / 2) ? stands : Math.Max(seated, stands);
            // a drive that doesn't fit a part by itself, cut where this part is full (unless that's little of it and the
            // part can end before the drive); one that would, cut only if the part can't end before it
            long room = most - (head + at[over] - at[start] + tail);
            bool alone = LineBytes(lines[over]) + Head(PartName(name, k), seats[over + 1]) + tail <= most;
            bool again = ReferenceEquals(lines[over], rest);   // (the same drive's rest: counted once)
            if (Verb(lines[over]) == "drive" && (cut <= start || !alone && room >= most / 4) && Cut(lines, over, room))
            {
                if (!again) drivesCut++;
                rest = lines[over + 1];
                cut = over + 1;
            }
            if (cut <= start) throw new InvalidOperationException("one of its steps is too long for a notecard");
            bounds.Add(cut);
            start = cut;
        }
        bounds.Add(lines.Count);
        return (bounds, drivesCut);
    }

    /// <summary>What a part after the first has before its lines, at most: its "Starts in" line, which part it comes
    /// after, and her sit where it begins seated.</summary>
    static long Head(string before, (bool Seated, string? Sit) seat) =>
        StartsAtMost + 1 + LineBytes($"Comes after {before}.") + (seat.Seated && seat.Sit is { } s ? LineBytes(s) : 0);

    static int? NextCommand(List<string> lines, int from)
    {
        for (int i = from; i < lines.Count; i++) if (Commands.IsCommand(lines[i])) return i;
        return null;
    }

    /// <summary>The `//drive` at line i cut into two drives, one after the other, the first at most <paramref name="room"/>
    /// bytes: at its slowest place on the ground (not in a jump, nor at its takeoff or landing) in the last quarter of
    /// what fits, a stop's wait there dropped (a drive stands still at its ends anyway). The first in the drive's frame,
    /// the second in the frame of the region the first ends in, as a route's next step is. False if under two points
    /// fit.</summary>
    static bool Cut(List<string> lines, int i, long room)
    {
        // (its frame put far from 0, as RouteReverse reads routes, so every region it crosses has a corner)
        ulong origin = RouteReverse.Handle((0, RouteReverse.Corner, RouteReverse.Corner));
        if (DriveTrack.Parse(Words(lines[i]), origin) is not { } track) return false;
        var pts = track.Points.ToList();
        bool Fits(int e) => LineBytes(Piece(pts, 0, e).Line(origin)) <= room;
        if (!Fits(1)) return false;
        int lo = 1, hi = pts.Count - 1;   // (the whole doesn't fit)
        while (hi - lo > 1)
        {
            int mid = (lo + hi) / 2;
            if (Fits(mid)) lo = mid; else hi = mid;
        }
        bool Ground(int j) => !pts[j].Air && (j == 0 || !pts[j - 1].Air) && (j + 1 >= pts.Count || !pts[j + 1].Air);
        int c = lo;
        for (int j = lo; j >= 1 && j >= lo * 3 / 4; j--)
            if (Ground(j) && (!Ground(c) || pts[j].V < pts[c].V)) c = j;
        lines[i] = Piece(pts, 0, c).Line(origin);
        lines.Insert(i + 1, Piece(pts, c, pts.Count - 1).Line(RouteReverse.Handle((0, RouteReverse.Region(pts[c].X), RouteReverse.Region(pts[c].Y)))));
        return true;
    }

    /// <summary>Points a to e as a drive of their own: no wait at a cut end.</summary>
    static DriveTrack Piece(List<DriveTrack.Point> pts, int a, int e)
    {
        var p = pts.GetRange(a, e - a + 1);
        if (a > 0) p[0] = p[0] with { Wait = 0 };
        if (e < pts.Count - 1) p[^1] = p[^1] with { Wait = 0 };
        return new DriveTrack(p);
    }

    /// <summary>The "Starts in" line for a part beginning at line <paramref name="from"/>: where the route is by then, read
    /// as the player reads it, in the metres of the region it's in, that region named by the route or the map; null when
    /// nothing can name it.</summary>
    static async Task<string?> StartsAsync(List<string> lines, int from, RouteReverse.RegionNamer regionOf, Dictionary<(int, double, double), string?> names)
    {
        var parsed = RouteReverse.Parse(lines.GetRange(0, from), lenient: true);
        var at = parsed.Places[^1];
        if (!at.Known || parsed.Islands[at.Island] is not { } first) return null;
        double cx = RouteReverse.Region(at.X), cy = RouteReverse.Region(at.Y);
        int east = (int)Math.Round((cx - RouteReverse.Corner) / 256), north = (int)Math.Round((cy - RouteReverse.Corner) / 256);
        if (!names.TryGetValue((at.Island, cx, cy), out var name))
            names[(at.Island, cx, cy)] = name = east == 0 && north == 0 ? first : await regionOf(first, east, north);
        if (name == null) return null;
        double x = Math.Clamp(Math.Round(at.X - cx), 0, 255), y = Math.Clamp(Math.Round(at.Y - cy), 0, 255);
        return string.Create(CultureInfo.InvariantCulture, $"Starts in {name}, at {x:0}, {y:0}") + (at.Z is { } z ? string.Create(CultureInfo.InvariantCulture, $", {Math.Round(z):0}.") : ".");
    }

    static string Verb(string line)
    {
        if (!Commands.IsCommand(line)) return "";
        var w = Words(line, verb: true).FirstOrDefault();
        return w == null ? "" : w.ToLowerInvariant().TrimEnd(':');
    }

    /// <summary>A `//` line's words after its command word (with it, <paramref name="verb"/>).</summary>
    static IEnumerable<string> Words(string line, bool verb = false)
    {
        var w = line.Trim()[2..].TrimStart('/').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return verb ? w : w.Skip(1);
    }
}
