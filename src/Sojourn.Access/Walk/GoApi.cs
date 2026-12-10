using System.Text.Json.Nodes;
using LibreMetaverse;
using Sojourn.Core;
using Sojourn.Core.Agents;
using Sojourn.Core.Leap;

namespace Sojourn.Access.Walk;

/// <summary>SojournGo: going somewhere in her region Sojourn Access's own way, for the assistant's go tool: a walk as
/// `//go` and Walk to walk (round things and people, ending beside a person, each line said to her as her own walks'
/// are), or a teleport as `//go tp` lands (beside a person, clear of others). Until 2026-12-04 the assistant walked by
/// the session's autopilot (LLAgent startAutoPilot), which goes round things here but walks straight through people,
/// and a tester's friend, walking to people through the assistant at clubs and ballrooms, went visibly through dancers.
/// Claude Opus 5.5.</summary>
public sealed class GoApi : LeapApi
{
    readonly Commands _cmd;

    public override string Name => "SojournGo";
    public override string Desc => "Sojourn Access: going somewhere in the person's region the app's own way, as their own //go does";

    public GoApi(AgentSession s, Commands cmd) : base(s)
    {
        _cmd = cmd;
        Op("go", "{to: a person's or a thing's id (in view) | [x, y] or [x, y, z] in this region, how?: walk (the default) | into (a thing walked into, not stopped beside: what breaks, opens or sends you on when bumped) | teleport} -> "
            + "{walking, distance, said: the walk's first lines, as the person heard them, ended?, arrived?} once it has set out or found no way "
            + "(up to 6 s; the walk goes on, round things and people, ending beside a person; the app says it to the person as it goes and "
            + "when it ends; said starting \"No way\" means it didn't set out) | {teleported, said} once it's landed (beside a person, clear of others)",
            async (a, ct) =>
            {
                var how = a.Str("how") ?? "walk";
                if (how is not ("walk" or "into" or "teleport")) throw new LeapError("how: walk, into or teleport");
                Vector3? point = null;
                var id = UUID.Zero;
                if (a["to"] is JsonArray xyz)
                {
                    if (xyz.Count is < 2 or > 3 || xyz.Any(n => n is not JsonValue v || !v.TryGetValue<double>(out _)))
                        throw new LeapError("to: [x, y] or [x, y, z] in this region");
                    point = new Vector3((float)xyz[0]!.GetValue<double>(), (float)xyz[1]!.GetValue<double>(), xyz.Count > 2 ? (float)xyz[2]!.GetValue<double>() : float.NaN);
                }
                else if (!UUID.TryParse(a.Str("to"), out id)) throw new LeapError("to: a person's or a thing's id, or [x, y, z] in this region");
                return await _cmd.GoForAssistantAsync(id, point, how == "teleport", how == "into");
            });
    }
}
