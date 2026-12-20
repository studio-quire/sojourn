// tools/routecheck: a route played backwards (src/Sojourn.Access/Walk/RouteReverse.cs) over routes the recorder writes
// (RouteRecorder.LinesOf) and a few written by hand. Exit code: the number of failed checks. With a path: that route
// printed backwards. Written by Claude Opus 5.5, 2026-12-16.
using System.Globalization;
using LibreMetaverse;
using Sojourn.Access.Walk;
using K = Sojourn.Access.Walk.RouteRecorder.Kind;
using Step = Sojourn.Access.Walk.RouteRecorder.Step;
using V3 = System.Numerics.Vector3;

// the regions: Atelier, Atelier East (east of it), Concinna and Region 28 (Region 28 south of Concinna), Bay City and Bay City
// East somewhere else
const uint AX = 256000, AY = 256000, CX = 262144, CY = 262144, BX = 300032, BY = 300032;
var regions = new Dictionary<(string, int, int), string>
{
    [("Atelier", 1, 0)] = "Atelier East", [("Concinna", 0, -1)] = "Region 28", [("Bay City", 1, 0)] = "Bay City East",
};
RouteReverse.RegionNamer namer = (r, e, n) => Task.FromResult(regions.TryGetValue((r, e, n), out var name) ? name : null);

if (args.Length > 0)
{
    var r = await RouteReverse.ReverseAsync(File.ReadAllLines(args[0]).Where(l => l.Trim().Length > 0).ToList(), (_, _, _) => Task.FromResult<string?>(null));
    Console.WriteLine(r.Lines != null ? string.Join("\n", r.Lines) : $"Can't be played backwards: {r.Why}");
    return 0;
}

int failed = 0;
void Check(string what, bool ok, string detail = "")
{
    Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}{(ok || detail.Length == 0 ? "" : $"\n     {detail}")}");
    if (!ok) failed++;
}

ulong A = Utils.UIntsToLong(AX, AY), AE = Utils.UIntsToLong(AX + 256, AY);
ulong Con = Utils.UIntsToLong(CX, CY), Spo = Utils.UIntsToLong(CX, CY - 256);
ulong Bay = Utils.UIntsToLong(BX, BY), BayE = Utils.UIntsToLong(BX + 256, BY);
string NameOf(ulong h) => h == A ? "Atelier" : h == AE ? "Atelier East" : h == Con ? "Concinna" : h == Spo ? "Region 28" : h == Bay ? "Bay City" : "Bay City East";
Step S(K kind, ulong region, float x, float y, float z, string? text = null, int secs = 0, DriveTrack? track = null) =>
    new(kind, region, NameOf(region), new V3(x, y, z), text, secs, null, track);
Step Go(ulong r, float x, float y, float z) => S(K.Go, r, x, y, z);
(double X, double Y) G(ulong r, double x, double y) { Utils.LongToUInts(r, out var gx, out var gy); return (gx + x, gy + y); }
(double X, double Y) Corner(ulong r) => G(r, 0, 0);

string Show(IEnumerable<string> lines) => string.Join(" | ", lines.Select(l => l.Length > 90 ? l[..90] + "..." : l));
// the places a route's lines go to (walks, teleports, drives' ends), in the grid's metres, read from its start's corner
List<(double X, double Y, float? Z, RouteRecorder.Kind Kind)> PlacesOf(IReadOnlyList<string> lines, ulong start)
{
    var (cx, cy) = Corner(start);
    var p = RouteReverse.Parse(lines, cx, cy);
    if (p.Why != null) throw new Exception(p.Why);
    return p.Places.Where(q => q.By != RouteReverse.By.Start)
        .Select(q => (q.X, q.Y, q.Z, q.By switch { RouteReverse.By.Walk => K.Go, RouteReverse.By.Teleport => K.Teleport, _ => K.Drive })).ToList();
}
bool Near((double X, double Y) a, (double X, double Y) b, double within = 0.11) => Math.Abs(a.X - b.X) <= within && Math.Abs(a.Y - b.Y) <= within;
string Pt((double X, double Y) a) => string.Create(CultureInfo.InvariantCulture, $"{a.X % 100000:0.0},{a.Y % 100000:0.0}");
async Task<RouteReverse.Result> Back(List<string> lines) => await RouteReverse.ReverseAsync(lines, namer);

