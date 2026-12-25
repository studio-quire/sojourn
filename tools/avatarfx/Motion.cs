// `check`'s part on time: what must go on evenly however long it's been going (loops, spins, rides) and however the
// region's dilation wavers. Written by Claude Opus 5.6, 2026-12-24, after each of these was found broken.
using System.Diagnostics;
using System.Reflection;
using System.Text;
using LibreMetaverse;
using Sojourn.Render.Bodies;
using Sojourn.Render.World;
using V3 = System.Numerics.Vector3;

static partial class Tool
{
    static void CheckMotion(CharacterData cd, Action<bool, string> ok)
    {
        var sk = cd.Skeleton;
        var shape = new BodyShape(cd, null);
        int elbow = sk["mElbowRight"];

        // how far a 4 s loop's elbow swings over 8 s, this long after the loop began
        float Swing(double after, bool firstLook)
        {
            var lib = new MotionLibrary(sk);
            var src = new MadeAssets(ElbowLoop);
            const double now = 1000;
            var an = new AvatarAnimator(now);
            if (!firstLook) an.Sync(new List<Animation>(), now);
            an.Sync(new List<Animation> { new() { AnimationID = UUID.Random(), AnimationSequence = 1 } }, now);
            var pose = new SkeletonPose(sk);
            int pending = 1;
            for (int i = 0; i < 400 && pending > 0; i++) { pending = 0; an.Evaluate(shape, pose, lib, src, now, ref pending); Thread.Sleep(5); }
            float lo = float.MaxValue, hi = float.MinValue;
            for (double t = now + after; t < now + after + 8; t += 0.05)
            {
                an.Evaluate(shape, pose, lib, src, t, ref pending);
                (lo, hi) = (MathF.Min(lo, pose.Rot[elbow].X), MathF.Max(hi, pose.Rot[elbow].X));
            }
            return hi - lo;
        }
        ok(Swing(1, false) > 0.6f, "loops: one just begun moves");
        ok(Swing(1, true) > 0.6f, "loops: one already playing when the avatar is first seen moves");
        ok(Swing(3700, false) > 0.6f && Swing(40 * 3600, false) > 0.6f, "loops: one begun over an hour ago moves, and 40 hours ago");

        {
            var lib = new MotionLibrary(sk);
            int n = 0;
            var src = new MadeAssets(() => n++ == 0 ? throw new HttpRequestException("connection reset") : ElbowLoop());
            var id = UUID.Random();
            var clock = Stopwatch.StartNew();
            KeyframeMotion? m = null;
            while (m == null && clock.Elapsed.TotalSeconds < 7) { m = lib.Get(id, src, out _); Thread.Sleep(50); }
            ok(m != null, "loops: an animation whose first download threw is asked for again");
        }

        // moving prims: the largest departure from an even step, over frames made up at 90 Hz. from: when the frames begin
        // (s after the prim's only update); quiet: when the region was last heard from (null: all along)
        (float Worst, float Total) Steps(Primitive prim, double from, double seconds, float waver, double? heardAgainAt, Func<(V3 Pos, System.Numerics.Quaternion Rot), float> read, float step, bool angle)
        {
            const ulong region = 1;
            long hz = Stopwatch.Frequency, t0 = Stopwatch.GetTimestamp();
            var ms = new MotionSmoother();
            var heard = (Dictionary<ulong, long>)typeof(MotionSmoother).GetField("_heard", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(ms)!;
            var rng = new Random(3);
            ms.BeginFrame(t0);
            heard[region] = t0;
            ms.Prim(prim, region);
            float worst = 0, total = 0, last = float.NaN;
            for (int i = 0; i < seconds * 90; i++)
            {
                long at = t0 + (long)((from + i / 90.0) * hz);
                if (heardAgainAt == null || i == (int)(heardAgainAt * 90)) heard[region] = at;
                ms.BeginFrame(at);
                float v = read(ms.Prim(prim, region, 1 - waver * rng.NextSingle()));
                if (!float.IsNaN(last))
                {
                    float d = angle ? MathF.IEEERemainder(v - last, MathF.Tau) : v - last;
                    worst = MathF.Max(worst, MathF.Abs(d - step));
                    total += d;
                }
                last = v;
            }
            return (worst, total);
        }
        static float Yaw((V3 Pos, System.Numerics.Quaternion Rot) p) { var f = V3.Transform(V3.UnitX, p.Rot); return MathF.Atan2(f.Y, f.X); }
        static Primitive At(float x) => new() { ID = UUID.Random(), LocalID = 5, Position = new(x, 128, 25), Rotation = LibreMetaverse.Quaternion.Identity };

        var spinner = At(128);
        spinner.AngularVelocity = new(0, 0, 0.5f);
        var (off, _) = Steps(spinner, 600, 5, 0.005f, null, Yaw, 0.5f / 90, true);
        ok(off < 0.001f, $"spins: even ten minutes on while dilation wavers by half a percent (at most {off:F4} rad a frame off)");
        var (still, turned) = Steps(spinner, 0, 30, 0, 20, Yaw, 0.5f / 90, true);
        ok(still < 0.001f && turned > 14.5f, $"spins: go on where nothing is heard from the region (turned {turned:F1} of 15 rad)");
        var ride = At(20);
        ride.Velocity = new(10, 0, 0);
        var (jerk, _) = Steps(ride, 5, 5, 0.005f, null, p => p.Pos.X, 10 / 90f, false);
        ok(jerk < 0.005f, $"rides: even at 10 m/s five to ten seconds after the update while dilation wavers (at most {jerk * 100:F2} cm a frame off)");

        // a frame of ours that took ten seconds (a stall, not the region's), which the region is found to have spoken in
        // only after it: the ride is where the region has it, not left behind until its next update
        float Behind(double before, double gap)
        {
            const ulong region = 1;
            long hz = Stopwatch.Frequency, t0 = Stopwatch.GetTimestamp();
            var ms = new MotionSmoother();
            var heard = (Dictionary<ulong, long>)typeof(MotionSmoother).GetField("_heard", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(ms)!;
            var prim = At(20);
            prim.Velocity = new(10, 0, 0);
            double t = 0;
            float x = 0;
            void Frame() { long at = t0 + (long)(t * hz); ms.BeginFrame(at); x = ms.Prim(prim, region).Pos.X; heard[region] = at; }
            for (; t < before; t += 1 / 90.0) Frame();
            t += gap;
            for (int i = 0; i < 9; i++, t += 1 / 90.0) Frame();
            return MathF.Abs(20 + 10 * (float)(t - 1 / 90.0) - x);
        }
        float behind = Behind(1, 10);
        ok(behind < 0.2f, $"rides: where the region has them after a frame of ours that took ten seconds ({behind:F2} m off)");

        // the headset off for ten minutes (no frames; the scene kept current), and something set spinning just before it's back
        {
            long hz = Stopwatch.Frequency, t0 = Stopwatch.GetTimestamp();
            var ms = new MotionSmoother();
            var other = At(100);
            other.AngularVelocity = new(0, 0, 0.5f);
            var late = At(128);
            late.AngularVelocity = new(0, 0, 0.5f);
            ms.BeginFrame(t0 - 600 * hz);
            ms.Prim(other, 1, 1);
            ms.Prim(late, 1, 1);   // (really now, by its own clock)
            long back = Stopwatch.GetTimestamp();
            ms.BeginFrame(back);
            float a0 = Yaw(ms.Prim(late, 1, 0.98f));
            ms.BeginFrame(back + hz);
            float turn = Yaw(ms.Prim(late, 1, 0.98f)) - a0;
            ok(MathF.Abs(turn - 0.49f) < 0.02f, $"spins: one begun while the headset was off turns as it's back on ({turn:F2} of 0.49 rad in its first second)");
        }
    }

    /// <summary>A 4 s loop: the right elbow a quarter turn about X and back.</summary>
    static byte[] ElbowLoop()
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        void Name(string s) { w.Write(Encoding.ASCII.GetBytes(s)); w.Write((byte)0); }
        w.Write((ushort)1); w.Write((ushort)0);   // version
        w.Write(4); w.Write(4f); Name("");        // priority, duration, no expression
        w.Write(0f); w.Write(4f); w.Write(1);     // the loop: all of it
        w.Write(0f); w.Write(0f); w.Write(0u);    // no easing, no hand pose
        w.Write(1u);
        Name("mElbowRight");
        w.Write(4); w.Write(3);
        foreach (var (at, x) in new[] { (0f, 0f), (0.5f, 0.7071f), (1f, 0f) })
        {
            w.Write((ushort)(at * 65535)); w.Write((ushort)((x + 1) / 2 * 65535)); w.Write((ushort)32768); w.Write((ushort)32768);
        }
        w.Write(0);   // no positions
        w.Write(0);   // no constraints
        return ms.ToArray();
    }

    sealed class MadeAssets(Func<byte[]?> animation) : IAssetSource
    {
        public Task<byte[]?> GetTextureAsync(UUID id, CancellationToken ct) => Task.FromResult<byte[]?>(null);
        public Task<byte[]?> GetMeshAsync(UUID id, CancellationToken ct) => Task.FromResult<byte[]?>(null);
        public Task<byte[]?> GetAssetAsync(UUID id, AssetType type, CancellationToken ct) => Task.Run(animation);
    }
}
