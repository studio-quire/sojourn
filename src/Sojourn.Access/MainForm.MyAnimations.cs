using LibreMetaverse;
using Microsoft.Extensions.Logging;
using Sojourn.Core.Access;
using Sojourn.Core.Agents;
using Sojourn.Core.World;

namespace Sojourn.Access;

/// <summary>
/// What plays on her own avatar, and a line when something not hers starts, changes or stops animating her. A tester's
/// friend dances at clubs on couples' and group dance systems and couldn't tell whether a dance was playing on her: a
/// description, a picture of one moment, said she stood (2026-12-04). Control+Shift+N, //animations and World's Your
/// animations say the list as a person's Their animations does (MainForm.TheirThings.cs), "Dancing." first where there's a
/// sign of a dance. The watcher says "Dancing, from Sharkrista's Couples Dance HUD." once a change has held
/// <see cref="AnimSettleMs"/>, by what started the animations, not which they are: a dance system going through its playlist
/// (a new dance from the same thing every minute or so) says nothing, a new thing animating her does, and so does the last
/// one stopping. Her own (the region's moves, her gestures, the AO) and what she wears or sits on that isn't named for
/// dancing aren't said: she started them, and sitting is said already. Claude Opus 5.5, 2026-12-04.
/// </summary>
public sealed partial class MainForm
{
    enum AnimFrom { Hers, Worn, Seat, Other }

    /// <summary>What started an animation on her. Key: the thing (its root, once seen in view, so its prims and its coming into
    /// view are one thing); Name: its own name, for the dance signs; Short: "Kestrel's Dance Machine"; Said: as the list says
    /// it ("Dance Ball, which you're sitting on"); Dance: a sign of a dance (its name, or one of Second Life's own dances).</summary>
    sealed record AnimSource(UUID Key, AnimFrom From, string Name, string Short, string Said, bool Dance = false);

    /// <summary>Source prims seen in view, to their roots: a thing out of view again keeps its key.</summary>
    readonly Dictionary<UUID, UUID> _animRoots = new();
    /// <summary>The seat she sat on last (its root): its pose left playing a moment after she stands, until the seat or
    /// SeatLeftovers stops it, is still the seat's, not something new animating her.</summary>
    UUID _lastSeat;
    /// <summary>What she wore that animated her, by root: gone from view it came off, and isn't someone else's HUD.</summary>
    readonly Dictionary<UUID, string> _animWorn = new();

    AnimSource AnimSourceOf(AgentSession s, RegionWorld w, UUID me, uint sittingOn, UUID source)
    {
        if (source == UUID.Zero || source == me) return new(UUID.Zero, AnimFrom.Hers, "", "", "");
        if (w.PrimById(source) is { } prim)
        {
            s.Objects.IsAttachment(w, prim, out var wearer, out var root);
            _animRoots[source] = root.ID;
            var name = root.Properties?.Name is { Length: > 0 } n ? n : null;
            var thing = name ?? "something";
            bool dance = name != null && Commands.DanceWords.IsMatch(name);
            if (wearer?.ID == me && name != null) _animWorn[root.ID] = name;
            if (wearer?.ID == me) return new(root.ID, AnimFrom.Worn, name ?? "", thing, $"{thing}, which you wear", dance);
            if (wearer != null)
            {
                var who = s.Names.DisplayName(wearer.ID) ?? NameCache.UserName(wearer.Name);
                return new(root.ID, AnimFrom.Other, name ?? "", $"{who}'s {name ?? "attachment"}", $"{thing}, which {who} wears", dance);
            }
            var owner = root.Properties?.OwnerID is { } o && o != UUID.Zero ? o : root.OwnerID;
            var whose = owner == me ? "your " : owner != UUID.Zero && s.Names.DisplayName(owner) is { } on ? $"{on}'s " : "";
            var said = whose.Length > 0 ? whose + (name ?? "object") : name ?? "an object";
            bool sitting = sittingOn != 0 && (sittingOn == root.LocalID || sittingOn == prim.LocalID);
            if (sitting) _lastSeat = root.ID;
            return new(root.ID, sitting || root.ID == _lastSeat ? AnimFrom.Seat : AnimFrom.Other, name ?? "", said, sitting ? $"{said}, which you're sitting on" : said, dance);
        }
        var key = _animRoots.GetValueOrDefault(source, source);
        // someone else's HUD (a partner's couples' dance, a group's) never comes into view: its permission question named it
        if (s.Anims.Asker(source) is { } asked)
        {
            var thing = asked.Object.Length > 0 ? asked.Object : "object";
            var said = asked.Owner.Length > 0 ? $"{OwnerSaid(s, asked.Owner)}'s {thing}" : thing;
            return new(key, AnimFrom.Other, asked.Object, said, said, Commands.DanceWords.IsMatch(asked.Object));
        }
        if (_animWorn.TryGetValue(key, out var off)) return new(key, AnimFrom.Other, off, off, $"{off}, which came off you", Commands.DanceWords.IsMatch(off));
        return new(key, AnimFrom.Other, "", "something not in view", "something not in view, most likely someone else's HUD");
    }

