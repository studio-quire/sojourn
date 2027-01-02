using System.Globalization;
using LibreMetaverse;
using Microsoft.Extensions.Logging;
using Sojourn.Access.Walk;
using Sojourn.Core.Agents;
using Vector2 = System.Numerics.Vector2;

namespace Sojourn.Access;

/// <summary>
/// `//rezzones` (also `//rez zones`, World > Where you can rez in this region): the parcels of her region where she may
/// rez, the nearest first, with how far, which way, and whether it's for anyone or a group of hers; one by its number or
/// name walked to, teleported to, or its SLurl copied. And `//slurl` (World > Copy SLurl): the SLurl of where she is.
/// The blind tester's ask: driving a long road she wondered which regions she could rez in, and noted each
/// region's hubs for a game's map by making a landmark and reading its SLurl. Claude Opus 5.5.
/// </summary>
public sealed partial class Commands
{
    /// <summary>Text onto the clipboard (the window's): null once it's there, <see cref="TestCopy"/> where the scripted
    /// test leaves the clipboard alone (SOJOURN_TEST_NO_CLIPBOARD), else why not, in her words.</summary>
    public Func<string, string?>? Copy { get; set; }
    public const string TestCopy = "a test";

    /// <summary>The last list of places to rez said: its region, the parcels in its order, and when.</summary>
    (ulong Region, List<int> Ids, long At)? _rezListed;

    const int RezListMost = 8;
    const long RezListKept = 30 * 60_000;

