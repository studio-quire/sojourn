using System.Globalization;
using LibreMetaverse;
using Sojourn.Core.Agents;

namespace Sojourn.Access.Walk;

/// <summary>
/// When coming onto land where she may rez is said (docs/access-app.md > Walk mode > Land where you can rez), apart from
/// the world so the rules can be checked offline (`SojournAccess --rez-check`):
/// - said as she comes onto a parcel where she may (anyone may, or a group of hers, with its tag on or once she wears
///   it), never her own land;
/// - not again for the same parcel within 10 minutes;
/// - where all the region is such land (one parcel, or every parcel of it known and giving her the same right), once as
///   she arrives, and then nothing more there for 10 minutes;
/// - not in a string: onto one from another giving her the same right, in the same region, within a minute of the last
///   said (a row of sandboxes passed every few seconds is one line; a new region, or another right, is said).
/// Each verdict has its reason, for the session log.
/// </summary>
public sealed class RezCue
{
    public const long Again = 10 * 60_000, StringGap = 60_000;

    public enum Say { No, Here, Region }
    public readonly record struct Verdict(Say Say, string Why);

    readonly Dictionary<(ulong Region, int Id), long> _said = new();
    readonly Dictionary<ulong, long> _regionSaid = new();
    long _lastSaid = long.MinValue / 2;
    (ulong Region, RezRights.Right Right)? _prev;

    /// <summary>Nothing said remembered (the scripted test's //rezforget, so its step starts as a session does).</summary>
    public void Forget()
    {
        _said.Clear();
        _regionSaid.Clear();
        _lastSaid = long.MinValue / 2;
        _prev = null;
    }

    /// <param name="region">The region's handle.</param>
    /// <param name="whole">Every parcel of the region known to give her this same right.</param>
    /// <param name="arrived">The first parcel since a teleport or login, not walked, ridden or driven onto.</param>
    public Verdict Entered(long now, ulong region, int id, RezRights.Right right, bool whole, bool arrived)
    {
        var prev = arrived ? null : _prev;
        _prev = (region, right);
        if (!right.May) return new(Say.No, "she may not rez there");
        if (right.Who == RezRights.Who.Owner) return new(Say.No, "her own land");
        if (_said.Count > 500) foreach (var k in _said.Where(kv => now - kv.Value >= Again).Select(kv => kv.Key).ToList()) _said.Remove(k);
        if (whole)
        {
            if (_regionSaid.TryGetValue(region, out var at) && now - at < Again) return new(Say.No, $"all its region is so, said {Ago(now - at)} ago");
            _regionSaid[region] = _lastSaid = _said[(region, id)] = now;
            return new(Say.Region, "all its region is so");
        }
        if (_said.TryGetValue((region, id), out var when) && now - when < Again) return new(Say.No, $"said {Ago(now - when)} ago");
        if (prev is { } p && p.Region == region && RezRights.Same(p.Right, right) && now - _lastSaid < StringGap)
            return new(Say.No, $"a string: from land giving her the same, {Ago(now - _lastSaid)} after the last said");
        _lastSaid = _said[(region, id)] = now;
        return new(Say.Here, prev == null ? "arrived" : "came onto it");
    }

    static string Ago(long ms) => ms < 60_000 ? $"{ms / 1000} s" : $"{ms / 60_000} min";

    // --- the words ------------------------------------------------------------------------------------------------------

    /// <summary>"You can rez here: Rez Zone North." / "You can rez here as a member of Builders: Corner Lot." / "You can rez
    /// here once you wear the Builders tag: Corner Lot." / "You can rez anywhere in Sandbox Island."</summary>
    public static string Line(Say say, string parcel, string region, RezRights.Right r, string group)
    {
        var how = r.Who is RezRights.Who.Group or RezRights.Who.GroupPower
            ? r.TagNeeded ? $" once you wear the {group} tag" : $" as a member of {group}"
            : "";
        if (say == Say.Region) return $"You can rez anywhere in {region}{how}.";
        parcel = parcel.Trim();
        return $"You can rez here{how}{(parcel.Length > 0 ? $": {parcel}" : "")}.";
    }

    /// <summary>", objects returned after 10 minutes" (others' objects, as the parcel's auto return has it), or nothing.</summary>
    public static string Returned(int minutes) => minutes <= 0 ? "" : $", objects returned after {Minutes(minutes)}";

    public static string Minutes(int m) =>
        m % 60 == 0 && m >= 120 ? $"{m / 60} hours" : m == 60 ? "an hour" : m == 1 ? "a minute" : string.Create(CultureInfo.InvariantCulture, $"{m} minutes");

    /// <summary>Who lets her, for the list: "for anyone", "for the group Builders", "..., once you wear its tag", "yours".</summary>
    public static string Who(RezRights.Right r, string group) => r.Who switch
    {
        RezRights.Who.Everyone => "for anyone",
        RezRights.Who.Owner => "yours",
        _ => r.TagNeeded ? $"for the group {group}, once you wear its tag" : $"for the group {group}",
    };
}
