using System.Globalization;
using System.Text.RegularExpressions;

namespace Sojourn.Access.Walk;

/// <summary>
/// The loops (or parts) of one card, each under a heading of its own, so one can be played by itself
/// (docs/access-app.md > `//` commands > One loop of a card). The trail cards made for the blind tester are written so:
///
///     # Nitida Ridge Trail
///     ## Loop 1: Nitida Breeze (about 1 km)
///     Starts in Nitida Breeze at 46, 124, 40.
///     //go xyz ...
///     ## Loop 2: Nitida Nova (about 900 m)
///     Starts in Nitida Nova at 60, 75, 31: teleport there by the region name ...
///
/// Not RouteParts, which is one route cut over several notecards. Written by Claude Opus 5.6.
/// </summary>
public static class RouteLoops
{
    /// <summary>A loop: its heading's words, and its lines (the heading first) from From up to To.</summary>
    public sealed record Loop(string Title, int From, int To)
    {
        /// <summary>"Loop 2" of "Loop 2: Nitida Nova (about 900 m)".</summary>
        public string Short => Title.Split(':')[0].Trim();
    }

    static readonly Regex Heading = new(@"^(#+)\s*(.*?)\s*#*$", RegexOptions.CultureInvariant);

    /// <summary>A route's start as a person writes it: RouteReverse.StartsLine, or without its comma, or with more words after the
    /// numbers. RouteWay keeps to the strict one, which marks a route the recorder wrote.</summary>
    public static readonly Regex Starts = new(@"^Starts in (.+?),? at (-?\d+(?:\.\d+)?), ?(-?\d+(?:\.\d+)?)(?:, ?(-?\d+(?:\.\d+)?))?(?!\d)", RegexOptions.CultureInvariant);

    static readonly Regex TeleportLine = new(@"^//\s*tp\s+([^/:]+)/(\d+)/(\d+)(?:/(\d+))?$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    static readonly Regex Point = new(@"^//\s*go\s+(?:xyz\s+)?(-?\d+(?:\.\d+)?)\s*,\s*(-?\d+(?:\.\d+)?)(?:\s*,\s*(-?\d+(?:\.\d+)?))?", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>A heading's words, or any other line as it is: what's read out (a reader says each # as "number").</summary>
    public static string Words(string line) => Heading.Match(line.Trim()) is { Success: true } m && m.Groups[2].Length > 0 ? m.Groups[2].Value : line;

    /// <summary>A card's loops: the highest level of heading that two or more with steps under them share. Empty for a card
    /// that's one route.</summary>
    public static List<Loop> Of(IReadOnlyList<string> lines)
    {
        var heads = lines.Select((l, i) => (M: Heading.Match(l.Trim()), I: i)).Where(h => h.M.Success && h.M.Groups[2].Length > 0)
            .Select(h => (Level: h.M.Groups[1].Length, Title: h.M.Groups[2].Value, h.I)).ToList();
        foreach (var level in heads.Select(h => h.Level).Distinct().Order())
        {
            var loops = new List<Loop>();
            for (int k = 0; k < heads.Count; k++)
            {
                if (heads[k].Level != level) continue;
                int next = heads.FindIndex(k + 1, h => h.Level <= level);
                int to = next < 0 ? lines.Count : heads[next].I;
                if (lines.Skip(heads[k].I).Take(to - heads[k].I).Any(Commands.IsCommand)) loops.Add(new(heads[k].Title, heads[k].I, to));
            }
            if (loops.Count >= 2) return loops;
        }
        return [];
    }

    /// <summary>The loop meant by "loop 2", "2" or a word or more of its heading; null when none is, or more than one.</summary>
    public static Loop? Find(IReadOnlyList<Loop> loops, string words)
    {
        words = words.Trim().TrimEnd('.', ':');
        if (words.Length == 0) return null;
        Loop? Only(Func<Loop, bool> which) => loops.Where(which).Take(2).ToList() is [var one] ? one : null;
        var whole = new Regex($@"(?<!\w){Regex.Escape(words)}(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (Only(l => l.Short.Equals(words, StringComparison.OrdinalIgnoreCase)) is { } named) return named;
        // (a number is the loop's own before its place on the card, and never one in its title's other words: "about 2 km")
        if (Regex.Match(words, @"^(?:[A-Za-z]+\s+)?(\d+)$") is { Success: true } n && int.TryParse(n.Groups[1].Value, out int number))
        {
            var numbered = new Regex($@"(?<!\d){number}(?!\d)", RegexOptions.CultureInvariant);
            return Only(l => numbered.IsMatch(l.Short)) ?? (!loops.Any(l => l.Short.Any(char.IsDigit)) && number >= 1 && number <= loops.Count ? loops[number - 1] : null);
        }
        return Only(l => whole.IsMatch(l.Title));
    }

    /// <summary>One loop's lines, to play as a route. One that doesn't say where it starts gets a start at its first point, in the
    /// region the card was in by then, so it can be played from elsewhere; left out where a walk before it crosses a border, or a
    /// teleport goes somewhere this can't read, as its region isn't known then.</summary>
    public static List<string> Lines(IReadOnlyList<string> lines, Loop loop)
    {
        var own = lines.Skip(loop.From).Take(loop.To - loop.From).Where((_, k) => !RouteParts.Marker(lines, loop.From + k)).ToList();
        int first = own.FindIndex(Commands.IsCommand);
        if (own.Take(first).Any(l => Starts.IsMatch(l)) || Point.Match(own[first]) is not { Success: true } p) return own;
        string? region = null;
        foreach (var l in lines.Take(loop.From))
        {
            if (Starts.Match(l) is { Success: true } s) region = s.Groups[1].Value;
            else if (TeleportLine.Match(l) is { Success: true } t) region = t.Groups[1].Value.Trim();
            else if (Regex.IsMatch(l, @"^//\s*(tp|drive|sit)\b", RegexOptions.IgnoreCase)) region = null;
            else if (Point.Match(l) is { Success: true } q && (Outside(q.Groups[1]) || Outside(q.Groups[2]))) region = null;
        }
        if (region != null && !Outside(p.Groups[1]) && !Outside(p.Groups[2]))
            own.Insert(first, $"Starts in {region} at {p.Groups[1].Value}, {p.Groups[2].Value}{(p.Groups[3].Success ? $", {p.Groups[3].Value}" : "")}.");
        return own;
    }

    static bool Outside(Group g) => double.Parse(g.Value, CultureInfo.InvariantCulture) is < 0 or >= 256;

    /// <summary>What was typed, taken as a card's name and one of its loops, the likeliest first: "NAME, loop 2", "NAME loop 2",
    /// "NAME 2". Asked only when no notecard has all of it as its name.</summary>
    public static IEnumerable<(string Card, string Loop)> Asked(string typed)
    {
        int comma = typed.LastIndexOf(',');
        if (comma > 0 && typed[(comma + 1)..].Trim() is { Length: > 0 } after) yield return (typed[..comma].Trim(), after);
        if (Regex.Match(typed, @"^(.+?),?\s+((?:[A-Za-z]+\s+)?\d+)$") is { Success: true } m)
        {
            yield return (m.Groups[1].Value, m.Groups[2].Value);
            // ("Astoria 2": the word before the number may be the name's own)
            if (Regex.Match(typed, @"^(.+?),?\s+(\d+)$") is { Success: true } n && n.Groups[1].Value != m.Groups[1].Value) yield return (n.Groups[1].Value, n.Groups[2].Value);
        }
    }
}