// --- 1. a walk across a border, and a level change ---------------------------------------------------------------
{
    var steps = new List<Step>
    {
        Go(A, 200, 100, 22), Go(A, 230, 100, 22), Go(A, 255.5f, 100, 22), Go(AE, 0.5f, 100, 22), Go(AE, 40, 120, 25.5f),
        Go(AE, 80, 120, 25.6f),
    };
    var fwd = RouteRecorder.LinesOf(steps);
    var places = PlacesOf(fwd, A);
    var want = steps.Select(s => G(s.Region, s.Pos.X, s.Pos.Y)).ToList();
    Check("1. a walk over a border read back to the places the recorder kept", places.Count == want.Count && places.Zip(want).All(x => Near((x.First.X, x.First.Y), x.Second)),
          Show(fwd));
    var back = await Back(fwd);
    Check("1. turned round", back.Lines != null, back.Why ?? "");
    if (back.Lines != null)
    {
        var bp = PlacesOf(back.Lines, AE);
        var rev = Enumerable.Reverse(want).ToList();
        Check("1. backwards it walks the same places from the last to the first", bp.Count == rev.Count && bp.Zip(rev).All(x => Near((x.First.X, x.First.Y), x.Second)),
              Show(back.Lines) + " / " + string.Join(" ", bp.Select(q => Pt((q.X, q.Y)))));
        Check("1. its first line says where it starts: Atelier East, by the map", back.Lines[0] == "Starts in Atelier East, at 80, 120, 26.", back.Lines[0]);
        Check("1. the point before the step up written with its height going back, the step down: 22", back.Lines.Any(l => l == "//go xyz 0.5,100,22")
              && back.Lines.Count(l => l.Count(c => c == ',') == 2) == 1, Show(back.Lines));
        // turned round again: the same lines as forward, but for the start (the recorder's start line has its point)
        var again = await Back(back.Lines);
        var ap = again.Lines != null ? PlacesOf(again.Lines, A) : new();
        Check("1. turned round twice, the same places as the route", ap.Count == want.Count && ap.Zip(want).All(x => Near((x.First.X, x.First.Y), x.Second)),
              again.Why ?? Show(again.Lines!));
    }
}

// --- 2. an old route: a point kept just past a border, in the frame of the region left (through 0.1.0.1527) ----------
{
    // walking south from Concinna into Region 28: the edge kept at y -0.4 in Concinna's frame, the next point (Region 28's 253)
    // written in Concinna's as -3, as her Home to Club route's step 10 and 11 were
    var steps = new List<Step>
    {
        Go(Con, 70, 60, 30), Go(Con, 70, 20, 30), Go(Con, 69.8f, -0.4f, 30), Go(Spo, 67.3f, 253, 30), Go(Spo, 67, 200, 30), Go(Spo, 120, 200, 30),
    };
    var fwd = RouteRecorder.LinesOf(steps);
    // (the recorder then kept the frame on Concinna for the step after the edge: written by hand so, as LinesOf now does
    // the same for a step whose Region is Concinna)
    var places = PlacesOf(fwd, Con);
    var want = steps.Select(s => G(s.Region, s.Pos.X, s.Pos.Y)).ToList();
    Check("2. an old route's edge point past the border read as the player reads it", places.Count == want.Count && places.Zip(want).All(x => Near((x.First.X, x.First.Y), x.Second)),
          Show(fwd) + " / " + string.Join(" ", places.Select(q => Pt((q.X, q.Y)))));
    var back = await Back(fwd);
    if (back.Lines == null) Check("2. turned round", false, back.Why ?? "");
    else
    {
        var bp = PlacesOf(back.Lines, Spo);
        var rev = Enumerable.Reverse(want).ToList();
        Check("2. backwards it walks the same places, back over the border into Concinna", bp.Count == rev.Count && bp.Zip(rev).All(x => Near((x.First.X, x.First.Y), x.Second)),
              Show(back.Lines) + " / " + string.Join(" ", bp.Select(q => Pt((q.X, q.Y)))));
        Check("2. starts in Region 28, by the map", back.Lines[0].StartsWith("Starts in Region 28, at 120, 200"), back.Lines[0]);
    }
}

