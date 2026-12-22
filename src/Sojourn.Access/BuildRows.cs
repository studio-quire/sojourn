using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LibreMetaverse;
using Sojourn.Core.Agents;

namespace Sojourn.Access;

/// <summary>What the build editor knows of one prim when it's shown, read from the world model: the prim, its flags,
/// where it is in the region (a child's too), how many faces it has and what to call each, and how to name people and
/// textures. Where: where it is from the person and what it rests on and touches, worked out apart (MainForm.Build.cs).
/// Something worn has Pos and Rot from where it's worn instead (its attachment point's frame, as the official editor
/// shows an attachment; a part's through its root).</summary>
public sealed record PrimLook(Primitive P, PrimFlags Flags, bool IsRoot, int Number, int Count, string Name, string RootName,
    Vector3 Pos, Quaternion Rot, int Faces, Func<int, string> FaceName, Func<UUID, string> NameOf, Func<UUID, string> GroupOf,
    Func<UUID, string?> TextureName)
{
    public string? Where { get; init; }
    /// <summary>The attachment point it's worn on ("Left Shoulder", "HUD Center"); null when it's out in the world.</summary>
    public string? WornOn { get; init; }
    public bool Worn => WornOn != null;
    /// <summary>Worn on a HUD point: its frame is the screen's (x into it, y left, z up).</summary>
    public bool OnHud { get; init; }
    /// <summary>A whole linked object being edited (the official editor's Edit linked off): each part as read, root
    /// first; null when it's one prim.</summary>
    public IReadOnlyList<PrimLook>? Parts { get; init; }
    public bool Whole => Parts != null;
    /// <summary>All of a whole object's extent along the region's east, north and up, in metres.</summary>
    public System.Numerics.Vector3 Overall { get; init; }
    /// <summary>The prim its object's root is (what's locked goes by it).</summary>
    public Primitive? RootPrim { get; init; }
    /// <summary>The Locked box: the owner has taken their own move and modify rights off it (no modify rights alone
    /// isn't locked: something bought may come so). It's the object's: the root's, since a region may keep a part's own
    /// rights apart from the lock (the local grid's does).</summary>
    public bool Locked => (Flags & PrimFlags.ObjectYouOwner) != 0
        && ((RootPrim ?? P).Properties is { } pr ? (pr.Permissions.OwnerMask & PermissionMask.Move) == 0 : (Flags & PrimFlags.ObjectMove) == 0);
    public bool Projecting => P.LightMap is { LightTexture: var lt } && lt != UUID.Zero;
    public string Shape => ObjectViews.ShapeName(P);
    public bool Made => Shape is "mesh" or "sculpt";
    public bool Circular => ((byte)P.PrimData.PathCurve & 0xf0) is not (0x10 or 0x80);
    public bool Sphere => (P.PrimData.profileCurve & 0x0f) == 5 && Circular;
    /// <summary>A torus, tube or ring: the editor's rows for a circular path that isn't a sphere.</summary>
    public bool Ring => Circular && !Sphere;
    public bool Flexible => ((byte)P.PrimData.PathCurve & 0xf0) == 0x80;
    public bool LightOn => P.Light is { Intensity: > 0 };
    public Primitive.ObjectProperties? Props => P.Properties is { } pr && pr.ObjectID == P.ID ? pr : null;

    public Primitive.TextureEntryFace Face(int i) =>
        P.Textures is { } te ? te.GetFace((uint)i) : new Primitive.TextureEntry(Primitive.TextureEntry.WHITE_TEXTURE).DefaultTexture;
}

public enum RowKind { Info, Text, Number, Pair, Switch, Choice, Colour, Texture }

/// <summary>One row of the editor: its words as listed ("Hollow: 50 percent"), what kind of value it takes, the value as
/// it would be typed (Now, put in the box Enter opens), and for numbers and choices how a step moves it.</summary>
public sealed record BuildRow(string Key, string Words, RowKind Kind)
{
    public string Label { get; init; } = "";
    public string Now { get; init; } = "";
    public string Ask { get; init; } = "";
    public double Value { get; init; }
    public double Step { get; init; }
    public string[]? Choices { get; init; }
    public int First { get; init; }
    public int Chosen { get; init; } = -1;
    /// <summary>The person's confirmation in Notices first: "permissions" (who may do what, a sale), "delete" (temporary).</summary>
    public string? Gate { get; init; }
}

/// <summary>
/// The build editor's vocabulary (docs/access.md > M6; a 2009 design for a blind builder's editor):
/// the official editor's tabs (General, Object, Features, Texture, Content) and their settings under the editor's own
/// names, so blind and sighted builders speak the same language; metres and degrees, never quaternions; numbered
/// choices (shininess 0-3, bumpiness 0-17, as scripts number them); a value shared by every face said once, "all
/// sides". Each setting is a row to browse and the same words typed as a command ("hollow 50", "phantom on", "colour
/// red"). Pure words over a <see cref="PrimLook"/>; a change comes back as TesselBuild modify's keys.
/// </summary>
public static class BuildRows
{
    public static readonly string[] Tabs = { "General", "Object", "Features", "Texture", "Content" };

    sealed record Def(string Key, string Tab, string Label, RowKind Kind, string[] Aliases, Func<PrimLook, bool> Shows);

    static bool All(PrimLook _) => true;
    static bool Never(PrimLook _) => false;

    public static readonly string[] ClickWords = { "touch", "sit", "buy", "pay", "open", "play media", "open media", "zoom", "nothing" };
    static readonly string[] ClickOps = { "touch", "sit", "buy", "pay", "open", "play", "open_media", "zoom", "disabled" };
    public static readonly string[] Materials = { "stone", "metal", "glass", "wood", "flesh", "plastic", "rubber" };
    public static readonly string[] Types = { "box", "cylinder", "prism", "sphere", "torus", "tube", "ring" };
    public static readonly string[] Shininess = { "none", "low", "medium", "high" };
    public static readonly string[] Bumps =
    {
        "none", "brightness", "darkness", "woodgrain", "bark", "bricks", "checker", "concrete", "crusty tile", "cut stone",
        "discs", "gravel", "petri dish", "siding", "stone tile", "stucco", "suction", "weave",
    };
    static readonly string[] Mappings = { "default", "planar" };
    static readonly string[] PhysicsShapes = { "prim", "none", "convex hull" };