    async Task RezZonesAsync(List<string> a)
    {
        if (_ops.Client is not { } c || c.Network.CurrentSim is not { } sim || _ops.Me() is not { } me || WalkMode is not { } walk)
        {
            _say("Not in a region yet.");
            return;
        }
        var verb = a.Count > 0 ? a[0].ToLowerInvariant() : "";
        string? act = verb switch { "slurl" or "copy" => "slurl", "tp" or "teleport" => "tp", "go" or "walk" => "go", _ => null };
        var which = string.Join(" ", act != null ? a.Skip(1) : a).Trim();
        bool all = act == null && which.Equals("all", StringComparison.OrdinalIgnoreCase);
        if (act == null && which.Length > 0 && !all) act = "go";   // (//rezzones 2, //rezzones Rez Zone North: as //tp N goes)
        if (act != null && which.Length == 0) { Help("rezzones"); return; }
        var from = new Vector2(me.Pos.X, me.Pos.Y);
        long now = Environment.TickCount64;
        List<int> ids;
        if (act != null && _rezListed is { } listed && listed.Region == sim.Handle && now - listed.At < RezListKept) ids = listed.Ids;
        else
        {
            if (await SurveyHereAsync(c, sim, walk, from, "//rezzones") is not { } survey) return;
            // (from where she is now: she may have driven on while it asked)
            if (_ops.Me() is { } moved) (me, from) = (moved, new Vector2(moved.Pos.X, moved.Pos.Y));
            var found = RezLand.Zones(survey.Parcels, p => walk.Rez.RightOn(c, p), from);
            _rezListed = (sim.Handle, found.Select(z => z.Id).ToList(), Environment.TickCount64);
            if (act == null) { _say(RezListWords(survey, found, me.Heading, from, all)); return; }
            ids = _rezListed.Value.Ids;
        }
        // (as they stand now, from where she is now: the list may be from a few minutes ago)
        var zones = RezLand.Zones(sim.Parcels.Values.Where(p => ids.Contains(p.LocalID)), p => walk.Rez.RightOn(c, p), from)
            .OrderBy(z => ids.IndexOf(z.Id)).ToList();
        int at = int.TryParse(which, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= 1 && n <= ids.Count ? zones.FindIndex(z => z.Id == ids[n - 1])
            : zones.FindIndex(z => z.Name.Contains(which, StringComparison.OrdinalIgnoreCase));
        if (at < 0)
        {
            bool number = int.TryParse(which, out var asked);
            _say(ids.Count == 0 ? $"Nowhere in {sim.Name} lets you rez."
                : number && asked >= 1 && asked <= ids.Count ? $"Number {asked} doesn't let you rez now. //rezzones lists them again."
                : number ? $"The list has {ids.Count} {(ids.Count == 1 ? "place" : "places")}: //rezzones lists them again."
                : $"No parcel called {which} in the list. //rezzones lists them again.");
            return;
        }
        var zone = zones[at];
        var name = RezCalled(zone);
        switch (act)
        {
            case "slurl":
            {
                var (x, y, z) = RezPlace(sim, zone);
                CopySlurl(Places.Slurl(sim.Name, x, y, z), $"SLurl of {name} copied to the clipboard", string.Create(CultureInfo.InvariantCulture,
                    $"{sim.Name} {Math.Round(x):0}, {Math.Round(y):0}{(z is { } h ? $", {Math.Round(h):0}" : "")}"));
                break;
            }
            case "tp":
            {
                var (x, y, z) = RezPlace(sim, zone);
                var target = new Vector3((float)x, (float)y, (float)(z ?? me.Pos.Z));
                if (BanRefused(target, name) is { } refused) { _say(refused); return; }
                var (_, line) = await TeleportNearAsync(target, name, level: z != null);
                _say(line);
                break;
            }
            default:
            {
                if (zone.Distance < 0.5f) { _say($"You're on {name} now."); return; }
                var target = new Vector3(zone.Walk.X, zone.Walk.Y, me.Pos.Z);
                if (BanRefused(target, name) is { } refused) { _say(refused); return; }
                await WalkAsync(target, name, 1, string.Create(CultureInfo.InvariantCulture, $"//rezzones tp {ids.IndexOf(zone.Id) + 1}"));
                break;
            }
        }
    }

    /// <summary>Her region's parcels asked for (RezLand.SurveyAsync), for //rezzones and //parcelinfo (<paramref name="again"/>);
    /// null, said, where there's no answer for where she is now: another survey still asking, this one stopped by //kill
    /// (which says so), or she's left the region meanwhile, its parcels and their metres not of the one she's in. Until
    /// Neon's audit, //rezzones 2 typed before a crossing could walk or teleport her to the place in the new
    /// region that number 2 had in the old.</summary>
    async Task<RezLand.Survey?> SurveyHereAsync(GridClient c, Simulator sim, WalkMode walk, Vector2 from, string again)
    {
        var kill = _kill.Token;
        var survey = await walk.Rez.SurveyAsync(c, sim, from,
            n => _say(n > 0 ? $"Asking {sim.Name} about its {n} {(n == 1 ? "parcel" : "parcels")}." : $"Asking {sim.Name} about its parcels."), kill);
        if (survey == null) { _say("Still asking the region about its parcels."); return null; }
        if (kill.IsCancellationRequested) return null;
        if (!sim.Connected || c.Network.CurrentSim?.Handle != sim.Handle)
        {
            _say($"You've left {sim.Name} since I asked about its parcels. {again} asks about the region you're in.");
            return null;
        }
        return survey;
    }

    /// <summary>A place in it for an SLurl or a teleport, and its height where that's known (its landing point's, else the
    /// ground's there).</summary>
    (double X, double Y, double? Z) RezPlace(Simulator sim, RezLand.Zone zone)
    {
        var p = zone.Place;
        if (!float.IsNaN(p.Z)) return (p.X, p.Y, p.Z);
        var ground = _s.World.Region(_s.GridKey, sim.Handle)?.TerrainHeight(p.X, p.Y);
        return (p.X, p.Y, ground is { } g && !float.IsNaN(g) ? g : null);
    }

    static string RezCalled(RezLand.Zone z) => z.Name.Length > 0 ? z.Name : "a parcel with no name";

    /// <summary>The list: how many of the region's parcels let her, the nearest first with how far, which way and for whom
    /// (the first eight, unless all), what the region didn't describe, and how to go to one or copy its SLurl.</summary>
    string RezListWords(RezLand.Survey survey, List<RezLand.Zone> zones, double heading, Vector2 from, bool all)
    {
        string region = survey.RegionName;
        int parcels = survey.Parcels.Count;
        string Parcels(int k) => k == 1 ? "1 parcel" : $"{k} parcels";
        var unknown = survey.UnknownArea <= 0 ? ""
            : survey.UnknownPieces > 0 ? $" The region didn't describe {(survey.UnknownPieces == 1 ? "one of its parcels" : $"{survey.UnknownPieces} of its parcels")}, so there may be more."
            : string.Create(CultureInfo.InvariantCulture, $" The region didn't describe {survey.UnknownArea} square metres of its land, so there may be more.");
        if (zones.Count == 0)
            return parcels == 0 ? $"The region didn't describe its parcels, so I can't tell where you can rez in {region}."
                : $"You can't rez anywhere in {region}: none of its {Parcels(parcels)} lets you.{unknown}";
        string Group(RezLand.Zone z) => z.Right.Group != UUID.Zero ? _s.Parcels.GroupName(z.Right.Group) : "";
        string Whom(RezLand.Zone z) => RezCue.Who(z.Right, Group(z)) + (z.Right.Who == RezRights.Who.Everyone ? RezCue.Returned(z.ReturnMinutes) : "");
        string Where(RezLand.Zone z)
        {
            if (z.Distance < 0.5f) return "here";
            double compass = Bearings.Compass(from.X, from.Y, z.Toward.X, z.Toward.Y);
            return $"{Bearings.Metres(z.Distance)}, {Bearings.Clock(compass - heading)}, to the {Bearings.Point(compass)}";
        }
        int example = zones.FindIndex(z => z.Distance >= 0.5f) is var e and >= 0 ? e + 1 : 1;
        var how = $" //rezzones {example} walks you there, //rezzones slurl {example} copies its SLurl, //rezzones tp {example} teleports you.";
        bool every = zones.Count == parcels && survey.UnknownArea <= 0;
        if (every && zones.Count == 1)
            return $"You can rez anywhere in {region}: {RezCalled(zones[0])}, {Whom(zones[0])}. //rezzones slurl 1 copies its SLurl.";
        var head = every ? $"All {Parcels(parcels)} in {region} let you rez, the nearest first:"
            : $"{zones.Count} of the {Parcels(parcels)} in {region} let you rez{(zones.Count > 1 ? ", the nearest first" : "")}:";
        var shown = all ? zones : zones.Take(RezListMost).ToList();
        var lines = shown.Select((z, i) => $"{i + 1}, {RezCalled(z)}, {Where(z)}: {Whom(z)}.");
        var more = zones.Count > shown.Count ? $" And {zones.Count - shown.Count} more: //rezzones all lists them." : "";
        return $"{head} {string.Join(" ", lines)}{more}{unknown}{how}";
    }

    /// <summary>`//slurl`: the SLurl of where she is, onto the clipboard (the viewers' Copy SLurl), in the form a route's
    /// teleports are written.</summary>
    void Slurl()
    {
        if (_ops.Me() is not { } me) { _say("Not in a region yet."); return; }
        CopySlurl(Places.Slurl(me.Region, me.Pos.X, me.Pos.Y, me.Pos.Z), "SLurl copied to the clipboard",
            string.Create(CultureInfo.InvariantCulture, $"{me.Region} {Math.Round(me.Pos.X):0}, {Math.Round(me.Pos.Y):0}, {Math.Round(me.Pos.Z):0}"));
    }

    /// <summary>An SLurl copied, and said with the place in words ("SLurl copied to the clipboard: Bay City 128, 40, 22.");
    /// the SLurl itself is written in the nearby chat history after it, to find again.</summary>
    void CopySlurl(string slurl, string done, string place)
    {
        var copied = Copy?.Invoke(slurl) ?? "there's no clipboard here";
        if (copied is { } why && why != TestCopy) { _say($"Couldn't copy the SLurl: {why}."); return; }
        _s.Log.LogInformation("slurl: copied {Slurl}{Test}", slurl, copied == TestCopy ? " (not onto the clipboard: a test)" : "");
        _say($"{done}: {place}{(copied == TestCopy ? " (not onto the clipboard: a test)" : "")}.");
        Unsaid?.Invoke($"SLurl: {slurl}");
    }
}