    /// <summary>A permission question's owner (a legacy name) as names are said, where the name's known by its key; looked
    /// for again after half a minute (the watcher asks twice a second while their HUD dances her).</summary>
    string OwnerSaid(AgentSession s, string legacy)
    {
        long now = Environment.TickCount64;
        if (_ownersSaid.TryGetValue(legacy, out var known) && now - known.At < 30_000) return known.Said;
        var said = NameCache.UserName(legacy);
        foreach (var (id, l, _) in s.Names.All())
            if (string.Equals(l, legacy, StringComparison.OrdinalIgnoreCase)) { said = s.Names.DisplayName(id) ?? said; break; }
        _ownersSaid[legacy] = (said, now);
        return said;
    }

    readonly Dictionary<string, (string Said, long At)> _ownersSaid = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Asks for the names of the things that started them, and their owners', waiting a moment.</summary>
    async Task NameAnimSourcesAsync(AgentSession s, RegionWorld w, IEnumerable<UUID> sources)
    {
        var roots = sources.Where(x => x != UUID.Zero).Select(w.PrimById).OfType<Primitive>().Select(p => s.Objects.RootOf(w, p))
            .DistinctBy(r => r.LocalID).ToList();
        var unnamed = roots.Where(r => r.Properties == null).ToList();
        if (unnamed.Count > 0)
            try { await s.Objects.FetchAsync(w, unnamed, TimeSpan.FromSeconds(2), CancellationToken.None); } catch (Exception) { }
        var owners = roots.Select(r => r.Properties?.OwnerID is { } o && o != UUID.Zero ? o : r.OwnerID)
            .Where(o => o != UUID.Zero && !s.Names.Has(o)).Distinct().ToList();
        if (owners.Count > 0 && s.Client is { } c)
            try { await s.Names.ResolveAsync(c, owners, TimeSpan.FromSeconds(2)); } catch (Exception) { }
    }

    /// <summary>Control+Shift+N, //animations, World's Your animations: what plays on her, as Their animations words a
    /// person's, "Dancing." first where there's a sign of one.</summary>
    async Task MyAnimationsAsync()
    {
        if (Host?.Session is not { } s || s.Client is not { } c || s.Region is not { } w || w.AvatarById(c.Self.AgentID) is not { } me)
        {
            Answer("Not in a region yet.");
            return;
        }
        List<Animation>? list;
        lock (me) list = me.Animations?.ToList();
        if (list == null) { Answer("Second Life hasn't said what's playing on you yet."); return; }
        if (list.Count == 0) { Answer("Nothing is playing on you."); return; }
        var inventory = await Task.Run(() => AnimationNames(list.Select(a => a.AnimationID).ToHashSet()));
        await NameAnimSourcesAsync(s, w, list.Select(a => a.AnimationSourceObjectID));
        var each = new List<(string? Named, string From)>();
        bool dancing = false;
        foreach (var a in list)
        {
            var named = GestureOps.BuiltInName(a.AnimationID) is { } b ? b.Replace('_', ' ') : s.Anims.NameOf(a.AnimationID) ?? inventory.GetValueOrDefault(a.AnimationID);
            var src = AnimSourceOf(s, w, c.Self.AgentID, c.Self.SittingOn, a.AnimationSourceObjectID);
            each.Add((named, src.From == AnimFrom.Hers ? "" : $"from {src.Said}"));
            dancing |= Commands.BuiltInDances.Contains(a.AnimationID) || src.Dance || named != null && Commands.DanceWords.IsMatch(named);
        }
        Answer($"{(dancing ? "Dancing. " : "")}You're playing {AnimationCount(list.Count)}: {LineSources.Theirs(AnimationGroups(each))}.", LineFrom.People);
    }