    static readonly Def[] Defs =
    {
        // General
        new("name", "General", "Name", RowKind.Text, new[] { "name" }, All),
        new("desc", "General", "Description", RowKind.Text, new[] { "description", "desc" }, All),
        new("creator", "General", "Creator", RowKind.Info, new[] { "creator" }, All),
        new("owner", "General", "Owner", RowKind.Info, new[] { "owner" }, All),
        new("group", "General", "Group", RowKind.Info, new[] { "group" }, All),
        new("share", "General", "Share with group", RowKind.Switch, new[] { "share with group", "share" }, All),
        new("anyone_move", "General", "Anyone can move", RowKind.Switch, new[] { "anyone can move" }, All),
        new("anyone_copy", "General", "Anyone can copy", RowKind.Switch, new[] { "anyone can copy" }, All),
        new("sale", "General", "For sale", RowKind.Text, new[] { "not for sale", "for sale", "sale" }, All),
        new("next_modify", "General", "Next owner can modify", RowKind.Switch, new[] { "next owner can modify", "next owner modify", "next modify" }, All),
        new("next_copy", "General", "Next owner can copy", RowKind.Switch, new[] { "next owner can copy", "next owner copy", "next copy" }, All),
        new("next_transfer", "General", "Next owner can transfer", RowKind.Switch, new[] { "next owner can transfer", "next owner transfer", "next transfer" }, All),
        new("click", "General", "When left-clicked", RowKind.Choice, new[] { "when left-clicked", "when left clicked", "when clicked", "click action", "click" }, All),
        // Object
        new("edit_linked", "Object", "Edit linked", RowKind.Switch, Array.Empty<string>(), l => l.Count > 1),
        new("where", "Object", "Where", RowKind.Info, new[] { "where" }, All),
        new("overall", "Object", "Overall size", RowKind.Text, new[] { "overall size", "overall" }, l => l.Whole),
        new("locked", "Object", "Locked", RowKind.Switch, new[] { "locked", "lock" }, All),
        // (the official editor greys these for something worn)
        new("physical", "Object", "Physical", RowKind.Switch, new[] { "physical" }, l => !l.Worn),
        new("temp", "Object", "Temporary", RowKind.Switch, new[] { "temporary on rez", "temporary", "temp" }, l => !l.Worn),
        new("phantom", "Object", "Phantom", RowKind.Switch, new[] { "phantom" }, l => !l.Worn),
        new("pos.x", "Object", "Position X, east", RowKind.Number, new[] { "position x", "x position", "pos x" }, All),
        new("pos.y", "Object", "Position Y, north", RowKind.Number, new[] { "position y", "y position", "pos y" }, All),
        new("pos.z", "Object", "Position Z, height", RowKind.Number, new[] { "position z", "z position", "pos z", "height above sea" }, All),
        new("size.x", "Object", "Size X", RowKind.Number, new[] { "size x", "x size" }, All),
        new("size.y", "Object", "Size Y", RowKind.Number, new[] { "size y", "y size" }, All),
        new("size.z", "Object", "Size Z", RowKind.Number, new[] { "size z", "z size" }, All),
        new("rot.x", "Object", "Rotation X", RowKind.Number, new[] { "rotation x", "x rotation" }, All),
        new("rot.y", "Object", "Rotation Y", RowKind.Number, new[] { "rotation y", "y rotation" }, All),
        new("rot.z", "Object", "Rotation Z", RowKind.Number, new[] { "rotation z", "z rotation" }, All),
        new("material", "Object", "Material", RowKind.Choice, new[] { "material" }, All),
        new("type", "Object", "Building block type", RowKind.Choice, new[] { "building block type", "block type", "type", "shape" }, l => !l.Made),
        new("made", "Object", "Building block type", RowKind.Info, Array.Empty<string>(), l => l.Made),
        // the editor's cut rows: on a straight path its Path cut is the profile's, and Slice the path's
        new("cut", "Object", "Path cut, begin and end", RowKind.Pair, new[] { "path cut", "cut" }, l => !l.Made),
        new("hollow", "Object", "Hollow", RowKind.Number, new[] { "hollow" }, l => !l.Made),
        new("twist", "Object", "Twist, begin and end", RowKind.Pair, new[] { "twist" }, l => !l.Made),
        new("taper", "Object", "Taper, X and Y", RowKind.Pair, new[] { "taper" }, l => !l.Made && !l.Sphere),
        new("top_shear", "Object", "Top shear, X and Y", RowKind.Pair, new[] { "top shear", "shear" }, l => !l.Made && !l.Sphere),
        new("slice", "Object", "Slice, begin and end", RowKind.Pair, new[] { "slice" }, l => !l.Made && !l.Circular),
        new("dimple", "Object", "Dimple, begin and end", RowKind.Pair, new[] { "dimple" }, l => !l.Made && l.Sphere),
        new("hole_size", "Object", "Hole size, X and Y", RowKind.Pair, new[] { "hole size" }, l => !l.Made && l.Ring),
        new("profile_cut", "Object", "Profile cut, begin and end", RowKind.Pair, new[] { "profile cut" }, l => !l.Made && l.Ring),
        new("radius", "Object", "Radius", RowKind.Number, new[] { "radius" }, l => !l.Made && l.Ring),
        new("revolutions", "Object", "Revolutions", RowKind.Number, new[] { "revolutions" }, l => !l.Made && l.Ring),
        new("skew", "Object", "Skew", RowKind.Number, new[] { "skew" }, l => !l.Made && l.Ring),
        // Features
        new("parts_own", "Features", "All parts", RowKind.Info, Array.Empty<string>(), l => l.Whole),
        new("flexible", "Features", "Flexible path", RowKind.Switch, new[] { "flexible path", "flexible", "flexi" }, l => !l.Made && !l.Circular),
        new("softness", "Features", "Softness", RowKind.Number, new[] { "softness" }, l => l.Flexible),
        new("gravity", "Features", "Gravity", RowKind.Number, new[] { "gravity" }, l => l.Flexible),
        new("drag", "Features", "Drag", RowKind.Number, new[] { "drag" }, l => l.Flexible),
        new("wind", "Features", "Wind", RowKind.Number, new[] { "wind" }, l => l.Flexible),
        new("tension", "Features", "Tension", RowKind.Number, new[] { "tension" }, l => l.Flexible),
        new("force", "Features", "Force, X, Y and Z", RowKind.Text, new[] { "force" }, l => l.Flexible),
        new("light", "Features", "Light", RowKind.Switch, new[] { "light" }, All),
        new("light_colour", "Features", "Light colour", RowKind.Colour, new[] { "light colour", "light color" }, l => l.LightOn),
        new("intensity", "Features", "Light intensity", RowKind.Number, new[] { "light intensity", "intensity" }, l => l.LightOn),
        new("light_radius", "Features", "Light radius", RowKind.Number, new[] { "light radius" }, l => l.LightOn),
        new("falloff", "Features", "Light falloff", RowKind.Number, new[] { "light falloff", "falloff" }, l => l.LightOn),
        new("projector", "Features", "Projector", RowKind.Texture, new[] { "projector" }, l => l.LightOn),
        new("projector_fov", "Features", "Field of view", RowKind.Number, new[] { "field of view", "fov" }, l => l.LightOn && l.Projecting),
        new("focus", "Features", "Focus", RowKind.Number, new[] { "focus" }, l => l.LightOn && l.Projecting),
        new("ambiance", "Features", "Ambiance", RowKind.Number, new[] { "ambiance" }, l => l.LightOn && l.Projecting),
        new("physics_shape", "Features", "Physics shape type", RowKind.Choice, new[] { "physics shape type", "physics shape" }, All),
        // Texture: of the face chosen, or all sides
        new("face", "Texture", "Face", RowKind.Info, Array.Empty<string>(), All),
        new("texture", "Texture", "Texture", RowKind.Texture, new[] { "texture" }, All),
        new("colour", "Texture", "Colour", RowKind.Colour, new[] { "colour", "color" }, All),
        new("transparency", "Texture", "Transparency", RowKind.Number, new[] { "transparency", "transparent" }, All),
        new("glow", "Texture", "Glow", RowKind.Number, new[] { "glow" }, All),
        new("fullbright", "Texture", "Full bright", RowKind.Switch, new[] { "full bright", "fullbright" }, All),
        new("shiny", "Texture", "Shininess", RowKind.Choice, new[] { "shininess", "shiny" }, All),
        new("bump", "Texture", "Bumpiness", RowKind.Choice, new[] { "bumpiness", "bump" }, All),
        new("mapping", "Texture", "Mapping", RowKind.Choice, new[] { "mapping", "texgen" }, All),
        new("repeats.u", "Texture", "Repeats, horizontal", RowKind.Number, new[] { "horizontal repeats", "repeats horizontal" }, All),
        new("repeats.v", "Texture", "Repeats, vertical", RowKind.Number, new[] { "vertical repeats", "repeats vertical" }, All),
        new("repeats", "Texture", "Repeats, horizontal and vertical", RowKind.Pair, new[] { "repeats" }, Never),
        new("repeats_m", "Texture", "Repeats per metre", RowKind.Number, new[] { "repeats per metre", "repeats per meter", "per metre", "per meter" }, All),
        new("flip.u", "Texture", "Flip, horizontal", RowKind.Switch, new[] { "flip horizontal", "horizontal flip" }, All),
        new("flip.v", "Texture", "Flip, vertical", RowKind.Switch, new[] { "flip vertical", "vertical flip" }, All),
        new("tex_rotation", "Texture", "Texture rotation", RowKind.Number, new[] { "texture rotation" }, All),
        new("offset.u", "Texture", "Offset, horizontal", RowKind.Number, new[] { "horizontal offset", "offset horizontal" }, All),
        new("offset.v", "Texture", "Offset, vertical", RowKind.Number, new[] { "vertical offset", "offset vertical" }, All),
        new("offset", "Texture", "Offset, horizontal and vertical", RowKind.Pair, new[] { "offset" }, Never),
    };

