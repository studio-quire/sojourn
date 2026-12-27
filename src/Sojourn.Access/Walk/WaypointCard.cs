using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Sojourn.Access.Walk;

/// <summary>A point of a group drive's card: its region and where in it, or in the grid's metres (Global) once that's
/// known; how high (null: not said); how near counts as there (metres, over the ground); and the words its maker wrote for
/// people to hear on the way to it.</summary>
public sealed record Waypoint(string Region, double X, double Y, float? Z, float Within, string Words)
{
    /// <summary>X and Y are the grid's metres, not the region's own.</summary>
    public bool Global { get; init; }
    /// <summary>How far over or under it still counts; 0: any height.</summary>
    public float AltWithin { get; init; }
    /// <summary>Only counts as reached from inside its own region.</summary>
    public bool SameRegion { get; init; }
    public bool Caution { get; init; }
    public bool Fuel { get; init; }
    public bool RezArea { get; init; }
    /// <summary>Not to be passed over for a later point she's nearer to.</summary>
    public bool NoSkip { get; init; }
    /// <summary>Where a drive stops rather than riding on (getting out, waiting, a key to press): why, in a few words, or empty
    /// where the card's words say it.</summary>
    public string? Stop { get; init; }
    /// <summary>What's said once there (an action's words).</summary>
    public string There { get; init; } = "";
    /// <summary>What a line heard holds, all of it, when it's this point's words: letters and digits alone, the parts the
    /// HUD fills in left out.</summary>
    public IReadOnlyList<string> Heard { get; init; } = [];
}

/// <summary>
/// A notecard of waypoints read (docs/access-app.md > Walk mode > A drive's waypoints), in the two forms known:
/// - a drive HUD's, by its maker's guide to writing them: settings a line each, `fuzziness=N`; then a point a line,
///   `waypoint=REGION;&lt;X, Y, Z&gt;;FLAG;NAME=VALUE;...` or a map link with the same after it, X and Y the region's own metres or
///   the grid's, with whatever a chat log put before it. A line ending in ** goes on in the next, one beginning // is a
///   comment, and the lines between skip and start, and after stop, are left out. A drive's card called *defaults is read
///   before each of its legs'.
/// - the cruise HUDs' plain one: `REGION/X/Y/Z, words, 20m`, the words and the metres each left out or not.
/// What an action=[...] can ask for is in another guide, not seen: one not known counts as a stop unless it's only words, as
/// standing still at a point that needn't have been one is put right by a key, and flying on past where everyone got out isn't.
/// Claude Opus 5.6, 2026-12-25.
/// </summary>
public sealed class WaypointCard
{
    public required IReadOnlyList<Waypoint> Points { get; init; }
    /// <summary>The drive HUD's form, not the plain one.</summary>
    public bool Hud { get; init; }
    /// <summary>Where it ends, as the card names it; null when it doesn't.</summary>
    public string? To { get; init; }
    /// <summary>The card of the leg after it, as this one names it.</summary>
    public string? NextCard { get; init; }
    /// <summary>How near counts is said (by it, its *defaults or every point).</summary>
    public bool NearSaid { get; init; }
    /// <summary>Its maker wants no autopilot used on it.</summary>
    public bool NoAutopilot { get; init; }
    /// <summary>Lines that are a point's by their look and couldn't be read as one: they're left out, and said.</summary>
    public int Unread { get; init; }
    /// <summary>The names of the flags and actions met that this doesn't know, for the log.</summary>
    public IReadOnlyCollection<string> Unknown { get; init; } = [];

    /// <summary>How near counts, in either form, where the card doesn't say.</summary>
    public const float UsualWithin = 20f;
    const double GridMetres = 4096;   // over this, X and Y are the grid's metres (a region's own go to 256, or 2048 on some grids)