// --- 3. begun seated in a kart, driven over a border, stood up (the test's route) ---------------------------------
var track = new DriveTrack(new List<DriveTrack.Point>
{
    new(AX + 222, AY + 64, 0, Z: 22), new(AX + 226, AY + 64, 5, Z: 22), new(AX + 240, AY + 66, 9, Z: 22),
    new(AX + 245, AY + 68, 9, Air: true, Z: 23), new(AX + 250, AY + 69, 9, Air: true, Z: 23), new(AX + 255, AY + 70, 9, Z: 22),
    new(AX + 262, AY + 70, 0, Wait: 4, Z: 22), new(AX + 271, AY + 70, 0, Z: 21),
});
{
    var steps = new List<Step>
    {
        Go(A, 222, 64, 22.4f), S(K.Sit, A, 222, 64, 22.4f, "Drive Kart"), S(K.Drive, AE, 15, 70, 22.4f, "Drive Kart", track: track),
        S(K.Stand, AE, 16, 71.5f, 22.9f, "Drive Kart"),
    };
    var fwd = RouteRecorder.LinesOf(steps);
    var back = await Back(fwd);
    var cmds = back.Lines?.Where(l => l.StartsWith("//")).ToList() ?? new();
    Check("3. begun seated, driven, stood up: backwards it sits at the far end and drives back, and ends seated", cmds.Count == 2
          && cmds[0] == "//sit Drive Kart" && cmds[1].StartsWith("//drive "), back.Why ?? Show(back.Lines!));
    if (cmds.Count == 2)
    {
        var (ex, ey) = Corner(AE);
        var t = DriveTrack.Parse(cmds[1].Split(' ').Skip(1), Utils.UIntsToLong((uint)ex, (uint)ey));
        var fp = track.Points.Reverse().ToList();
        Check("3. the drive back: the same points from the end, each with its speed, wait and air mark, in Atelier East's frame",
              t != null && t.Points.Count == fp.Count && t.Points.Zip(fp).All(x => Near((x.First.X, x.First.Y), (x.Second.X, x.Second.Y)) && x.First.V == x.Second.V
                  && x.First.Wait == x.Second.Wait && x.First.Air == x.Second.Air && x.First.Z == x.Second.Z), cmds[1]);
        Check("3. its length and time as the drive's", t != null && Math.Abs(t.Length - track.Length) < 0.5 && Math.Abs(t.Secs - track.Secs) < 0.5,
              $"{t?.Length:0.0} m {t?.Secs:0.0} s against {track.Length:0.0} m {track.Secs:0.0} s");
        Check("3. one jump, taken from its landing side", back.Jumps == 1, $"{back.Jumps}");
    }
}

// --- 4. walked to a bike, sat, drove, stood up and walked on --------------------------------------------------------
{
    var steps = new List<Step>
    {
        Go(A, 210, 60, 22), Go(A, 220, 62, 22), S(K.Sit, A, 222, 64, 22.4f, "Bike"), S(K.Drive, AE, 15, 70, 22.4f, "Bike", track: track),
        S(K.Stand, AE, 16, 71.5f, 22.9f, "Bike"), Go(AE, 30, 80, 23), Go(AE, 50, 80, 23),
    };
    var fwd = RouteRecorder.LinesOf(steps);
    var back = await Back(fwd);
    var cmds = back.Lines?.Where(l => l.StartsWith("//")).ToList() ?? new();
    var verbs = string.Join(" ", cmds.Select(c => c.Split(' ')[0]));
    Check("4. backwards: walks back to near the bike, sits, drives back, stands, walks to the start",
          verbs == "//go //go //go //sit //drive //stand //go", back.Why ?? Show(back.Lines!));
    if (cmds.Count == 7)
    {
        var bp = PlacesOf(back.Lines!, AE);
        var drive = G(AE, 15, 70);
        var short2 = bp.Count > 2 ? Math.Sqrt(Math.Pow(bp[2].X - drive.X, 2) + Math.Pow(bp[2].Y - drive.Y, 2)) : -1;
        Check("4. the walk back to the bike stops 2 m short of where its seat was", Math.Abs(short2 - 2) < 0.15, $"{short2:0.00} m");
        Check("4. the drive back to where it began, then a walk to the start", bp.Count == 5 && Near((bp[3].X, bp[3].Y), G(A, 222, 64)) && Near((bp[4].X, bp[4].Y), G(A, 210, 60)),
              string.Join(" ", bp.Select(q => Pt((q.X, q.Y)))));
        Check("4. sits on the bike by name", cmds[3] == "//sit Bike", cmds[3]);
    }
}

// --- 5. saved seated: begun on the bike, the drive last ----------------------------------------------------------------
{
    var steps = new List<Step> { Go(A, 222, 64, 22.4f), S(K.Sit, A, 222, 64, 22.4f, "Blind Driver"), S(K.Drive, AE, 15, 70, 22.4f, "Blind Driver", track: track) };
    var fwd = RouteRecorder.LinesOf(steps);
    var back = await Back(fwd);
    var cmds = back.Lines?.Where(l => l.StartsWith("//")).ToList() ?? new();
    Check("5. saved seated and begun seated: it begins on the bike and ends on it", cmds.Count == 2 && cmds[0] == "//sit Blind Driver" && cmds[1].StartsWith("//drive "),
          back.Why ?? Show(back.Lines!));
}

