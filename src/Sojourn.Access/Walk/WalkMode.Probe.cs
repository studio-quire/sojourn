using LibreMetaverse;
using Sojourn.Render.World;
using Sojourn.Session.Collision;
using Vector3 = System.Numerics.Vector3;

namespace Sojourn.Access.Walk;

/// <summary>Walk mode's rays while moving (ten a second at most, one batch in flight): ahead along the way the avatar
/// goes (a warning before a bump), to both sides (openings and doors passed), under the feet (the surface for
/// footsteps) and down a little ahead (a drop, water).</summary>
public sealed partial class WalkMode
{
    bool _probing;
    long _probeAt;
    sealed class Side { public bool Closed; public double ClosedFor; public long ToldAt; }
    readonly Side _left = new(), _right = new();
    readonly Dictionary<uint, long> _doorsTold = new();
    string? _warnedKey;
    long _warnedAt, _clearSince, _edgeAt, _waterAt;
    /// <summary>Seated: what's been met ahead, by object, with how far it was when first met (to tell what the vehicle
    /// is closing on from what stays ahead of it round a curve), when it was last met and when it was last warned of.</summary>
    readonly Dictionary<string, (float D0, long T0, long Seen, long Warned)> _ahead = new();
    float _lastSpeedTold, _topSinceTold;
    long _speedToldAt;

    /// <summary>The way the avatar is going: its velocity's, else the held keys' (relative to the facing), else ahead.</summary>
    float MoveYaw(Body b)
    {
        if (Speed(b) > 0.5f) return MathF.Atan2(b.Vel.Y, b.Vel.X);
        float yaw = b.Sitting ? b.Yaw : _yaw;
        int fwd = Get(K.Fwd) - Get(K.Back), side = Get(K.SideR) - Get(K.SideL);
        if (fwd == 0 && side == 0) return yaw;
        return yaw + MathF.Atan2(-side, fwd);
    }

    void Probe(Body b, long now)
    {
        if (!_rays.Ready || _probing) return;
        bool moving = Speed(b) > 0.3f || HeldMove;
        if (now - _probeAt < (moving ? 100 : 1000)) return;
        if (!moving && !On && !b.Sitting) { _probeAt = now; return; }
        _probeAt = now;
        float knee = b.Sitting ? b.Pos.Z - 0.2f : b.Feet + 0.5f, chest = b.Sitting ? b.Pos.Z + 0.6f : b.Feet + 1.3f;
        float speed = Speed(b), moveYaw = MoveYaw(b);
        float look = b.Sitting ? Math.Clamp(speed * 1.5f + 2f, 3f, 30f) : Math.Clamp(speed * 1.0f + 1.2f, 1.8f, 6f);
        Vector3 At(float z) => new(b.Pos.X, b.Pos.Y, z);
        // ahead as far again as the warning looks: what's met there has its name asked before it's warned of
        var rays = new List<(Vector3, Vector3, float)>
        {
            (At(knee), Dir(moveYaw), look * 2), (At(chest), Dir(moveYaw), look * 2),
            (At(knee), Dir(b.Yaw + MathF.PI / 2), 6), (At(chest), Dir(b.Yaw + MathF.PI / 2), 6),
            (At(knee), Dir(b.Yaw - MathF.PI / 2), 6), (At(chest), Dir(b.Yaw - MathF.PI / 2), 6),
            (At(chest), -Vector3.UnitZ, 2.6f),
            (At(chest) + Dir(moveYaw) * 1.5f, -Vector3.UnitZ, 15f),
        };
        _probing = true;
        _ = Run();

        async Task Run()
        {
            long asked = Environment.TickCount64;
            try
            {
                var got = await _rays.CollideManyAsync(rays, b.Linkset);
                if (WalkLog != null && Environment.TickCount64 - asked > 300) Log($"probe late: {Environment.TickCount64 - asked} ms ({(got == null ? "no answer" : "answered")})");
                if (got is { } batch && batch.Region == b.Region) Read(b, batch.Hits, chest, look, moveYaw, Environment.TickCount64);
            }
            catch (Exception) { /* a ray lost (a region left meanwhile): the next probe asks again */ }
            finally { _probing = false; }
        }
    }