    static readonly (string Alias, Def Def)[] ByAlias = Defs.SelectMany(d => d.Aliases.Select(a => (a, d)))
        .OrderByDescending(x => x.a.Length).ToArray();

    /// <summary>The words that name a setting, by its key (its first alias).</summary>
    public static string? WordsFor(string key) => Defs.FirstOrDefault(d => d.Key == key)?.Aliases.FirstOrDefault();

    /// <summary>The tab a setting is on, by its key.</summary>
    public static string TabOf(string key) => Defs.FirstOrDefault(d => d.Key == key)?.Tab ?? "Object";

    static readonly HashSet<string> ShapeRows = new()
    {
        "type", "made", "cut", "hollow", "twist", "taper", "top_shear", "slice", "dimple", "hole_size", "profile_cut", "radius", "revolutions", "skew",
    };

    /// <summary>A setting only one part at a time can have, as the official editor greys these out with a whole linked
    /// object chosen: its size, its shape, its Features.</summary>
    public static bool OnesOwn(string key) => key.StartsWith("size.") || ShapeRows.Contains(key) || TabOf(key) == "Features" && key != "parts_own";

    /// <summary>What's said for one of those on a whole linked object.</summary>
    public static string OwnWords(PrimLook l, string key) =>
        $"{Defs.FirstOrDefault(d => d.Key == key)?.Label ?? key} is each part's own: part 2, next or root picks one. You're editing all {l.Count} parts.";

    /// <summary>On a whole linked object, a setting that goes to every part (read together, a value they share said once,
    /// as "all sides"). The rest are the object's: its name, sale, place and turn are its root's, the region keeps
    /// physical, temporary and phantom for a linked object as one, and locked is sent to every part but goes by the root.</summary>
    static bool EveryPart(Def d) => d.Tab == "Texture" && d.Key != "face"
        || d.Key is "share" or "anyone_move" or "anyone_copy" or "next_modify" or "next_copy" or "next_transfer" or "click" or "material";

    /// <summary>A typed command's setting and the value after its name ("hollow 50": hollow and "50"); null when it names
    /// none. The value keeps its case (a name or description as typed).</summary>
    /// <summary>Every word a setting goes by, for a mistyped one.</summary>
    public static IEnumerable<string> Words => ByAlias.Select(a => a.Alias);

    public static (string Key, string Value)? Match(string command)
    {
        var t = command.Trim();
        var lower = t.ToLowerInvariant();
        foreach (var (alias, def) in ByAlias)
        {
            if (!lower.StartsWith(alias, StringComparison.Ordinal)) continue;
            if (lower.Length > alias.Length && !char.IsWhiteSpace(lower[alias.Length]) && lower[alias.Length] != ':') continue;
            var value = t[alias.Length..].TrimStart(':', ' ', '\t');
            if (alias == "not for sale") value = "no";
            if (value.StartsWith("to ", StringComparison.OrdinalIgnoreCase) && def.Kind != RowKind.Text) value = value[3..];
            return (def.Key, value);
        }
        return null;
    }

    /// <summary>The rows a tab shows for this prim (Texture's for one face, or all sides when face is null).</summary>
    public static List<BuildRow> For(PrimLook l, string tab, int? face) =>
        Defs.Where(d => d.Tab.Equals(tab, StringComparison.OrdinalIgnoreCase) && d.Shows(l) && !(l.Whole && OnesOwn(d.Key))).Select(d => Row(l, d, face)).ToList();

    /// <summary>One setting's row, shown or not (a command can read any).</summary>
    public static BuildRow? Row(PrimLook l, string key, int? face) => Defs.FirstOrDefault(d => d.Key == key) is { } d ? Row(l, d, face) : null;

    /// <summary>How far something worn may sit from where it's worn (the viewer's MAX_ATTACHMENT_DIST).</summary>
    public const double MaxWornOffset = 3.5;

    /// <summary>Why a setting doesn't apply to something worn (the official editor greys these), or null.</summary>
    public static string? NotWorn(PrimLook l, string key) => l.Worn && key is "physical" or "temp" or "phantom"
        ? "Physical, temporary and phantom don't apply to something worn: they're for things out in the world." : null;

    /// <summary>A setting's name as listed: something worn has its position and rotation from where it's worn, as the
    /// official editor shows an attachment's ("Position Z, up, from HUD Center"; a HUD's axes are the screen's).</summary>
    static string LabelOf(PrimLook l, Def d)
    {
        if (l.WornOn is not { } at || !(d.Key.StartsWith("pos.") || d.Key.StartsWith("rot."))) return d.Label;
        char axis = char.ToUpperInvariant(d.Key[^1]);
        var way = d.Key[0] == 'p' && l.OnHud ? axis switch { 'X' => ", into the screen", 'Y' => ", to the left", _ => ", up" } : "";
        return $"{(d.Key[0] == 'p' ? "Position" : "Rotation")} {axis}{way}, from {at}";
    }