// --- 6. waits and notes kept at their places ----------------------------------------------------------------------
{
    var steps = new List<Step>
    {
        Go(A, 100, 100, 22), Go(A, 120, 100, 22), S(K.Note, A, 120, 100, 22, "the fountain"), Go(A, 140, 110, 22),
        S(K.Wait, A, 140, 110, 22, secs: 19), Go(A, 160, 110, 22), S(K.Wait, A, 160, 110, 22, secs: 700),
    };
    var fwd = RouteRecorder.LinesOf(steps);
    var back = await Back(fwd);
    var want = new[] { "//go xyz 160,110", "//pause 600", "//pause 100", "//go xyz 140,110", "//pause 19", "//go xyz 120,100", "the fountain", "//go xyz 100,100" };
    var got = back.Lines?.Skip(1).ToList() ?? new();
    Check("6. backwards, each wait and note where it was, after arriving there (a long wait's lines in order)", got.SequenceEqual(want), back.Why ?? Show(got));
}

// --- 7. a door touched, walked through -------------------------------------------------------------------------------
{
    var steps = new List<Step>
    {
        Go(A, 100, 100, 22), Go(A, 120, 100, 22), S(K.Touch, A, 120, 100, 22, "Front Door"), Go(A, 121.5f, 100, 22), Go(A, 141.5f, 100, 22),
    };
    var fwd = RouteRecorder.LinesOf(steps);
    var back = await Back(fwd);
    var got = back.Lines?.Skip(1).ToList() ?? new();
    var want = new[] { "//go xyz 141.5,100", "//go xyz 125,100", "//touch Front Door", "//pause 2", "//go xyz 121.5,100", "//go xyz 120,100", "//go xyz 100,100" };
    Check("7. the door touched going back 5 m past where it was touched, before walking back through it", got.SequenceEqual(want), back.Why ?? Show(got));
    Check("7. the log's count of touches moved", back.Moved == 1 && back.LeftOut == 0, $"{back.Moved} {back.LeftOut}");
}

// --- 8. a teleport within the region, and a teleporter touched before another -------------------------------------
{
    var steps = new List<Step>
    {
        Go(A, 100, 100, 22), Go(A, 110, 100, 22), S(K.Touch, A, 110, 100, 22, "Sky Teleporter"), S(K.Teleport, A, 128, 128, 501),
        Go(A, 140, 128, 501),
    };
    var fwd = RouteRecorder.LinesOf(steps);
    var back = await Back(fwd);
    var got = back.Lines?.Skip(1).ToList() ?? new();
    var want = new[] { "//go xyz 140,128", "//go xyz 128,128", "//go tp xyz 110,100,22", "//go xyz 100,100" };
    Check("8. a teleport within the region back to where it left from, with its height; the teleporter's touch left out",
          got.SequenceEqual(want) && back.LeftOut == 1, back.Why ?? Show(got));
}

// --- 9. a teleport to another region and back, over borders on both sides -------------------------------------------
{
    var steps = new List<Step>
    {
        Go(A, 200, 100, 22), Go(A, 255.5f, 100, 22), Go(AE, 0.5f, 100, 22), Go(AE, 30, 100, 22), S(K.Teleport, Bay, 10, 20, 30),
        Go(Bay, 255.5f, 20, 30), Go(BayE, 0.5f, 20, 30), Go(BayE, 9, 20, 30),
    };
    var fwd = RouteRecorder.LinesOf(steps);
    var back = await Back(fwd);
    var got = back.Lines ?? new();
    Check("9. starts in Bay City East, by the map", got.FirstOrDefault() == "Starts in Bay City East, at 9, 20, 30.", got.FirstOrDefault() ?? back.Why ?? "");
    Check("9. back from Bay City by //tp to where it left from in Atelier East", got.Contains("//tp http://maps.secondlife.com/secondlife/Atelier%20East/30/100/22"), back.Why ?? Show(got));
    if (back.Lines != null)
    {
        var bp = PlacesOf(back.Lines, BayE);
        var want = new[] { G(BayE, 9, 20), G(BayE, 0.5, 20), G(Bay, 255.5, 20), G(Bay, 10, 20) };
        Check("9. the walk in Bay City back over its border", bp.Count >= 4 && bp.Take(4).Zip(want).All(x => Near((x.First.X, x.First.Y), x.Second)),
              string.Join(" ", bp.Select(q => Pt((q.X, q.Y)))));
        // after the //tp, read in Atelier East's own frame
        int tp = back.Lines.FindIndex(l => l.StartsWith("//tp "));
        var after = back.Lines.Skip(tp + 1).ToList();
        var ap = PlacesOf(after, AE);
        var want2 = new[] { G(AE, 0.5, 100), G(A, 255.5, 100), G(A, 200, 100) };
        Check("9. then back over the border into Atelier", ap.Count == 3 && ap.Zip(want2).All(x => Near((x.First.X, x.First.Y), x.Second)),
              Show(after) + " / " + string.Join(" ", ap.Select(q => Pt((q.X, q.Y)))));
    }
    // a region the map can't name
    regions.Remove(("Atelier", 1, 0));
    var no = await Back(fwd);
    Check("9. a region the map can't name: said, with the step", no.Lines == null && no.Why == "the map can't name the region the teleport at step 5 leaves from, so there's no teleport back to it.",
          no.Why ?? "");
    regions[("Atelier", 1, 0)] = "Atelier East";
}