    static CollideHit? Nearer(CollideHit? a, CollideHit? b) => a is not { } x ? b : b is not { } y ? a : x.Distance <= y.Distance ? a : b;

    /// <summary>Seated, what a ray ahead met, unless it's a face turned up enough to drive onto (under about 45 degrees):
    /// that's the way rising ahead, not something in it. The flat ray from the seat met the road climbing, "Atoll Road,
    /// 15 metres, ahead", 9 of 20 warnings on one of her van rides. Faces met are those turned toward the
    /// ray, so a low bridge's underside points down and still counts; a parked car's windshield doesn't, but the knee
    /// ray meets its front.</summary>
    static CollideHit? InTheWay(CollideHit? h) => h is { Avatar: false } x && x.Normal.Z > 0.7f ? null : h;

    void Read(Body b, CollideHit?[] h, float chest, float look, float moveYaw, long now)
    {
        float speed = Speed(b);
        if (WalkLog != null)
            Log(FormattableString.Invariant($"probe pos {b.Pos.X:F2},{b.Pos.Y:F2},{b.Pos.Z:F2} vel {b.Vel.X:F2},{b.Vel.Y:F2} reported {S.Client?.Self.Velocity} held {HeldMove} rays ")
                + string.Join(" ", h.Select(x => x is { } y ? y.Distance.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) : "-")));
        bool moving = speed > 0.3f || HeldMove;
        var w = S.Region;
        var sim = S.Client?.Network.CurrentSim;

        // the surface underfoot: the higher of a prim's top and the ground
        if (!b.Sitting)
        {
            float terrain = w?.TerrainHeight(b.Pos.X, b.Pos.Y) ?? float.NegativeInfinity;
            float primTop = h[6] is { } under ? chest - under.Distance : float.NegativeInfinity;
            float floor = Math.Max(terrain, primTop);
            if (b.Feet - floor < 0.6f)
            {
                _surface = sim != null && sim.WaterHeight > floor + 0.15f ? "water"
                    : primTop >= terrain - 0.05f && h[6] is { } u && w != null && w.Prims.TryGetValue(u.LocalId, out var p) ? Material(p) : "ground";
                _surfaceAt = now;
            }
            // a drop or water a step and a half ahead (not riding over a border whose far side hasn't sent her seat: "Drop
            // ahead, 9 metres down." 30 m up)
            if (moving && !b.Flying && On && !SeatInDoubt(b))
            {
                var ahead = new Vector3(b.Pos.X, b.Pos.Y, 0) + Dir(moveYaw) * 1.5f;
                float aheadTerrain = w?.TerrainHeight(ahead.X, ahead.Y) ?? float.NegativeInfinity;
                float aheadPrim = h[7] is { } f ? chest - f.Distance : float.NegativeInfinity;
                float aheadFloor = Math.Max(aheadTerrain, aheadPrim);
                float drop = floor - aheadFloor;
                if (float.IsFinite(aheadFloor) && drop > 1.5f && now - _edgeAt > 4000)
                {
                    _edgeAt = now;
                    Cue("edges", CueSounds.Cue.Edge, $"Drop ahead, {Bearings.Metres(drop)} down.", b, moveYaw);
                }
                else if (sim != null && sim.WaterHeight > aheadFloor + 0.3f && sim.WaterHeight <= floor + 0.1f && now - _waterAt > 6000)
                {
                    _waterAt = now;
                    Cue("edges", CueSounds.Cue.Water, "Water ahead.", b, moveYaw);
                }
            }
        }

