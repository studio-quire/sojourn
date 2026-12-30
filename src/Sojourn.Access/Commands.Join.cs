using System.Text.Json.Nodes;
using LibreMetaverse;
using Sojourn.Core;
using Sojourn.Core.Agents;

namespace Sojourn.Access;

// //route join OLD, NEW: a route's end recorded anew, joined onto what's still good of the old one (Walk/RouteJoin.cs).
public sealed partial class Commands
{
    /// <summary>A notecard's text saved beside another (its id) under a name like this one: the name it got. Throws why not.</summary>
    public Func<UUID, string, string, Task<(string Name, string? Folder)>>? SaveBeside;

    static readonly System.Text.RegularExpressions.Regex JoinWord = new(@"^join\b\s*",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>`//route join OLD, NEW`; false when that's not what the words are (a notecard called "Join the club" plays).</summary>
    async Task<bool> JoinAsync(string arg)
    {
        var word = JoinWord.Match(arg);
        if (!word.Success || await FindNotecardAsync(arg, contains: false) != null) return false;
        var both = arg[word.Length..].Trim();
        // (a route's name can have a comma in it: the first one with a notecard on each side)
        for (int i = both.IndexOf(','); i >= 0; i = both.IndexOf(',', i + 1))
        {
            var (a, b) = (both[..i].Trim(), both[(i + 1)..].Trim());
            if (a.Length == 0 || b.Length == 0) continue;
            if (await FindNotecardAsync(a, exact: true) is { } old && await FindNotecardAsync(b, exact: true) is { } made) { await JoinRoutesAsync(old, made); return true; }
        }
        int comma = both.IndexOf(',');
        if (comma <= 0 || comma == both.Length - 1)
        {
            _say("Join takes two routes, the old one first: //route join OLD, NEW. NEW is the piece you recorded, starting somewhere along OLD.");
            return true;
        }
        var names = new[] { both[..comma].Trim(), both[(comma + 1)..].Trim() };
        foreach (var n in names)
            if (await FindNotecardAsync(n, exact: true) == null) { _say($"No notecard called {n}. Join needs both names in full, the old route first: //route join OLD, NEW."); return true; }
        return true;
    }

    /// <summary>The old route up to where the new one starts, going on in the new one, saved as a notecard of its own beside the old,
    /// which stays as it was.</summary>
    public async Task JoinRoutesAsync((UUID Id, string Name) old, (UUID Id, string Name) made)
    {
        if (SaveBeside == null || _ops.Client is not { } c) { _say("Not in a region yet."); return; }
        if (old.Id == made.Id) { _say($"{old.Name} can't be joined to itself."); return; }
        var texts = new List<List<string>>();
        var at = new List<(uint X, uint Y, Place Start, float? Z)>();   // (Z: the start's height, where its line gives one)
        foreach (var card in new[] { old, made })
        {
            var r = await _ops.ReadAsync("TesselInventory", "readNotecard", new JsonObject { ["item_id"] = card.Id.ToString() });
            if (PersonOps.Error(r) is { } e) { _say($"Couldn't read {card.Name}: {e}"); return; }
            var lines = RouteLines(r.Str("text") ?? "");
            int first = lines.FindIndex(IsCommand);
            if (first < 0) { _say($"{card.Name} has no // lines to play."); return; }
            var starts = lines.Take(first).Select(l => Walk.RouteLoops.Starts.Match(l)).FirstOrDefault(m => m.Success);
            if (starts == null) { _say($"{card.Name} doesn't say where it starts, so there's no telling where the two meet. A route recorded here begins with \"Starts in\"."); return; }
            var start = StartPlace(starts);
            if (await CornerAsync(c, start.Region) is not { } corner) { _say($"The map doesn't have {start.Region}, where {card.Name} starts."); return; }
            texts.Add(lines);
            at.Add((corner.Item1, corner.Item2, start, starts.Groups[4].Success ? (float)start.Z : null));
        }
        var to = at[1];
        var kept = await Task.Run(() => Walk.RouteJoin.Cut(texts[0], at[0].X, at[0].Y, to.X + to.Start.X, to.Y + to.Start.Y, to.Z));
        WalkNote($"route: join: {(kept.Lines == null ? kept.Why : $"cut in step {kept.Step}, {kept.Metres:0} of {kept.Whole:0} m kept, the new start {kept.Off:0.0} m off")}");
        if (kept.Lines is not { } o) { _say($"{old.Name} and {made.Name} can't be joined. {kept.Why}"); return; }
        o.Add(Walk.RouteParts.GoesOn(made.Name));
        try
        {
            var (name, folder) = await SaveBeside(old.Id, string.Join("\n", o), $"{old.Name} joined");
            _say($"Saved {name}{(folder != null ? $" in {folder}" : "")}: the first {Walk.DriveTrack.LengthWords(kept.Metres)} of {old.Name}, and from there on {made.Name}. //route {name} plays it. "
                + $"Keep {made.Name}, as it's played from there; {old.Name} is as it was.");
        }
        catch (Exception ex) { _say($"Couldn't save the two joined: {ex.Message}"); }
    }
}
