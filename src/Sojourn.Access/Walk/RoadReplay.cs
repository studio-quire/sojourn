using System.Text.Json;
using System.Text.Json.Nodes;
using LibreMetaverse;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;
using Quaternion = System.Numerics.Quaternion;

namespace Sojourn.Access.Walk;

/// <summary>
/// The road model run again offline over a drive's scene as her log saw it (`SojournAccess --road-replay SCENE OUT`, made
/// and read by tools/roadreplay.py): the parts the road log wrote (boxes, cylinders as prisms, the rest as their boxes;
/// phantom ones and those without physics left out), the parcels with their cells, the ground from what the log's rays
/// met, and a build at each place a `road: model` line had her. The same build as in the session (RoadModel.Build), so a
/// change to the model can be judged against her real roads before it reaches her. What it can't know: parts the log
/// didn't write (smaller than 2 m, away from the road's level, beyond 25 m of where she went), cut shapes, meshes' own
/// shapes, and which names hadn't come at the time (all are in). Claude Opus 5.5, 2026-12-14.
/// </summary>
internal static class RoadReplay
{
    public const string Arg = "--road-replay";

    public static int Run(string[] args)
    {
        if (args.Length < 3) { Console.Error.WriteLine("road replay: SojournAccess --road-replay SCENE.json OUT.jsonl"); return 2; }
        var scene = JsonNode.Parse(File.ReadAllText(args[1]))!.AsObject();
        var world = new ReplayWorld(scene);
        var model = new RoadModel(world);
        using var output = new StreamWriter(args[2]);
        long now = 0;
        foreach (var pose in scene["poses"]!.AsArray())
        {
            string region = pose!["region"]!.GetValue<string>();
            world.Her = world.Handle(region);
            float x = F(pose["x"]), y = F(pose["y"]), z = F(pose["z"]), speed = F(pose["speed"]);
            // (the compass heading: 0 north, clockwise; the model's yaw: 0 east, counter-clockwise)
            float yaw = (90 - F(pose["heading"])) * MathF.PI / 180;
            var vel = new Vector3(MathF.Cos(yaw), MathF.Sin(yaw), 0) * speed;
            var body = new WalkMode.Body(world.Her, region, new Vector3(x, y, z), z - 1, yaw, vel, false, true, null, null);
            now += 1000;
            var snap = model.Build(body, world.Her, now);
            var o = new JsonObject { ["t"] = pose["t"]!.GetValue<string>() };
            if (snap != null)
            {
                o["line"] = RoadModel.Line(snap, region);
                o["origin"] = new JsonArray(snap.Origin.X, snap.Origin.Y);
                o["labels"] = Convert.ToBase64String(snap.Labels);
                o["floor"] = snap.Floor;
                o["surfaces"] = new JsonArray(model.Surfaces().Select(s => (JsonNode?)new JsonObject
                {
                    ["region"] = world.Name(s.Region), ["id"] = s.Local, ["cells"] = s.Cells, ["land"] = s.LandCells,
                    ["says"] = s.Says, ["road"] = s.Road, ["basis"] = s.Basis,
                }).ToArray());
            }
            output.WriteLine(o.ToJsonString());
        }
        return 0;
    }

    static float F(JsonNode? n) => (float)n!.GetValue<double>();

    sealed class Part
    {
        public ulong Region;
        public uint Local;
        public string? Name, RootName, Texture;
        public bool IsRoot, Solid;
        public Vector2 Middle, RootMiddle;
        public Vector3[] Tris = [];
        public Vector3 Lo, Hi;
    }

    sealed class ReplayWorld : IRoadWorld
    {
        readonly Dictionary<string, (ulong Handle, float Water)> _regions = new();
        readonly Dictionary<ulong, float[]> _ground = new();
        readonly Dictionary<ulong, RoadLand> _land = new();
        readonly Dictionary<(ulong, int), RoadParcel> _parcels = new();
        readonly Dictionary<(ulong, uint), Part> _parts = new();
        public ulong Her;

        public ulong Handle(string region) => _regions[region].Handle;
        public string Name(ulong handle) => _regions.FirstOrDefault(r => r.Value.Handle == handle).Key ?? "";

