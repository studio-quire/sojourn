using System.Globalization;
using LibreMetaverse;
using LQuaternion = LibreMetaverse.Quaternion;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

namespace Sojourn.Access.Walk;

/// <summary>
/// A card's points out on open water, on foot: flown to, just over the surface. The region walks an avatar along the
/// bottom, and on the blind tester's trail by the Fae Crossing that took her 19 m down into the wall of a house on the seabed,
/// twice, with no way on from it. Up as the first such point comes, down again at the first with land or a
/// floor at it; begun while she's flying, every point's flown to and landing is left to her.
/// By our own keys, not the region's autopilot: that flies at 16 m/s on Second Life, went 12 m up as it set off and swung past
/// the point by 6 to 11 m each way without coming to rest (that same place, our own account, the same evening).
/// Claude Opus 5.6.
/// </summary>
public sealed partial class WalkMode
{
    // Open water: at least this deep; the point within these over or under the surface; flown this far over it (her middle)
    const float LegDeep = 1.5f, LegOverSurface = 1.2f, LegUnderSurface = 2.5f, LegOverWater = 1.5f;
    // The flight: there within this across; its fastest; how far on she's taken to go at a speed once the key's let go (s, learned
    // between these); climbed in place first where the point's height is over hers by this; how much higher each time something holds her
    const float LegFlyThere = 2f, LegFlyFast = 12f, LegCoastLeast = 0.4f, LegCoastMost = 2f, LegClimbFirst = 3f, LegOver = 6f;
    float _legCoast = 1f;
    bool _legFlown;   // taken up by a leg, so its to land
    long _noFlySaid;

    /// <summary>The water's height at a point of this region's metres (or over its edge) that lies by the surface of open
    /// water, with nothing there to stand on; else null, as where the ground there isn't known yet.</summary>
    async Task<float?> OpenWaterAsync(Vector3 at)
    {
        if (GroundPast(at.X, at.Y) is not { } bottom || RegionPast(at) is not { } region || S.Client is not { } c) return null;
        if (c.Network.Simulators.ToArray().FirstOrDefault(s => s.Handle == region)?.WaterHeight is not { } water) return null;
        if (water - bottom < LegDeep || at.Z > water + LegOverSurface || at.Z < water - LegUnderSurface) return null;
        float top = water + 2.5f;
        if (await _rays.CollideManyAsync([(new Vector3(at.X, at.Y, top), -Vector3.UnitZ, top - (water - 1.2f))]) is not { } got) return null;
        return got.Hits[0] is { Avatar: false } ? null : water;
    }

    /// <summary>Whether there's something to come down on under her: land, or a floor out of the water. False too where the ground
    /// isn't known yet, just over a border (told to land by the last region's metres, our own account sank 20 m).</summary>
    async Task<bool> LegFootingAsync()
    {
        for (int i = 0; i < 10; i++, await Task.Delay(500))
        {
            if (Me() is not { } b || S.Region?.Simulator?.WaterHeight is not { } water || GroundAt(b.Pos.X, b.Pos.Y) is not { } ground) continue;
            if (water - ground < LegDeep) return true;
            float down = b.Pos.Z - (water - 1.2f);
            if (down <= 0 || await _rays.CollideManyAsync([(b.Pos, -Vector3.UnitZ, down)]) is not { } got) return false;
            if (got.Hits[0] is { Avatar: false }) return true;
            if (Environment.TickCount64 - S.RegionSince > 10_000) return false;   // (a deck there may only not have come yet)
        }
        return false;
    }

    /// <summary>A point's on open water, as far as is known.</summary>
    async Task<bool> LegWetAsync(Waypoint p)
    {
        if (Me() is not { } b || p.Z is not { } z) return false;
        Utils.LongToUInts(b.Region, out var gx, out var gy);
        return await OpenWaterAsync(new((float)(p.X - gx), (float)(p.Y - gy), z)) != null;
    }

    /// <summary>How the leg goes to a point: null, walked; else flown, at this height. Takes her up when it has to.</summary>
    async Task<float?> LegFlownAsync(Vector3 to)
    {
        if (S.Client is not { } c || Me() is not { Sitting: false } b) return null;
        var water = await OpenWaterAsync(to);
        if (b.Flying) return water is { } w ? MathF.Max(to.Z, w + LegOverWater) : to.Z + 1;
        if (water is not { } surface) return null;
        if (Sojourn.Session.Map.Where.Now(S) is { NoFly: true })
        {
            LegLog("open water at the next point, and no flying here");
            if (Environment.TickCount64 - _noFlySaid > 60_000) LegSay("The next point is out on open water, and flying isn't allowed here, so this may go along the bottom.");
            _noFlySaid = Environment.TickCount64;
            return null;
        }
        LegSay("Open water: flying you over it.");
        c.Self.Fly(true);
        c.Self.Movement.Fly = true;
        _legFlown = true;
        return MathF.Max(to.Z, surface + LegOverWater);
    }

