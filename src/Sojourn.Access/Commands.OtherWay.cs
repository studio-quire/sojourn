using System.Text.Json.Nodes;
using LibreMetaverse;
using Sojourn.Core;

namespace Sojourn.Access;

/// <summary>`//route NAME, on foot` and `//route NAME, riding`: a route gone the other way than it was recorded
/// (Walk/RouteOtherWay.cs; docs/access-app.md > Walk mode > Recording a route > On foot, or riding). Walked, it's played as any
/// route, by its new lines; ridden, its points are driven to as a card's are (Walk/WalkMode.Leg.cs). Claude Opus 5.6, 2026-12-28.</summary>
public sealed partial class Commands
{
    enum Going_ { AsWritten, OnFoot, Riding }

    static readonly (string Words, Going_ How)[] HowWords =
    [
        ("on foot", Going_.OnFoot), ("walking", Going_.OnFoot), ("by foot", Going_.OnFoot),
        ("riding", Going_.Riding), ("driving", Going_.Riding), ("on horseback", Going_.Riding),
    ];

    /// <summary>What was typed after `//route` with how to go it taken off its end: "Coast road, on foot", "Coast road on foot",
    /// "on foot" alone (the route that's paused).</summary>
    static (string Name, Going_ How) HowOf(string arg)
    {
        foreach (var (words, how) in HowWords)
            if (arg.Equals(words, StringComparison.OrdinalIgnoreCase)) return ("", how);
            else if (arg.EndsWith(" " + words, StringComparison.OrdinalIgnoreCase)) return (arg[..^words.Length].TrimEnd(' ', ','), how);
        return (arg, Going_.AsWritten);
    }

    /// <summary>`//route NAME, on foot` (or riding); true when that's what was typed, whatever came of it. A notecard called all of it
    /// is played as itself.</summary>
    async Task<bool> OtherWayAsync(string arg)
    {
        var (name, how) = HowOf(arg);
        if (how == Going_.AsWritten) return false;
        if (name.Length == 0) { await RestOtherWayAsync(how); return true; }
        if (await FindNotecardAsync(arg, contains: false) != null) return false;
        string? loop = null;
        if (await FindNotecardAsync(name) is not { } card)
        {
            if (await FindLoopAsync(name) is not { } one) { _say($"No notecard called {name}."); return true; }
            (card, loop) = (one.Card, one.Loop);
        }
        var r = await _ops.ReadAsync("TesselInventory", "readNotecard", new JsonObject { ["item_id"] = card.Id.ToString() });
        if (PersonOps.Error(r) is { } e) { _say($"Couldn't read {card.Name}: {e}"); return true; }
        var (lines, called) = (RouteLines(r.Str("text") ?? ""), card.Name);
        if (loop != null)
        {
            var loops = Walk.RouteLoops.Of(lines);
            if (Walk.RouteLoops.Find(loops, loop) is not { } l) { _say($"Which part of {called}? It has {loops.Count}: {Theirs(string.Join("; ", loops.Select(x => x.Title)))}."); return true; }
            (lines, called) = (Walk.RouteLoops.Lines(lines, l), $"{called}, {l.Short}");
        }
        if (!lines.Any(IsCommand)) { _say($"{called} is a card of points: //route {name} says them, and walks you or drives to them by whether you're riding."); return true; }
        if (how == Going_.OnFoot) await PlayOnFootAsync(called, lines);
        else await RideRouteAsync(called, lines, asked: true);
        return true;
    }

    /// <summary>The route that's paused, the rest of it the other way: from the step it's at, a drive from as far as it got.</summary>
    async Task RestOtherWayAsync(Going_ how)
    {
        if (_route != null) { _say("A route's playing. //route stop first, then the same again."); return; }
        if (_routeAt is not { } at) { _say(how == Going_.OnFoot ? "No route paused. //route NAME, on foot walks a route that was ridden." : "No route paused. //route NAME, riding takes you along a route that was walked, on what you're sitting on."); return; }
        var rest = at.Lines.Skip(at.Next).ToList();
        if (how == Going_.Riding) { await RideRouteAsync(at.Name, rest, asked: true, frame: at.Frame); return; }
        if (rest.Count > 0 && _driveAt is { } d && d.Lines == at.Lines && d.Index == at.Next && d.Along > 1
            && Walk.DriveTrack.Parse(Split(rest[0].TrimStart()[2..].TrimStart('/')).Skip(1), 0)?.Played(out _) is { } track && track.From(d.Along) is { } left)
            rest[0] = left.Line(0);
        await PlayOnFootAsync(at.Name, rest, at.Frame);
    }