        public ReplayWorld(JsonObject scene)
        {
            foreach (var r in scene["regions"]!.AsArray())
            {
                uint gx = (uint)r!["gx"]!.GetValue<int>(), gy = (uint)r["gy"]!.GetValue<int>();
                ulong h = Utils.UIntsToLong(gx * 256, gy * 256);
                _regions[r["name"]!.GetValue<string>()] = (h, r["water"] is { } w ? F(w) : 20f);
                if (r["ground"] is { } g)
                {
                    var bytes = Convert.FromBase64String(g.GetValue<string>());
                    var heights = new float[256 * 256];
                    Buffer.BlockCopy(bytes, 0, heights, 0, Math.Min(bytes.Length, heights.Length * 4));
                    _ground[h] = heights;
                }
            }
            foreach (var p in scene["parcels"]!.AsArray())
            {
                ulong h = Handle(p!["region"]!.GetValue<string>());
                if (!_land.TryGetValue(h, out var l)) _land[h] = l = new RoadLand(64, new int[64 * 64], 1, new HashSet<int>());
                int id = p["id"]!.GetValue<int>();
                foreach (var c in p["cells"]!.AsArray()) l.Cells[c!.GetValue<int>()] = id;
                if (p["shut"]?.GetValue<bool>() == true) ((HashSet<int>)l.Shut).Add(id);
                _parcels[(h, id)] = new RoadParcel(p["name"]!.GetValue<string>(), p["whose"]!.GetValue<string>(), (ParcelFlags)p["flags"]!.GetValue<uint>());
            }
            foreach (var n in scene["prims"]!.AsArray())
            {
                var p = n!.AsObject();
                var part = new Part
                {
                    Region = Handle(p["region"]!.GetValue<string>()), Local = p["id"]!.GetValue<uint>(),
                    Name = p["name"]?.GetValue<string>(), RootName = p["rootname"]?.GetValue<string>(), Texture = p["texture"]?.GetValue<string>(),
                    IsRoot = p["root"] == null, Solid = p["solid"]!.GetValue<bool>(),
                };
                var s = V(p["scale"]!); var at = V(p["pos"]!);
                part.Middle = new Vector2(at.X, at.Y);
                // (the root's middle as logged; a root the log didn't write is taken as where the part is)
                part.RootMiddle = p["rootpos"] is { } rp ? new Vector2(F(rp[0]), F(rp[1])) : part.Middle;
                var q = p["rot"]!.AsArray();
                var rot = new Quaternion(F(q[0]), F(q[1]), F(q[2]), F(q[3]));
                part.Tris = Shape(p["shape"]!.GetValue<string>(), s, at, rot);
                part.Lo = new Vector3(float.MaxValue);
                part.Hi = new Vector3(float.MinValue);
                foreach (var v in part.Tris) { part.Lo = Vector3.Min(part.Lo, v); part.Hi = Vector3.Max(part.Hi, v); }
                _parts[(part.Region, part.Local)] = part;
            }
        }

        static Vector3 V(JsonNode n) { var a = n.AsArray(); return new Vector3(F(a[0]), F(a[1]), F(a[2])); }

        /// <summary>A part's triangles in its region's frame: a box's twelve, a cylinder as a prism of 16 sides, anything else
        /// as its box.</summary>
        static Vector3[] Shape(string shape, Vector3 s, Vector3 at, Quaternion rot)
        {
            var h = s / 2;
            var tris = new List<Vector3>();
            Vector3 P(float x, float y, float z) => at + Vector3.Transform(new Vector3(x, y, z), rot);
            if (shape == "cylinder")
            {
                const int n = 16;
                var ring = new (float X, float Y)[n];
                for (int i = 0; i < n; i++) ring[i] = (h.X * MathF.Cos(i * MathF.Tau / n), h.Y * MathF.Sin(i * MathF.Tau / n));
                for (int i = 0; i < n; i++)
                {
                    var (ax, ay) = ring[i];
                    var (bx, by) = ring[(i + 1) % n];
                    tris.AddRange([P(ax, ay, -h.Z), P(bx, by, -h.Z), P(bx, by, h.Z), P(ax, ay, -h.Z), P(bx, by, h.Z), P(ax, ay, h.Z)]);
                    if (i > 0 && i < n - 1)
                    {
                        tris.AddRange([P(ring[0].X, ring[0].Y, h.Z), P(ax, ay, h.Z), P(bx, by, h.Z)]);
                        tris.AddRange([P(ring[0].X, ring[0].Y, -h.Z), P(bx, by, -h.Z), P(ax, ay, -h.Z)]);
                    }
                }
                return tris.ToArray();
            }
            // a box: each face two triangles wound outward
            var c = new Vector3[8];
            for (int i = 0; i < 8; i++) c[i] = P((i & 1) != 0 ? h.X : -h.X, (i & 2) != 0 ? h.Y : -h.Y, (i & 4) != 0 ? h.Z : -h.Z);
            int[] faces = [0, 2, 3, 1, 4, 5, 7, 6, 0, 1, 5, 4, 2, 6, 7, 3, 0, 4, 6, 2, 1, 3, 7, 5];
            for (int f = 0; f < 6; f++)
            {
                int a = faces[f * 4], b = faces[f * 4 + 1], d = faces[f * 4 + 2], e = faces[f * 4 + 3];
                tris.AddRange([c[a], c[b], c[d], c[a], c[d], c[e]]);
            }
            return tris.ToArray();
        }