        // a warning before a bump (walking or driving)
        string cue = b.Sitting ? "vehicle" : "walls";
        var front = b.Sitting ? Nearer(InTheWay(h[0]), InTheWay(h[1])) : Nearer(h[0], h[1]);
        if (front is { Avatar: false } far && far.Distance > look) KnowName(far);
        if (b.Sitting) { if (moving) Approach(front, look, speed, cue, b, moveYaw, now); }
        else if (moving && On && front is { } hit && hit.Distance <= look)
        {
            var key = (hit.Avatar ? "a" : "p") + RootId(hit);
            if (key != _warnedKey || now - _warnedAt > 4000)
            {
                _warnedKey = key;
                _warnedAt = now;
                var name = Obstacle(hit);
                bool door = IsDoor(name);
                Cue(cue, door ? CueSounds.Cue.Door : CueSounds.Cue.Wall, $"{name}, {Bearings.Metres(hit.Distance)}.", b, moveYaw);
            }
            _clearSince = 0;
        }
        else if (_warnedKey != null)
        {
            // clear for a while: the same thing warns again when it's next ahead
            if (_clearSince == 0) _clearSince = now;
            else if (now - _clearSince > 1500) _warnedKey = null;
        }

        // openings and doors passed, on foot in walk mode
        if (On && !b.Sitting && speed > 0.5f)
        {
            double travelled = speed * 0.1;
            Pass(b, _left, Nearer(h[2], h[3]), +1, travelled, now);
            Pass(b, _right, Nearer(h[4], h[5]), -1, travelled, now);
        }
        else if (!moving) { _left.Closed = _right.Closed = false; }