    /// <summary>A route walked; <paramref name="after"/>: the part before it, walked so too (its last line said so: RouteParts.OnFoot),
    /// said as it starts. The part after it, if any, is walked as well.</summary>
    async Task PlayOnFootAsync(string name, List<string> lines, ulong frame = 0, string? after = null)
    {
        if (_ops.Client?.Self.SittingOn is not (null or 0) && WalkMode?.ReadyToDrive == true) { _say("You're riding. Stand up first, and the same again walks it."); return; }
        var on = await Task.Run(() => Walk.RouteOtherWay.Walked(lines));
        string playing = after != null ? $"Finished {after}; going on with" : "Playing";
        if (on.Lines is not { } walks)
        {
            if (Walk.RouteOtherWay.Drives(lines)) { _say($"{(after != null ? $"Finished {after}. " : "")}{name} can't be walked. {on.Why}"); return; }
            int n = lines.Count(IsCommand);
            await PlayAsync(name, Walk.RouteParts.OnFoot(lines), 0, frame,
                opening: after == null ? null : $"{playing} {name}: {n} {(n == 1 ? "step" : "steps")}. //route stop stops.");
            return;
        }
        int steps = walks.Count(IsCommand);
        WalkNote($"route: on foot, {steps} steps from {lines.Count(IsCommand)}, {on.Metres:0} m of drives walked, {on.Jumps} jumps");
        var jumps = on.Jumps == 0 ? "" : $" It has {(on.Jumps == 1 ? "a jump" : $"{on.Jumps} jumps")}, which a walk may not get over.";
        await PlayAsync($"{name} on foot", Walk.RouteParts.OnFoot(walks), 0, frame, opening: $"{playing} {name} on foot: {steps} steps, {Walk.DriveTrack.LengthWords(on.Metres)} of it a drive, about "
            + $"{Walk.RouteRecorder.WaitWords(Math.Max(60, (int)Math.Round(on.Metres / 2.7 / 60) * 60))} to walk.{jumps} //route stop stops.");
    }

    /// <summary>A route's walks ridden, on what she's driving. <paramref name="asked"/>: by her words, so said why when it can't be;
    /// else only a route that's all walking, begun beside it, as anything else may be for a place she'd get off at. False: not ridden,
    /// and nothing said.</summary>
    async Task<bool> RideRouteAsync(string name, List<string> lines, bool asked, ulong frame = 0)
    {
        bool Not(string why) { if (asked) _say(why); return asked; }
        if (WalkMode is not { } walk || _ops.Client is not { } c) return Not("Not in a region yet.");
        if (!walk.ReadyToDrive) return Not("You're not on anything you drive. Sit on it first, then the same again.");
        if (asked && Walk.RouteOtherWay.Drives(lines) && lines.All(l => !WalkToPoint(l, out _))) { await PlayAsync(name, lines, 0, frame); return true; }
        uint gx, gy;
        if (frame != 0) Utils.LongToUInts(frame, out gx, out gy);
        else
        {
            int first = lines.FindIndex(IsCommand);
            var starts = lines.Take(Math.Max(0, first)).Select(l => Walk.RouteLoops.Starts.Match(l)).FirstOrDefault(m => m.Success);
            if (starts == null) Utils.LongToUInts(Here(), out gx, out gy);
            else if (await CornerAsync(c, starts.Groups[1].Value) is { } corner) (gx, gy) = corner;
            else return Not($"The map doesn't have {starts.Groups[1].Value}, where {name} starts.");
        }
        var ride = await Task.Run(() => Walk.RouteOtherWay.Ridden(lines, gx, gy));
        if (ride.Points.Count < 2) return Not($"{name} has no way to ride: it needs you on foot from step {ride.OnFootFrom ?? 1}.");
        if (!asked && (ride.OnFootFrom != null || walk.FarFrom(ride.Points) > 40)) return false;
        WalkNote($"route: ridden, {ride.Points.Count} points of {lines.Count(IsCommand)} steps, {ride.Metres:0} m{(ride.OnFootFrom is { } f ? $", on foot from step {f}" : "")}");
        _route?.Cancel();
        _routeAt = null;
        string then = "", note = asked ? "" : " To walk it, stand up and play it again.";
        if (ride.OnFootFrom is { } on)
        {
            int at = 0, step = 0;
            for (; at < lines.Count; at++) if (IsCommand(lines[at]) && ++step == on) break;
            _routeAt = (name, lines, at, 0, null);
            then = $" The rest, from step {on}, needs you on foot: stand up, and //route resume goes on with it.";
            note += $" From step {on} it needs you on foot.";
        }
        // (a route in parts, or joined: its points are this card's alone, and a ride's end can't play the next on by itself. It ended
        // there without a word of the next. Said with the command for it, not left for //route resume: ended early by //route stop,
        // a resume would skip the rest of the ride)
        else if (Walk.RouteParts.GoesOnFrom(lines) is { } goes)
            then = $" It goes on in {goes.Card}: //route {(goes.Back ? "back " : "")}{goes.Card} plays it.";
        walk.LegStart(name, new Walk.WaypointCard { Points = ride.Points, NearSaid = true }, note, route: true, then: then);
        return true;
    }
}
