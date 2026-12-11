using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Sojourn.Session.Media;

/// <summary>
/// A page an object keeps in itself (a data: address, the page's own text encoded in it): what web page it goes to or
/// holds, and its words. For Sojourn Access, which opens screens in the person's browser: a browser isn't given such a
/// page (as a file it could reach the PC's other files and the network's shares; browsers refuse data: addresses), but
/// what it shows is nearly always someone's player or site in a frame, and that has an address. Only looked through as
/// text, never run. Claude Opus 5.5, 2026-12-10, for a tester's friend whose panel showed one.
/// </summary>
public static class KeptPage
{
    /// <param name="Link">the web page it goes to or holds (http or https), or null</param>
    /// <param name="Words">what it says, tags and scripts left out; empty for a picture</param>
    public sealed record Inside(string? Link, string Words);

    static readonly Inside Nothing = new(null, "");
    static readonly ConcurrentDictionary<string, Inside> Known = new();
    const RegexOptions Loose = RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant;
    static Regex Re(string pattern) => new(pattern, Loose, TimeSpan.FromMilliseconds(200));

    // in the order they decide: where it sends you, what it holds, where it links to
    static readonly Regex[] Links =
    [
        Re("""<meta\b[^>]*\brefresh\b[^>]*\burl\s*=\s*['"]?(?<u>[^'">\s]+)"""),
        Re("""\blocation(?:\.href)?\s*=\s*['"](?<u>[^'"]+)|\blocation\.(?:replace|assign)\(\s*['"](?<u>[^'"]+)"""),
        Re("""<(?:iframe|frame|embed|video|audio|source)\b[^>]*?\bsrc\s*=\s*['"]?(?<u>[^'">\s]+)"""),
        Re("""<object\b[^>]*?\bdata\s*=\s*['"]?(?<u>[^'">\s]+)"""),
        Re("""<a\b[^>]*?\bhref\s*=\s*['"]?(?<u>[^'">\s]+)|\bwindow\.open\(\s*['"](?<u>[^'"]+)"""),
    ];
    static readonly Regex Unsaid = Re(@"<(script|style)\b.*?</\1\s*>|<!--.*?-->"), Picture = Re("""<img\b[^>]*?\balt\s*=\s*(?:"(?<w>[^"]*)"|'(?<w>[^']*)')[^>]*>"""),
        Tag = Re("<[^>]*>"), Space = Re(@"\s+");

    public static bool Is(string url) => url.StartsWith("data:", StringComparison.OrdinalIgnoreCase);

    public static Inside Look(string url)
    {
        if (!Is(url)) return Nothing;
        if (Known.Count > 200) Known.Clear();
        return Known.GetOrAdd(url, Read);
    }

    static Inside Read(string url)
    {
        try
        {
            int comma = url.IndexOf(',');
            if (comma < 0 || url.Length > 100_000) return Nothing;
            var kind = url[5..comma].Trim().ToLowerInvariant();
            var type = kind.Split(';')[0].Trim();
            if (type.Length > 0 && !type.StartsWith("text/") && !type.Contains("html") && !type.Contains("xml")) return Nothing;
            var page = Uri.UnescapeDataString(url[(comma + 1)..]);
            if (kind.EndsWith("base64")) page = Encoding.UTF8.GetString(Convert.FromBase64String(Padded(Space.Replace(page, ""))));
            if (type is "" or "text/plain") return new(null, Shown(page));
            string? link = null;
            foreach (var re in Links)
                if ((link = re.Matches(page).Select(m => Web(m.Groups["u"].Value)).FirstOrDefault(u => u != null)) != null) break;
            var words = Picture.Replace(Unsaid.Replace(page, " "), m => $" {m.Groups["w"].Value} ");
            return new(link, Shown(WebUtility.HtmlDecode(Tag.Replace(words, " "))));
        }
        catch (Exception e) when (e is FormatException or RegexMatchTimeoutException or ArgumentException) { return Nothing; }
    }

    static string Padded(string b64) => b64.Replace('-', '+').Replace('_', '/').PadRight((b64.Length + 3) / 4 * 4, '=');

    static string Shown(string text) => Space.Replace(text, " ").Trim() is { Length: > 600 } t ? t[..600] + "..." : Space.Replace(text, " ").Trim();

    static string? Web(string found)
    {
        var u = WebUtility.HtmlDecode(found).Trim();
        if (u.StartsWith("//")) u = "https:" + u;
        return Uri.TryCreate(u, UriKind.Absolute, out var full) && full.Scheme is ("http" or "https") ? u : null;
    }
}
