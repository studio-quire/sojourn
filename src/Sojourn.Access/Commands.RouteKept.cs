using System.Globalization;
using System.Text.Json;
using LibreMetaverse;
using RouteAt = (string Name, System.Collections.Generic.List<string> Lines, int Next, ulong Frame, (float Z, int Count)? Carry);

namespace Sojourn.Access;

/// <summary>
/// The route paused, playing or stopped, kept on disk in the account's state dir, so `//route resume` goes on with it once
/// the app has closed and she's logged in again (logging off, an update, a crash). The blind tester paused a 2294-step walk
/// at step 1071, logged off for a while, and came back to "No route to resume.". Written off the window's
/// thread whenever what's kept changes (a step begun, a pause, a stop), the newest winning; gone once a route finishes. Read
/// at login into what `//route resume` and `//route skip` go on from: one that was playing as the app closed is paused at
/// the step it was on, and said once after arriving. Claude Opus 5.5. Nothing of an incognito spell's goes in
/// it (KeepRoute; Neon's audit).
/// </summary>
public sealed partial class Commands
{
    const string KeptFileName = "route-kept.json";

    /// <summary>How = paused, playing or stopped; At in UTC.</summary>
    sealed record KeptRoute(string Name, List<string> Lines, int Next, ulong Frame, float? CarryZ, int CarryCount, string How, DateTime At);

    string? _keptFile;
    readonly object _keptLock = new();
    long _keptAsked, _keptWritten;
    /// <summary>The step a route playing is on, as a pause there would keep it (PlayLinesAsync).</summary>
    RouteAt? _routeOn;
    KeptRoute? _keptAtLogin;
    /// <summary>The route as the last incognito spell left it: the step playing, the one paused, the one put away.</summary>
    (RouteAt? On, RouteAt? At, RouteAt? Was) _spellLeft;

    /// <summary>At login: where this account's route is kept, and what was kept there read back.</summary>
    public void KeepRoutesIn(string stateDir)
    {
        _keptFile = Path.Combine(stateDir, KeptFileName);
        try
        {
            if (!File.Exists(_keptFile)) return;
            if (JsonSerializer.Deserialize<KeptRoute>(File.ReadAllText(_keptFile)) is not { Lines.Count: > 0 } k || k.Next < 0 || k.Next > k.Lines.Count) return;
            var at = (k.Name, k.Lines, k.Next, k.Frame, k.CarryZ is { } z ? (z, k.CarryCount) : ((float, int)?)null);
            if (k.How == "stopped") _routeWasNow = at;
            else _routeAtNow = at;
            _keptAtLogin = k;
            WalkNote($"route: kept from before: {k.How} at line {k.Next + 1} of {k.Lines.Count}, {k.At:yyyy-MM-dd HH:mm} UTC");
        }
        catch (Exception e) { WalkNote($"route: the route kept from before couldn't be read: {e.Message}"); }
    }

    /// <summary>The step a route playing is on, kept; null as it ends.</summary>
    void KeepPlaying(RouteAt? on)
    {
        _routeOn = on;
        KeepRoute();
    }

    void KeepRoute()
    {
        if (_keptFile is not { } path) return;
        // (a route playing first: one it cut short sets itself paused as it ends, after the new one has begun)
        bool playing = _route != null && _routeOn != null;
        RouteAt? r = playing ? _routeOn : _routeAtNow ?? _routeWasNow;
        // incognito keeps nothing (docs/assistant-incognito.md): a route that moves on, pauses or is put away in a spell isn't
        // kept, the file going rather than saying what it was before; nor is where the spell left it, once it's over (paused at a
        // place kept incognito, then put away), till it goes on from there. Every step and pause in a spell was written until
        // Neon's audit, 2026-12-31, and said at the next login
        if (_s.Private.On)
        {
            _spellLeft = (_routeOn, _routeAtNow, _routeWasNow);
            r = null;
        }
        else if (r != null && (Nullable.Equals(r, _spellLeft.On) || Nullable.Equals(r, _spellLeft.At) || Nullable.Equals(r, _spellLeft.Was))) r = null;
        KeptRoute? k = r is { } kr ? new(kr.Name, kr.Lines, kr.Next, kr.Frame, kr.Carry?.Z, kr.Carry?.Count ?? 0,
            playing ? "playing" : _routeAtNow != null ? "paused" : "stopped", DateTime.UtcNow) : null;
        long asked = Interlocked.Increment(ref _keptAsked);
        _ = Task.Run(() =>
        {
            try
            {
                var text = k == null ? null : JsonSerializer.Serialize(k);
                lock (_keptLock)
                {
                    if (asked < _keptWritten) return;
                    _keptWritten = asked;
                    if (text == null) { File.Delete(path); return; }
                    File.WriteAllText(path + ".tmp", text);
                    File.Move(path + ".tmp", path, overwrite: true);
                }
            }
            catch (Exception e) { WalkNote($"route: couldn't be kept on disk: {e.Message}"); }
        });
    }