        Vector2 Off(ulong region)
        {
            Utils.LongToUInts(region, out var rx, out var ry);
            Utils.LongToUInts(Her, out var mx, out var my);
            return new Vector2((float)((double)rx - mx), (float)((double)ry - my));
        }

        public float? Down(ulong region, Vector3 from, float max, IReadOnlySet<uint>? car)
        {
            float? best = null;
            foreach (var p in _parts.Values)
            {
                if (!p.Solid) continue;
                var o = Off(p.Region);
                var f = from - new Vector3(o, 0);
                if (f.X < p.Lo.X || f.X > p.Hi.X || f.Y < p.Lo.Y || f.Y > p.Hi.Y || p.Lo.Z > f.Z) continue;
                for (int t = 0; t + 2 < p.Tris.Length; t += 3)
                    if (DownHit(f, p.Tris[t], p.Tris[t + 1], p.Tris[t + 2]) is { } d && d <= max && (best is not { } b || d < b)) best = d;
            }
            return best;
        }

        /// <summary>How far straight down from a point its column meets a triangle, or null.</summary>
        static float? DownHit(Vector3 f, Vector3 a, Vector3 b, Vector3 c)
        {
            float den = (b.Y - c.Y) * (a.X - c.X) + (c.X - b.X) * (a.Y - c.Y);
            if (MathF.Abs(den) < 1e-9f) return null;
            float l1 = ((b.Y - c.Y) * (f.X - c.X) + (c.X - b.X) * (f.Y - c.Y)) / den;
            float l2 = ((c.Y - a.Y) * (f.X - c.X) + (a.X - c.X) * (f.Y - c.Y)) / den;
            float l3 = 1 - l1 - l2;
            if (l1 < 0 || l2 < 0 || l3 < 0) return null;
            float z = l1 * a.Z + l2 * b.Z + l3 * c.Z;
            return z <= f.Z ? f.Z - z : null;
        }

        public IEnumerable<RoadRegion> Regions()
        {
            foreach (var (_, (h, water)) in _regions.OrderBy(r => r.Value.Handle == Her ? 0 : 1))
            {
                var heights = _ground.GetValueOrDefault(h);
                yield return new RoadRegion(h, Off(h), new Vector2(256, 256), water, (x, y) =>
                {
                    if (heights == null) return null;
                    int ix = (int)Math.Clamp(x, 0, 255), iy = (int)Math.Clamp(y, 0, 255);
                    float g = heights[iy * 256 + ix];
                    return float.IsNaN(g) ? null : g;
                });
            }
        }

        public bool Solids(Vector3 lo, Vector3 hi, IReadOnlySet<uint>? car, List<Vector3> tris, List<uint> ids, List<(int From, ulong Region)> holders)
        {
            tris.Clear();
            ids.Clear();
            holders.Clear();
            foreach (var group in _parts.Values.Where(p => p.Solid).GroupBy(p => p.Region))
            {
                var o = new Vector3(Off(group.Key), 0);
                bool first = true;
                foreach (var p in group)
                {
                    if (p.Hi.X + o.X < lo.X || p.Lo.X + o.X > hi.X || p.Hi.Y + o.Y < lo.Y || p.Lo.Y + o.Y > hi.Y || p.Hi.Z < lo.Z || p.Lo.Z > hi.Z) continue;
                    if (first) { holders.Add((ids.Count, group.Key)); first = false; }
                    for (int t = 0; t + 2 < p.Tris.Length; t += 3)
                    {
                        tris.Add(p.Tris[t] + o); tris.Add(p.Tris[t + 1] + o); tris.Add(p.Tris[t + 2] + o);
                        ids.Add(p.Local);
                    }
                }
            }
            return true;
        }

        public RoadLand? Land(ulong region) => _land.GetValueOrDefault(region);
        public RoadParcel? Parcel(ulong region, int id) => _parcels.GetValueOrDefault((region, id));

        public RoadPart? Part(ulong region, uint local) =>
            _parts.TryGetValue((region, local), out var p)
                ? new RoadPart(p.Name, p.IsRoot ? p.Name : p.RootName, p.IsRoot, p.Texture, p.Middle, p.RootMiddle) : null;

        public bool AskLand(ulong region, Vector2 at, Vector2 ahead, float reach, ulong mine, long now) => false;
        public void AskNames(IEnumerable<(ulong Region, uint Local)> parts, long now) { }
    }
}
