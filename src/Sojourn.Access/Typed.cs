namespace Sojourn.Access;

/// <summary>Words someone typed to find a thing by its name.</summary>
static class Typed
{
    static readonly char[] Marks = ['"', '“', '”', '„', '«', '»', '\'', '‘', '’', '`'];

    /// <summary>The words without the quotation marks round them: a name copied as the assistant writes it ("The Dickens
    /// Project) found nothing in a tester's inventory, and a stray apostrophe nothing for another, the same evening
    /// (2026-12-10). A name that does begin with one is still found, as names are looked for by what they contain.</summary>
    public static string Name(string words) => words.Trim().Trim(Marks).Trim() is { Length: > 0 } name ? name : words.Trim();
}