// --- 10. a ride refused; lines it can't turn round --------------------------------------------------------------------
{
    var steps = new List<Step> { Go(A, 100, 100, 22), S(K.Sit, A, 100, 100, 22, "Gondola"), S(K.Stand, A, 200, 100, 22, "Gondola", secs: 95), Go(A, 205, 100, 22) };
    var back = await Back(RouteRecorder.LinesOf(steps));
    Check("10. a ride: can't, said with its step", back.Lines == null && back.Why == "step 2 is a ride on Gondola, which goes only where its seat takes it.", back.Why ?? "");
    var hand = new List<string> { "//go xyz 100,100", "//follow Kestrel", "//go xyz 120,100" };
    var h = await Back(hand);
    Check("10. a line it doesn't know: can't, said with its step", h.Why == "step 2, //follow Kestrel, can't be turned round.", h.Why ?? "");
    var mark = await Back(new List<string> { "//go xyz 100,100", "//tp Home" });
    Check("10. a teleport by landmark: can't", mark.Why == "step 2, //tp Home, can't be turned round.", mark.Why ?? "");
}

// --- 11. begun seated on a chair, stood up, walked off -----------------------------------------------------------------
{
    var steps = new List<Step> { Go(A, 100, 100, 22), S(K.Sit, A, 100, 100, 22, "Armchair"), S(K.Stand, A, 101, 100, 22, "Armchair"), Go(A, 120, 100, 22), Go(A, 130, 110, 22) };
    var fwd = RouteRecorder.LinesOf(steps);
    var back = await Back(fwd);
    var got = back.Lines?.Skip(1).ToList() ?? new();
    var want = new[] { "//go xyz 130,110", "//go xyz 120,100", "//go xyz 102,100", "//sit Armchair" };
    Check("11. begun seated on a chair: backwards it walks back to 2 m short of it and sits, and ends seated", got.SequenceEqual(want), back.Why ?? Show(got));
}

// --- 12. a chair sat on and left on the way comes out as it was ---------------------------------------------------
{
    var steps = new List<Step>
    {
        Go(A, 100, 100, 22), Go(A, 120, 100, 22), S(K.Note, A, 120, 100, 22, "the bench"), S(K.Sit, A, 121, 100, 22, "Bench"),
        S(K.Wait, A, 121, 100, 22, secs: 30), S(K.Stand, A, 120, 100, 22, "Bench"), S(K.Note, A, 120, 100, 22, "on again"), Go(A, 140, 100, 22),
    };
    var back = await Back(RouteRecorder.LinesOf(steps));
    var got = back.Lines?.Skip(1).ToList() ?? new();
    var want = new[] { "//go xyz 140,100", "//go xyz 120,100", "on again", "//sit Bench", "//pause 30", "//stand", "the bench", "//go xyz 100,100" };
    Check("12. a bench sat on on the way: sitting, the wait and standing as they were, the notes round them swapped", got.SequenceEqual(want), back.Why ?? Show(got));
}

// --- 13. a route written by hand, as Radegast's: no start line, bare coordinates -----------------------------------------
{
    var hand = new List<string> { "Lobby to bar", "//go xyz 128,128", "//go 140,128,25", "//pause 3", "//go xyz 140,150" };
    var back = await Back(hand);
    var got = back.Lines ?? new();
    var want = new[] { "Lobby to bar", "//go xyz 140,150", "//go xyz 140,128", "//pause 3", "//go xyz 128,128" };
    Check("13. a hand-written route without a start line: its heading first, no height where it gave none", got.SequenceEqual(want), back.Why ?? Show(got));
}

