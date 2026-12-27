using System.Globalization;
using System.Text.RegularExpressions;
using LibreMetaverse;
using Microsoft.Extensions.Logging;
using Sojourn.Core.Agents;
using Sojourn.Core.World;

namespace Sojourn.Access.Walk;

/// <summary>
/// How a worn HUD's display changes while she rides, in the session log she sends (`hud:` lines): which part turned and to
/// what, moved, changed its text's numbers or its picture. A group drive's HUD shows the way by a compass and signs, as a
/// sighted driver follows it, and its route is locked inside it (the blind tester's question: could a vehicle
/// follow one?); her next drive's log says whether what it shows is enough to steer by. Every 2 s, only what changed, each with where
/// she is and which way she faces. Text by its numbers alone, as its words may name people.
/// Claude Opus 5.6.
/// </summary>
public sealed class HudLog : IDisposable
{
    const int Every = 2000, Cap = 4000, PartsALine = 12;
    static readonly Regex Numbers = new(@"-?\d+(?:\.\d+)?\s*(?:m|km|°|%)?\b", RegexOptions.CultureInvariant);

    readonly record struct Shown(float Turn, Vector3 At, string Text, string Look);

    readonly AgentSession _s;
    readonly System.Threading.Timer _timer;
    readonly Dictionary<UUID, Shown> _was = new();
    readonly HashSet<UUID> _told = new();
    int _lines, _busy;

    public HudLog(AgentSession s)
    {
        _s = s;
        _timer = new(_ => Look(), null, Every, Every);
    }

    public void Dispose() => _timer.Dispose();

    void Look()
    {
        if (_lines >= Cap || Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            if (_s.Client is not { } c || c.Self.SittingOn == 0 || _s.Region is not { } w) { _was.Clear(); return; }
            // (incognito: nothing of it on disk)
            if (_s.Private.On) return;
            foreach (var root in w.Prims.Values.Where(p => p.ParentID == c.Self.LocalID && c.Self.LocalID != 0 && (int)p.PrimData.AttachmentPoint is >= 31 and <= 38).ToList())
                Changes(w, root, c);
        }
        catch (Exception e) when (e is InvalidOperationException or NullReferenceException or KeyNotFoundException) { }   // (its parts coming and going at a crossing)
        finally { Volatile.Write(ref _busy, 0); }
    }

    void Changes(RegionWorld w, Primitive root, GridClient c)
    {
        var set = _s.Objects.Linkset(w, root).OrderBy(p => p.ID == root.ID ? 0u : p.LocalID).ToList();
        var said = new List<string>();
        for (int i = 0; i < set.Count; i++)
        {
            var p = set[i];
            var now = new Shown(Turn(p.Rotation), p.Position, string.Join(" ", Numbers.Matches(p.Text ?? "").Select(m => m.Value.Trim())), LookOf(p));
            bool had = _was.TryGetValue(p.ID, out var was);
            _was[p.ID] = now;
            if (!had || said.Count >= PartsALine) continue;
            var what = new List<string>();
            float by = MathF.IEEERemainder(now.Turn - was.Turn, 360);
            if (MathF.Abs(by) >= 2) what.Add(Inv($"turned {now.Turn:0} ({by:+0;-0})"));
            if (Vector3.Distance(now.At, was.At) > 0.002f) what.Add(Inv($"at {now.At.Y:0.000},{now.At.Z:0.000}"));
            if (now.Text != was.Text) what.Add($"numbers [{now.Text}]");
            if (now.Look != was.Look) what.Add($"picture {now.Look}");
            if (what.Count > 0) said.Add($"part {i + 1}{(p.Properties?.Name is { Length: > 0 } n && n != "Object" ? $" \"{n}\"" : "")} {string.Join(", ", what)}");
        }
        if (_told.Add(root.ID))
        {
            // (a worn thing's names come only once it's been selected: asked for once, and in the lines after)
            _ = _s.Objects.FetchFullAsync(w, set, TimeSpan.FromSeconds(5), CancellationToken.None).ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
            Write($"{Name(root)}: {set.Count} parts, watched while seated");
        }
        if (said.Count == 0) return;
        var at = c.Self.SimPosition;
        // (the seat's facing: hers is relative to it while seated)
        var seat = w.Prims.TryGetValue(c.Self.SittingOn, out var on) ? w.RegionRotation(on) : c.Self.Turned(c);
        var ahead = Vector3.UnitX * seat;
        Write(Inv($"{Name(root)} in {w.Name} {at.X:0},{at.Y:0} facing {(90 - MathF.Atan2(ahead.Y, ahead.X) * 180 / MathF.PI + 360) % 360:0}: ") + string.Join("; ", said));
    }

    static string Name(Primitive root) => $"\"{root.Properties?.Name ?? "a HUD"}\"";

    /// <summary>How far a part is turned on the screen, degrees: about the axis that faces her, which on a HUD is x.</summary>
    static float Turn(Quaternion q) => (2 * MathF.Atan2(q.X, q.W) * 180 / MathF.PI + 360) % 360;

    /// <summary>Its faces' pictures and where on each it looks, as a short word that changes when they do (a sign's sheet of
    /// arrows is moved to the one it shows).</summary>
    static string LookOf(Primitive p)
    {
        if (p.Textures is not { } t) return "none";
        var h = new HashCode();
        foreach (var f in t.FaceTextures.Append(t.DefaultTexture))
            if (f != null) { h.Add(f.TextureID); h.Add(MathF.Round(f.OffsetU, 3)); h.Add(MathF.Round(f.OffsetV, 3)); h.Add(MathF.Round(f.Rotation, 2)); h.Add(f.RGBA.A < 0.05f); }
        return ((uint)h.ToHashCode() % 46656).ToString(CultureInfo.InvariantCulture);
    }

    void Write(string line)
    {
        if (Interlocked.Increment(ref _lines) <= Cap) _s.Log.LogInformation("hud: {Line}", line);
    }

    static string Inv(FormattableString f) => f.ToString(CultureInfo.InvariantCulture);
}