    /// <summary>`//route resume` (or skip) far from the step it goes on with, in another region than hers (over FarStep: logged
    /// in at home, or teleported away since): to its point by teleport first, at the step's height (StepHeight), said. The
    /// frame the step's point was found by, for the step's line to be read in once she's there or near it, though that region
    /// isn't in view yet (PlayLinesAsync's sure); 0 where it isn't looked at (the next step isn't a walk to a point). Null where
    /// it couldn't be done (said), or a stop, skip or another play came while it looked the region up or teleported
    /// (<paramref name="asked"/>, _routeAsked as this was asked: that's what goes). Not teleported where she's near enough or
    /// in its region, she's on something she drives (it's hers to bring), or teleports for a walk are off
    /// (walk_teleport_fallback). Walked, a resume set out on 470 m from the region she'd logged in to.</summary>
    async Task<ulong?> ToStepAsync(string name, List<string> lines, int next, ulong frame, ulong frameBefore, float? carry, int asked)
    {
        while (next < lines.Count && !IsCommand(lines[next])) next++;   // (paused between steps: the notes before the next)
        if (next >= lines.Count || !WalkToPoint(lines[next], out _) || _ops.Client is not { } c || c.Network.CurrentSim is not { } sim || _ops.Me() is not { } me
            || frame == 0 || GoPoint(Split(lines[next].TrimStart()[2..].TrimStart('/')).Skip(1).ToList()) is not { } p) return 0;
        Utils.LongToUInts(sim.Handle, out var hx, out var hy);
        double Off((double X, double Y) g) => Math.Sqrt((g.X - hx - me.Pos.X) * (g.X - hx - me.Pos.X) + (g.Y - hy - me.Pos.Y) * (g.Y - hy - me.Pos.Y));
        (double X, double Y) In(ulong f) { Utils.LongToUInts(f, out var x, out var y); return (x + p.X, y + p.Y); }
        // (a skip over a border leaves the next line in either region's metres, as the player reads it: the nearer. Read in the
        // next alone, an old route's point past the border was 256 m on, in a region that isn't there, 2026-12-30)
        ulong by = frameBefore != 0 && Off(In(frameBefore)) < Off(In(frame)) ? frameBefore : frame;
        var (gx, gy) = In(by);
        if (Off((gx, gy)) <= FarStep) return by;
        // (the region the point is in, by its grid metres: a point past its frame's edge is the next one's)
        ulong into = Utils.UIntsToLong((uint)(Math.Floor(gx / 256) * 256), (uint)(Math.Floor(gy / 256) * 256));
        if (into == sim.Handle) return by;   // (in hers, walked as ever)
        if (WalkMode?.ReadyToDrive == true || !TeleportFallback()) return 0;
        int step = lines.Take(next + 1).Count(IsCommand);
        _toStep = (name, step, asked);
        try
        {
            Utils.LongToUInts(into, out var ix, out var iy);
            string? region = c.Network.Simulators.ToArray().FirstOrDefault(s => s.Handle == into)?.Name;
            if (region == null && c.Grid.RegionsByHandleReadOnly.TryGetValue(into, out var known)) region = known.Name;
            if (string.IsNullOrEmpty(region))
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                try { region = (await c.Grid.GetGridRegionAsync(into, GridLayerType.Objects, cts.Token))?.Name; }
                catch (OperationCanceledException) { }
                if (_routeAsked != asked) return null;
            }
            if (string.IsNullOrEmpty(region)) { _say($"Step {step}'s point is far from here, and the map can't say which region it's in, so I can't take you there."); return null; }
            // (her own height only where the route gives none: on a flat route up on a platform, from her home on the ground, she
            // was taken to the ground under it; past a teleport, to the height before it. Neon's audit)
            float? given = StepHeight(lines, next, carry);
            float z = given ?? me.Pos.Z;
            WalkNote(string.Create(CultureInfo.InvariantCulture, $"route: resumed {(int)Math.Round(Off((gx, gy)))} m from step {step}'s point: teleporting there, at {z:0.0} m{(given == null ? " (her own height: the route gives none)" : "")}"));
            if (await GoToAsync(new Place(region, gx - ix, gy - iy, z), $"step {step}'s point", heard: true)) return by;
            if (_routeAsked == asked) Heard($"Route paused at step {step}. //route resume tries the teleport again.");
            return null;
        }
        finally { if (_toStep?.Asked == asked) _toStep = null; }
    }

    const double FarStep = 100;

    /// <summary>The route a resume or skip is teleporting to a step of, which step, and the _routeAsked it was asked at.</summary>
    (string Name, int Step, int Asked)? _toStep;

    /// <summary>The height a route's walk to a point (line <paramref name="i"/>) is at, as the recorder writes it
    /// (RouteRecorder.LinesOf: a height only where it changes by over a metre): its own; else the one it was paused with
    /// (<paramref name="carry"/>, PlayLinesAsync's); else the last the lines before it give, back to where she last got to by
    /// other means than walking: a point's, a teleport's (`//tp` to a place, `//go tp xyz`), a drive's end, or the route's or a
    /// loop's start ("Starts in ..."). Sitting, standing, a touch or a wait leave it as it was, as RouteReverse.Parse reads
    /// them. Null where nothing gives one: a hand-written route, a landmark's teleport, a walk to someone or something.</summary>
    public static float? StepHeight(IReadOnlyList<string> lines, int i, float? carry = null)
    {
        if (PointHeight(lines[i]) is { } own) return own;
        if (carry != null) return carry;
        for (int j = i - 1; j >= 0; j--)
        {
            var line = lines[j];
            if (!IsCommand(line))
            {
                if (Walk.RouteLoops.Starts.Match(line) is { Success: true } s)
                    return s.Groups[4].Success ? float.Parse(s.Groups[4].Value, CultureInfo.InvariantCulture) : null;
                continue;
            }
            var rest = Split(line.TrimStart()[2..].TrimStart('/')).Skip(1).ToList();
            switch (LineVerb(line))
            {
                case "go" when WalkToPoint(line, out bool level):
                    if (level) return PointHeight(line);
                    break;
                case "go" when rest.Count > 1 && rest[0].Equals("tp", StringComparison.OrdinalIgnoreCase):
                    return PointHeight("//go " + string.Join(" ", rest.Skip(1)));
                case "go" or "follow":
                    return null;
                case "tp":
                    return Places.Parse(string.Join(" ", rest)) is { } to ? (float)to.Z : null;
                // (a drive recorded without heights, before 2026-12-06, or written by hand: where it ended isn't known in
                // height, and the lines before it are of somewhere else. Until Neon's audit, 2027-01-01, it read on past it)
                case "drive":
                    return Walk.DriveTrack.Parse(rest, 0) is { Points: [.., { Z: { } end }] } ? end : null;
            }
        }
        return null;
    }

    /// <summary>Said once after arriving: the route that was paused or playing when the app closed, within the last two days,
    /// and how to go on with it; null when there's none, or it's been played or put away since.</summary>
    public string? KeptRouteWords()
    {
        if (_keptAtLogin is not { } k) return null;
        _keptAtLogin = null;
        if (k.How == "stopped" || DateTime.UtcNow - k.At > TimeSpan.FromDays(2) || _routeAtNow?.Lines != k.Lines) return null;
        int steps = k.Lines.Count(IsCommand), step = Math.Min(steps, k.Lines.Take(k.Next).Count(IsCommand) + 1);
        return $"{k.Name} was {(k.How == "paused" ? "paused" : "playing")} at step {step} of {steps} when Sojourn Access closed. //route resume goes on with it.";
    }
}