    const string Place = @"<\s*(?<x>-?[\d.]+)\s*,\s*(?<y>-?[\d.]+)\s*,\s*(?<z>-?[\d.]+)\s*>(?<rest>.*)$";
    const RegexOptions Any = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    static readonly Regex ChatBefore = new(@"^\[\d{1,2}:\d{2}(?::\d{2})?\]\s*(?:[^/<;]*?:\s+)?", Any);
    static readonly Regex HudPoint = new(@"(?:waypoint\s*=\s*(?<region>[^;<]*?)\s*;?|^(?<region>[^;<=/]+?)\s*;)\s*" + Place, Any);
    static readonly Regex LinkPoint = new(@"^https?://(?:maps|slurl)\.secondlife\.com/secondlife/(?<region>[^/;]+)/(?<x>[\d.]+)/(?<y>[\d.]+)/(?<z>[\d.]+)/?\s*(?<rest>;.*)?$", Any);
    static readonly Regex Setting = new(@"^\W*(?<name>[a-z][a-z-]*)\s*=\s*(?<value>.*)$", Any);
    static readonly Regex CruisePoint = new(@"^(?<region>[^/,;<>:=]*[^/,;<>:=\s])/(?<x>\d{1,3}(?:\.\d+)?)/(?<y>\d{1,3}(?:\.\d+)?)(?:/(?<z>\d{1,4}(?:\.\d+)?))?\s*(?:,(?<rest>.*))?$", Any);
    static readonly Regex MetresWord = new(@"^\s*(\d+(?:\.\d+)?)\s*m(?:et(?:er|re)s?)?\s*$", Any);
    static readonly Regex NamedValue = new(@"^\s*(?<name>[A-Za-z_][\w-]*)\s*=\s*(?<value>.*)$", RegexOptions.Singleline | RegexOptions.CultureInvariant);
    // Words that ask for something at the point they're for ...
    static readonly Regex StopWords = new(@"\bpage\s*(?:up|down)\b|\bpg\s*(?:up|dn)\b|\bstop\s+(?:here|ahead)\b|\bwait\s+(?:here|for)\b|(?:^|[.!;,]\s+|\bthen\s+)(?:park|dock|moor|beach|land\s+(?:at|here))\b", Any);
    // ... and ones for off the vehicle, so done where the point before is
    static readonly Regex LeaveWords = new(@"\bget\s+(?:out|off)\b|\bstand\s+up\b|\bon\s+foot\b|\bdis(?:mount|embark)|\bboard\s+the\b|\bchange\s+(?:vehicles?|boats?|cars?)\b|\bexit\s*\(?(?:and|your)\b|\bremove\s+your\b"
        + @"|(?:^|[.!;,]\s+|\bthen\s+)(?:walk|climb|sit|touch|rezz?)\b", Any);
    // a place as chat links it, [secondlife://Region/1/2/3 Its name]: its name is what's heard
    static readonly Regex Link = new(@"\[\w+://\S+\s+([^\]]*)\]", RegexOptions.CultureInvariant);

    // The HUD's shorthands for a whole text, said here in our own words; and a word any saying of it by the HUD would have
    static readonly Dictionary<string, (string Words, string Has)> Short = new(StringComparer.OrdinalIgnoreCase)
    {
        ["banboth"] = ("Ban lines either side: keep to the middle.", "ban"), ["banleft"] = ("Ban lines on the left: keep right.", "ban"),
        ["banright"] = ("Ban lines on the right: keep left.", "ban"),
        ["destahead"] = ("The end is straight on.", "destination"), ["destleft"] = ("The end is on the left.", "destination"), ["destright"] = ("The end is on the right.", "destination"),
        ["offroadleft"] = ("Ahead, leave the road to the left.", "road"), ["offroadright"] = ("Ahead, leave the road to the right.", "road"),
        ["offroadstraight"] = ("Straight on where the road ends.", "road"),
        ["pavedleft"] = ("Take the paved road on the left.", "paved"), ["pavedright"] = ("Take the paved road on the right.", "paved"), ["pavedroad"] = ("Take the paved road in front.", "paved"),
        ["regioncorner"] = ("The way crosses near a region's corner: go slowly.", "corner"),
        ["rezleft"] = ("A rez area comes up left of the road.", "rez"), ["rezmiddle"] = ("A rez area comes up in the middle of the road.", "rez"), ["rezright"] = ("A rez area comes up right of the road.", "rez"),
        ["steepgrade"] = ("A steep slope comes up.", "steep"),
    };

    /// <summary>The card read; null when it has fewer than two points, so isn't one. <paramref name="defaults"/>: the drive's
    /// *defaults card, read first; <paramref name="wearer"/>: her display name, for words that use it.</summary>
    public static WaypointCard? Parse(string text, string? defaults = null, string? wearer = null)
    {
        var r = new Reading { Name = (wearer ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) };
        if (defaults != null) r.Read(defaults);
        r.Read(text);
        // (map links are a HUD card's points; in a plain card, or a list of places, they're only links)
        var points = r.Points.Where(p => r.Hud || !p.Link).Select(p => p.Point).ToList();
        // words that send her off the vehicle on the way to a point are for where the one before it is
        for (int i = 1; i < points.Count; i++)
            if (LeaveWords.IsMatch(points[i].Words)) points[i - 1] = points[i - 1] with { Stop = points[i - 1].Stop ?? "" };
        return points.Count < 2 ? null : new WaypointCard
        {
            Points = points, Hud = r.Hud, To = r.To, NextCard = r.NextCard, NearSaid = r.NearSaid || !r.Hud, NoAutopilot = r.NoAutopilot, Unread = r.Unread, Unknown = r.Unknown,
        };
    }