    // --- said as it changes ---------------------------------------------------------------------------------------------

    /// <summary>How long a change of what animates her holds before it's said: a dance system's change of dance that leaves
    /// a moment between one and the next isn't a stop and a start.</summary>
    const long AnimSettleMs = 2500;

    /// <summary>The things last said as animating her; what animates her now while it settles, and since when; each thing's
    /// words while it's in the said set (it may be gone from view by the time it stops).</summary>
    HashSet<UUID> _animSaid = new();
    HashSet<UUID>? _animSeen;
    long _animSeenAt, _animWatchedAt;
    readonly Dictionary<UUID, AnimSource> _animKnown = new();

    /// <summary>Of what plays on her now, the things that animate her that aren't hers, and those that are only where they
    /// dance her (her seat, or a dance HUD she wears that a group's dance system drives), by key, each with any sign of a
    /// dance among its animations; null before the region has said.</summary>
    Dictionary<UUID, AnimSource>? AnimatingHer(AgentSession s, GridClient c, RegionWorld w)
    {
        if (w.AvatarById(c.Self.AgentID) is not { } me) return null;
        List<Animation>? list;
        lock (me) list = me.Animations?.ToList();
        if (list == null) return null;
        var now = new Dictionary<UUID, AnimSource>();
        foreach (var a in list)
        {
            var src = AnimSourceOf(s, w, c.Self.AgentID, c.Self.SittingOn, a.AnimationSourceObjectID);
            if (src.From == AnimFrom.Hers) continue;
            bool dance = src.Dance || Commands.BuiltInDances.Contains(a.AnimationID);
            now[src.Key] = now.TryGetValue(src.Key, out var had) ? had with { Dance = had.Dance || dance } : src with { Dance = dance };
        }
        foreach (var (k, _) in now.Where(x => x.Value.From is AnimFrom.Seat or AnimFrom.Worn && !x.Value.Dance).ToList()) now.Remove(k);
        return now;
    }

