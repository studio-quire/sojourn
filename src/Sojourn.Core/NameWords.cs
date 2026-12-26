using System.Text.RegularExpressions;

namespace Sojourn.Core;

/// <summary>
/// Whether a thing's name is the one a person's words mean. By what it contains, and where that finds nothing by each of the
/// words: "#24" and "advent box 24" are "No 24 Advent Box" (the blind tester at an advent calendar: told six times
/// there was no object called that, 6 m from it, its name known). A number is a whole number: 24 isn't in "Booth 240".
/// Written by Claude Opus 5.6.
/// </summary>
public static class NameWords
{
    static readonly Regex Numbers = new(@"\d+", RegexOptions.CultureInvariant);

    /// <summary>Every word is in the name: a number as one of its numbers, any other by what it contains. "#", and a "no" or
    /// "number" before a number, are only ways to say it.</summary>
    public static bool Says(string name, string words)
    {
        var all = words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(w => w.Trim('#', '.', ',', ':', ';', '!', '?', '(', ')')).Where(w => w.Length > 0).ToList();
        var want = all.Where((w, i) => !(i + 1 < all.Count && Number(all[i + 1]) && w.ToLowerInvariant() is ("no" or "nr" or "number"))).ToList();
        if (want.Count == 0) return false;
        var numbers = Numbers.Matches(name).Select(m => m.Value.TrimStart('0')).ToHashSet();
        return want.All(w => Number(w) ? numbers.Contains(w.TrimStart('0')) : name.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>How well the name fits: 0, it holds the words as they are; 1, each of them; 2, they're a number that's only a
    /// part of one of its own; null, not at all.</summary>
    public static int? Fit(string name, string words)
    {
        words = words.Trim();
        bool held = words.Length > 0 && name.Contains(words, StringComparison.OrdinalIgnoreCase);
        if (held && Number(words) && !Says(name, words)) return 2;
        return held ? 0 : Says(name, words) ? 1 : null;
    }

    static bool Number(string w) => w.Length > 0 && w.All(char.IsAsciiDigit);
}