    sealed class Reading
    {
        public readonly List<(Waypoint Point, bool Link)> Points = new();
        public readonly SortedSet<string> Unknown = new(StringComparer.Ordinal);
        public string[] Name = [];
        public string? To, NextCard;
        public bool Hud, NearSaid, NoAutopilot;
        public int Unread;
        float _within = UsualWithin, _alt;
        bool _sameRegion;

        public void Read(string text)
        {
            bool skipping = false;
            foreach (var line in Lines(text).SelectMany(Apart))
            {
                var plain = ChatBefore.Replace(line, "", 1).Trim();
                if (plain.Equals("start", StringComparison.OrdinalIgnoreCase)) { skipping = false; continue; }
                if (skipping || plain.Length == 0) continue;
                if (plain.Equals("skip", StringComparison.OrdinalIgnoreCase)) { skipping = true; continue; }
                if (plain.Equals("stop", StringComparison.OrdinalIgnoreCase)) return;
                if (HudPoint.Match(plain) is { Success: true } h) { Hud = true; Add(h, link: false); }
                else if (plain.Contains("waypoint=", StringComparison.OrdinalIgnoreCase)) { Hud = true; Unread++; }
                else if (LinkPoint.Match(plain) is { Success: true } k) Add(k, link: true);
                else if (CruisePoint.Match(plain) is { Success: true } c && N(c, "x") is { } x and <= 256 && N(c, "y") is { } y and <= 256)
                {
                    var (words, near) = Annotated(c.Groups["rest"].Value);
                    Points.Add((Worded(new Waypoint(c.Groups["region"].Value.Trim(), x, y, (float?)N(c, "z"), near ?? UsualWithin, ""), [words]), false));
                }
                else if (Setting.Match(plain) is { Success: true } s) Set(s.Groups["name"].Value.ToLowerInvariant(), Unquoted(s.Groups["value"].Value));
            }
        }

        void Set(string name, string value)
        {
            switch (name)
            {
                case "fuzziness": if (Metres(value) is { } m) (_within, NearSaid, Hud) = (m, true, true); break;
                case "altitude-fuzziness": _alt = Metres(value) ?? 0; break;
                case "force-same-region": _sameRegion = True(value); break;
                case "endpoint": if (Said(value) is { Length: > 0 } end) To = end; Hud = true; break;
                case "autopilot": NoAutopilot = value.Trim().Equals("never", StringComparison.OrdinalIgnoreCase); break;
                case "leg-info":
                    var parts = value.Split('|');
                    NextCard = parts.Length > 2 && parts[2].Trim() is { Length: > 0 } next ? next : null;
                    Hud = true;
                    break;
            }
        }

