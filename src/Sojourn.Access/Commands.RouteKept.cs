using System.Text.Json;
using LibreMetaverse;

namespace Sojourn.Access;

/// <summary>
/// The route paused, playing or stopped, kept on disk in the account's state dir, so `//route resume` goes on with it once
/// the app has closed and she's logged in again (logging off, an update, a crash). The blind tester paused a 2294-step walk
/// at step 1071, logged off for a while, and came back to "No route to resume.". Written off the window's
/// thread whenever what's kept changes (a step begun, a pause, a stop), the newest winning; gone once a route finishes. Read
/// at login into what `//route resume` and `//route skip` go on from: one that was playing as the app closed is paused at
/// the step it was on, and said once after arriving. Claude Opus 5.5.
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
    (string Name, List<string> Lines, int Next, ulong Frame, (float Z, int Count)? Carry)? _routeOn;
    KeptRoute? _keptAtLogin;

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
    void KeepPlaying((string Name, List<string> Lines, int Next, ulong Frame, (float Z, int Count)? Carry)? on)
    {
        _routeOn = on;
        KeepRoute();
    }

    void KeepRoute()
    {
        if (_keptFile is not { } path) return;
        static KeptRoute Of((string Name, List<string> Lines, int Next, ulong Frame, (float Z, int Count)? Carry) r, string how) =>
            new(r.Name, r.Lines, r.Next, r.Frame, r.Carry?.Z, r.Carry?.Count ?? 0, how, DateTime.UtcNow);
        // (a route playing first: one it cut short sets itself paused as it ends, after the new one has begun)
        KeptRoute? k = _route != null && _routeOn is { } o ? Of(o, "playing") : _routeAtNow is { } a ? Of(a, "paused")
            : _routeWasNow is { } w ? Of(w, "stopped") : null;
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
    /// in at home, or teleported away since): to its point by teleport first, at the height of the nearest line up to it that
    /// gives one, said, and true; false where that couldn't be done (said). True with nothing done where she's near enough or in
    /// its region, the next step isn't a walk to a point, she's on something she drives (it's hers to bring), or teleports for a
    /// walk are off (walk_teleport_fallback). Walked, a resume set out on 470 m from the region she'd logged in to.</summary>
    async Task<bool> ToStepAsync(List<string> lines, int next, ulong frame, ulong frameBefore = 0)
    {
        while (next < lines.Count && !IsCommand(lines[next])) next++;   // (paused between steps: the notes before the next)
        if (next >= lines.Count || !WalkToPoint(lines[next], out _) || _ops.Client is not { } c || c.Network.CurrentSim is not { } sim || _ops.Me() is not { } me
            || frame == 0 || WalkMode?.ReadyToDrive == true || !TeleportFallback()
            || GoPoint(Split(lines[next].TrimStart()[2..].TrimStart('/')).Skip(1).ToList()) is not { } p) return true;
        Utils.LongToUInts(sim.Handle, out var hx, out var hy);
        double Off((double X, double Y) g) => Math.Sqrt((g.X - hx - me.Pos.X) * (g.X - hx - me.Pos.X) + (g.Y - hy - me.Pos.Y) * (g.Y - hy - me.Pos.Y));
        (double X, double Y) In(ulong f) { Utils.LongToUInts(f, out var x, out var y); return (x + p.X, y + p.Y); }
        // (a skip over a border leaves the next line in either region's metres, as the player reads it: the nearer. Read in the
        // next alone, an old route's point past the border was 256 m on, in a region that isn't there, 2026-12-30)
        var (gx, gy) = frameBefore != 0 && Off(In(frameBefore)) < Off(In(frame)) ? In(frameBefore) : In(frame);
        if (Off((gx, gy)) <= FarStep) return true;
        // (the region the point is in, by its grid metres: a point past its frame's edge is the next one's)
        ulong into = Utils.UIntsToLong((uint)(Math.Floor(gx / 256) * 256), (uint)(Math.Floor(gy / 256) * 256));
        if (into == sim.Handle) return true;   // (in hers, walked as ever)
        Utils.LongToUInts(into, out var ix, out var iy);
        string? region = c.Network.Simulators.ToArray().FirstOrDefault(s => s.Handle == into)?.Name;
        if (region == null && c.Grid.RegionsByHandleReadOnly.TryGetValue(into, out var known)) region = known.Name;
        if (string.IsNullOrEmpty(region))
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            try { region = (await c.Grid.GetGridRegionAsync(into, GridLayerType.Objects, cts.Token))?.Name; }
            catch (OperationCanceledException) { }
        }
        int step = lines.Take(next + 1).Count(IsCommand);
        if (string.IsNullOrEmpty(region)) { _say($"Step {step}'s point is far from here, and the map can't say which region it's in, so I can't take you there."); return false; }
        float z = lines.Take(next + 1).Reverse().Where(l => WalkToPoint(l, out _)).Select(PointHeight).FirstOrDefault(h => h != null) ?? me.Pos.Z;
        WalkNote($"route: resumed {(int)Math.Round(Off((gx, gy)))} m from step {step}'s point: teleporting there");
        if (await GoToAsync(new Place(region, gx - ix, gy - iy, z), $"step {step}'s point", heard: true)) return true;
        Heard($"Route paused at step {step}. //route resume tries the teleport again.");
        return false;
    }

    const double FarStep = 100;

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