    static BuildRow Row(PrimLook l, Def d, int? face)
    {
        if (l.Parts is { } all && EveryPart(d)) return EveryPartRow(all, d);
        var p = l.P;
        var props = l.Props;
        var pd = p.PrimData;
        var label = LabelOf(l, d);
        BuildRow R(string value, string now = "", string ask = "") =>
            new(d.Key, $"{label}: {value}", d.Kind) { Label = label, Now = now.Length > 0 ? now : value, Ask = ask.Length > 0 ? ask : label };
        BuildRow Sw(bool on, string? gate = null) => R(on ? "on" : "off") with { Value = on ? 1 : 0, Gate = gate };
        BuildRow Num(double v, string unit, double step, int dp = 3, string ask = "") =>
            R(N(v, dp) + One(N(v, dp), unit), N(v, dp), ask) with { Value = v, Step = step };
        BuildRow Pair(double a, double b, string unit, int dp = 3) =>
            R(a == b ? $"{N(a, dp)}{unit} both" : $"{N(a, dp)}{unit} and {N(b, dp)}{unit}", $"{N(a, dp)} {N(b, dp)}", $"{d.Label} (two numbers)");
        BuildRow Pick(string[] names, int chosen, int first = 0, string? gate = null) =>
            R(chosen >= 0 && chosen < names.Length ? $"{chosen + first} {names[chosen]}" : "not known yet",
                chosen >= 0 && chosen < names.Length ? names[chosen] : "", $"{d.Label} ({first} to {names.Length - 1 + first}, or a name)")
            with { Choices = names, First = first, Chosen = chosen, Gate = gate };
        var perms = props?.Permissions;
        var twistScale = l.Circular ? 360 : 180;
        switch (d.Key)
        {
            case "name": return R(props?.Name is { Length: > 0 } n ? n : "not known yet", props?.Name ?? "");
            case "desc": return R(props?.Description is { Length: > 0 } ds && ds != "(No Description)" ? ds : "none", props?.Description ?? "");
            case "creator": return R(props == null ? "not known yet" : l.NameOf(props.CreatorID));
            case "owner": return R(props == null ? "not known yet" : (l.Flags & PrimFlags.ObjectYouOwner) != 0 ? "you" : l.NameOf(props.OwnerID));
            case "group": return R(props == null ? "not known yet" : props.GroupID == UUID.Zero ? "none" : l.GroupOf(props.GroupID));
            case "share": return Sw(perms is { } g && (g.GroupMask & PermissionMask.Modify) != 0, "permissions");
            case "anyone_move": return Sw(perms is { } m && (m.EveryoneMask & PermissionMask.Move) != 0, "permissions");
            case "anyone_copy": return Sw(perms is { } c && (c.EveryoneMask & PermissionMask.Copy) != 0, "permissions");
            case "next_modify": return Sw(perms is { } nm && (nm.NextOwnerMask & PermissionMask.Modify) != 0, "permissions");
            case "next_copy": return Sw(perms is { } nc && (nc.NextOwnerMask & PermissionMask.Copy) != 0, "permissions");
            case "next_transfer": return Sw(perms is { } nt && (nt.NextOwnerMask & PermissionMask.Transfer) != 0, "permissions");
            case "sale":
            {
                var row = props == null ? R("not known yet", "no") : props.SaleType == SaleType.Not ? R("no", "no")
                    : R($"L${props.SalePrice}, {SaleWords(props.SaleType)}", $"{props.SalePrice} {SaleWords(props.SaleType)}");
                return row with { Gate = "permissions", Ask = "For sale (a price, and original, copy or contents; or no)" };
            }
            case "click": return Pick(ClickWords, Math.Clamp((int)p.ClickAction, 0, ClickWords.Length - 1));
            case "where": return R(l.Where ?? "not worked out yet");
            case "edit_linked": return Sw(!l.Whole);
            case "overall":
                return R($"{N(l.Overall.X)} by {N(l.Overall.Y)} by {N(l.Overall.Z)} metres ({(l.Worn ? $"along X, Y and Z from {l.WornOn}" : "east to west, south to north, height")})",
                    "2", "Scale all of it by (2 doubles it, 0.5 halves it)");
            case "parts_own": return R("each part has its own features: part 2, next or root picks one");
            case "locked": return Sw(l.Locked);
            case "physical": return Sw((l.Flags & PrimFlags.Physics) != 0);
            case "temp": return Sw((l.Flags & PrimFlags.TemporaryOnRez) != 0, "delete");
            case "phantom": return Sw((l.Flags & PrimFlags.Phantom) != 0);
            // (something worn: from where it's worn, in centimetres' steps)
            case "pos.x": return Num(l.Pos.X, " metres", l.Worn ? 0.01 : 0.1, ask: l.Worn ? $"{label}, in metres" : "Position X, east, in metres in the region");
            case "pos.y": return Num(l.Pos.Y, " metres", l.Worn ? 0.01 : 0.1, ask: l.Worn ? $"{label}, in metres" : "Position Y, north, in metres in the region");
            case "pos.z": return Num(l.Pos.Z, " metres", l.Worn ? 0.01 : 0.1, ask: l.Worn ? $"{label}, in metres" : "Position Z, height, in metres");
            case "size.x": return Num(p.Scale.X, " metres", 0.05, ask: "Size X in metres");
            case "size.y": return Num(p.Scale.Y, " metres", 0.05, ask: "Size Y in metres");
            case "size.z": return Num(p.Scale.Z, " metres", 0.05, ask: "Size Z in metres");
            case "rot.x": return Num(Euler(l.Rot).X, " degrees", 15, 1, $"{label}, in degrees");
            case "rot.y": return Num(Euler(l.Rot).Y, " degrees", 15, 1, $"{label}, in degrees");
            case "rot.z": return Num(Euler(l.Rot).Z, " degrees", 15, 1, $"{label}, in degrees");
            case "material": return Pick(Materials, (int)pd.Material is >= 0 and <= 6 ? (int)pd.Material : -1);
            case "type": return Pick(Types, Array.IndexOf(Types, l.Shape switch { "half-circle" => "sphere", var s => s }));
            case "made": return R(l.Shape == "mesh" ? "mesh (its shape comes from a model; only size, place and faces change here)" : "sculpted (its shape comes from a sculpt map)");
            case "cut": return l.Circular ? Pair(pd.PathBegin, pd.PathEnd, "") : Pair(pd.ProfileBegin, pd.ProfileEnd, "");
            case "slice": return Pair(pd.PathBegin, pd.PathEnd, "");
            case "dimple" or "profile_cut": return Pair(pd.ProfileBegin, pd.ProfileEnd, "");
            case "hollow": return Num(Math.Round(pd.ProfileHollow * 100, 1), " percent", 5, 1, "Hollow, percent (0 to 95)");
            case "twist": return Pair(Math.Round(pd.PathTwistBegin * twistScale), Math.Round(pd.PathTwist * twistScale), " degrees", 0);
            case "taper": return l.Circular ? Pair(pd.PathTaperX, pd.PathTaperY, "", 2) : Pair(Math.Round(1 - pd.PathScaleX, 2), Math.Round(1 - pd.PathScaleY, 2), "", 2);
            case "top_shear": return Pair(pd.PathShearX, pd.PathShearY, "", 2);
            case "hole_size": return Pair(pd.PathScaleX, pd.PathScaleY, "", 2);
            case "radius": return Num(pd.PathRadiusOffset, "", 0.05, 2);
            case "revolutions": return Num(pd.PathRevolutions, "", 0.1, 2);
            case "skew": return Num(pd.PathSkew, "", 0.05, 2);
            case "flexible": return Sw(l.Flexible);
            case "softness": return Num(p.Flexible?.Softness ?? 2, "", 1, 0, "Softness (0 to 3)");
            case "gravity": return Num(p.Flexible?.Gravity ?? 0.3, "", 0.5, 2);
            case "drag": return Num(p.Flexible?.Drag ?? 2, "", 0.5, 2);
            case "wind": return Num(p.Flexible?.Wind ?? 0, "", 0.5, 2);
            case "tension": return Num(p.Flexible?.Tension ?? 1, "", 0.5, 2);
            case "force":
            {
                var fo = p.Flexible?.Force ?? Vector3.Zero;
                return R($"{N(fo.X, 2)}, {N(fo.Y, 2)}, {N(fo.Z, 2)}", $"{N(fo.X, 2)} {N(fo.Y, 2)} {N(fo.Z, 2)}", "Force (X, Y and Z, each -10 to 10)");
            }
            case "light": return Sw(l.LightOn);
            case "light_colour":
                return p.Light is { } lc ? R(ColourWords(lc.Color), Rgb(lc.Color), "Light colour (a name, or red, green and blue 0 to 255)") : R("white");
            case "intensity": return Num(p.Light?.Intensity ?? 1, "", 0.1, 2, "Light intensity (0 to 1)");
            case "light_radius": return Num(p.Light?.Radius ?? 10, " metres", 1, 1, "Light radius in metres (0 to 20)");
            case "falloff": return Num(p.Light?.Falloff ?? 0.75, "", 0.25, 2, "Light falloff (0 to 2)");
            case "projector":
                return R(l.Projecting ? TextureWords(l, p.LightMap!.LightTexture) : "off", l.Projecting ? TextureWords(l, p.LightMap!.LightTexture) : "off",
                    "Projector (a texture to cast: blank, plywood, or a texture's name in your inventory; or off)");
            case "projector_fov": return Num(Math.Round((p.LightMap?.Params.X ?? Math.PI / 2) * 180 / Math.PI, 1), " degrees", 5, 1, "Field of view in degrees (0 to 170)");
            case "focus": return Num(p.LightMap?.Params.Y ?? 0, "", 1, 2, "Focus (-20 to 20)");
            case "ambiance": return Num(p.LightMap?.Params.Z ?? 0, "", 0.1, 2, "Ambiance (0 to 1)");
            case "physics_shape":
                return Pick(PhysicsShapes, p.PhysicsProps is { } ph ? (int)ph.PhysicsShapeType : -1);
            case "face": return R(face is { } f ? l.FaceName(f) : $"all sides ({(l.Faces == 1 ? "1 face" : $"{l.Faces} faces")})");
        }
        // a face's settings: of the face chosen, or every face's, a value they share said once
        string Faces(Func<Primitive.TextureEntryFace, string> words) => FacesBy(i => words(l.Face(i)));
        string FacesBy(Func<int, string> words)
        {
            if (face is { } one) return words(one);
            var groups = Enumerable.Range(0, Math.Max(1, l.Faces)).GroupBy(words).OrderByDescending(g => g.Count()).ToList();
            if (groups.Count == 1) return $"{groups[0].Key}, all sides";
            return string.Join("; ", groups.Select((g, i) => i == 0 && g.Count() > 1 && groups.Count <= 3
                ? $"{g.Key} on {g.Count()} sides" : $"{g.Key} on {string.Join(" and ", g.Select(l.FaceName))}"));
        }
        var shown = l.Face(face ?? 0);
        BuildRow FaceNum(Func<Primitive.TextureEntryFace, double> v, string unit, double step, int dp, string ask) =>
            R(Faces(f => N(v(f), dp) + One(N(v(f), dp), unit)), N(v(shown), dp), ask) with { Value = v(shown), Step = step };
        BuildRow FacePick(string[] names, Func<Primitive.TextureEntryFace, int> v, int first = 0) =>
            R(Faces(f => v(f) is var i && i >= 0 && i < names.Length ? $"{i + first} {names[i]}" : "unknown"), names[Math.Clamp(v(shown), 0, names.Length - 1)],
                $"{d.Label} ({first} to {names.Length - 1 + first}, or a name)") with { Choices = names, First = first, Chosen = v(shown) };
        switch (d.Key)
        {
            case "texture": return R(Faces(f => TextureWords(l, f.TextureID)), TextureWords(l, shown.TextureID), "Texture (plywood, blank, transparent, or a texture's name in your inventory)");
            case "colour": return R(Faces(f => ColourWords(f.RGBA)), Rgb(shown.RGBA), "Colour (a name, or red, green and blue 0 to 255)");
            case "transparency": return FaceNum(f => Math.Round((1 - f.RGBA.A) * 100), " percent", 10, 0, "Transparency, percent (0 to 100)");
            case "glow": return FaceNum(f => f.Glow, "", 0.05, 2, "Glow (0 to 1)");
            case "fullbright": return R(Faces(f => f.Fullbright ? "on" : "off")) with { Value = shown.Fullbright ? 1 : 0 };
            case "shiny": return FacePick(Shininess, f => (int)f.Shiny >> 6);
            case "bump": return FacePick(Bumps, f => (int)f.Bump is var b && b < Bumps.Length ? b : -1);
            case "mapping": return FacePick(Mappings, f => f.TexMapType == MappingType.Planar ? 1 : 0);
            // (a negative repeat is the official editor's Flip, said on its own row)
            case "repeats.u": return FaceNum(f => Math.Abs(f.RepeatU), "", 0.5, 2, "Horizontal repeats");
            case "repeats.v": return FaceNum(f => Math.Abs(f.RepeatV), "", 0.5, 2, "Vertical repeats");
            case "repeats_m":
            {
                double Per(int i) => Math.Abs(l.Face(i).RepeatU) / Along(p.Scale, TexAxes(i).S);
                return R(FacesBy(i => N(Per(i), 2)), N(Per(face ?? 0), 2), "Repeats per metre") with { Value = Per(face ?? 0), Step = 0.5 };
            }
            case "flip.u": return R(Faces(f => f.RepeatU < 0 ? "on" : "off")) with { Value = shown.RepeatU < 0 ? 1 : 0 };
            case "flip.v": return R(Faces(f => f.RepeatV < 0 ? "on" : "off")) with { Value = shown.RepeatV < 0 ? 1 : 0 };
            case "repeats": return R(Faces(f => $"{N(f.RepeatU, 2)} by {N(f.RepeatV, 2)}"), $"{N(shown.RepeatU, 2)} {N(shown.RepeatV, 2)}");
            case "tex_rotation": return FaceNum(f => Math.Round(f.Rotation * 180 / Math.PI, 1), " degrees", 15, 1, "Texture rotation in degrees");
            case "offset.u": return FaceNum(f => f.OffsetU, "", 0.05, 2, "Horizontal offset (-1 to 1)");
            case "offset.v": return FaceNum(f => f.OffsetV, "", 0.05, 2, "Vertical offset (-1 to 1)");
            case "offset": return R(Faces(f => $"{N(f.OffsetU, 2)} and {N(f.OffsetV, 2)}"), $"{N(shown.OffsetU, 2)} {N(shown.OffsetV, 2)}");
        }
        return R("?");
    }