        // driving: the speed said once it settles at a new one. A vehicle's reported velocity swings from update to update
        // (a train read 19, 6, 13, 8 metres a second three seconds apart), so it's the distance travelled over 2 s, said
        // after holding within 15% for 2 s, and only when it differs from the last said by 3 m/s and a third. Come to rest,
        // "Stopped." where the last said was 1 m/s or more, or, on a vehicle she drives herself, where it has gone 1.5 m/s
        // since the last said: her motorbike rolled to a stop at 2.5 m/s after "Stopped." had been said, nothing was, and
        // its engine's sound going on, she took it to be moving (Region 26); a crawl's pauses aren't said
        if (b.Sitting && TrackedSpeed(b, now) is float s)
        {
            _topSinceTold = MathF.Max(_topSinceTold, s);
            bool driven = SeatDriven && _convoy == null;
            if (Math.Abs(s - _settling) > Math.Max(1f, _settling * 0.15f)) { _settling = s; _settlingSince = now; }
            // (not while stopping it: the stop says "Stopped." itself)
            else if (now - _settlingSince > 2000 && now - _speedToldAt > 4000 && _vstop == null
                && (s < 0.3f ? _lastSpeedTold >= 1f || driven && _topSinceTold >= 1.5f : Math.Abs(s - _lastSpeedTold) > Math.Max(3f, _lastSpeedTold * 0.35f)))
            {
                if (s < 0.3f && _lastSpeedTold < 1f) Log($"stopped, having gone {_topSinceTold:0.0} m/s since the last speed said: said");
                _lastSpeedTold = s;
                _speedToldAt = now;
                _topSinceTold = 0;
                if (_set.WalkSpeed) ByItself(s < 0.3f ? "Stopped." : $"{SpeedWords(s)}.");
            }
        }
        // (not in a seated crossing's moment before the region has sent her seat: forgotten there, the same speed was said again
        // after each border, and a vehicle that stopped just over one wasn't said to have)
        else if (!b.Sitting && _track.Count > 0 && !SeatInDoubt(b)) { _track.Clear(); _lastSpeedTold = _settling = _topSinceTold = 0; }
    }

    /// <summary>Seated: a warning only for what the vehicle is closing on, at about its own speed, met for 0.4 s or more,
    /// each thing once in 4 s. On a train a straight ray from the seat meets the track's own pieces and guides ahead on
    /// every curve, staying about as far ahead as the track bends away (the blind tester's ride of one day had 157
    /// such warnings, "Atoll Railroad Section, 20 metres." five times in three seconds, two things taking turns); what's
    /// really in the way comes nearer as fast as the vehicle goes.</summary>
    void Approach(CollideHit? front, float look, float speed, string cue, Body b, float moveYaw, long now)
    {
        if (_ahead.Count > 0)
        {
            List<string>? gone = null;
            foreach (var (k, v) in _ahead) if (now - v.Seen > 1500) (gone ??= new()).Add(k);
            if (gone != null) foreach (var k in gone) _ahead.Remove(k);
        }
        if (front is not { } hit || hit.Distance > look * 2) return;
        var key = (hit.Avatar ? "a" : "p") + RootId(hit);
        if (!_ahead.TryGetValue(key, out var a)) { _ahead[key] = (hit.Distance, now, now, 0); return; }
        _ahead[key] = a with { Seen = now };
        float secs = (now - a.T0) / 1000f, closed = a.D0 - hit.Distance;
        if (hit.Distance > look || secs < 0.4f || closed < Math.Max(0.5f, speed * secs * 0.5f) || now - a.Warned < 4000) return;
        _ahead[key] = a with { Seen = now, Warned = now };
        var name = Obstacle(hit);
        var (side, sideSign) = SideOf(hit, moveYaw, _set.WalkDriveClock);
        Cue(cue, IsDoor(name) ? CueSounds.Cue.Door : CueSounds.Cue.Wall, $"{name}, {Bearings.Metres(hit.Distance)}{side}.", b, moveYaw + sideSign * MathF.PI / 4);
    }

    /// <summary>Which side of her heading a thing met straight ahead is on, from the way its surface faces: one facing her
    /// left is on her right, and the reverse; one facing her squarely, ahead. The blind tester's sled between cliffs heard "Tall Cliff, 4 metres." with nothing to say which way to steer, and asked for the side.</summary>
    /// As a clock (her suggestion, a setting): twelve for ahead, one or eleven for a face met at an angle, two or ten for one
    /// nearly along the way, as the thing then lies more to that side.
    static (string Words, int Sign) SideOf(CollideHit hit, float moveYaw, bool clock)
    {
        var n = new System.Numerics.Vector2(hit.Normal.X, hit.Normal.Y);
        if (n.Length() < 0.2f) return (clock ? ", twelve o'clock" : ", ahead", 0);   // (a floor's or roof's face, or an avatar's, which has none)
        n = System.Numerics.Vector2.Normalize(n);
        var fwd = new System.Numerics.Vector2(MathF.Cos(moveYaw), MathF.Sin(moveYaw));
        if (System.Numerics.Vector2.Dot(n, fwd) > 0) n = -n;   // (the face met from behind)
        float facingLeft = System.Numerics.Vector2.Dot(n, new System.Numerics.Vector2(-fwd.Y, fwd.X));
        if (clock)
            return facingLeft > 0.75f ? (", two o'clock", -1) : facingLeft > 0.35f ? (", one o'clock", -1)
                : facingLeft < -0.75f ? (", ten o'clock", 1) : facingLeft < -0.35f ? (", eleven o'clock", 1) : (", twelve o'clock", 0);
        return facingLeft > 0.35f ? (", on the right", -1) : facingLeft < -0.35f ? (", on the left", 1) : (", ahead", 0);
    }

    readonly Queue<(long T, Vector3 P)> _track = new();
    float _settling;
    long _settlingSince;

    /// <summary>Ground speed over the last 2 s from global positions (a region crossing doesn't jump), once there's 1 s of track.</summary>
    float? TrackedSpeed(Body b, long now)
    {
        var g = new Vector3((b.Region >> 32) + b.Pos.X, (b.Region & 0xFFFFFFFF) + b.Pos.Y, 0);
        _track.Enqueue((now, g));
        while (now - _track.Peek().T > 2000) _track.Dequeue();
        var (t0, p0) = _track.Peek();
        if (now - t0 < 1000) return null;
        return Vector3.Distance(g, p0) * 1000f / (now - t0);
    }

    void Pass(Body b, Side s, CollideHit? hit, int side, double travelled, long now)
    {
        double d = hit?.Distance ?? double.PositiveInfinity;
        string where = side > 0 ? "left" : "right";
        float yaw = b.Yaw + side * MathF.PI / 2;
        if (hit is { Avatar: false } dh && dh.Distance < 3)
        {
            var name = Obstacle(dh);
            uint root = RootId(dh);
            if (IsDoor(name) && (!_doorsTold.TryGetValue(root, out var at) || now - at > 30_000))
            {
                _doorsTold[root] = now;
                Cue("openings", CueSounds.Cue.Door, $"{name} on the {where}.", b, yaw);
            }
        }
        if (d < 3.0)
        {
            if (!s.Closed) { s.Closed = true; s.ClosedFor = 0; }
            else s.ClosedFor += travelled;
        }
        else if (d > 4.5)
        {
            if (s.Closed && s.ClosedFor >= 1.0 && now - s.ToldAt > 1500)
            {
                s.ToldAt = now;
                Cue("openings", CueSounds.Cue.Opening, $"Opening on the {where}.", b, yaw);
            }
            s.Closed = false;
        }
    }

    uint RootId(CollideHit h)
    {
        if (h.Avatar || S.Region is not { } w || !w.Prims.TryGetValue(h.LocalId, out var p)) return h.LocalId;
        return S.Objects.RootOf(w, p).LocalID;
    }

    static readonly HashSet<string> Unnamed = new(StringComparer.OrdinalIgnoreCase) { "", "Object", "Primitive", "Prim", "Mesh" };

    /// <summary>What a ray met, in a word or a name: the person's name, the part's or the object's own name where it has
    /// one, else "Wall" for something upright and "Something" otherwise.</summary>
    string Obstacle(CollideHit h)
    {
        if (h.Avatar) return S.Region is { } w && w.Avatars.TryGetValue(h.LocalId, out var av) && av.Name is { Length: > 0 } n ? n : "Someone";
        return KnowName(h) ?? (MathF.Abs(h.Normal.Z) < 0.5f ? "Wall" : "Something");
    }

    /// <summary>The part's or its object's own name, else null, its names asked for (once).</summary>
    string? KnowName(CollideHit h)
    {
        var w = S.Region;
        if (w == null || !w.Prims.TryGetValue(h.LocalId, out var p)) return null;
        if (p.Properties?.Name is { } own && !Unnamed.Contains(own.Trim())) return own.Trim();
        var root = S.Objects.RootOf(w, p);
        if (root.Properties?.Name is { } rn && !Unnamed.Contains(rn.Trim())) return rn.Trim();
        RequestNames(w, p, root);
        return null;
    }

    readonly Dictionary<(ulong Region, uint Local), long> _askedNames = new();
    const long AskNamesAgain = 30_000;

    /// <summary>Names aren't sent with objects: asked for what the rays meet (the part and its object), so the next
    /// warning can use them; again 30 s on where they still haven't come. (Asked once a session by local id alone, a door
    /// whose region was slow to answer, or sent again as she came back to it, or with a local id something in another
    /// region had had, stayed "Wall".)</summary>
    void RequestNames(Sojourn.Core.World.RegionWorld w, Primitive part, Primitive root)
    {
        if (part.Properties != null && root.Properties != null) return;   // (known, and it has no name of its own)
        long now = Environment.TickCount64;
        if (_askedNames.TryGetValue((w.Handle, part.LocalID), out var at) && now - at < AskNamesAgain) return;
        if (_askedNames.Count > 4000) _askedNames.Clear();
        _askedNames[(w.Handle, part.LocalID)] = now;
        Log($"names asked for {part.LocalID} (root {root.LocalID})");
        var both = part.LocalID == root.LocalID ? new[] { root } : new[] { part, root };
        _ = S.Objects.FetchAsync(w, both, TimeSpan.FromSeconds(3), CancellationToken.None);
    }

    static bool IsDoor(string name) => name.Contains("door", StringComparison.OrdinalIgnoreCase) || name.Contains("gate", StringComparison.OrdinalIgnoreCase);

    internal static string SpeedWords(float speed) => $"{(speed < 1 ? Bearings.MetresTenths(speed) : Bearings.Metres(speed))} a second";
}
