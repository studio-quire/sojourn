using LibreMetaverse;
using Vector2 = System.Numerics.Vector2;

namespace Sojourn.Access;

/// <summary>
/// Ban lines in the commands (docs/access-app.md > Walk mode > Ban lines): the app's walk stopped before land she may not
/// enter (WalkMode.BanLines.cs finds it ahead), a `//go` to someone, something or a point in such land refused with why
/// rather than walked or teleported toward, and a seat that's gone over a border said where it is and whose land that is.
/// Claude Opus 5.5, after the blind tester's horse went on into a group's land in the next region without
/// her: `//go` teleported her to where it had been, and her sit was refused as "too far away".
/// </summary>
public sealed partial class Commands
{
    /// <summary>The app's walk (a //go, a follow, a route's walk) stopped before land she may not enter: the line why,
    /// then the walk ended as by a person's own key would (a route says it stopped, with how to go on, after this line in
    /// the same breath: said apart, its "Route stopped" cut this off at once. Neon's audit).</summary>
    public void StopForBanLine(string line)
    {
        if (_route is { IsCancellationRequested: false } route)
        {
            var mine = _banStopped = new BanStop(line);
            route.Cancel();
            // (a step that doesn't end at once, the route's word not come: said alone)
            _ = Task.Delay(2000).ContinueWith(_ => { if (ReferenceEquals(Interlocked.CompareExchange(ref _banStopped, null, mine), mine)) _say(line); }, TaskScheduler.Default);
        }
        else _say(line);
        StopWalking();
        EndFollowSaid();
    }

    sealed record BanStop(string Line);
    BanStop? _banStopped;

    /// <summary>For the route's own stop (PlayLinesAsync): the ban line it was stopped for just now, to say first, else "".</summary>
    string BanStoppedWords() => Interlocked.Exchange(ref _banStopped, null) is { } b ? b.Line + " " : "";

    /// <summary>Where a //go is to (her region's frame) is land she may not enter for certain, she not in it now: the line
    /// why, else null. Land closed by its flags alone, a list's or a group's, is gone to (she may be on its list): the
    /// region decides.</summary>
    string? BanRefused(LibreMetaverse.Vector3 target, string what)
    {
        if (WalkMode is not { } walk || _ops.Client?.Network.CurrentSim is not { } sim) return null;
        Utils.LongToUInts(sim.Handle, out var gx, out var gy);
        if (walk.Bans.At(new Vector2(gx + target.X, gy + target.Y), target.Z, walk.BanInside) is not { Sure: true } land) return null;
        string region = land.Region != sim.Handle && land.RegionName.Length > 0 ? $" in {land.RegionName}" : "";
        walk.Note(FormattableString.Invariant($"ban lines: a go to {target.X:0.0},{target.Y:0.0},{target.Z:0.0} refused: in {land.Log}"));
        return $"{what} is in {land.Called}{region}, and {land.WhoMay}, so I can't take you there.";
    }

    /// <summary>A seat's land where that's closed to her, as a sentence to add to a sit that didn't work (" It's in Hedge
    /// Garden in Eastmoor, where only its group may enter."), else empty: by its copy in a region beside hers where there is
    /// one (a seat gone over a border: the copy in her own region can stay a while after it crossed), else here.</summary>
    public string SeatLandWords(UUID id)
    {
        if (WalkMode is not { } walk || _ops.Session.Region is not { } here) return "";
        (ulong Handle, System.Numerics.Vector3 At)? at = null;
        foreach (var w in _ops.Session.VisibleRegions())
            if (!ReferenceEquals(w, here) && w.PrimById(id) is { } p) { var v = w.RegionPosition(p); at = (w.Handle, new System.Numerics.Vector3(v.X, v.Y, v.Z)); break; }
        if (at == null && here.PrimById(id) is { } mine) { var v = here.RegionPosition(mine); at = (here.Handle, new System.Numerics.Vector3(v.X, v.Y, v.Z)); }
        if (at is not { } a) return "";
        Utils.LongToUInts(a.Handle, out var gx, out var gy);
        if (walk.Bans.At(new Vector2(gx + a.At.X, gy + a.At.Y), a.At.Z, walk.BanInside) is not { } land) return "";
        string region = land.Region != here.Handle && land.RegionName.Length > 0 ? $" in {land.RegionName}" : "";
        return $" It's in {land.Called}{region}, where {land.WhoMay.Replace("you're banned from it", "you're banned", StringComparison.Ordinal)}.";
    }
}