    /// <summary>A setting across all of a whole object's parts: what they share said once, else how many have what.</summary>
    static BuildRow EveryPartRow(IReadOnlyList<PrimLook> parts, Def d)
    {
        var rows = parts.Select(x => Row(x, d, null)).ToList();
        string Value(BuildRow r)
        {
            var v = r.Words[(r.Label.Length + 2)..];
            return v.EndsWith(", all sides", StringComparison.Ordinal) ? v[..^11] : v;
        }
        var groups = rows.GroupBy(Value).OrderByDescending(g => g.Count()).ToList();
        static string Many(int n) => n == 1 ? "1 part" : $"{n} parts";
        var said = groups.Count == 1 ? $"{groups[0].Key}, all {parts.Count} parts"
            : string.Join("; ", groups.Take(3).Select(g => $"{g.Key} on {Many(g.Count())}"))
              + (groups.Count > 3 ? $"; others on {Many(groups.Skip(3).Sum(g => g.Count()))}" : "");
        return rows[0] with { Words = $"{d.Label}: {said}" };
    }

    /// <summary>The prim's axes a face's horizontal and vertical repeats run along (LLPrimitive::getTESTAxes), as the
    /// official editor's Repeats per metre reckons them.</summary>
    static (int S, int T) TexAxes(int face) => face switch { 0 => (0, 1), 1 => (0, 2), 2 => (1, 2), 3 => (0, 2), 4 => (1, 2), _ => (0, 1) };

    static double Along(Vector3 scale, int axis) => axis == 0 ? scale.X : axis == 1 ? scale.Y : scale.Z;

    // --- a change -------------------------------------------------------------------------------------------------------