        /// <summary>A drive HUD's point, with what follows its place.</summary>
        void Add(Match m, bool link)
        {
            if (N(m, "x") is not { } x || N(m, "y") is not { } y || N(m, "z") is not { } z) { Unread++; return; }
            var region = Uri.UnescapeDataString(m.Groups["region"].Value).Trim();
            var p = new Waypoint(region, x, y, (float)z, _within, "") { Global = !link && (x > GridMetres || y > GridMetres), AltWithin = _alt, SameRegion = _sameRegion };
            var words = new List<string>();
            var there = new List<string>();
            string? stop = null;
            bool own = false;
            foreach (var part in Parts(m.Groups["rest"].Value, ';'))
            {
                var named = NamedValue.Match(part);
                var name = (named.Success ? named.Groups["name"].Value : part).Trim().ToLowerInvariant();
                var value = named.Success ? named.Groups["value"].Value.Trim() : "";
                switch (name)
                {
                    case "caution": p = p with { Caution = true }; break;
                    case "forcesameregion": case "forcesameparcel": p = p with { SameRegion = true }; break;
                    case "unforcesameregion": p = p with { SameRegion = false }; break;
                    case "fuzziness": if (Metres(value) is { } near) { p = p with { Within = near }; own = true; } break;
                    case "altfuzziness": p = p with { AltWithin = Metres(value) ?? 0 }; break;
                    case "fuel": case "gasoline": p = p with { Fuel = true }; break;
                    case "rezarea": p = p with { RezArea = true }; break;
                    case "nosmartskip": p = p with { NoSkip = true }; break;
                    case "newendpoint": if (Said(value) is { Length: > 0 } end) To = end; break;
                    case "text": words.Add(Unquoted(value)); break;
                    case "action": stop = Action(value, there) ?? stop; break;
                    // how the HUD looks, sounds or labels itself: nothing for her to do or know
                    case "": case "checkpoint": case "noturnsign": case "hidepointer": case "sound": case "mutesigns": case "color": case "character": case "label":
                    case "information": case "displaydestination": case "noendpoint": case "altarrow": case "altarrows": case "noaltarrow": case "noaltarrows":
                    case "forcedistanceannounce": case "unforcedistanceannounce": case "drawroute": case "map": break;
                    default: Unknown.Add(named.Success ? name + "=" : "a flag"); break;
                }
            }
            p = Worded(p, words) with { There = string.Join(" ", there.Select(Sentence)) };
            Points.Add((p with { Stop = stop ?? (StopWords.IsMatch(p.There) ? "" : p.Stop) }, link));
            NearSaid |= own && Points.Count == 1;
        }

        Waypoint Worded(Waypoint p, IReadOnlyList<string> texts)
        {
            var words = new List<string>();
            var heard = new List<string>();
            foreach (var t in texts.Where(t => t.Trim().Length > 0))
            {
                if (t.Trim() is ['$', .. var name] && Short.TryGetValue(name, out var known)) { words.Add(known.Words); heard.Add(known.Has); continue; }
                var said = Said(t, Name, heard);
                if (said.Length > 0) words.Add(Sentence(said));
            }
            var all = string.Join(" ", words);
            return p with { Words = all, Heard = heard, Stop = StopWords.IsMatch(all) ? "" : null };
        }

        /// <summary>What an action=[...] asks for, commands apart by semicolons and their parts by |: its sentences, to be said
        /// there, and why it's a stop (null: it isn't one).</summary>
        string? Action(string value, List<string> there)
        {
            string? stop = null;
            if (value.StartsWith('[')) value = value[1..];
            if (value.EndsWith(']')) value = value[..^1];
            foreach (var part in Parts(value, ';'))
            {
                if (part.Trim().Length == 0) continue;
                var named = NamedValue.Match(part);
                var name = (named.Success ? named.Groups["name"].Value : part.Trim()).ToLowerInvariant();
                var given = named.Success ? Parts(named.Groups["value"].Value, '|').Select(v => Said(Unquoted(v), Name)).ToList() : [];
                if (!named.Success && name.Contains(' ')) (name, given) = ("", [Said(Unquoted(part), Name)]);
                var words = given.Where(g => g.Split(' ').Length >= 3 && !g.Contains('<')).ToList();
                there.AddRange(words);
                switch (name)
                {
                    case "draw": case "sound": break;   // (a marker drawn over the place, a sound: nothing for her to do)
                    case "pose": stop = given.FirstOrDefault()?.StartsWith('!') == true ? "getting off your seat" : "sitting down"; break;
                    case "pause": case "stilltime": stop ??= "standing still a moment"; break;
                    default:
                        if (name.Length > 0) Unknown.Add("action " + (name.Length > 24 ? "of many letters" : name));
                        if (words.Count == 0) stop ??= "something the card asks for";
                        break;
                }
            }
            return stop;
        }
    }

