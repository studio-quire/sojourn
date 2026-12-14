using System.Text.Json.Nodes;
using Sojourn.Core.Agents;
using Sojourn.Core.Leap;
using Vector2 = System.Numerics.Vector2;

namespace Sojourn.Access.Walk;

/// <summary>SojournRoad: the road model (RoadModel.cs) for the agent API: tests, and the assistant asked where the road
/// goes. Reads the latest snapshot; changes nothing.</summary>
public sealed class RoadApi : LeapApi
{
    readonly RoadModel _model;

    public override string Name => "SojournRoad";
    public override string Desc => "Sojourn Access's road model: the road around the car she's in, where she is on it, its middle ahead, bends and junctions";

    public RoadApi(AgentSession s, RoadModel model) : base(s)
    {
        _model = model;
        Op("model", "-> {model: null | {region, age_ms, car, heading, floor, speed, position: {on, offset, width, left, right, turned, off_by, off_side}, "
            + "line: [[x, y, left, right, along]], bends: [{along, turn, length}], junctions: [{at, along, open, ways: [{turn, words, width, length, dir}]}], "
            + "known, ends, basis, ms, triangles}}: the latest model (positions in the frame of the region it was made in)", _ => Model());
        Op("classify", "{points: [[x, y], ...]} -> {labels: [{label, edge_m}]}: what the latest model has at each point (her region's frame "
            + "now): road, not road, shut, in the way, water, nothing drivable, or outside (beyond the model); edge_m: how far a road "
            + "point is from the road's edge", a =>
            {
                var snap = _model.Current;
                var pts = a["points"] as JsonArray ?? throw new LeapError("points: [[x, y], ...]");
                ulong region = S.Client?.Network.CurrentSim?.Handle ?? 0;
                var labels = new JsonArray();
                foreach (var pt in pts)
                {
                    if (pt is not JsonArray xy || xy.Count < 2) throw new LeapError("points: [[x, y], ...]");
                    if (snap == null) { labels.Add(new JsonObject { ["label"] = "no model" }); continue; }
                    var p = snap.FromRegion(region, new Vector2((float)xy[0]!.GetValue<double>(), (float)xy[1]!.GetValue<double>()));
                    int k = snap.CellAt(p);
                    labels.Add(k < 0 ? new JsonObject { ["label"] = "outside" } : new JsonObject
                    {
                        ["label"] = RoadModel.LabelWord(snap.Labels[k]),
                        ["edge_m"] = snap.Labels[k] == RoadModel.Road ? Math.Round(snap.EdgeAt(k), 2) : null,
                    });
                }
                return new JsonObject { ["labels"] = labels };
            });
    }

    static double R(float v, int digits = 2) => Math.Round(v, digits);
    static JsonArray P(Vector2 v) => new(R(v.X), R(v.Y));

    JsonNode Model()
    {
        var s = _model.Current;
        if (s == null) return new JsonObject { ["model"] = null };
        var pos = s.Position;
        return new JsonObject
        {
            ["model"] = new JsonObject
            {
                ["region"] = s.RegionName, ["age_ms"] = Environment.TickCount64 - s.At, ["car"] = P(s.Car), ["heading"] = P(s.Heading),
                ["floor"] = R(s.Floor), ["speed"] = R(s.Speed),
                ["position"] = pos == null ? null : new JsonObject
                {
                    ["on"] = pos.On, ["offset"] = R(pos.Offset), ["width"] = R(pos.Width), ["left"] = R(pos.Left), ["right"] = R(pos.Right),
                    ["turned"] = R(pos.Turned, 1), ["off_by"] = pos.OffBy is { } ob ? R(ob) : null, ["off_side"] = pos.OffSide,
                },
                ["line"] = new JsonArray(s.Line.Select(p => (JsonNode?)new JsonArray(R(p.At.X), R(p.At.Y), R(p.Left), R(p.Right), R(p.Along, 1))).ToArray()),
                ["bends"] = new JsonArray(s.Bends.Select(b => (JsonNode?)new JsonObject { ["along"] = R(b.Along, 1), ["turn"] = R(b.Turn, 1), ["length"] = R(b.Length, 1) }).ToArray()),
                ["junctions"] = new JsonArray(s.Junctions.Select(j => (JsonNode?)new JsonObject
                {
                    ["at"] = P(j.At), ["along"] = R(j.Along, 1), ["open"] = j.Open,
                    ["ways"] = new JsonArray(j.Ways.Select(w => (JsonNode?)new JsonObject
                    {
                        ["turn"] = R(w.Turn, 1), ["words"] = RoadModel.WayWord(w.Turn), ["width"] = R(w.Width, 1), ["length"] = R(w.Length, 1), ["dir"] = P(w.Dir),
                    }).ToArray()),
                }).ToArray()),
                ["known"] = R(s.Known, 1), ["ends"] = s.Ends, ["basis"] = s.Basis, ["ms"] = Math.Round(s.Ms, 1), ["triangles"] = s.Triangles,
            },
        };
    }
}