    /// <summary>A setting changed to the value typed: TesselBuild modify's keys (several sets where faces must each keep
    /// a part of a pair they don't share), or why not, in words. texture: a texture's words to what modify takes.</summary>
    public static (List<JsonObject>? Args, string? Error) Change(PrimLook l, string key, string value, int? face, Func<string, (string? Id, string? Error)> texture)
    {
        if (NotWorn(l, key) is { } notWorn) return (null, notWorn);
        if (l.Parts is { } all)
        {
            if (OnesOwn(key)) return (null, OwnWords(l, key));
            if (Defs.FirstOrDefault(d => d.Key == key) is { } every && EveryPart(every))
            {
                var found = new Dictionary<string, (string?, string?)>();
                (string?, string?) Once(string words) => found.TryGetValue(words, out var known) ? known : found[words] = texture(words);
                var edits = new List<JsonObject>();
                foreach (var part in all)
                {
                    var (args, why) = Change(part, key, value, null, Once);
                    if (args == null) return (null, why);
                    foreach (var edit in args)
                    {
                        edit["id"] = part.P.ID.ToString();
                        edits.Add(edit);
                    }
                }
                return (edits, null);
            }
        }
        var v = value.Trim();
        var p = l.P;
        var pd = p.PrimData;
        var row = Row(l, key, face);
        var label = row?.Label ?? key;
        List<JsonObject> One(JsonObject o) => new() { o };
        (List<JsonObject>?, string?) Ok(JsonObject o) => (One(o), null);
        (List<JsonObject>?, string?) No(string why) => (null, why);
        if (v.Length == 0) return No($"{label}: give a value. {row?.Ask}.");
        // numbers in the words, with units where they're lengths or turns
        bool Number(out double n, bool metres = false) => TryNumber(v, metres, out n);
        bool Two(out double a, out double b, bool metres = false)
        {
            var nums = Numbers(v, metres);
            (a, b) = nums.Count switch { 1 => (nums[0], nums[0]), >= 2 => (nums[0], nums[1]), _ => (0, 0) };
            return nums.Count is 1 or 2;
        }
        JsonArray Arr(params double[] xs) => new(xs.Select(x => (JsonNode)Math.Round(x, 5)).ToArray());
        JsonObject Face(JsonObject o) { if (face is { } f) o["face"] = f; return o; }
        // a pair per face: one call where every face (or the one chosen) comes to the same, else a set each
        (List<JsonObject>?, string?) EachFace(string name, Func<int, (double, double)> want)
        {
            var faces = face is { } chosen ? new[] { chosen } : Enumerable.Range(0, Math.Max(1, l.Faces)).ToArray();
            var same = faces.Select(want).Distinct().ToList();
            if (same.Count == 1) return Ok(Face(new JsonObject { [name] = Arr(same[0].Item1, same[0].Item2) }));
            return (faces.Select(f => new JsonObject { ["face"] = f, [name] = Arr(want(f).Item1, want(f).Item2) }).ToList(), null);
        }
        int? Choice(string[] names, int first = 0)
        {
            var w = v.ToLowerInvariant();
            if (int.TryParse(w, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i)) return i - first >= 0 && i - first < names.Length ? i - first : null;
            var exact = Array.FindIndex(names, n => n == w || n.Replace(" ", "") == w.Replace(" ", ""));
            if (exact >= 0) return exact;
            var starts = Array.FindIndex(names, n => n.StartsWith(w, StringComparison.Ordinal));
            return starts >= 0 ? starts : null;
        }
        string Choices(string[] names, int first = 0) => string.Join(", ", names.Select((n, i) => $"{i + first} {n}"));
        bool? On()
        {
            var w = v.ToLowerInvariant().TrimEnd('.');
            return w is "on" or "yes" or "true" or "1" or "checked" or "y" ? true : w is "off" or "no" or "false" or "0" or "unchecked" or "n" ? false : null;
        }
        var perms = l.Props?.Permissions;
        string Letters(PermissionMask m, PermissionMask bit, bool on, PermissionMask keep) =>
            ObjectViews.PermLetters(((on ? m | bit : m & ~bit) & keep)).Replace("-", "");
        switch (key)
        {
            case "name": return v.Length > 63 ? No("A name is at most 63 characters.") : Ok(new JsonObject { ["name"] = v });
            case "desc": return v.Length > 127 ? No("A description is at most 127 characters.") : Ok(new JsonObject { ["desc"] = v });
            case "creator" or "owner" or "group" or "where" or "face" or "made": return No($"{label} can't be changed here.");
            case "share" or "anyone_move" or "anyone_copy" or "next_modify" or "next_copy" or "next_transfer":
            {
                if (On() is not { } on) return No($"{label}: on or off.");
                if (perms is not { } pm) return No($"{label}: its permissions aren't known yet; try again in a moment.");
                return key switch
                {
                    "share" => Ok(new JsonObject { ["group_perms"] = on ? "MCV" : "" }),
                    "anyone_move" => Ok(new JsonObject { ["everyone_perms"] = Letters(pm.EveryoneMask, PermissionMask.Move, on, PermissionMask.Move | PermissionMask.Copy) }),
                    "anyone_copy" => Ok(new JsonObject { ["everyone_perms"] = Letters(pm.EveryoneMask, PermissionMask.Copy, on, PermissionMask.Move | PermissionMask.Copy) }),
                    _ => Ok(new JsonObject
                    {
                        ["next_perms"] = Letters(pm.NextOwnerMask, key switch { "next_modify" => PermissionMask.Modify, "next_copy" => PermissionMask.Copy, _ => PermissionMask.Transfer },
                            on, PermissionMask.Modify | PermissionMask.Copy | PermissionMask.Transfer),
                    }),
                };
            }
            case "sale":
            {
                var w = v.ToLowerInvariant();
                if (w is "no" or "not" or "off" or "none" or "not for sale") return Ok(new JsonObject { ["sale"] = false });
                if (Price(w) is not { } price) return No("For sale: a price in L$ (and original, copy or contents), or no.");
                var kind = w.Contains("contents") ? "contents" : w.Contains("copy") ? "copy" : w.Contains("original") ? "original"
                    : l.Props is { SaleType: not SaleType.Not } sp ? SaleWords(sp.SaleType) : "original";
                return Ok(new JsonObject { ["sale"] = new JsonObject { ["type"] = kind, ["price"] = price } });
            }
            case "click":
                return Choice(ClickWords) is { } ci ? Ok(new JsonObject { ["click_action"] = ClickOps[ci] }) : No($"When left-clicked: {Choices(ClickWords)}.");
            case "locked":
                return On() is { } lk ? Ok(new JsonObject { ["locked"] = lk }) : No("Locked: on or off.");
            case "physical" or "temp" or "phantom":
                return On() is { } fo ? Ok(new JsonObject { [key == "temp" ? "temp" : key == "physical" ? "physics" : "phantom"] = fo }) : No($"{label}: on or off.");
            case "pos.x" or "pos.y" or "pos.z":
            {
                if (!Number(out var n, metres: true)) return No($"{label}: a number of metres.");
                var at = new[] { (double)l.Pos.X, l.Pos.Y, l.Pos.Z };
                int axis = key[^1] - 'x';
                if (l.Worn)
                {
                    // (from where it's worn: the editor's frame for it, which the build window turns into modify's)
                    at[axis] = n;
                    return l.IsRoot && Math.Sqrt(at.Sum(x => x * x)) > MaxWornOffset ? No(WornTooFar(l)) : Ok(new JsonObject { ["pos"] = Arr(at) });
                }
                if (axis < 2 && (n < 0 || n > 256)) return No($"{label}: 0 to 256 metres, inside the region.");
                if (axis == 2 && (n < 0 || n > 4096)) return No($"{label}: 0 to 4096 metres.");
                at[axis] = n;
                return Ok(new JsonObject { ["pos"] = Arr(at) });
            }
            case "size.x" or "size.y" or "size.z":
            {
                if (!Number(out var n, metres: true)) return No($"{label}: a number of metres.");
                if (n < 0.01 || n > 64) return No($"{label}: 0.01 to 64 metres.");
                var s = new[] { (double)p.Scale.X, p.Scale.Y, p.Scale.Z };
                s[key[^1] - 'x'] = n;
                return Ok(new JsonObject { ["scale"] = Arr(s) });
            }
            case "rot.x" or "rot.y" or "rot.z":
            {
                if (!Number(out var n)) return No($"{label}: a number of degrees.");
                var e = Euler(l.Rot);
                var r = new[] { (double)e.X, e.Y, e.Z };
                r[key[^1] - 'x'] = (n % 360 + 360) % 360;   // (Right from 359.9 is 375: said as 15)
                return Ok(new JsonObject { ["rot_euler"] = Arr(r) });
            }
            case "material":
                return Choice(Materials) is { } mi ? Ok(new JsonObject { ["material"] = Materials[mi] }) : No($"Material: {Choices(Materials)}.");
            case "type":
                return Choice(Types) is { } ti ? Ok(new JsonObject { ["shape"] = Types[ti] }) : No($"Building block type: {Choices(Types)}.");
            case "cut" or "slice" or "dimple" or "profile_cut":
            {
                if (!Two(out var a, out var b) || a < 0 || b > 1 || b - a < 0.02) return No($"{label}: begin and end, from 0 to 1, the end at least 0.02 past the begin.");
                // which of the shape's cuts this is, as the editor maps its rows
                var op = key switch { "cut" => l.Circular ? "path_cut" : "profile_cut", "slice" => "path_cut", _ => "profile_cut" };
                return Ok(new JsonObject { [op] = Arr(a, b) });
            }
            case "hollow":
                return Number(out var h) && h >= 0 && h <= 95 ? Ok(new JsonObject { ["hollow"] = Math.Round(h / 100, 4) }) : No("Hollow: a percentage, 0 to 95.");
            case "twist":
            {
                int scale = l.Circular ? 360 : 180;
                if (!Two(out var a, out var b) || Math.Abs(a) > scale || Math.Abs(b) > scale) return No($"Twist: begin and end in degrees, {-scale} to {scale}.");
                return Ok(new JsonObject { ["twist"] = Arr(a / scale, b / scale) });
            }
            case "taper":
                return Two(out var tx, out var ty) && Math.Abs(tx) <= 1 && Math.Abs(ty) <= 1 ? Ok(new JsonObject { ["taper"] = Arr(tx, ty) }) : No("Taper: X and Y, from -1 to 1.");
            case "top_shear":
                return Two(out var sx, out var sy) && Math.Abs(sx) <= 0.5 && Math.Abs(sy) <= 0.5 ? Ok(new JsonObject { ["top_shear"] = Arr(sx, sy) }) : No("Top shear: X and Y, from -0.5 to 0.5.");
            case "hole_size":
                return Two(out var hx, out var hy) && hx is >= 0.05 and <= 1 && hy is >= 0.05 and <= 0.5 ? Ok(new JsonObject { ["hole_size"] = Arr(hx, hy) }) : No("Hole size: X from 0.05 to 1, Y from 0.05 to 0.5.");
            case "radius":
                return Number(out var ro) && Math.Abs(ro) <= 1 ? Ok(new JsonObject { ["radius_offset"] = ro }) : No("Radius: -1 to 1.");
            case "revolutions":
                return Number(out var rv) && rv is >= 1 and <= 4 ? Ok(new JsonObject { ["revolutions"] = rv }) : No("Revolutions: 1 to 4.");
            case "skew":
                return Number(out var sk) && Math.Abs(sk) <= 0.95 ? Ok(new JsonObject { ["skew"] = sk }) : No("Skew: -0.95 to 0.95.");
            case "flexible":
                if (On() is not { } fl) return No("Flexible path: on or off.");
                return Ok(new JsonObject { ["flexi"] = fl ? Flexi(p, null, 0) : false });
            case "softness" or "gravity" or "drag" or "wind" or "tension":
            {
                if (!Number(out var n)) return No($"{label}: a number.");
                var (lo, hi) = key switch { "softness" => (0.0, 3.0), "gravity" => (-10.0, 10.0), _ => (0.0, 10.0) };
                if (n < lo || n > hi) return No($"{label}: {N(lo)} to {N(hi)}.");
                return Ok(new JsonObject { ["flexi"] = Flexi(p, key, n) });
            }
            case "force":
            {
                var ns = Numbers(v, false);
                if (ns.Count != 3 || ns.Any(n => Math.Abs(n) > 10)) return No("Force: X, Y and Z, each from -10 to 10.");
                var fx = Flexi(p, null, 0);
                fx["force"] = Arr(ns[0], ns[1], ns[2]);
                return Ok(new JsonObject { ["flexi"] = fx });
            }
            case "projector":
            {
                if (v.ToLowerInvariant() is "off" or "no" or "none") return Ok(new JsonObject { ["projector"] = false });
                var (id, why) = texture(v);
                return id == null ? No(why ?? "No such texture.") : Ok(new JsonObject { ["projector"] = new JsonObject { ["texture"] = id } });
            }
            case "projector_fov" or "focus" or "ambiance":
            {
                if (!l.Projecting) return No($"{label}: a projector first (projector and a texture).");
                if (!Number(out var n)) return No($"{label}: a number.");
                var (lo, hi, name) = key switch { "projector_fov" => (0.0, 170.0, "fov"), "focus" => (-20.0, 20.0, "focus"), _ => (0.0, 1.0, "ambiance") };
                if (n < lo || n > hi) return No($"{label}: {N(lo)} to {N(hi)}.");
                return Ok(new JsonObject { ["projector"] = new JsonObject { ["texture"] = p.LightMap!.LightTexture.ToString(), [name] = n } });
            }
            case "light":
                if (On() is not { } lo2) return No("Light: on or off.");
                return Ok(new JsonObject { ["light"] = lo2 ? Light(p, null, null) : false });
            case "light_colour":
                return ParseColour(v) is { } lcol ? Ok(new JsonObject { ["light"] = Light(p, "color", Arr(lcol.R, lcol.G, lcol.B)) }) : No(ColourHelp("Light colour"));
            case "intensity" or "light_radius" or "falloff":
            {
                if (!Number(out var n, metres: key == "light_radius")) return No($"{label}: a number.");
                var (lo, hi) = key switch { "intensity" => (0.0, 1.0), "light_radius" => (0.0, 20.0), _ => (0.0, 2.0) };
                if (n < lo || n > hi) return No($"{label}: {N(lo)} to {N(hi)}.");
                return Ok(new JsonObject { ["light"] = Light(p, key == "light_radius" ? "radius" : key, n) });
            }
            case "physics_shape":
                return Choice(PhysicsShapes) is { } psi ? Ok(new JsonObject { ["physics_shape"] = new[] { "prim", "none", "convex" }[psi] }) : No($"Physics shape type: {Choices(PhysicsShapes)}.");
            case "texture":
            {
                var (id, why) = texture(v);
                return id == null ? No(why ?? "No such texture.") : Ok(Face(new JsonObject { ["texture"] = id }));
            }
            case "colour":
                return ParseColour(v) is { } col ? Ok(Face(new JsonObject { ["color"] = Arr(col.R, col.G, col.B) })) : No(ColourHelp("Colour"));
            case "transparency":
                return Number(out var tr) && tr is >= 0 and <= 100 ? Ok(Face(new JsonObject { ["alpha"] = Math.Round(1 - tr / 100, 4) })) : No("Transparency: a percentage, 0 to 100.");
            case "glow":
                return Number(out var gl) && gl is >= 0 and <= 1 ? Ok(Face(new JsonObject { ["glow"] = gl })) : No("Glow: 0 to 1.");
            case "fullbright":
                return On() is { } fb ? Ok(Face(new JsonObject { ["fullbright"] = fb })) : No("Full bright: on or off.");
            case "shiny":
                return Choice(Shininess) is { } si ? Ok(Face(new JsonObject { ["shiny"] = si })) : No($"Shininess: {Choices(Shininess)}.");
            case "bump":
                return Choice(Bumps) is { } bi ? Ok(Face(new JsonObject { ["bump"] = Bumps[bi].Replace(" ", "") })) : No($"Bumpiness: {Choices(Bumps)}.");
            case "mapping":
                return Choice(Mappings) is { } mpi ? Ok(Face(new JsonObject { ["texgen"] = Mappings[mpi] })) : No("Mapping: 0 default or 1 planar.");
            case "tex_rotation":
                return Number(out var trot) ? Ok(Face(new JsonObject { ["tex_rotation"] = trot })) : No("Texture rotation: a number of degrees.");
            case "repeats" or "offset":
            {
                if (!Two(out var a, out var b)) return No($"{label}: one number for both, or two.");
                if (key == "offset" && (Math.Abs(a) > 1 || Math.Abs(b) > 1)) return No("Offset: -1 to 1.");
                return Ok(Face(new JsonObject { [key == "repeats" ? "repeats" : "tex_offset"] = Arr(a, b) }));
            }
            case "repeats.u" or "repeats.v" or "offset.u" or "offset.v":
            {
                if (!Number(out var n)) return No($"{label}: a number.");
                bool rep = key.StartsWith("repeats"), u = key.EndsWith(".u");
                if (!rep && Math.Abs(n) > 1) return No($"{label}: -1 to 1.");
                if (rep && (n == 0 || Math.Abs(n) > 100)) return No($"{label}: not 0, and -100 to 100.");
                // each face keeps its own other half, and a repeat its flip unless the number typed is negative
                double Kept(double now) => rep && n > 0 && now < 0 ? -n : n;
                if (!rep) return EachFace("tex_offset", f => u ? (n, l.Face(f).OffsetV) : (l.Face(f).OffsetU, n));
                return EachFace("repeats", f => u ? (Kept(l.Face(f).RepeatU), l.Face(f).RepeatV) : (l.Face(f).RepeatU, Kept(l.Face(f).RepeatV)));
            }
            case "repeats_m":
            {
                if (!Number(out var n) || n <= 0) return No("Repeats per metre: a number above 0.");
                // along each face's own axes, as the official editor does it: what the prim's size makes of that number
                (double, double) Want(int f)
                {
                    var (s, t) = TexAxes(f);
                    double U = Along(p.Scale, s) * n, V = Along(p.Scale, t) * n;
                    return (l.Face(f).RepeatU < 0 ? -U : U, l.Face(f).RepeatV < 0 ? -V : V);
                }
                var faces = face is { } chosen ? new[] { chosen } : Enumerable.Range(0, Math.Max(1, l.Faces)).ToArray();
                if (faces.Any(f => Math.Abs(Want(f).Item1) > 100 || Math.Abs(Want(f).Item2) > 100)) return No($"Repeats per metre: {N(n)} would be over 100 repeats on a side of this size.");
                return EachFace("repeats", Want);
            }
            case "flip.u" or "flip.v":
            {
                if (On() is not { } on) return No($"{label}: on or off.");
                double Signed(double now) => on ? -Math.Abs(now) : Math.Abs(now);
                return EachFace("repeats", f => key == "flip.u" ? (Signed(l.Face(f).RepeatU), l.Face(f).RepeatV) : (l.Face(f).RepeatU, Signed(l.Face(f).RepeatV)));
            }
        }
        return No($"{label} can't be changed here yet.");
    }

