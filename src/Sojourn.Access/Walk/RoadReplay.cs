using System.Text.Json;
using System.Text.Json.Nodes;
using LibreMetaverse;
using Sojourn.Render.Collision;
using Sojourn.Render.Geometry;
using Sojourn.Render.World;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;
using Quaternion = System.Numerics.Quaternion;

namespace Sojourn.Access.Walk;

/// <summary>
/// The road model run again offline over a drive's scene as her log saw it (`SojournAccess --road-replay SCENE OUT`, made
/// and read by tools/roadreplay.py): the parts the road log wrote (a prim whose shape the log gave, its volume, built as
/// the collision model builds it, its hull where its physics is one; else boxes, cylinders as prisms, the rest as their
/// boxes; phantom ones and those without physics left out), the parcels with their cells, the ground from what the log's
/// rays met, and a build at each place a `road: model` line had her. The same build as in the session (RoadModel.Build),
/// so a change to the model can be judged against her real roads before it reaches her. The log's cross-sections are cast
/// again in the scene too, so what it gets right near her way can be told from what it can't. What it can't know: parts
/// the log didn't write (smaller than 2 m, away from the road's level, beyond 25 m of where she went), the shapes of prims
/// logged before their volumes were and of meshes, and which names hadn't come at the time (all are in).
/// Claude Opus 5.5; built shapes and the cross-sections cast again.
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
            // (the seat's height from the nearest `at` line, a second or so off: her floor here is the surface nearest that
            // line's floor, the part it had under her first, and the seat as far over it as there; on a ramp under a
            // tunnel's roof the line's own height put the seat over the roof)
            if (pose["below"] is { } bl && world.FloorNear(new Vector2(x, y), z - F(bl), pose["under"]?.GetValue<uint>()) is { } fz) z = fz + F(bl);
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
                // (the middle traced, every point: x, y, the way it runs there, the width; the line has every other one)
                o["middle"] = new JsonArray(snap.Line.Select(p => (JsonNode?)new JsonArray(p.At.X, p.At.Y, p.Dir.X, p.Dir.Y, p.Left + p.Right)).ToArray());
                o["surfaces"] = new JsonArray(model.Surfaces().Select(s => (JsonNode?)new JsonObject
                {
                    ["region"] = world.Name(s.Region), ["id"] = s.Local, ["cells"] = s.Cells, ["land"] = s.LandCells,
                    ["says"] = s.Says, ["road"] = s.Road, ["basis"] = s.Basis,
                }).ToArray());
            }
            output.WriteLine(o.ToJsonString());
        }
        // the log's cross-sections cast again: 25 rays down, 1 m apart left to right across the heading, from 2 m over the
        // floor to 3 m under it, each the first part met from above (local id and decimetres over the floor) or none
        foreach (var ac in scene["acrosses"]?.AsArray() ?? [])
        {
            string region = ac!["region"]!.GetValue<string>();
            world.Her = world.Handle(region);
            float x = F(ac["x"]), y = F(ac["y"]), floor = F(ac["floor"]);
            float h = F(ac["heading"]) * MathF.PI / 180;
            var left = new Vector2(-MathF.Cos(h), MathF.Sin(h));
            var rays = new JsonArray();
            for (int i = 0; i < 25; i++)
            {
                var at = new Vector2(x, y) + left * (12 - i);
                var hit = world.First(world.Her, new Vector3(at, floor + 2), 5f);
                rays.Add(hit is { } got ? (JsonNode)$"{got.Local}:{MathF.Round((2 - got.Down) * 10):0}" : "-");
            }
            output.WriteLine(new JsonObject { ["across"] = ac["t"]!.GetValue<string>(), ["x"] = x, ["y"] = y, ["rays"] = rays }.ToJsonString());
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
        public Vector3 At;       // where it is, and how far round that its shape can reach, as the collision model
        public float Radius;     // picks the prims a box asks for (CollisionWorld: the sphere round its scaled box)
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
                part.At = at;
                part.Radius = 0.5f * s.Length() * 1.05f + 0.02f;
                // (the root's middle as logged; a root the log didn't write is taken as where the part is)
                part.RootMiddle = p["rootpos"] is { } rp ? new Vector2(F(rp[0]), F(rp[1])) : part.Middle;
                var q = p["rot"]!.AsArray();
                var rot = new Quaternion(F(q[0]), F(q[1]), F(q[2]), F(q[3]));
                var volume = p["volume"] is JsonArray va && va.Count == 18 ? va.Select(v => v!.GetValue<int>()).ToArray() : null;
                part.Tris = volume != null ? Built(volume, p["hull"]?.GetValue<bool>() == true, s, at, rot) : Shape(p["shape"]!.GetValue<string>(), s, at, rot);
                part.Lo = new Vector3(float.MaxValue);
                part.Hi = new Vector3(float.MinValue);
                foreach (var v in part.Tris) { part.Lo = Vector3.Min(part.Lo, v); part.Hi = Vector3.Max(part.Hi, v); }
                _parts[(part.Region, part.Local)] = part;
            }
        }

        static Vector3 V(JsonNode n) { var a = n.AsArray(); return new Vector3(F(a[0]), F(a[1]), F(a[2])); }

        /// <summary>A prim's triangles from its volume as the region sends it (RoadLog.Volume), built as the collision model
        /// builds them (CollisionShapes: the viewer's volume code at LOD 2; the hull of that where its physics is a convex
        /// hull), in its region's frame.</summary>
        static Vector3[] Built(int[] v, bool hull, Vector3 s, Vector3 at, Quaternion rot)
        {
            var vp = VolumeParams.FromWire((byte)v[0], (ushort)v[1], (ushort)v[2], (byte)v[3], (byte)v[4], (sbyte)v[5], (sbyte)v[6], (sbyte)v[7],
                (sbyte)v[8], (sbyte)v[9], (sbyte)v[10], (sbyte)v[11], (byte)v[12], (sbyte)v[13], (byte)v[14], (ushort)v[15], (ushort)v[16], (ushort)v[17]);
            var unit = DrawnTriangles.Of(VolumeBuilder.BuildPrim(vp, VolumeBuilder.DetailForLod(2)))?.Flat() ?? [];
            if (hull && unit.Length > 0) unit = ConvexHull.Triangles(unit);
            var tris = new Vector3[unit.Length];
            for (int i = 0; i < unit.Length; i++) tris[i] = at + Vector3.Transform(unit[i] * s, rot);
            return tris;
        }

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

        public float? Down(ulong region, Vector3 from, float max, IReadOnlySet<uint>? car) => First(region, from, max)?.Down;

        /// <summary>The height of a surface facing up over a point of her region's frame nearest a height, one of a given
        /// part's when it has one there; null when none is within 6 m of it.</summary>
        public float? FloorNear(Vector2 at, float near, uint? part)
        {
            float? best = null, bestOwn = null;
            foreach (var p in _parts.Values)
            {
                if (!p.Solid) continue;
                var f = new Vector3(at - Off(p.Region), near + 6);
                if (f.X < p.Lo.X || f.X > p.Hi.X || f.Y < p.Lo.Y || f.Y > p.Hi.Y) continue;
                for (int t = 0; t + 2 < p.Tris.Length; t += 3)
                {
                    if (DownHit(f, p.Tris[t], p.Tris[t + 1], p.Tris[t + 2]) is not { } d || d > 12) continue;
                    float z = f.Z - d;
                    if (best is not { } b || MathF.Abs(z - near) < MathF.Abs(b - near)) best = z;
                    if (p.Local == part && (bestOwn is not { } o || MathF.Abs(z - near) < MathF.Abs(o - near))) bestOwn = z;
                }
            }
            return bestOwn ?? best;
        }

        /// <summary>The first part a ray straight down from a point (the frame of the region she's in) meets from above,
        /// within max: its local id and how far down. As the session's rays, a face is met only from outside (a ray from
        /// inside a solid wall goes on through it).</summary>
        public (uint Local, float Down)? First(ulong region, Vector3 from, float max)
        {
            (uint, float)? best = null;
            foreach (var p in _parts.Values)
            {
                if (!p.Solid) continue;
                var o = Off(p.Region);
                var f = from - new Vector3(o, 0);
                if (f.X < p.Lo.X || f.X > p.Hi.X || f.Y < p.Lo.Y || f.Y > p.Hi.Y || p.Lo.Z > f.Z) continue;
                for (int t = 0; t + 2 < p.Tris.Length; t += 3)
                    if (DownHit(f, p.Tris[t], p.Tris[t + 1], p.Tris[t + 2]) is { } d && d <= max && (best is not { } b || d < b.Item2)) best = (p.Local, d);
            }
            return best;
        }

        /// <summary>How far straight down from a point its column meets a triangle facing up (wound counter-clockwise seen
        /// from above, as from outside), or null.</summary>
        static float? DownHit(Vector3 f, Vector3 a, Vector3 b, Vector3 c)
        {
            if ((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X) <= 0) return null;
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
                    // (whole prims whose sphere meets the box, as the session's: a hairpin's tube is taken whole from the foot of
                    // the straight climbing to it, though its floor is 11 m over the box's top)
                    var c = p.At + o;
                    float r = p.Radius;
                    if (c.X + r < lo.X || c.X - r > hi.X || c.Y + r < lo.Y || c.Y - r > hi.Y || c.Z + r < lo.Z || c.Z - r > hi.Z) continue;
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