// --- 14. a drive's stops taken out (the inventory's "Copy the route without its stops") ------------------------------
// East along y 100 at 12 m/s, a stop of 43 s at x 150 on the straight, a corner left taken at 5 m/s round x 250, and a stop
// of 10 s at the next corner (right, at y 260), then on east to a stand
var stoppy = new DriveTrack(new List<DriveTrack.Point>
{
    new(AX + 10, AY + 100, 0, Z: 22), new(AX + 20, AY + 100, 6, Z: 22), new(AX + 35, AY + 100, 12, Z: 22), new(AX + 120, AY + 100, 12, Z: 22),
    new(AX + 130, AY + 100, 9, Z: 22), new(AX + 140, AY + 100, 5, Z: 22), new(AX + 148, AY + 100, 2, Z: 22), new(AX + 150, AY + 100, 0, Wait: 43, Z: 22),
    new(AX + 155, AY + 100, 3, Z: 22), new(AX + 165, AY + 100, 7, Z: 22), new(AX + 180, AY + 100, 11, Z: 22), new(AX + 200, AY + 100, 12, Z: 22),
    new(AX + 230, AY + 100, 12, Z: 22), new(AX + 240, AY + 100, 8, Z: 22),
    new(AX + 242, AY + 100, 5, Z: 22), new(AX + 245.1, AY + 100.6, 5, Z: 22), new(AX + 247.7, AY + 102.3, 5, Z: 22), new(AX + 249.4, AY + 104.9, 5, Z: 22), new(AX + 250, AY + 108, 5, Z: 22),
    new(AX + 250, AY + 120, 8, Z: 22), new(AX + 250, AY + 140, 12, Z: 22), new(AX + 250, AY + 230, 12, Air: true, Z: 23), new(AX + 250, AY + 245, 6, Z: 22),
    new(AX + 250, AY + 255, 2, Z: 22), new(AX + 250, AY + 260, 0, Wait: 10, Z: 22), new(AX + 252.3, AY + 265.7, 2, Z: 22), new(AX + 258, AY + 268, 4, Z: 22),
    new(AX + 270, AY + 268, 8, Z: 22), new(AX + 290, AY + 268, 12, Z: 22), new(AX + 330, AY + 268, 0, Z: 22),
});
{
    var steps = new List<Step> { Go(A, 10, 100, 22), S(K.Sit, A, 10, 100, 22, "Bike"), S(K.Drive, A, 330, 268, 22, "Bike", track: stoppy), S(K.Stand, A, 331, 269, 22, "Bike") };
    var fwd = RouteRecorder.LinesOf(steps);
    var (lines, drives, stops, secs, driveSecs) = DriveTrack.WithoutStops(fwd);
    var drive = lines.FirstOrDefault(l => l.StartsWith("//drive ")) ?? "";
    var t = DriveTrack.Parse(drive.Split(' ').Skip(1), A);
    Check("14. a copy without stops: one drive, its two stops and their 53 s counted", drives == 1 && stops == 2 && secs == 53, $"{drives} {stops} {secs}");
    Check("14. every other line as it was", lines.Count == fwd.Count && lines.Zip(fwd).All(x => x.First == x.Second || x.First.StartsWith("//drive ")), Show(lines));
    Check("14. no wait left on the drive", t != null && t.Points.All(p => p.Wait == 0) && !drive.Contains(",w"), drive);
    if (t != null)
    {
        Check("14. the same points, air marks and heights", t.Points.Count == stoppy.Points.Count && t.Points.Zip(stoppy.Points).All(x =>
            Near((x.First.X, x.First.Y), (x.Second.X, x.Second.Y)) && x.First.Air == x.Second.Air && x.First.Z == x.Second.Z), drive);
        var at = (int i) => t.Points[i].V;
        Check("14. the stop on the straight driven through at the pace either side (12 m/s), its slowing and setting off too",
              at(7) == 12 && Enumerable.Range(4, 8).All(i => at(i) == 12), string.Join(" ", t.Points.Take(13).Select(p => p.V)));
        Check("14. the stop at a corner taken no faster than the corner before it (5 m/s), not at a crawl", at(24) is >= 3 and <= 6,
              string.Join(" ", t.Points.Skip(21).Select(p => p.V)));
        Check("14. the corner without a stop, and the jump, as recorded", Enumerable.Range(14, 5).All(i => at(i) == 5) && at(21) == 12, string.Join(" ", t.Points.Select(p => p.V)));
        Check("14. its words worked out again: the drive's time without the stops", drive.StartsWith($"//drive {DriveTrack.LengthWords(stoppy.Length)}, about {RouteRecorder.WaitWords((int)Math.Round(t.Secs))}:")
              && t.Secs < stoppy.Secs - 53 && Math.Abs(t.Secs - driveSecs) < 0.5, $"{drive[..60]}... {t.Secs:0} s against {stoppy.Secs:0}");
    }
    var again = DriveTrack.WithoutStops(lines);
    Check("14. a route with none: nothing to take out, its lines as they were", again.Stops == 0 && again.Lines.SequenceEqual(lines), $"{again.Stops}");
    var none = DriveTrack.WithoutStops(new List<string> { "Lobby to bar", "//go xyz 128,128", "//pause 3" });
    Check("14. a route with no drive: none", none.Drives == 0 && none.Stops == 0, "");
}