    /// <summary>What's said for a place too far from where something is worn.</summary>
    public static string WornTooFar(PrimLook l) =>
        $"Something worn stays within {N(MaxWornOffset)} metres of where it's worn, {l.WornOn}, as Second Life keeps it.";

    static JsonObject Flexi(Primitive p, string? key, double value)
    {
        var f = p.Flexible;
        double Get(string k, double now) => k == key ? value : now;
        return new JsonObject
        {
            ["softness"] = Get("softness", f?.Softness ?? 2), ["gravity"] = Get("gravity", f?.Gravity ?? 0.3), ["drag"] = Get("drag", f?.Drag ?? 2),
            ["wind"] = Get("wind", f?.Wind ?? 0), ["tension"] = Get("tension", f?.Tension ?? 1),
            ["force"] = new JsonArray((double)(f?.Force.X ?? 0), (double)(f?.Force.Y ?? 0), (double)(f?.Force.Z ?? 0)),
        };
    }

    static JsonObject Light(Primitive p, string? key, JsonNode? value)
    {
        var l = p.Light is { Intensity: > 0 } on ? on : null;
        var o = new JsonObject
        {
            ["color"] = new JsonArray((double)(l?.Color.R ?? 1), (double)(l?.Color.G ?? 1), (double)(l?.Color.B ?? 1)),
            ["intensity"] = (double)(l?.Intensity ?? 1), ["radius"] = (double)(l?.Radius ?? 10), ["falloff"] = (double)(l?.Falloff ?? 0.75),
        };
        if (key != null) o[key] = value?.DeepClone();
        return o;
    }

