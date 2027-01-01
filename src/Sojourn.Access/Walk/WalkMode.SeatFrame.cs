using LibreMetaverse;
using Microsoft.Extensions.Logging;
using Vector2 = System.Numerics.Vector2;

namespace Sojourn.Access.Walk;

/// <summary>
/// The seat's place said in the next region's metres by the region she's leaving. As a vehicle goes over a border, the old
/// region's last word on it can be where it is in the region it's going into, standing still, before CrossedRegion has come:
/// the blind tester's car, at 237,158 in Zeds Pitch, was next at 1.0,149.6 in Zeds Pitch, 256 m back from where it
/// was, and a second later at 4.3,148.2 in Rimutaka Park. The route's drive let go of the keys ("You ran wide of the route,
/// 224 metres off it", "going backward, at 283 metres a second") and a ban line 130 m behind her was called ahead. (Not the
/// region read twice in Me() with the switch between: its seat had its name, which a region's prim has only once asked for, and
/// Rimutaka Park first sent the seat 378 ms after CrossedRegion.) Seen once in her logs' 684 crossings, which show her place every 2
/// or 3 s.
/// So a seat's place far from where it was a moment ago is read in the metres of a neighbour where that puts it on from there.
/// Written by Claude Opus 5.6.
/// </summary>
public sealed partial class WalkMode
{
    // Further than this from where it last was, in its own region's metres; within FrameNear of there in the neighbour's (a
    // vehicle whose news paused as it neared the border, at speed); and read so for FrameFor at most: a seat its script did
    // move across its region is then where it says
    const float FrameJump = 128f, FrameNear = 60f;
    const long FrameFor = 10_000;

    // the seat as the last tick had it (the grid's metres), and since when its place has been read in another region's metres
    (ulong Region, uint Root, Vector2 At)? _seatLast;
    (ulong Region, uint Root, long Since)? _seatFrame;

    /// <summary>What to add to a place said in <paramref name="region"/>'s metres where it's a neighbour's: the neighbour in whose
    /// metres it's within FrameNear of <paramref name="last"/> (the grid's metres), when in its own region's it's further than
    /// FrameJump from there; null where it's as said.</summary>
    internal static Vector2? OtherFrame(Vector2 last, Vector2 at, ulong region, IEnumerable<ulong> neighbours)
    {
        var own = Corner(region);
        if (Vector2.Distance(own + at, last) <= FrameJump) return null;
        (float Off, Vector2 Add)? best = null;
        foreach (var n in neighbours)
        {
            if (n == region) continue;
            var corner = Corner(n);
            float off = Vector2.Distance(corner + at, last);
            if (off <= FrameNear && (best is not { } b || off < b.Off)) best = (off, corner - own);
        }
        return best?.Add;
    }

    static Vector2 Corner(ulong region)
    {
        Utils.LongToUInts(region, out var x, out var y);
        return new Vector2(x, y);
    }

    /// <summary>The seated avatar's place as her region says it, in that region's metres whatever it was said in.</summary>
    LibreMetaverse.Vector3 InItsFrame(GridClient c, Simulator sim, uint root, LibreMetaverse.Vector3 at)
    {
        at = TestFrame(c, sim, at);
        if (_testFrame > 0 && _testFrameRaw) return at;
        if (_seatLast is not { } last || last.Region != sim.Handle || last.Root != root) return at;
        if (Vector2.Distance(Corner(sim.Handle) + new Vector2(at.X, at.Y), last.At) <= FrameJump) return at;
        if (_seatFrame is { } f && f.Region == sim.Handle && f.Root == root && Environment.TickCount64 - f.Since > FrameFor) return at;
        ulong[] near;
        try { near = c.Network.Simulators.Select(s => s.Handle).ToArray(); }
        catch (InvalidOperationException) { return at; }   // (the list changing meanwhile: the next look has it)
        return OtherFrame(last.At, new Vector2(at.X, at.Y), sim.Handle, near) is { } add ? new(at.X + add.X, at.Y + add.Y, at.Z) : at;
    }

    long _testFrame, _testFrameTill;
    bool _testFrameRaw;
    ulong _testFrameIn;
    /// <summary>The scripted test's (//frameborder SECONDS): the next time the seat is within 4 m of its region's edge, its place is
    /// said in the metres of the region over it for that long, or till she's in that region (0: never). <paramref name="raw"/>: and left so,
    /// for what's done with a place that leapt.</summary>
    public void FrameBorderFor(double secs, bool raw) => (_testFrame, _testFrameTill, _testFrameRaw, _testFrameIn) = ((long)(secs * 1000), 0, raw, 0);

    LibreMetaverse.Vector3 TestFrame(GridClient c, Simulator sim, LibreMetaverse.Vector3 at)
    {
        if (_testFrame == 0) return at;
        const float edge = 4f;
        long now = Environment.TickCount64;
        if (_testFrameTill != 0 && (now > _testFrameTill || sim.Handle != _testFrameIn)) { _testFrame = 0; return at; }
        var over = new Vector2(at.X < edge ? -8 : at.X > sim.SizeX - edge ? 8 : 0, at.Y < edge ? -8 : at.Y > sim.SizeY - edge ? 8 : 0);
        if (over == Vector2.Zero) return at;
        if (_testFrameTill == 0) (_testFrameTill, _testFrameIn) = (now + _testFrame, sim.Handle);
        var to = Corner(sim.Handle) + new Vector2(at.X, at.Y) + over;
        foreach (var n in c.Network.Simulators.ToArray())
        {
            var corner = Corner(n.Handle);
            if (n.Handle == sim.Handle || to.X < corner.X || to.Y < corner.Y || to.X >= corner.X + n.SizeX || to.Y >= corner.Y + n.SizeY) continue;
            var by = Corner(sim.Handle) - corner;
            return new(at.X + by.X, at.Y + by.Y, at.Z);
        }
        return at;
    }

    /// <summary>Each tick: where the seat is, for the next look, and the log's line as its place comes in another region's metres.</summary>
    void SeatFrameTick(Body b, long now)
    {
        if (!b.Sitting || S.Client is not { Network.CurrentSim: { } sim } c || S.World.Region(S.GridKey, b.Region) is not { } w || w.AvatarById(c.Self.AgentID) is not { ParentID: not 0 } av
            || !w.Prims.TryGetValue(av.ParentID, out var seat)) { (_seatLast, _seatFrame) = (null, null); return; }
        uint root = S.Objects.RootOf(w, seat).LocalID;
        var said = sim.Handle == b.Region ? TestFrame(c, sim, w.RegionPosition(av)) : w.RegionPosition(av);
        bool other = MathF.Abs(said.X - b.Pos.X) + MathF.Abs(said.Y - b.Pos.Y) > FrameJump;
        if (!other) _seatFrame = null;
        else if (_seatFrame is not { } f || f.Region != b.Region || f.Root != root)
        {
            _seatFrame = (b.Region, root, now);
            string line = Inv($"the seat's place said by {b.RegionName} in the next region's metres, {said.X:0.0},{said.Y:0.0}: read as {b.Pos.X:0.0},{b.Pos.Y:0.0} there");
            Log(line);
            S.Log.LogInformation("{Line}", line);
        }
        _seatLast = (b.Region, root, Global(b));
    }
}
