using System.Text.Json.Nodes;
using Sojourn.Core.Agents;
using Sojourn.Core.Leap;

namespace Sojourn.Access.Walk;

/// <summary>SojournWalk: walk mode's state for the agent API (tests, and the assistant asked "what's around me"), and
/// the sonar's words on asking. Moving is the person's keys' (and the existing autopilot ops'), never this API's.</summary>
public sealed class WalkApi : LeapApi
{
    readonly WalkMode _walk;
    readonly Func<Func<Task>, Task> _onWindow;

    public override string Name => "SojournWalk";
    public override string Desc => "Sojourn Access's walk mode: its state, the cues heard, and the sonar's description of what's around";

    /// <param name="onWindow">Runs on the window's thread (walk mode lives there).</param>
    public WalkApi(AgentSession s, WalkMode walk, Func<Func<Task>, Task> onWindow) : base(s)
    {
        _walk = walk;
        _onWindow = onWindow;
        Op("status", "-> {speed (how fast she's really going, m/s: say this one, and that she's moving when it's over 0.3), route_drive (a recorded route's drive under way: how it's going, in words), on, held, surface, pos, global, vel (of this instant: 0 between the steps of a horse or anything its script moves), reported: {pos, vel}, cues_played, last_line, last_cue, sound}: whether walk mode has the keys, where it has her and where the region last said, what it last said and played", _ => Status());
        Op("bans", "-> {regions, parcels, closed: [{region, id, name, who (group, list, banned), regions_word (the region said, else by "
            + "its flags), sure, passes, reach (m over the ground)}], last_warning}: land she may not enter (ban lines) as the session has "
            + "learned it, and the last warning of one ahead", _ => Bans());
        Op("rez", "-> {here: {region, id, name, who (everyone, group, group's land, owner, none), group?, tag_needed} or null, last_line}: "
            + "whether she may rez on the parcel she's on as the region last described it (as the viewer decides: her group's tag counted), "
            + "and the last line said of coming onto land where she may", _ => Rez());
        Op("sweep", "-> {words, distances}: the sonar sweep (as S in walk mode: walls on four sides, openings by clock face, doors near), said to the person too",
            async (_, ct) =>
            {
                await _onWindow(() => _walk.SweepAsync());
                return new JsonObject
                {
                    ["words"] = _walk.LastLine ?? "",
                    ["distances"] = _walk.LastSweep is { } d ? new JsonArray(d.Select(x => (JsonNode?)(double.IsFinite(x) ? Math.Round(x, 2) : null)).ToArray()) : null,
                };
            });
    }

    static JsonArray Arr(System.Numerics.Vector3 v) => new(Math.Round(v.X, 2), Math.Round(v.Y, 2), Math.Round(v.Z, 2));

    static JsonArray Global(WalkMode.Body b)
    {
        LibreMetaverse.Utils.LongToUInts(b.Region, out var x, out var y);
        return new(Math.Round(x + (double)b.Pos.X, 2), Math.Round(y + (double)b.Pos.Y, 2), Math.Round(b.Pos.Z, 2));
    }

    JsonNode Status() => Status(_walk.Me());

    JsonNode Rez()
    {
        JsonObject? here = null;
        if (S.Client is { Network.CurrentSim: { } sim } c && _walk.Me() is { } b && _walk.Rez.At(sim, b.Pos.X, b.Pos.Y) is { } p)
        {
            var r = _walk.Rez.RightOn(c, p);
            here = new JsonObject { ["region"] = sim.Name, ["id"] = p.LocalID, ["name"] = p.Name, ["who"] = r.Word.Replace(", its tag needed", ""), ["tag_needed"] = r.TagNeeded };
            if (r.Group != LibreMetaverse.UUID.Zero) here["group"] = S.Parcels.GroupName(r.Group);
        }
        return new JsonObject { ["here"] = here, ["last_line"] = _walk.RezLastLine };
    }

    JsonNode Bans()
    {
        var (regions, parcels, shut) = _walk.Bans.Summary();
        return new JsonObject
        {
            ["regions"] = regions, ["parcels"] = parcels, ["last_warning"] = _walk.BanLastWarning,
            ["closed"] = new JsonArray(shut.Select(c => (JsonNode?)new JsonObject
            {
                ["region"] = c.RegionName, ["id"] = c.Id, ["name"] = c.Name, ["who"] = c.Kind.ToString().ToLowerInvariant(),
                ["regions_word"] = c.RegionSaid, ["sure"] = c.Sure, ["passes"] = c.Passes, ["reach"] = c.Reach,
            }).ToArray()),
        };
    }