    // --- words ------------------------------------------------------------------------------------------------------

    public static string N(double v, int dp = 3) =>
        Math.Round(v, dp).ToString("0." + new string('#', Math.Max(1, dp)), CultureInfo.InvariantCulture) is var s && s == "-0" ? "0" : s;

    /// <summary>"1 metre", "1 degree": a unit's singular after a one.</summary>
    static string One(string number, string unit) => number is "1" or "-1" && unit is " metres" or " degrees" ? unit[..^1] : unit;

    static string SaleWords(SaleType t) => t switch { SaleType.Copy => "copy", SaleType.Contents => "contents", _ => "original" };

    /// <summary>The prim's rotation as the editor shows it: degrees about X, Y and Z, each 0 to 360.</summary>
    public static System.Numerics.Vector3 Euler(Quaternion q)
    {
        q.GetEulerAngles(out var roll, out var pitch, out var yaw);
        static float D(float r) => (float)(Math.Round(((r * 180 / Math.PI) % 360 + 360) % 360, 1) % 360);
        return new(D(roll), D(pitch), D(yaw));
    }

    static string TextureWords(PrimLook l, UUID id) =>
        id == new UUID("89556747-24cb-43ed-920b-47caed15465f") ? "plywood"
        : id == new UUID("5748decc-f629-461c-9a36-a35a221fe21f") ? "blank"
        : id == new UUID("8dcd4a48-2d37-4909-9f78-f7a9eb4ef903") ? "transparent"
        : l.TextureName(id) ?? "a texture not in your inventory";

    static readonly (string Name, float R, float G, float B)[] Colours =
    {
        ("white", 1, 1, 1), ("black", 0, 0, 0), ("grey", .5f, .5f, .5f), ("light grey", .75f, .75f, .75f), ("dark grey", .25f, .25f, .25f),
        ("red", 1, 0, 0), ("dark red", .55f, 0, 0), ("orange", 1, .5f, 0), ("yellow", 1, 1, 0), ("gold", 1, .84f, 0),
        ("green", 0, 1, 0), ("dark green", 0, .4f, 0), ("olive", .5f, .5f, 0), ("lime", .6f, 1, .2f), ("teal", 0, .5f, .5f),
        ("cyan", 0, 1, 1), ("light blue", .55f, .75f, 1), ("sky blue", .53f, .81f, .92f), ("blue", 0, 0, 1), ("navy", 0, 0, .5f),
        ("purple", .5f, 0, .5f), ("violet", .56f, 0, 1), ("magenta", 1, 0, 1), ("pink", 1, .75f, .8f), ("hot pink", 1, .41f, .71f),
        ("brown", .55f, .27f, .07f), ("tan", .82f, .71f, .55f), ("beige", .96f, .96f, .86f), ("cream", 1, .99f, .82f),
    };

    static readonly Dictionary<string, string> ColourAliases = new() { ["gray"] = "grey", ["light gray"] = "light grey", ["dark gray"] = "dark grey", ["silver"] = "light grey", ["aqua"] = "cyan", ["fuchsia"] = "magenta", ["maroon"] = "dark red" };

    /// <summary>"red", or "close to orange" (the nearest named colour), with the editor's 0-255 numbers.</summary>
    public static string ColourWords(Color4 c)
    {
        var (name, d) = Colours.Select(k => (k.Name, D: Math.Sqrt(Sq(k.R - c.R) + Sq(k.G - c.G) + Sq(k.B - c.B)))).MinBy(x => x.D);
        return $"{(d < 0.03 ? name : $"close to {name}")} ({Rgb(c).Replace(" ", ", ")})";
        static double Sq(double x) => x * x;
    }

    static string Rgb(Color4 c) => $"{Math.Round(c.R * 255)} {Math.Round(c.G * 255)} {Math.Round(c.B * 255)}";

    static string ColourHelp(string label) => $"{label}: a name (red, light blue, dark grey...), or red, green and blue from 0 to 255.";

    /// <summary>A colour by name or as three numbers (0-255, or 0-1 when none is over 1).</summary>
    public static (double R, double G, double B)? ParseColour(string text)
    {
        var w = Regex.Replace(text.Trim().ToLowerInvariant(), @"\s+", " ").TrimEnd('.');
        if (ColourAliases.TryGetValue(w, out var a)) w = a;
        foreach (var k in Colours) if (k.Name == w) return (k.R, k.G, k.B);
        var nums = Numbers(w, false);
        if (nums.Count != 3 || nums.Any(n => n < 0 || n > 255)) return null;
        double scale = nums.Any(n => n > 1) ? 255 : 1;
        return (nums[0] / scale, nums[1] / scale, nums[2] / scale);
    }

    /// <summary>The first amount of L$ in the words, its thousands set apart or not ("1,500", "L$1500"): 1,500 read as far
    /// as its comma would sell a thing, or her land, for L$1. Null for none, or one too big to be a price.</summary>
    public static int? Price(string words) =>
        Regex.Match(words, @"\d{1,3}(?:[,.]\d{3})+(?!\d)|\d+") is { Success: true } m
        && int.TryParse(m.Value.Replace(",", "").Replace(".", ""), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;

    static readonly Regex NumberWithUnit = new(@"(?<n>-?\d+(?:[.,]\d+)?)\s*(?<u>cm|centimetres?|centimeters?|mm|millimetres?|millimeters?|m|metres?|meters?|ft|feet|foot|%|percent|degrees?|deg)?",
        RegexOptions.Compiled);

    /// <summary>Numbers set apart by commas with no spaces ("128,64,25", "255,0,0", "0,0.5"): a comma is a decimal one
    /// ("0,5") only where there's one alone and no point beside it.</summary>
    static readonly Regex CommaList = new(@"(?<![\d.,])-?\d+(?:\.\d+)?(?:,-?\d+(?:\.\d+)?){2,}|(?<![\d.,])-?\d+\.\d+,-?\d+(?:\.\d+)?|(?<![\d.,])-?\d+,-?\d+\.\d+",
        RegexOptions.Compiled);

    /// <summary>The numbers in the words, metres from centimetres, millimetres and feet where they're lengths.</summary>
    public static List<double> Numbers(string text, bool metres)
    {
        text = CommaList.Replace(text, m => m.Value.Replace(',', ' '));
        var list = new List<double>();
        foreach (Match m in NumberWithUnit.Matches(text))
        {
            var n = double.Parse(m.Groups["n"].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
            if (metres) n *= m.Groups["u"].Value switch
            {
                "cm" or "centimetre" or "centimetres" or "centimeter" or "centimeters" => 0.01,
                "mm" or "millimetre" or "millimetres" or "millimeter" or "millimeters" => 0.001,
                "ft" or "feet" or "foot" => 0.3048,
                _ => 1,
            };
            list.Add(n);
        }
        return list;
    }

    static bool TryNumber(string text, bool metres, out double n)
    {
        var nums = Numbers(text, metres);
        n = nums.Count == 1 ? nums[0] : 0;
        return nums.Count == 1;
    }
}
