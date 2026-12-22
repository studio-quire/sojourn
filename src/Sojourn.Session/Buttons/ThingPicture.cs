using LibreMetaverse;
using Sojourn.Core.Agents;
using Sojourn.Core.World;
using Sojourn.Render.Realtime;
using Sojourn.Render.World;
using Sojourn.Session.Offscreen;
using LVector3 = LibreMetaverse.Vector3;
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

namespace Sojourn.Session.Buttons;

/// <summary>
/// A picture of a thing in the world for reading its buttons, and its camera, for turning a place on the picture back into
/// a click there. Straight at the side with the writing: the way its textured surfaces mostly face, toward the person
/// where two sides are alike (they may be standing behind it without knowing). Framed on the parts that show, nothing
/// nearer than its front drawn (whatever stands before it), no avatars, and little of what's behind.
/// </summary>
public sealed record ThingPicture(int Number, UUID Thing, ulong Region, Vector3 Eye, Vector3 Forward, Vector3 Right, Vector3 Up,
    float TanUp, int Width, int Height, float Reach)
{
    float TanRight => TanUp * Width / Height;

    /// <summary>The way a click at this pixel goes.</summary>
    public Vector3 Ray(float x, float y) =>
        Vector3.Normalize(Forward + Right * ((2 * x / Width - 1) * TanRight) + Up * ((1 - 2 * y / Height) * TanUp));

    /// <summary>A point's pixel (outside the picture's edges too).</summary>
    public (float X, float Y) At(Vector3 p)
    {
        var d = p - Eye;
        float z = MathF.Max(0.01f, Vector3.Dot(d, Forward));
        return ((Vector3.Dot(d, Right) / z / TanRight + 1) / 2 * Width, (1 - Vector3.Dot(d, Up) / z / TanUp) / 2 * Height);
    }

    // the most a picture may be without the standard models' own shrinking of it, which would move every coordinate they
    // give: 1568 tiles of 28 pixels (platform.claude.com > Vision > Coordinates)
    const int Tiles = 1568, Tile = 28, LongSide = 1280;

    static (int W, int H) Size(float aspect)
    {
        for (int side = LongSide; ; side -= 8)
        {
            int w = Math.Max(64, (int)(aspect >= 1 ? side : side * aspect)), h = Math.Max(64, (int)(aspect >= 1 ? side / aspect : side));
            if (((w + Tile - 1) / Tile) * ((h + Tile - 1) / Tile) <= Tiles) return (w, h);
        }
    }

    /// <summary>The picture to take of a thing (its parts, root first), from the person's side unless its writing is on
    /// another. On the render thread.</summary>
    public static (ThingPicture Picture, ShotSpec Shot) Plan(FrameRenderer r, RegionWorld w, IReadOnlyList<Primitive> parts, Vector3 person, int number)
    {
        ulong region = w.Handle;
        var shown = parts.Where(p => Enumerable.Range(0, 8).Any(i => Weight(p, i) > 0)).ToList();
        if (shown.Count == 0) shown = parts.ToList();
        var corners = shown.SelectMany(p => Corners(w, p)).ToList();
        var middle = corners.Aggregate(Vector3.Zero, (a, b) => a + b) / corners.Count;

        var faces = shown.SelectMany(p => (r.FaceList(region, p.LocalID) ?? []).Where(f => f.Flat >= 0.6f && !f.Inner)
            .Select(f => (Part: p, Face: f, Weight: f.Area * Weight(p, f.Face)))).Where(f => f.Weight > 0).OrderByDescending(f => f.Weight).ToList();
        var toPerson = person - middle;
        toPerson = toPerson.LengthSquared() > 1e-4f ? Vector3.Normalize(toPerson) : Vector3.UnitX;
        var normal = toPerson;
        if (faces.Count > 0)
        {
            var ways = faces.Take(16).Select(f => f.Face.Mean).Select(n => (Way: n, Score: faces.Sum(f => f.Weight * MathF.Pow(MathF.Max(0, Vector3.Dot(n, f.Face.Mean)), 3)))).ToList();
            float best = ways.Max(x => x.Score);
            normal = ways.Where(x => x.Score >= 0.8f * best).MaxBy(x => Vector3.Dot(x.Way, toPerson)).Way;
        }

        // upright, or on something lying flat the way its writing runs, else as the person sees it from where they are
        var up = Vector3.UnitZ;
        if (MathF.Abs(normal.Z) > 0.9f)
        {
            up = new Vector3(-toPerson.X, -toPerson.Y, 0);
            var top = faces.FirstOrDefault(f => Vector3.Dot(f.Face.Mean, normal) > 0.9f);
            if (top.Part != null && r.PickPrims(region, top.Face.Point + normal * 0.05f, -normal, 0.1f, p => p.ID == top.Part.ID) is { Surface: { } s }) up = s.Binormal;
            if (up.LengthSquared() < 1e-4f) up = Vector3.UnitY;
        }
        var forward = -normal;
        var right = Vector3.Normalize(Vector3.Cross(forward, up));
        up = Vector3.Cross(right, forward);

        // its box as the camera sees it: across, up, and toward it
        var seen = corners.Select(c => c - middle).Select(c => (X: Vector3.Dot(c, right), Y: Vector3.Dot(c, up), Z: Vector3.Dot(c, normal))).ToList();
        var (x0, x1, y0, y1) = (seen.Min(c => c.X), seen.Max(c => c.X), seen.Min(c => c.Y), seen.Max(c => c.Y));
        float front = seen.Max(c => c.Z), depth = front - seen.Min(c => c.Z);
        const float margin = 1.05f;
        float halfX = MathF.Max(0.01f, (x1 - x0) / 2 * margin), halfY = MathF.Max(0.01f, (y1 - y0) / 2 * margin);
        float aspect = Math.Clamp(halfX / halfY, 0.35f, 3f);
        (halfX, halfY) = halfX / halfY > aspect ? (halfX, halfX / aspect) : (halfY * aspect, halfY);
        var (pw, ph) = Size(aspect);
        // a long lens (about 33 degrees across its long side), so parts at different depths stay where they are face-on
        float away = MathF.Max(0.3f, MathF.Max(halfX, halfY) / 0.3f);
        float tanUp = halfY / away;
        var centre = middle + right * ((x0 + x1) / 2) + up * ((y0 + y1) / 2) + normal * front;
        var eye = centre + normal * away;
        float near = MathF.Max(0.02f, away - MathF.Max(0.02f, 0.01f * away));
        var picture = new ThingPicture(number, parts[0].ID, region, eye, forward, right, up, tanUp, pw, ph, away + depth + 1);
        return (picture, new ShotSpec("its buttons", eye, forward, 2 * MathF.Atan(tanUp), pw, ph)
        {
            Up = up, Subject = parts[0].ID, Target = middle, Daylight = true, Near = near, Reach = away + depth + 8,
            Hide = w.Avatars.Values.Select(a => a.ID).ToHashSet(),
        });
    }

    static readonly UUID Clear = new("8dcd4a48-2d37-4909-9f78-f7a9eb4ef903"), Blank = new("5748decc-f629-461c-9a36-a35a221fe21f"),
        Plywood = new("89556747-24cb-43ed-920b-47caed15465f");

    /// <summary>How likely a surface is to be what a picture is wanted of: none for a clear one, little for a plain one.</summary>
    static float Weight(Primitive p, int face)
    {
        if (p.Textures?.GetFace((uint)face) is not { } f) return 0.05f;
        if (f.TextureID == Clear || f.RGBA.A < 0.05f) return 0;
        return f.TextureID == Blank || f.TextureID == Plywood || f.TextureID == UUID.Zero ? 0.05f : 1;
    }

    /// <summary>Nothing of a part shows (an unseen part laid over a picture, to take the touch).</summary>
    public static bool Unseen(Primitive p) => Enumerable.Range(0, 8).All(i => Weight(p, i) == 0);

    static IEnumerable<Vector3> Corners(RegionWorld w, Primitive p)
    {
        var q = w.RegionRotation(p);
        var rot = new Quaternion(q.X, q.Y, q.Z, q.W);
        var at = V(w.RegionPosition(p));
        for (int k = 0; k < 8; k++)
            yield return at + Vector3.Transform(new Vector3((k & 1) == 0 ? -0.5f : 0.5f, (k & 2) == 0 ? -0.5f : 0.5f, (k & 4) == 0 ? -0.5f : 0.5f) * V(p.Scale), rot);
    }

    static Vector3 V(LVector3 v) => new(v.X, v.Y, v.Z);

    /// <summary>A part's box on the picture (left, top, width, height), or null when it's off it.</summary>
    public (int X, int Y, int W, int H)? Rect(RegionWorld w, Primitive p)
    {
        var at = Corners(w, p).Select(At).ToList();
        float x0 = Math.Clamp(at.Min(c => c.X), 0, Width), x1 = Math.Clamp(at.Max(c => c.X), 0, Width);
        float y0 = Math.Clamp(at.Min(c => c.Y), 0, Height), y1 = Math.Clamp(at.Max(c => c.Y), 0, Height);
        return x1 - x0 < 1 || y1 - y0 < 1 ? null : ((int)x0, (int)y0, (int)MathF.Ceiling(x1 - x0), (int)MathF.Ceiling(y1 - y0));
    }

    /// <summary>What a click at a pixel lands on among these prims, whatever stands before them: the first met, but one that
    /// neither shows nor takes touches is passed through, as the viewer's click passes it. Render thread.</summary>
    public PickHit? Click(FrameRenderer r, IReadOnlyDictionary<UUID, Primitive> parts, Func<Primitive, bool> touchable, float x, float y)
    {
        var through = new HashSet<UUID>();
        while (r.PickPrims(Region, Eye, Ray(x, y), Reach + 4, p => parts.ContainsKey(p.ID) && !through.Contains(p.ID)) is { } hit)
        {
            if (touchable(parts[hit.Id]) || !Unseen(parts[hit.Id])) return hit;
            through.Add(hit.Id);
        }
        return null;
    }
}