// --- 15. stops waited behind the one she drove after, left out as it records -------------------------------------
{
    // 10 m/s east, 5 s still at x 100 held behind someone, on, 4 s still at x 200 of her own, on to x 300 (samples each 0.1 s)
    var raw = new List<DriveTrack.Sample>();
    long ms = 0;
    void Run(double from, double to) { for (double x = from; x < to; x += 1) { raw.Add(new(ms, AX + x, AY + 50, false, 22)); ms += 100; } }
    void Still(double x, int secs, bool held) { for (int i = 0; i < secs * 10; i++) { raw.Add(new(ms, AX + x, AY + 50, false, 22, held)); ms += 100; } }
    Run(0, 100); Still(100, 5, held: true); Run(100, 200); Still(200, 4, held: false); Run(200, 300); raw.Add(new(ms, AX + 300, AY + 50, false, 22));
    var t = DriveTrack.FromSamples(raw);
    var waits = t?.Points.Where(p => p.Wait > 0).ToList() ?? new();
    Check("15. her own stop kept (4 s), the one waited behind them left out", t != null && waits.Count == 1 && waits[0].Wait == 4 && Math.Abs(waits[0].X - (AX + 200)) < 2
          && t.StopsLeftOut == 1, t == null ? "no track" : string.Join(" ", t.Points.Select(p => $"{p.X - AX:0},{p.V}{(p.Wait > 0 ? $",w{p.Wait}" : "")}")));
    var at100 = t?.Points.Where(p => Math.Abs(p.X - (AX + 100)) < 3).Select(p => p.V).ToList() ?? new();
    Check("15. where it was left out, driven through at the pace either side", at100.Count > 0 && at100.All(v => v >= 9),
          t == null ? "" : string.Join(" ", t.Points.Select(p => $"{p.X - AX:0},{p.V}")));
    Check("15. its time without that stop: about 34 s", t != null && Math.Abs(t.Secs - 34) < 3, $"{t?.Secs:0.0}");
}

// --- 16. a ride someone else drove, kept as a drive -------------------------------------------------------------------
{
    var steps = new List<Step>
    {
        Go(A, 222, 64, 22.4f), S(K.Sit, A, 222, 64, 22.4f, "Harley"), S(K.Drive, AE, 15, 70, 22.4f, "Harley", track: track) with { Driver = "Kestrel" },
        S(K.Stand, AE, 16, 71.5f, 22.9f, "Harley"),
    };
    var fwd = RouteRecorder.LinesOf(steps);
    var want = new[] { "Recorded riding on Harley, Kestrel driving: sit on your own vehicle, and the route drives it.", "//sit Harley" };
    Check("16. begun seated on his bike: the note, then the //sit (a route played seated goes straight on to the drive)",
          fwd.Count == 5 && fwd.Skip(1).Take(2).SequenceEqual(want) && fwd[3].StartsWith("//drive ") && fwd[4] == "//stand", Show(fwd));
    Check("16. what a step it was, said", RouteRecorder.Words(steps[2]).StartsWith("the drive Kestrel drove, "), RouteRecorder.Words(steps[2]));
    var back = await Back(fwd);
    var cmds = back.Lines?.Where(l => l.StartsWith("//")).ToList() ?? new();
    Check("16. backwards: the note first, then sitting at the far end and the drive back", back.Lines != null && back.Lines[1] == want[0]
          && cmds.Count == 2 && cmds[0] == "//sit Harley" && cmds[1].StartsWith("//drive "), back.Why ?? Show(back.Lines!));
    // a seat with no name: no //sit, so the note goes before the drive
    var nameless = new List<Step> { Go(A, 200, 64, 22), Go(A, 222, 64, 22), S(K.Drive, AE, 15, 70, 22.4f, track: track) with { Driver = "" }, S(K.Stand, AE, 16, 71.5f, 22.9f) };
    var nl = RouteRecorder.LinesOf(nameless);
    int d = nl.FindIndex(l => l.StartsWith("//drive "));
    Check("16. on a seat with no name: the note just before the drive, without a name for who drove", d > 0 && nl[d - 1] == "Recorded riding on a vehicle: sit on your own vehicle, and the route drives it.",
          Show(nl));
}