    JsonNode Status(WalkMode.Body? me) => new JsonObject
    {
        ["speed"] = me is { } going ? Math.Round(_walk.Going(going), 1) : null, ["route_drive"] = _walk.RouteLine(), ["route_lane"] = _walk.RouteLaneStatus(),
        ["on"] = _walk.On, ["surface"] = _walk.Surface, ["cues_played"] = _walk.Sounds.Played, ["last_line"] = _walk.LastLine,
        ["last_cue"] = _walk.Sounds.Last is { } l ? l.Cue.ToString() : null,
        ["last_cue_ms_ago"] = _walk.Sounds.Last is { } la ? Environment.TickCount64 - la.At : null,
        ["walked"] = _walk.Walked.Last is { } w ? Math.Round(w, 2) : null, ["walked_all"] = Math.Round(_walk.Walked.All, 2),
        // where walk mode has her (dead-reckoned between the region's updates) and, beside it, the region's own last word
        // (and in the grid's metres, in one answer with whether she's seated and driving)
        ["global"] = me is { } bg ? Global(bg) : null,
        ["pos"] = me is { } b ? Arr(b.Pos) : null, ["vel"] = me is { } bv ? Arr(bv.Vel) : null,
        ["reported"] = me is { } br && _walk.Reported(br) is var r ? new JsonObject { ["pos"] = Arr(r.Pos), ["vel"] = Arr(r.Vel) } : null,
        ["gaps"] = _walk.LastGaps is { } gs ? new JsonArray(gs.Select(g => (JsonNode?)new JsonObject
        {
            ["bearing"] = Math.Round(g.Bearing * 180 / Math.PI, 1), ["distance"] = Math.Round(g.Distance, 2), ["width"] = Math.Round(g.Width, 2),
        }).ToArray()) : null,
        ["stopping"] = _walk.Stopping, ["throttle_taps"] = _walk.ThrottleTaps, ["throttle"] = _walk.Throttle,
        // seated, the seat in the air now (a jump, by its height over the floor), and driving after someone or a route's drive
        ["seated"] = me?.Sitting, ["flying"] = me?.Flying, ["airborne"] = _walk.Airborne, ["driving"] = _walk.DrivingWords, ["road_drive"] = _walk.RoadDriveStatus(), ["leg"] = _walk.LegStatus(),
        ["sound"] = _walk.Sounds.Available, ["lines"] = new JsonArray(_walk.RecentLines.Select(x => (JsonNode?)x).ToArray()),
        // M4: the cues sent lately with where they were placed (degrees clockwise from facing, metres from the head),
        // the beacon's target and the marks last sounded
        ["recent"] = new JsonArray(_walk.Sounds.Recent.Select(c => (JsonNode?)new JsonObject
        {
            ["cue"] = c.Cue.ToString(), ["ms_ago"] = Environment.TickCount64 - c.At, ["level"] = Math.Round(c.Level, 3),
            ["bearing"] = c.Bearing, ["distance"] = c.Distance,
            // (a sound from her inventory as someone's IM sound: its asset)
            ["asset"] = c.Asset == LibreMetaverse.UUID.Zero ? null : c.Asset.ToString(),
        }).ToArray()),
        ["beacon"] = _walk.BeaconTarget() is { } t ? new JsonObject
        {
            ["name"] = t.Name, ["by_hand"] = t.ByHand,
            ["pos"] = t.Where() is { } p ? new JsonArray(Math.Round(p.X, 2), Math.Round(p.Y, 2), Math.Round(p.Z, 2)) : null,
        } : null,
        ["world_duck"] = Math.Round(_walk.WorldDuck, 3),
        // rail switches the last look found (Walk/WalkMode.Switches.cs), nearest first
        ["switches"] = new JsonArray(_walk.Switches.Take(8).Select(s => (JsonNode?)new JsonObject
        {
            ["id"] = s.Id.ToString(), ["stand"] = s.Stand, ["status"] = s.Setting?.Status,
            ["pos"] = new JsonArray(Math.Round(s.Pos.X, 2), Math.Round(s.Pos.Y, 2), Math.Round(s.Pos.Z, 2)),
            // along the track followed at the last look (null: no track; NaN as null with on_track false: not on it)
            ["on_track"] = s.Along is { } a ? !float.IsNaN(a) : null,
            ["along"] = s.Along is { } b && !float.IsNaN(b) ? Math.Round(b, 1) : null,
            ["kind"] = s.Junction?.Kind.ToString().ToLowerInvariant(), ["verdict"] = s.Junction?.Verdict.ToString().ToLowerInvariant(),
            ["other_side"] = s.Junction?.OtherSide.ToString().ToLowerInvariant(),
        }).ToArray()),
        ["track"] = _walk.RailWay is { } tr ? new JsonObject
        {
            ["rails"] = tr.Rails.Count, ["length"] = Math.Round(tr.Length, 1), ["ends"] = tr.Ends, ["junctions"] = tr.Junctions.Count,
        } : null,
        ["marks"] = _walk.LastMarks is { } ms ? new JsonArray(ms.Select(m => (JsonNode?)new JsonObject
        {
            ["name"] = m.Name, ["mark"] = m.Mark, ["bearing"] = Math.Round(m.Bearing, 1), ["distance"] = Math.Round(m.Dist, 2),
        }).ToArray()) : null,
    };
}