    /// <summary>The slow tick: a change of what animates her said once it has held (access_animated_by).</summary>
    void WatchAnimatedBy()
    {
        long t = Environment.TickCount64;
        if (t - _animWatchedAt < 500) return;
        _animWatchedAt = t;
        if (Host?.Session is { } ls && ls.Client is { } lc && ls.Region is { } lw) LogSeat(ls, lc, lw, t);
        if (!_set.AnimatedBy) { _animSaid.Clear(); _animSeen = null; return; }   // (turned on again: what animates her then is new)
        if (Host?.Session is not { } s || s.Client is not { } c || s.Region is not { } w) return;
        if (c.Self.SittingOn != 0 && w.Prims.TryGetValue(c.Self.SittingOn, out var seat)) _lastSeat = s.Objects.RootOf(w, seat).ID;
        if (AnimatingHer(s, c, w) is not { } now) return;   // (a teleport's region or a login that hasn't said yet)
        // (each thing's best words: one gone out of view, after a teleport, keeps its name for its stop)
        foreach (var (k, src) in now)
            if (!_animKnown.TryGetValue(k, out var had) || src.Name.Length > 0 || had.Name.Length == 0) _animKnown[k] = src;
        var keys = now.Keys.ToHashSet();
        if (keys.SetEquals(_animSaid)) { _animSeen = null; return; }
        if (_animSeen == null || !_animSeen.SetEquals(keys))
        {
            _animSeen = keys;
            _animSeenAt = t;
            _ = NameAnimSourcesAsync(s, w, keys);
            return;
        }
        if (t - _animSeenAt < AnimSettleMs) return;
        var was = _animSaid.Select(k => _animKnown.GetValueOrDefault(k)).OfType<AnimSource>().ToList();
        var line = AnimatedLine(was, now.Values.ToList());
        Host.Log.LogInformation("animating her: {Was} things, now {Now} ({Kinds})", was.Count, now.Count,
            string.Join("; ", now.Values.Select(x => $"{(x.Dance ? "a dance" : "not known as a dance")}, {(x.From == AnimFrom.Seat ? "her seat" : "not hers")}, {(x.Name.Length > 0 ? "named" : "unnamed")}")));
        _animSaid = keys;
        _animSeen = null;
        foreach (var k in _animKnown.Keys.Where(k => !keys.Contains(k)).ToList()) _animKnown.Remove(k);
        Announce(line, LineFrom.People);
    }

    // what the log last said she sat on, and what it played on her; the seat's animations as they've been since when
    UUID _seatLogged, _seatChange;
    long _seatChangeAt;
    string _seatLoggedName = "";
    HashSet<UUID> _seatAnimsLogged = new(), _seatAnimsSeen = new();
    long _seatAnimsSeenAt;

    /// <summary>For reading her logs (her friend's group dance mover, 2026-12-09, where the log said neither what she sat on
    /// nor whether it danced her): a line when she sits on something or stands from it, and when what her seat plays on her
    /// has changed and held <see cref="AnimSettleMs"/>, by name where known. Whatever access_animated_by is.</summary>
    void LogSeat(AgentSession s, GridClient c, RegionWorld w, long t)
    {
        UUID root = UUID.Zero;
        Primitive? rootPrim = null;
        if (c.Self.SittingOn != 0 && w.Prims.TryGetValue(c.Self.SittingOn, out var seat))
        {
            rootPrim = s.Objects.RootOf(w, seat);
            root = rootPrim.ID;
        }
        else if (c.Self.SittingOn != 0) return;   // (a seat not in view yet: said once it is)
        // (held a moment first: a vehicle's crossing can have her standing for a second, then seated again)
        if (root != _seatChange) { _seatChange = root; _seatChangeAt = t; }
        if (root != _seatLogged && t - _seatChangeAt >= AnimSettleMs)
        {
            if (_seatLogged != UUID.Zero) Host!.Log.LogInformation("sitting: stood up from {Seat}", _seatLoggedName);
            _seatLogged = root;
            _seatAnimsLogged.Clear();
            _seatAnimsSeen.Clear();
            if (rootPrim == null) return;
            _seatLoggedName = rootPrim.Properties?.Name is { Length: > 0 } n ? n : "something unnamed";
            var parts = w.Prims.Values.Count(p => p.ParentID == rootPrim.LocalID) + 1;
            var others = w.Avatars.Values.Count(a => a.ID != c.Self.AgentID && a.ParentID != 0
                && w.Prims.TryGetValue(a.ParentID, out var on) && s.Objects.RootOf(w, on).ID == root);
            Host!.Log.LogInformation("sitting: on {Seat} ({Parts} parts, {Others} others seated on it){Dance}", _seatLoggedName, parts, others,
                Commands.DanceWords.IsMatch(_seatLoggedName) ? ", named for dancing" : "");
        }
        if (root == UUID.Zero || w.AvatarById(c.Self.AgentID) is not { } me) return;
        List<Animation>? list;
        lock (me) list = me.Animations?.ToList();
        if (list == null) return;
        var fromSeat = list.Where(a => a.AnimationSourceObjectID != UUID.Zero && w.PrimById(a.AnimationSourceObjectID) is { } p
            && s.Objects.RootOf(w, p).ID == root).Select(a => a.AnimationID).ToHashSet();
        if (!fromSeat.SetEquals(_seatAnimsSeen)) { _seatAnimsSeen = fromSeat; _seatAnimsSeenAt = t; return; }
        if (t - _seatAnimsSeenAt < AnimSettleMs || fromSeat.SetEquals(_seatAnimsLogged)) return;
        _seatAnimsLogged = fromSeat;
        var named = fromSeat.Select(a => GestureOps.BuiltInName(a) is { } b ? b.Replace('_', ' ') : s.Anims.NameOf(a)).ToList();
        int unnamed = named.Count(n => n == null);
        var words = named.OfType<string>().Select(n => $"\"{n}\"").ToList();
        if (unnamed > 0) words.Add($"{unnamed} not named here");
        bool dance = fromSeat.Any(Commands.BuiltInDances.Contains) || named.Any(n => n != null && Commands.DanceWords.IsMatch(n));
        Host!.Log.LogInformation("sitting: {Seat} plays {Count} on her{List}{Dance}", _seatLoggedName,
            fromSeat.Count == 0 ? "nothing" : fromSeat.Count == 1 ? "1 animation" : $"{fromSeat.Count} animations",
            words.Count > 0 ? ": " + string.Join(", ", words) : "", dance ? " (a dance among them)" : "");
    }

