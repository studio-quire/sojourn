using Sojourn.Core.World;
using System.Globalization;
using System.Text.Json.Nodes;
using LibreMetaverse;
using Microsoft.Extensions.Logging;
using Sojourn.Access.Walk;

namespace Sojourn.Access;

/// <summary>
/// //face from a vehicle's seat turns the vehicle, as a sighted driver turns theirs round with the editor's rotation ring.
/// Most vehicles don't turn standing still, and one always rezzes facing the way it was taken: a tester's scooter
/// faced east each time, whichever way was wanted. It goes by the seat's own facing, so it's right whichever way a vehicle's root points. Only one the
/// person has the wheel of, theirs to move, standing still. Written by Claude Opus 5.6.
/// </summary>
public sealed partial class Commands
{
    /// <summary>A rotation turned about the vertical by so many degrees, plus counter-clockwise seen from above.</summary>
    internal static JsonArray TurnedBy(Quaternion rot, double degrees)
    {
        var q = Quaternion.Normalize(rot.In(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)(degrees * Math.PI / 180))));
        return new JsonArray((double)q.X, (double)q.Y, (double)q.Z, (double)q.W);
    }

    /// <summary>Seated: the vehicle turned, or why not, said. False when standing, for the person to turn themselves.</summary>
    async Task<bool> FaceSeatAsync(double compass, string to)
    {
        if (WalkMode is not { } walk || walk.Me() is not { Sitting: true } b || _s.Region is not { } w || _ops.Client is not { } c) return false;
        var av = w.AvatarById(c.Self.AgentID);
        uint on = av is { ParentID: not 0 } ? av.ParentID : c.Self.SittingOn;
        var seat = b.SeatName ?? "your seat";
        if (!w.Prims.TryGetValue(on, out var part)) { _say($"You're sitting on {seat}, so you face the way it does."); return true; }
        var root = _s.Objects.RootOf(w, part);
        bool mine = (_s.State.PrimFlagsOf(root) & (PrimFlags.ObjectMove | PrimFlags.ObjectYouOwner)) != 0;
        var no = walk.SeatRunsItsOwnWay ? $"{seat} isn't steered, so it can't be turned this way."
            : !walk.SeatDriven ? $"You're sitting on {seat}, so you face the way it does.{(mine ? " To turn it: Alt+7, its Move, then facing west, or whichever way." : "")}"
            : walk.SteersNow ? $"I'm steering {seat}. Take the wheel with an arrow key first, then turn it."
            : new System.Numerics.Vector2(b.Vel.X, b.Vel.Y).Length() > 0.5f ? $"{seat} is moving. Stop it first, then turn it."
            : !mine ? $"{seat} isn't yours, so only its owner can turn it standing still." : null;
        if (no != null) { _say(char.ToUpperInvariant(no[0]) + no[1..]); return true; }

        double from = Heading(b), by = Off(Bearings.Norm(from - compass));
        var args = new JsonObject { ["id"] = root.ID.ToString(), ["rot"] = TurnedBy(w.RegionRotation(root), by) };
        float lift = Lift(w, root, av == null ? 0 : Tilt(w.RegionRotation(av)), by);
        if (lift > 0) args["pos"] = new JsonArray((double)w.RegionPosition(root).X, (double)w.RegionPosition(root).Y, (double)w.RegionPosition(root).Z + lift);
        var r = await _ops.DoAsync("TesselBuild", "modify", args);
        double now = from;
        if (PersonOps.Error(r) is { } e) { _say($"Can't turn {seat}: {e}"); return true; }
        for (int i = 0; i < 25 && Math.Abs(Off(now - compass)) > 5; i++)
        {
            await Task.Delay(100);
            if (walk.Me() is not { Sitting: true } n) { _say($"You're not on {seat} any more."); return true; }
            now = Heading(n);
        }
        _s.Log.LogInformation("seat turned: {Seat} by //face, from {From} to {To} asked, {Now} after (Second Life's degrees), lifted {Lift:0.00} m", seat,
            Bearings.ToSl(from), Bearings.ToSl(compass), Bearings.ToSl(now), lift);
        bool turned = Math.Abs(Off(now - compass)) <= 15;
        _say(turned ? to.Length > 0 ? $"{seat} turned. Facing{to}, to the {Bearings.Point(now)}." : $"{seat} turned. Facing {Bearings.Point(now)}, {Bearings.ToSl(now)} degrees."
            : $"{seat} didn't turn that far: it's facing {Bearings.Point(now)}, {Bearings.ToSl(now)} degrees.");
        return true;

        // turned on a slope with its tilt kept, its nose would go into the hill and the ground push it back (the test's car,
        // 12 degrees up, came round 45 of 90): raised by what its ends would sink, and it settles
        float Lift(RegionWorld w, Primitive root, double tilt, double by)
        {
            if (tilt < 2 * Math.PI / 180) return 0;
            var at = w.RegionPosition(root);
            double reach = _s.Objects.Linkset(w, root).Max(p => Vector3.Distance(w.RegionPosition(p), at) + p.Scale.Length() / 2);
            return (float)Math.Min(2, 2 * Math.Min(reach, 6) * Math.Sin(tilt) * Math.Sin(Math.Abs(by) * Math.PI / 360) + 0.05);
        }

        static double Tilt(Quaternion q) => Math.Acos(Math.Clamp((Vector3.UnitZ * q).Z, -1, 1));
        static double Heading(WalkMode.Body b) => Bearings.FromSl(b.Yaw * 180 / Math.PI);
        static double Off(double d) => (d % 360 + 540) % 360 - 180;
    }
}