    /// <summary>Flown to a point (the grid's metres) at a height: true there, false held up by something, null ended. Forward is let go
    /// as far before it as she's been seen to go on; something in the way is gone over, higher each time.</summary>
    async Task<bool?> LegFlyAsync(LegRun l, Vector2 to, float height, string what)
    {
        if (S.Client is not { } c || Me() is not { } b0) return null;
        var mv = c.Self.Movement;
        float over = 0, best = float.PositiveInfinity, fastest = 0;
        long start = Environment.TickCount64, nearerAt = start, sentAt = 0;
        long most = 30_000 + (long)(1000 * Vector2.Distance(Global(b0), to) / 3);
        (Vector2 At, float Speed)? letGo = null;
        if (_set.WalkEveryStep) LegSay($"Flying {Bearings.Metres(Vector2.Distance(Global(b0), to))} to {what}.");
        string ended = "ended";
        bool? got = null;
        try
        {
            while (true)
            {
                await Task.Delay(50);
                long now = Environment.TickCount64;
                if (_leg != l && l.Next < l.Points.Count || l.Halt || l.Rewalk) break;
                if (Me() is not { } b) { if (now - nearerAt > 10_000) break; continue; }   // (between regions a moment)
                if (b.Sitting || !b.Flying) { ended = "no longer flying"; break; }
                var away = to - Global(b);
                float off = away.Length(), speed = new Vector2(b.Vel.X, b.Vel.Y).Length(), up = height + over - b.Pos.Z;
                fastest = MathF.Max(fastest, speed);
                if (off < best - 0.5f) (best, nearerAt) = (off, now);
                if (MathF.Abs(up) > 1.5f && MathF.Abs(b.Vel.Z) > 0.5f) nearerAt = Math.Max(nearerAt, now - 1000);   // (going up or down to its height first)
                if (off <= LegFlyThere && speed < 1.5f) { (got, ended) = (true, "there"); break; }
                if (now - nearerAt > 4000)
                {
                    if (over >= 3 * LegOver) { (got, ended) = (false, "held up"); break; }
                    over += LegOver;
                    nearerAt = now;
                    LegLog(Inv($"no nearer in the air for 4 s, {off:0} m off at {b.Pos.X:0.0},{b.Pos.Y:0.0},{b.Pos.Z:0.0}: {LegOver:0} m higher"));
                }
                if (now - start > most) { (got, ended) = (false, "took too long"); break; }
                // how far she went on after the key was let go, once she's as good as stopped
                if (letGo is { } was && speed < 0.5f)
                {
                    if (was.Speed > 3) _legCoast = Math.Clamp((_legCoast + Vector2.Distance(was.At, Global(b)) / was.Speed) / 2, LegCoastLeast, LegCoastMost);
                    letGo = null;
                }
                bool climb = up > LegClimbFirst;
                float toward = off > 0.1f ? Vector2.Dot(new Vector2(b.Vel.X, b.Vel.Y), away / off) : 0;
                bool press = !climb && off > 1.2f && toward < LegFlyFast && off - toward * _legCoast > 0.5f && (off > 8 || toward < 3);
                if (mv.AtPos && !press && !climb) letGo = (Global(b), speed);
                else if (press) letGo = null;
                bool high = up < -1 && b.Vel.Z > -4, low = up > 0.7f && b.Vel.Z < (up > 4 ? 12 : 2);
                float yaw = off > 1 ? MathF.Atan2(away.Y, away.X) : b.Yaw;
                bool changed = mv.AtPos != press || mv.UpPos != low || mv.UpNeg != high;
                (mv.AtPos, mv.UpPos, mv.UpNeg, mv.FastAt, mv.FastUp) = (press, low, high, press && off > 25, low && up > 8);
                mv.BodyRotation = mv.HeadRotation = LQuaternion.CreateFromAxisAngle(LibreMetaverse.Vector3.UnitZ, yaw);
                if (changed || now - sentAt > 100) { mv.SendUpdate(changed); sentAt = now; }
            }
        }
        finally
        {
            mv.AtPos = mv.UpPos = mv.UpNeg = mv.FastAt = mv.FastUp = false;
            mv.SendUpdate(true);
        }
        var at = Me();
        LegLog(Inv($"flown: {ended} after {(Environment.TickCount64 - start) / 1000.0:0.0} s, {(at is { } e ? Vector2.Distance(Global(e), to) : 0):0.0} m off, {at?.Pos.Z:0.0} up for {height:0.0}, at most {fastest:0.0} m/s; goes on {_legCoast:0.00} s let go"));
        return got;
    }

    /// <summary>Down again, at a point with something to stand on.</summary>
    async Task LegDownAsync()
    {
        if (!_legFlown || S.Client is not { } c) return;
        _legFlown = false;
        c.Self.Fly(false);
        c.Self.Movement.Fly = false;
        float from = Me()?.Pos.Z ?? 0;
        for (int i = 0; i < 20; i++)
        {
            await Task.Delay(200);
            if (i > 1 && MathF.Abs(c.Self.Velocity.Z) < 0.2f) break;
        }
        LegLog(Inv($"down again, from {from:0.0} to {Me()?.Pos.Z:0.0} m"));
    }

    /// <summary>The walking over while she's still up from it.</summary>
    void LegStillUp()
    {
        if (!_legFlown) return;
        _legFlown = false;
        if (S.Client?.Self.Movement.Fly == true) ByItself("You're still flying: Home in walk mode lands you.", history: false);
    }
}