    /// <summary>"Dancing, from Kestrel's Dance Machine.", "Now animated by Kestrel's Hug HUD.", "Not dancing now: Sharkrista's
    /// Couples Dance HUD stopped."</summary>
    static string AnimatedLine(List<AnimSource> was, List<AnimSource> now)
    {
        if (now.Count == 0)
            return was.Count == 0 ? "Not animated now." : $"{(was.Any(x => x.Dance) ? "Not dancing now" : "Not animated now")}: {AndList(was.Select(x => x.Short).ToList())} stopped.";
        var lead = now.Any(x => x.Dance) ? "Dancing, from" : "Animated by";
        var what = AndList(now.Select(x => x.Said).ToList());
        return was.Count == 0 ? $"{lead} {what}." : $"Now {char.ToLowerInvariant(lead[0])}{lead[1..]} {what}.";
    }

    /// <summary>What animates her now, as Stop all animations words it ("Not dancing now: Sharkrista's Couples Dance HUD");
    /// null when nothing not hers does.</summary>
    string? StoppingAnimatedBy() =>
        Host?.Session is { } s && s.Client is { } c && s.Region is { } w && AnimatingHer(s, c, w) is { Count: > 0 } now
            ? $"{(now.Values.Any(x => x.Dance) ? "Not dancing now" : "Not animated now")}: {AndList(now.Values.Select(x => x.Short).ToList())}"
            : null;

    /// <summary>Stop all animations has said what animated her: the watcher starts again from nothing, so the stop isn't said
    /// a second time as it comes.</summary>
    void AnimatedByStopped()
    {
        _animSaid.Clear();
        _animSeen = null;
        _animKnown.Clear();
    }

    /// <summary>//animations: hers; //animations on, off: the lines as it changes; //animations NAME: someone nearby's.</summary>
    async Task AnimationsWordsAsync(string words)
    {
        switch (words.ToLowerInvariant())
        {
            case "" or "me": await MyAnimationsAsync(); return;
            case "on": SetAnimatedBy(true); return;
            case "off": SetAnimatedBy(false); return;
        }
        if (await _ops.FindPersonAsync(words) is { } p) await AnimationsOfAsync(p.Id, p.Name);
        else Answer($"No one called {words} nearby.");
    }

    void SetAnimatedBy(bool on)
    {
        _set.SetAnimatedBy(on);
        Answer(on ? "Saying what animates you: a dance machine, someone's dance HUD or a dance ball starting, changing or stopping is said. //animations off stops it."
            : "Not saying what animates you as it starts and stops. Control+Shift+N still says what's playing on you; //animations on says them again.");
    }
}