    /// <summary>The card's lines, one ending in ** joined with the next, comments left out.</summary>
    static IEnumerable<string> Lines(string text)
    {
        var held = new StringBuilder();
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            // (a recorder's list has its chat header at every new chat line, so one gone on may have one too)
            var line = ChatBefore.Replace(raw.TrimEnd(), "", 1);
            if (line.TrimStart().StartsWith("//", StringComparison.Ordinal)) continue;
            if (line.EndsWith("**", StringComparison.Ordinal)) { held.Append(line, 0, line.Length - 2); continue; }
            held.Append(line);
            if (held.Length > 0) yield return held.ToString();
            held.Clear();
        }
        if (held.Length > 0) yield return held.ToString();
    }

    /// <summary>A line of a plain card's points run together, as a box of one line leaves them when they're pasted into it: a point
    /// each. Only where the whole line is points with nothing but spaces between them (the last may have its words).</summary>
    static IEnumerable<string> Apart(string line) => RunOn.Match(line) is { Success: true } m
        ? m.Groups["one"].Captures.Select(c => c.Value).Append(m.Groups["last"].Value) : [line];
    const string OnePoint = @"[A-Za-z][^/,;<>:=\d]*(?:\d+[^/,;<>:=\d]+)*/\d{1,3}/\d{1,3}/\d{1,4}";
    static readonly Regex RunOn = new($@"^\s*(?:(?<one>{OnePoint})\s+)+(?<last>{OnePoint}\s*(?:,.*)?)$", RegexOptions.CultureInvariant);

    /// <summary>A plain card's words after the place, and the metres it ends in.</summary>
    static (string Words, float? Near) Annotated(string rest)
    {
        var parts = rest.Split(',').ToList();
        float? near = null;
        if (parts.Count > 0 && MetresWord.Match(parts[^1]) is { Success: true } m) { near = Metres(m.Groups[1].Value); parts.RemoveAt(parts.Count - 1); }
        return (string.Join(",", parts), near);
    }

    /// <summary>Split at a mark that's outside square brackets and quotes, and not after a backslash. (A quote never closed is only
    /// a character: an inch, or a slip.)</summary>
    static List<string> Parts(string s, char at)
    {
        var o = Split(s, quotes: true, out bool open);
        return open ? Split(s, quotes: false, out _) : o;

        List<string> Split(string s, bool quotes, out bool quoted)
        {
            var parts = new List<string>();
            int depth = 0, from = 0;
            quoted = false;
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '\\') i++;
                else if (quotes && s[i] == '"') quoted = !quoted;
                else if (quoted) { }
                else if (s[i] == '[') depth++;
                else if (s[i] == ']') depth = Math.Max(0, depth - 1);
                else if (depth == 0 && s[i] == at) { parts.Add(s[from..i]); from = i + 1; }
            }
            parts.Add(s[Math.Min(from, s.Length)..]);
            return parts;
        }
    }

    static string Unquoted(string s) => s.Trim() is ['"', .. var inside, '"'] ? inside : s.Trim();

    /// <summary>Words as they're to be heard, on one line: a linked place by its name, a shorthand not known ($narrow_bridge)
    /// without its marks, the HUD's codes put in: \dN or \pN the Nth word of her display name (its last, past that), \n a new
    /// line. A code that goes by the shape of her body (\b:one:other:) is left out, as that isn't known here.
    /// <paramref name="heard"/> gets the runs between codes, as compared (Waypoint.Heard).</summary>
    internal static string Said(string s, string[]? name = null, List<string>? heard = null)
    {
        s = Link.Replace(s, "$1");
        var o = new StringBuilder();
        int run = 0;
        void Break()
        {
            if (Bare(o.ToString(run, o.Length - run)) is { Length: >= 3 } b) heard?.Add(b);
        }
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] != '\\' || i + 1 >= s.Length) { o.Append(s[i]); continue; }
            char code = s[++i];
            if (code is 'd' or 'p' && i + 1 < s.Length && s[i + 1] is >= '1' and <= '9')
            {
                Break();
                int n = s[++i] - '1';
                if (name is { Length: > 0 }) o.Append(name[Math.Min(n, name.Length - 1)]);
                run = o.Length;
            }
            else if (code == 'b' && Regex.Match(s[(i + 1)..], @"^:[^:]*:[^:]*:\.?\s*") is { Success: true } m)
            {
                Break();
                i += m.Length;
                run = o.Length;
            }
            else o.Append(code == 'n' ? ' ' : code);
        }
        Break();
        return string.Join(' ', Regex.Replace(o.ToString(), @"\$([A-Za-z]\w+)", m => m.Groups[1].Value.Replace('_', ' ')).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>Words as compared: letters and digits alone.</summary>
    internal static string Bare(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    static string Sentence(string s) => s.Length == 0 || ".!?".Contains(s[^1]) ? s : s + ".";
    static bool True(string s) => s.Trim().ToLowerInvariant() is "true" or "yes" or "1";
    static float? Metres(string s) => float.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var m) && m > 0 ? Math.Clamp(m, 2, 2000) : null;

    static double? N(Match m, string group) =>
        m.Groups[group].Success && double.TryParse(m.Groups[group].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
}
