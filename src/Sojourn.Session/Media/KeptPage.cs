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
    /// <param name="Shape">what kind of page it is, without its words, for the log: its type, the tags of note it has,
    /// and the sites of the web addresses anywhere in it, its scripts too ("html: script, img; sites youtube.com"), as a
    /// page building its address in a script isn't found to hold one</param>
    public sealed record Inside(string? Link, string Words, string Shape = "");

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
    // an address a script finishes by joining ('https://www.youtube.com/embed/' + id): only its start is written, and
    // opened alone it's a site's bare player or an error, so it isn't taken for the page's link
    static readonly Regex Joined = Re("""\G['"]?\s*\+""");
    static readonly Regex Unsaid = Re(@"<(script|style)\b.*?</\1\s*>|<!--.*?-->"), Picture = Re("""<img\b[^>]*?\balt\s*=\s*(?:"(?<w>[^"]*)"|'(?<w>[^']*)')[^>]*>"""),
        Tag = Re("<[^>]*>"), Space = Re(@"\s+");
    static readonly Regex TagName = Re(@"<([a-z][a-z0-9]*)\b"), Address = Re("""\bhttps?:\\?/\\?/(?<h>[^\s"'<>\\/?#]+)""");
    // the tags that say what a page does, in the order they're named
    static readonly string[] Noted = ["script", "iframe", "frame", "embed", "object", "video", "audio", "source", "img", "a", "form", "canvas", "svg", "meta", "link", "style"];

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
            if (type.Length > 0 && !type.StartsWith("text/") && !type.Contains("html") && !type.Contains("xml")) return new(null, "", Typed(type));
            var page = Uri.UnescapeDataString(url[(comma + 1)..]);
            if (kind.EndsWith("base64")) page = Encoding.UTF8.GetString(Convert.FromBase64String(Padded(Space.Replace(page, ""))));
            if (type is "" or "text/plain") return new(null, Shown(page), Shape("text", page, tags: false));
            string? link = null;
            foreach (var re in Links)
                if ((link = re.Matches(page).Where(m => !Joined.IsMatch(page, m.Index + m.Length))
                        .Select(m => Web(m.Groups["u"].Value)).FirstOrDefault(u => u != null)) != null) break;
            var words = Picture.Replace(Unsaid.Replace(page, " "), m => $" {m.Groups["w"].Value} ");
            return new(link, Shown(WebUtility.HtmlDecode(Tag.Replace(words, " "))), Shape(type.Contains("html") ? "html" : Typed(type), page, tags: true));
        }
        catch (Exception e) when (e is FormatException or RegexMatchTimeoutException or ArgumentException) { return Nothing; }
    }

    static string Shape(string kind, string page, bool tags)
    {
        var has = tags ? TagName.Matches(page).Select(m => m.Groups[1].Value.ToLowerInvariant()).ToHashSet() : [];
        var named = Noted.Where(has.Contains).ToList();
        var sites = new List<string>();
        foreach (Match m in Address.Matches(page))
        {
            var h = m.Groups["h"].Value;
            h = h[(h.LastIndexOf('@') + 1)..];   // (no one's name and password before the site)
            if (!Uri.TryCreate($"https://{h}/", UriKind.Absolute, out var u) || Uri.CheckHostName(u.Host) == UriHostNameType.Unknown) continue;
            var site = u.Host.ToLowerInvariant() is var host && host.StartsWith("www.") ? host[4..] : host;
            if (!sites.Contains(site)) sites.Add(site);
        }
        return kind + (named.Count > 0 ? $": {string.Join(", ", named)}" : "")
            + (sites.Count == 0 ? "" : $"; sites {string.Join(", ", sites.Take(4))}{(sites.Count > 4 ? $" and {sites.Count - 4} more" : "")}");
    }

    /// <summary>A media type as it's written ("image/png"); anything else in its place could be words.</summary>
    static string Typed(string type) => Regex.IsMatch(type, "^[a-z]+/[a-z0-9.+-]{1,40}$") ? type : "of another type";

    static string Padded(string b64) => b64.Replace('-', '+').Replace('_', '/').PadRight((b64.Length + 3) / 4 * 4, '=');

    static string Shown(string text) => Space.Replace(text, " ").Trim() is { Length: > 600 } t ? t[..600] + "..." : Space.Replace(text, " ").Trim();

    static string? Web(string found)
    {
        var u = WebUtility.HtmlDecode(found).Trim();
        if (u.StartsWith("//")) u = "https:" + u;
        return Uri.TryCreate(u, UriKind.Absolute, out var full) && full.Scheme is ("http" or "https") ? u : null;
    }
}