// --- 17. the 1527 recorder's points along an edge, in the metres of the region left (her club route) -------------------
{
    // her club route's steps 73-80 and 104-108 as written: along Region 21's edge with Region 18, 76 0.8 m into Region 18,
    // 77 back in Region 21, 78 and 79 in Region 18, all in Region 21's metres; then into Region 9, two points past Region 18's
    // edge in its metres. Read without the nearer rule, every place from 78 on was a region east, and backwards it began
    // in the region east of Region 9's neighbour (Region 3 for her, east of Region 2), one day
    const uint OX = 330240, OY = 330240;
    ulong Oce = Utils.UIntsToLong(OX, OY), Mur = Utils.UIntsToLong(OX + 256, OY), Cla = Utils.UIntsToLong(OX + 512, OY);
    regions[("Region 21", 1, 0)] = "Region 18";
    regions[("Region 21", 2, 0)] = "Region 9";
    regions[("Region 21", 3, 0)] = "Region 3";
    var fwd = new List<string>
    {
        "Starts in Region 21, at 242, 247, 56.", "//go xyz 241.7,236.4,53.8", "//go xyz 243.5,227.2,51.7", "//go xyz 247.9,215,48.9",
        "//go xyz 256.8,198.2,45.3", "//go xyz 255.2,200.2", "//go xyz 256.7,197.8", "//go xyz 259.5,195.5", "//go xyz 9.6,182.3,41.4",
        "//go xyz 12.4,173.9", "//go xyz 230.9,30", "//go xyz 256.9,17.3", "//go xyz 260.3,18.9", "//go xyz 17,22.2", "//go xyz 31.2,24.2",
    };
    var want = new List<(double, double)>
    {
        G(Oce, 241.7, 236.4), G(Oce, 243.5, 227.2), G(Oce, 247.9, 215), G(Oce, 256.8, 198.2), G(Oce, 255.2, 200.2), G(Oce, 256.7, 197.8),
        G(Oce, 259.5, 195.5), G(Mur, 9.6, 182.3), G(Mur, 12.4, 173.9), G(Mur, 230.9, 30), G(Mur, 256.9, 17.3), G(Mur, 260.3, 18.9),
        G(Cla, 17, 22.2), G(Cla, 31.2, 24.2),
    };
    var places = PlacesOf(fwd, Oce);
    Check("17. the 1527 recorder's points along an edge read where the player read them on 1575", places.Count == want.Count && places.Zip(want).All(x => Near((x.First.X, x.First.Y), x.Second)),
          string.Join(" ", places.Select(q => Pt((q.X, q.Y)))));
    var back = await Back(fwd);
    if (back.Lines == null) Check("17. turned round", false, back.Why ?? "");
    else
    {
        Check("17. backwards it starts in Region 9, where it ended", back.Lines[0].StartsWith("Starts in Region 9, at 31, 24"), back.Lines[0]);
        var bp = PlacesOf(back.Lines, Cla);
        var rev = Enumerable.Reverse(want).Append(G(Oce, 242, 247)).ToList();   // (and on to where it was begun)
        Check("17. backwards it walks the same places, over the edge and back as they went", bp.Count == rev.Count && bp.Zip(rev).All(x => Near((x.First.X, x.First.Y), x.Second)),
              Show(back.Lines) + " / " + string.Join(" ", bp.Select(q => Pt((q.X, q.Y)))));
        // (written right: no two points past the same edge, so the player has each step past a border cross before the next)
        var pts = back.Lines.Where(l => l.StartsWith("//go xyz ")).Select(l => l[9..].Split(',').Select(n => double.Parse(n, CultureInfo.InvariantCulture)).ToArray()).ToList();
        bool same = pts.Zip(pts.Skip(1)).Any(x => x.First[0] >= 256 && x.Second[0] >= 256 || x.First[0] < 0 && x.Second[0] < 0
                                                  || x.First[1] >= 256 && x.Second[1] >= 256 || x.First[1] < 0 && x.Second[1] < 0);
        Check("17. backwards it's written as today's recorder writes: no two points past the same edge", !same, Show(back.Lines));
    }
}

Console.WriteLine(failed == 0 ? "all passed" : $"{failed} failed");
return failed;
