// tools/routecheck: a route played backwards (src/Sojourn.Access/Walk/RouteReverse.cs), and one too long for a notecard cut
// into parts (Walk/RouteParts.cs, sections 18-19), and what a recorded route says of the way between its points
// (Walk/RouteWay.cs, section 20), and a drive's card of waypoints read (Walk/WaypointCard.cs, section 22), and the height a
// step far off is teleported to (Commands.StepHeight, section 28), over routes the recorder writes
// (RouteRecorder.LinesOf) and a few written by hand. Exit code: the number of failed checks. With a path: that route
// printed backwards, or a card's points as they're read. Written by Claude Opus 5.5, 2026-12-16.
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
    [("Atelier", 2, 0)] = "Atelier Far East",
};
RouteReverse.RegionNamer namer = (r, e, n) => Task.FromResult(regions.TryGetValue((r, e, n), out var name) ? name : null);

if (args is ["flight", var flown, ..])
{
    // a flight's //drive line (or its points alone), flown on the models of the blind tester's carpet and on others
    var words = File.ReadAllText(flown).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(w => w.TrimEnd(')', '.')).Where(w => w.Contains(',') && (char.IsAsciiDigit(w[0]) || w[0] == '-'));
    if (DriveTrack.Parse(words, 0) is not { } drive) { Console.WriteLine("no track in it"); return 1; }
    Console.WriteLine($"{drive.Points.Count} points, {drive.Length:0} m");
    foreach (var c in Carpet.Hers.Concat(Carpet.Others)) Console.WriteLine($"{c.Name}: {Carpet.Said(c.Fly(drive, aside: 6))}");
    return 0;
}
if (args.Length > 0)
{
    if (WaypointCard.Parse(File.ReadAllText(args[0])) is { } own)
    {
        foreach (var (p, i) in own.Points.Select((p, i) => (p, i + 1)))
            Console.WriteLine($"{i}. {p.Region} {p.X:0.0},{p.Y:0.0},{p.Z:0.0}{(p.Global ? "" : " in the region")}, {p.Within:0} m counts{(p.SameRegion ? " inside it" : "")}{(p.Caution ? ", caution" : "")}{(p.Stop is { } st ? $", a stop ({st})" : "")}: {p.Words}");
        Console.WriteLine($"to {own.To ?? "(not said)"}; {own.Unread} not read; not known: {string.Join(", ", own.Unknown)}");
        return 0;
    }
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

// --- 18. a route too long for one notecard, in parts (RouteParts) ---------------------------------------------------------
// An evening's driving as the recorder writes it: walks over a border, a car driven round Atelier (a line that fits a
// part by itself), a teleport to Bay City, a bike driven far further than a notecard holds (stops, jumps, heights), walks
// over a border with a note and a wait. Cut into parts, each read by itself from its own "Starts in" line must go where
// the whole route went, its drives' points the same; and turned round part by part, from the last, as the whole would.
var StartsRe = new System.Text.RegularExpressions.Regex(@"^Starts in (.+), at (-?\d+(?:\.\d+)?), (-?\d+(?:\.\d+)?)(?:, (-?\d+(?:\.\d+)?))?\.$");
bool Cmd(string l) => Sojourn.Access.Commands.IsCommand(l);
{
    var handles = new Dictionary<string, ulong> { ["Atelier"] = A, ["Atelier East"] = AE, ["Atelier Far East"] = Utils.UIntsToLong(AX + 512, AY), ["Bay City"] = Bay, ["Bay City East"] = BayE };
    // (the map: any of these regions from any other)
    RouteReverse.RegionNamer map = (r, e, n) =>
    {
        if (!handles.TryGetValue(r, out var h)) return Task.FromResult<string?>(null);
        Utils.LongToUInts(h, out var hx, out var hy);
        var want = Utils.UIntsToLong((uint)(hx + 256 * e), (uint)(hy + 256 * n));
        return Task.FromResult(handles.FirstOrDefault(kv => kv.Value == want).Key);
    };
    // a lawnmower's way over x0..x1 east of a region's corner, a point each 10 m, with a stop each 400 points and a jump
    // each 650, its height rising and falling
    DriveTrack Zigzag(uint cx, uint cy, int count, double x0, double x1, double y0, double dy, int seed)
    {
        var rnd = new Random(seed);
        var pts = new List<DriveTrack.Point>();
        double x = x0, y = y0, dir = 1;
        for (int i = 0; i < count; i++)
        {
            bool air = i % 650 is 300 or 301 or 302;
            int wait = i > 0 && i < count - 1 && i % 400 == 200 ? 5 + i % 7 : 0;
            float v = wait > 0 ? 0 : (float)Math.Round(6 + 8 * rnd.NextDouble(), 1);
            pts.Add(new DriveTrack.Point(cx + x, cy + y, v, air, wait, 22 + (float)Math.Round(6 * Math.Sin(i / 40.0))));
            x += 10 * dir;
            if (x > x1 || x < x0) { dir = -dir; x += 10 * dir; y += dy; }
        }
        return new DriveTrack(pts);
    }
    var car = Zigzag(AX, AY, 700, 30, 700, 30, 1.5, 1);    // (about 9 KB, over three regions)
    var bike = Zigzag(BX, BY, 14000, 20, 490, 20, 0.7, 2);  // (about 180 KB: three parts' worth)
    (ulong R, V3 P) End(DriveTrack t)
    {
        var p = t.Points[^1];
        foreach (var h in handles.Values)
        {
            Utils.LongToUInts(h, out var hx, out var hy);
            if (p.X >= hx && p.X < hx + 256 && p.Y >= hy && p.Y < hy + 256) return (h, new V3((float)(p.X - hx), (float)(p.Y - hy), p.Z ?? 22));
        }
        throw new Exception($"no region for {p.X},{p.Y}");
    }
    var (carR, carP) = End(car);
    var (bikeR, bikeP) = End(bike);
    var steps = new List<Step>
    {
        Go(A, 200, 20, 22), Go(A, 230, 25, 22), Go(A, 255.5f, 28, 22), Go(AE, 0.5f, 28, 22), Go(AE, 20, 30, 22), Go(A, 250, 30, 22),
        Go(A, 30, 30, 22), S(K.Sit, A, 30, 30, 22, "Car"), S(K.Drive, carR, carP.X, carP.Y, carP.Z, "Car", track: car), S(K.Stand, carR, carP.X + 1, carP.Y, carP.Z, "Car"),
        S(K.Note, carR, carP.X + 1, carP.Y, carP.Z, "the car park"), S(K.Wait, carR, carP.X + 1, carP.Y, carP.Z, secs: 20),
        S(K.Teleport, Bay, 20, 20, 30), S(K.Sit, Bay, 20, 20, 30, "Bike"), S(K.Drive, bikeR, bikeP.X, bikeP.Y, bikeP.Z, "Bike", track: bike),
        S(K.Stand, bikeR, bikeP.X + 1, bikeP.Y, bikeP.Z, "Bike"), Go(BayE, 100, 240, 22), Go(BayE, 120, 250, 22), S(K.Touch, BayE, 120, 250, 22, "Door"),
        Go(BayE, 125, 255.5f, 22),
    };
    var fwd = RouteRecorder.LinesOf(steps);
    int bytes = RouteParts.Bytes(fwd);
    var watch = System.Diagnostics.Stopwatch.StartNew();
    var split = await RouteParts.SplitAsync(fwd, "Evening", map);
    watch.Stop();
    var parts = split.Parts;
    Check($"18. {bytes} bytes cut into parts of at most {RouteParts.MostBytes} ({watch.ElapsedMilliseconds} ms)", parts.Count >= 3 && parts.All(p => RouteParts.Bytes(p) <= RouteParts.MostBytes),
          string.Join(", ", parts.Select(RouteParts.Bytes)));
    Check("18. one drive cut, the bike's, twice or more", split.DrivesCut == 1 && parts.Count(p => p.Count(l => l == "//sit Bike") > 0 && p.Where(Cmd).First() == "//sit Bike" && p.Any(l => l.StartsWith("Comes after"))) >= 2, $"{split.DrivesCut}");
    Check("18. part 1 begins as the route did", parts[0][0] == fwd[0], parts[0][0]);
    bool marked = Enumerable.Range(0, parts.Count).All(k =>
        (k == parts.Count - 1 ? RouteParts.GoesOnFrom(parts[k]) == null : RouteParts.GoesOnFrom(parts[k]) == ($"Evening part {k + 2}", false, false))
        && (k == 0 ? RouteParts.ComesAfterOf(parts[k]) == null : RouteParts.ComesAfterOf(parts[k]) == $"Evening part {k}"));
    Check("18. each part goes on in the next and comes after the one before", marked, string.Join(" / ", parts.Select(p => $"{p.FirstOrDefault(l => l.StartsWith("Comes"))} .. {p[^1]}")));
    Check("18. a part after the first begins with where it starts", parts.Skip(1).All(p => StartsRe.IsMatch(p[0])), string.Join(" / ", parts.Select(p => p[0][..Math.Min(60, p[0].Length)])));

    // each part read by itself from its "Starts in" region: where it goes, in the grid's metres
    List<(double X, double Y, K Kind, DriveTrack? Track)> Real(IReadOnlyList<string> lines)
    {
        var p = RouteReverse.Parse(lines);
        if (p.Why != null) throw new Exception(p.Why);
        (double X, double Y) Off(int island)
        {
            Utils.LongToUInts(handles[p.Islands[island] ?? "?"], out var hx, out var hy);
            return (hx - (double)RouteReverse.Corner, hy - (double)RouteReverse.Corner);
        }
        return p.Places.Where(q => q.By != RouteReverse.By.Start).Select(q =>
        {
            var o = Off(q.Island);
            var t = q.Track is { } tr ? new DriveTrack(tr.Points.Select(x => x with { X = x.X + o.X, Y = x.Y + o.Y }).ToList()) : null;
            return (q.X + o.X, q.Y + o.Y, q.By switch { RouteReverse.By.Walk => K.Go, RouteReverse.By.Teleport => K.Teleport, _ => K.Drive }, t);
        }).ToList();
    }
    var whole = Real(fwd);
    var inParts = parts.SelectMany(Real).ToList();
    var still = whole.Where(q => q.Kind != K.Drive).ToList();
    var stillParts = inParts.Where(q => q.Kind != K.Drive).ToList();
    Check("18. read part by part, its walks and teleport go where the whole route's do", still.Count == stillParts.Count
          && still.Zip(stillParts).All(x => Near((x.First.X, x.First.Y), (x.Second.X, x.Second.Y))),
          string.Join(" ", stillParts.Select(q => Pt((q.X, q.Y)))) + " / " + string.Join(" ", still.Select(q => Pt((q.X, q.Y)))));
    // the drives: the bike's in pieces, one after another, the same points as it (the cut point shared, no wait there)
    var drives = inParts.Where(q => q.Kind == K.Drive).Select(q => q.Track!).ToList();
    var joined = new List<DriveTrack.Point>();
    var cutAt = new List<DriveTrack.Point>();
    foreach (var t in drives.Skip(1))
    {
        if (joined.Count > 0) cutAt.Add(t.Points[0]);
        joined.AddRange(joined.Count == 0 ? t.Points : t.Points.Skip(1));
    }
    bool Same(DriveTrack.Point a, DriveTrack.Point b, bool cut) => Near((a.X, a.Y), (b.X, b.Y)) && a.V == b.V && a.Air == b.Air && a.Z == b.Z && (cut || a.Wait == b.Wait);
    Check("18. the car's drive whole, in the part it's in", drives.Count > 0 && drives[0].Points.Count == car.Points.Count && drives[0].Points.Zip(car.Points).All(x => Same(x.First, x.Second, false)),
          $"{drives.FirstOrDefault()?.Points.Count} points against {car.Points.Count}");
    var cutSet = cutAt.Select(p => (Math.Round(p.X, 1), Math.Round(p.Y, 1))).ToHashSet();
    Check("18. the bike's drive in pieces, read in their parts' frames, the same points as it", drives.Count >= 3 && joined.Count == bike.Points.Count
          && joined.Zip(bike.Points).All(x => Same(x.First, x.Second, cutSet.Contains((Math.Round(x.First.X, 1), Math.Round(x.First.Y, 1))))),
          $"{drives.Count} drives, {joined.Count} points against {bike.Points.Count}");
    Check("18. cut on the ground, not in a jump, and no wait where it's cut", cutAt.Count >= 1 && cutAt.All(p => !p.Air && p.Wait == 0)
          && drives.Skip(1).All(t => t.Points[0].Wait == 0 && t.Points[^1].Wait == 0), string.Join(" ", cutAt.Select(p => $"{p.V}{(p.Air ? "a" : "")}")));
    // a part that begins on the bike: its sit, then the drive's rest
    var seated = parts.Skip(1).Where(p => p.Any(l => l == "//sit Bike") && p.First(Cmd) == "//sit Bike").ToList();
    Check("18. a part beginning partway through the bike's drive: Starts in, Comes after, //sit Bike, //drive",
          seated.Count >= 1 && seated.All(p => p.Where(Cmd).Skip(1).First().StartsWith("//drive ")), string.Join(" / ", parts.Select(p => string.Join(" | ", p.Take(4).Select(l => l.Length > 40 ? l[..40] : l)))));
    Check("18. a cut where she stands goes before a step, not between the touch and its pause", parts.All(p => !p.Where(Cmd).First().StartsWith("//pause")),
          string.Join(" / ", parts.Select(p => p.Where(Cmd).First())));
    // the note after the car's stand goes with the part after when cut there, read where that part begins; every line kept
    var body = parts.SelectMany((p, k) => p.Where((l, i) => !(k > 0 && (i == 0 && StartsRe.IsMatch(l))) && !RouteParts.Marker(p, i))).ToList();
    var kept = fwd.Where(l => !l.StartsWith("//drive ") && l != "//sit Bike").ToList();
    var bodyKept = body.Where(l => !l.StartsWith("//drive ") && l != "//sit Bike").ToList();
    Check("18. every other line kept, in order", kept.SequenceEqual(bodyKept), $"{kept.Count} lines against {bodyKept.Count}");
    // a part played by itself from elsewhere finds its start: the "Starts in" of part 2 is where part 1 ended
    for (int k = 1; k < parts.Count; k++)
    {
        var endOfLast = Real(parts[k - 1])[^1];
        var m = StartsRe.Match(parts[k][0]);
        Utils.LongToUInts(handles.GetValueOrDefault(m.Groups[1].Value), out var sx, out var sy);
        var at = (sx + double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), sy + double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture));
        Check($"18. part {k + 1} starts in {m.Groups[1].Value} where part {k} ended", m.Success && Near(at, (endOfLast.X, endOfLast.Y), 0.71), $"{Pt(at)} against {Pt((endOfLast.X, endOfLast.Y))}");
    }
    // backwards, part by part from the last, as the whole route backwards (which a teleport and a touch don't stop)
    var backWhole = await RouteReverse.ReverseAsync(fwd, map);
    var backParts = new List<(double X, double Y, K Kind, DriveTrack? Track)>();
    string? why = backWhole.Why;
    for (int k = parts.Count - 1; k >= 0 && why == null; k--)
    {
        var b = await RouteReverse.ReverseAsync(parts[k], map);
        why = b.Why;
        if (b.Lines != null)
        {
            try { backParts.AddRange(Real(b.Lines)); }
            catch (Exception x) { why = $"part {k + 1} turned round: {x.Message}: " + Show(b.Lines.Where(l => !l.StartsWith("//drive")).Take(8)); }
        }
    }
    if (why != null || backWhole.Lines == null) Check("18. turned round", false, why ?? "");
    else
    {
        // (each part turned round begins with a walk to where it ends, where the part after it, turned round, ended)
        List<(double X, double Y, K Kind, DriveTrack? Track)> Once(IEnumerable<(double X, double Y, K Kind, DriveTrack? Track)> s) =>
            s.Aggregate(new List<(double X, double Y, K Kind, DriveTrack? Track)>(), (o, q) => { if (o.Count == 0 || !Near((o[^1].X, o[^1].Y), (q.X, q.Y), 0.71)) o.Add(q); return o; });
        var bw = Once(Real(backWhole.Lines).Where(q => q.Kind != K.Drive));
        var bp = Once(backParts.Where(q => q.Kind != K.Drive));
        Check("18. turned round part by part from the last, its walks and teleport go where the whole route's backwards do",
              bw.Count == bp.Count && bw.Zip(bp).All(x => Near((x.First.X, x.First.Y), (x.Second.X, x.Second.Y))),
              string.Join(" ", bp.Select(q => Pt((q.X, q.Y)))) + " / " + string.Join(" ", bw.Select(q => Pt((q.X, q.Y)))));
    }
    // fits: as it was; a part's own lines aren't notes going backwards
    var small = RouteRecorder.LinesOf(steps.Take(7).ToList());
    var one = await RouteParts.SplitAsync(small, "Short", namer);
    Check("18. a route that fits is one part, as it was", one.Parts.Count == 1 && one.Parts[0].SequenceEqual(small), Show(one.Parts[0]));
    var b2 = await RouteReverse.ReverseAsync(parts[1], map);
    Check("18. a part turned round doesn't read its Goes on or Comes after lines as notes", b2.Lines != null && !b2.Lines.Any(l => l.StartsWith("Goes on in") || l.StartsWith("Comes after")),
          b2.Why ?? Show(b2.Lines!.Take(6)));
}

// --- 19. walks only, cut where she stands and never before a wait ----------------------------------------------------------
{
    var steps = new List<Step> { Go(A, 10, 10, 22) };
    for (int i = 0; i < 400; i++)
    {
        steps.Add(Go(A, 10 + (i % 40) * 5, 10 + (i / 40) * 20, 22));
        if (i % 7 == 3) steps.Add(S(K.Note, A, 0, 0, 0, new string('n', 120)));
        if (i % 9 == 4) steps.Add(S(K.Wait, A, 0, 0, 0, secs: 15));
        if (i % 11 == 5) steps.Add(S(K.Touch, A, 0, 0, 0, "Gate"));
    }
    var fwd = RouteRecorder.LinesOf(steps);
    var split = await RouteParts.SplitAsync(fwd, "Walks", namer, 4000);
    var parts = split.Parts;
    Check($"19. {RouteParts.Bytes(fwd)} bytes of walks in parts of at most 4000", parts.Count > 3 && parts.All(p => RouteParts.Bytes(p) <= 4000), string.Join(", ", parts.Select(RouteParts.Bytes)));
    Check("19. no part begins with a wait, the touch's or her own", parts.All(p => !p.First(Cmd).StartsWith("//pause")), string.Join(" / ", parts.Select(p => p.First(Cmd))));
    Check("19. each part but the last nearly full (over 3500 bytes)", parts.SkipLast(1).All(p => RouteParts.Bytes(p) > 3500), string.Join(", ", parts.Select(RouteParts.Bytes)));
    var places = parts.SelectMany(p => PlacesOf(p, A)).ToList();
    var want = PlacesOf(fwd, A);
    Check("19. read part by part, the same places", places.Count == want.Count && places.Zip(want).All(x => Near((x.First.X, x.First.Y), (x.Second.X, x.Second.Y))), $"{places.Count} against {want.Count}");
}

// --- 20. what a recorded route says of the way between its points (Walk/RouteWay.cs) ------------------------------------------
{
    // her club route's steps 75 to 80 as 1527 wrote them, a border's edge turned back over, a region apart
    var border = new List<string>
    {
        "Starts in Atelier, at 244, 227, 51.", "//go xyz 247.9,215,48.9", "//go xyz 256.8,198.2,45.3", "//go xyz 255.2,200.2",
        "//go xyz 256.7,197.8", "//go xyz 259.5,195.5", "//go xyz 9.6,182.3,41.4",
    };
    var way = RouteWay.Of(border);
    Check("20. a recorded route has a way, a handwritten one or one with only a heading none",
          way != null && RouteWay.Of(border.Skip(1).ToList()) == null && RouteWay.Of(["Lobby to bar", .. border.Skip(1)]) == null);
    int? BackTo(IEnumerable<string> lines, int i) => RouteWay.Of(lines.ToList())!.TurnsBack(i);
    Check("20. back over the border and forward again: the two steps left out, from the first of them only",
          way!.TurnsBack(3) == 4 && new[] { 1, 2, 4, 5, 6 }.All(i => way.TurnsBack(i) == null), string.Join(",", Enumerable.Range(1, 6).Select(i => $"{way.TurnsBack(i)}")));
    List<string> With(string line) => [.. border.Take(4), line, .. border.Skip(4)];
    foreach (var there in new[] { "//pause 10", "//touch Gate", "the view from the edge", "//sit Bench" })
        Check($"20. not with something done back there ({there})", BackTo(With(there), 3) == null);
    Check("20. not up or down a level back there", BackTo(border.Select(l => l == "//go xyz 255.2,200.2" ? "//go xyz 255.2,200.2,47" : l), 3) == null);
    Check("20. not further back than a few metres", BackTo(border.Select(l => l == "//go xyz 255.2,200.2" ? "//go xyz 253.2,201.9" : l), 3) == null);
    Check("20. nor back and forth within a region", BackTo(border.Select(l => l.Replace("256.8,", "246.8,").Replace("255.2,", "245.2,").Replace("256.7,", "246.7,")), 3) == null);
    // as today's recorder writes the same walk, each point in its own region
    var today = RouteRecorder.LinesOf([Go(A, 247.9f, 215, 48.9f), Go(A, 255.5f, 198.2f, 45.3f), Go(AE, 0.8f, 198.2f, 45.3f), Go(A, 255.2f, 200.2f, 45.3f),
                                       Go(AE, 0.7f, 197.8f, 45.3f), Go(AE, 3.5f, 195.5f, 45.3f)]);
    Check("20. and as today's recorder writes it", BackTo(today, 4) == 5, Show(today));
    Check("20. a wait where it comes back to stays, the steps before it left out", BackTo([.. today.Take(6), "//pause 10", .. today.Skip(6)], 4) == 5);
    // where each step was walked from: the point before across a border, not a seat, a drive's end or a lone teleport
    Check("20. from the point before, over the border's change of metres", way.From(6) is { X: var bx, Y: var by, Z: null } && Near((bx, by), (-6.1, 13.2)), $"{way.From(6)}");
    Check("20. with its height where its line gives one", way.From(3) is { Z: 45.3f } && way.From(2) is { Z: 48.9f }, $"{way.From(3)} {way.From(2)}");
    var seat = new List<string> { "Starts in Atelier, at 10, 10, 22.", "//go xyz 10,10", "//sit Bench", "//stand", "//go xyz 20,10", "//go tp xyz 40,40,22", "//go xyz 50,40", "//tp Atelier Landing", "//go xyz 60,40" };
    var sw = RouteWay.Of(seat)!;
    Check("20. not from a seat stood up from, nor a landmark's landing; from a teleport's place, yes",
          sw.From(4) == null && sw.From(8) == null && sw.From(5) == null && sw.From(6) is { X: -10, Y: 0 }, $"{sw.From(4)} {sw.From(8)} {sw.From(6)}");
    // walked on through a point: from 1.5 m where it goes on ahead, near it at a corner
    var bends = RouteWay.Of(["Starts in Atelier, at 10, 10, 22.", "//go xyz 10,10", "//go xyz 20,10", "//go xyz 30,11", "//go xyz 40,18", "//go xyz 33,28", "//go xyz 40,18"])!;
    Check("20. walked on from 1.5 m ahead, nearer at a bend, 0.6 m at a corner or turned back",
          bends.FlowWithin(2) == 1.5f && bends.FlowWithin(3) is > 0.9f and < 1.2f && bends.FlowWithin(4) == 0.6f && bends.FlowWithin(5) == 0.6f,
          string.Join(" ", Enumerable.Range(1, 6).Select(bends.FlowWithin)));
    var turned = (await Back(border)).Lines!;
    Check("20. a route turned round has its way too, and its turn back left out", RouteWay.Of(turned) is { } tw && Enumerable.Range(0, turned.Count).Count(i => tw.TurnsBack(i) != null) >= 1, Show(turned));
}

// --- 21. a drive that was flown (DriveTrack.WasFlown, its line, its climbs) -----------------------------------------------
{
    // samples each 0.1 s: along x at a pace, at a height, over a floor that far under the seat
    var raw = new List<DriveTrack.Sample>();
    long ms = 0;
    double at = 0;
    void On(double metres, double pace, Func<double, double> z, Func<double, double?> clear, bool air = false)
    {
        for (double d = 0; d < metres; d += pace / 10, at += pace / 10, ms += 100)
            raw.Add(new(ms, AX + at, AY + 50, air, (float)z(d / metres), Clear: (float?)clear(d / metres)));
    }
    void Up(double from, double to, double floor)
    {
        for (double z = from; from < to ? z < to : z > to; z += from < to ? 0.4 : -0.4, ms += 100) raw.Add(new(ms, AX + at, AY + 50, false, (float)z, Clear: (float)(z - floor)));
    }
    DriveTrack Take() { var t = DriveTrack.FromSamples(raw)!; raw.Clear(); (ms, at) = (0, 0); return t; }

    // a carpet: stood on the road, straight up 48 m, 600 m well up and as far again low over roofs, straight down onto a floor
    void Carpet()
    {
        Up(33, 33.4, 31); On(0.4, 0.1, _ => 33, _ => 1.9);
        Up(33, 81, 31.1); On(600, 15, _ => 81, _ => 40); On(600, 15, u => 81 - 10 * u, _ => 3); Up(71, 60, 58); On(0.2, 0.1, _ => 60, _ => 2);
    }
    Carpet();
    var flight = Take();
    Check("21. a flight is known for one", flight.Flown, $"{flight.Points.Count} points");
    Check("21. going straight up isn't standing still, and its start and end are at the heights it stood at", flight.Points.All(p => p.Wait == 0)
          && flight.Points[0].Z is < 35 && flight.Points[^1].Z is < 61.5f && flight.Points.Any(p => p.Z > 80 && p.X - AX < 2), string.Join(" ", flight.Points.Take(5).Select(p => $"{p.X - AX:0.0},{p.Z:0},w{p.Wait}")) + $" ... {flight.Points[^1].Z:0}");
    var line = flight.Line(A);
    var read = DriveTrack.Parse(line.Split(' ').Skip(1), A)!;
    Check("21. its line says so once, and is read so", line.Split(",f").Length == 2 && read.Flown && read.Points.All(p => p.Fly), line[..Math.Min(120, line.Length)]);
    Check("21. and so is the way back, and what's made of it to play", new DriveTrack(read.Points.Reverse().ToList()).Flown && read.Played(out _).Flown && read.AsFlown().Points.All(p => !p.Air), "");

    // on the ground: a raised track 17 m up with jumps of 2.5 s, one place in eight with no floor known for it; a road
    for (int i = 0; i < 8; i++) { On(150, 15, _ => 40, _ => 1.2); On(38, 15, u => 40 + 6 * Math.Sin(u * Math.PI), u => 1.2 + 17 * Math.Sin(u * Math.PI), air: true); On(20, 15, _ => 40, _ => 400); }
    var raised = Take();
    Check("21. a raised track with jumps isn't a flight", !raised.Flown && !raised.Line(A).Contains(",f") && raised.Points.Any(p => p.Air), "");
    On(500, 12, u => 22 + 5 * u, _ => null);
    Check("21. nor one with no floor known", !Take().Flown, "");
}

// --- 22. a drive's card of waypoints (Walk/WaypointCard.cs), both forms, made up -------------------------------------------
{
    var hud = WaypointCard.Parse(string.Join("\r\n",
        "// how the drive begins", "leg-info=1|false|*Leg 2", "fuzziness=80", "endpoint=Fern Quay",
        "[10:01:02] Drive HUD: !!:!@waypoint=Atelier;<256100.00000, 256100.00000, 60.50000>;checkpoint;sound=$ding;text=Up and over the trees",
        "[10:01:30] Drive HUD: !!:!@waypoint=Atelier East;<256300.50000, 256100.00000, 80.0>;caution ;fuzziness=15;text=$narrow_gap;forcesameregion",
        "[10:02:00] Drive HUD: !!:!@waypoint=Atelier East;<256400.00000, 256200.00000, 80.0>;text=The long way **",
        "[10:02:00] Drive HUD: round",
        "waypoint=Atelier East;<256400.0, 256240.0, 22.0>;action=[draw=<256401.0, 256240.0, 22.0>|2;stilltime=5;pose=!sitting;tell=Once there was a mole, who dug];newendpoint=Moss Pier",
        "waypoint=Atelier Northeast;<256400.0, 256300.0, 22.0>;text=Press Page Down once everyone is aboard",
        "waypoint=Atelier Northeast;<256400.0, 256400.0, 22.0>;wobble=3;action=[draw=<1.0, 2.0, 3.0>]",
        "waypoint=Atelier Northeast;<broken, 1, 2>;checkpoint",
        "//waypoint=Atelier;<1, 2, 3>", "skip", "waypoint=Atelier;<1, 2, 3>", "start", "stop", "waypoint=Atelier;<1, 2, 3>"));
    var p = hud?.Points ?? [];
    Check("22. a HUD's card: its points, and one it can't read counted", p.Count == 6 && hud!.Unread == 1, $"{p.Count} points, {hud?.Unread} not read");
    if (p.Count == 6)
    {
        Check("22. where each is, in the grid's metres", p.All(x => x.Global) && p[0] is { X: 256100, Y: 256100, Z: 60.5f, Region: "Atelier" } && p[1].X == 256300.5, $"{p[0]}");
        Check("22. how near counts, the card's or its own", p[0].Within == 80 && p[1].Within == 15 && p[2].Within == 80, "");
        Check("22. its flags", p[1] is { Caution: true, SameRegion: true } && p[0] is { Caution: false, SameRegion: false }, "");
        Check("22. its words, a shorthand it doesn't know without its marks, a line gone on in the next", p[0].Words == "Up and over the trees." && p[1].Words == "narrow gap." && p[2].Words == "The long way round.", $"{p[0].Words} | {p[1].Words} | {p[2].Words}");
        Check("22. an action: a stop, its story said once there, its settings not", p[3].Stop == "getting off your seat" && p[3].There == "Once there was a mole, who dug." && p[3].Words == "", $"{p[3].Stop}: {p[3].There}");
        Check("22. words that ask for a key are a stop; a marker or a flag it doesn't know isn't", p[4].Stop == "" && p[5].Stop == null && p[0].Stop == null && hud!.Unknown.SequenceEqual(["action tell", "wobble="]), $"{p[4].Stop}, {p[5].Stop}; {string.Join(",", hud!.Unknown)}");
        Check("22. where it ends, and the next leg's card", hud!.To == "Moss Pier" && hud.NextCard == "*Leg 2" && hud.NearSaid, hud.To ?? "");
    }
    WaypointCard One(string options, string? defaults = null, string? wearer = null) => WaypointCard.Parse($"waypoint=A;<1, 2, 3>\nwaypoint=B%20C;<4, 5, 6>;{options}\nwaypoint=D;<7, 8, 9>", defaults, wearer)!;
    string Asks(string words) => string.Concat(One("text=" + words).Points.Select(x => x.Stop != null ? "s" : "-"));
    Check("22. told to moor there is a stop there, told to get off a stop at the point before; a park they pass is none",
          Asks("Moor at the jetty ahead") == "-s-" && Asks("Slow down, then park by the shed") == "-s-" && Asks("Exit and remove your boat") == "s--" && Asks("Walk down the hill") == "s--"
          && Asks("Bear left past the park") == "---" && Asks("Exit the harbour, keep right") == "---", string.Join(" ", Asks("Moor at the jetty ahead"), Asks("Exit and remove your boat"), Asks("Bear left past the park")));
    Check("22. a region's own metres, its name with a code in it", One("checkpoint").Points[1] is { Global: false, Region: "B C", X: 4 } && !One("checkpoint").NearSaid && One("checkpoint").Points[1].Within == 20, "");
    var set = One("altfuzziness=0;fuel;rezarea;nosmartskip", "fuzziness=33\naltitude-fuzziness=7\nforce-same-region=true\nautopilot=never");
    Check("22. the drive's *defaults are read first", set.NearSaid && set.NoAutopilot && set.Points[0] is { Within: 33, AltWithin: 7, SameRegion: true } && set.Points[1] is { Within: 33, AltWithin: 0, Fuel: true, RezArea: true, NoSkip: true }, $"{set.Points[0]}");
    var quoted = One("text=\"Easy; she said \\\"slow\\\"\";caution").Points[1];
    Check("22. words in quotes keep their semicolons", quoted.Words == "Easy; she said \"slow\"." && quoted.Caution, quoted.Words);
    var named = One("text=Well done, \\d1! Off you go, \\b:Mr:Ms:. \\p9, and mind the ducks", wearer: "Wren of Fern Quay").Points[1];
    Check("22. her name put in, the code for her body left out", named.Words == "Well done, Wren! Off you go, Quay, and mind the ducks." && named.Heard.SequenceEqual(["welldone", "offyougo", "andmindtheducks"]), $"{named.Words} [{string.Join(", ", named.Heard)}]");
    Check("22. a shorthand it knows, in words", One("text=$banleft").Points[1] is { Words: "Ban lines on the left: keep right.", Heard: ["ban"] }, One("text=$banleft").Points[1].Words);
    Check("22. a card of map links", WaypointCard.Parse("fuzziness=15\nhttp://maps.secondlife.com/secondlife/Bay%20City/1/2/3;caution\nhttp://maps.secondlife.com/secondlife/Region 28/4/5/6")?.Points is [{ Region: "Bay City", X: 1, Caution: true, Global: false }, { Region: "Region 28", Within: 15 }], "");
    Check("22. a linked place is its name", WaypointCard.Parse("waypoint=A;<1, 2, 3>;text=See [secondlife://Atelier/1/2/3 the old mill] on your left\nwaypoint=A;<4, 5, 6>")!.Points[0].Words == "See the old mill on your left.", "");
    var plain = WaypointCard.Parse("My cruise\n[12:43] WP Recorder: Atelier/36/222/21\nBay City/216/119/21,Mind the crane, it swings!\nBay City/93.5/178/21, Weir, 25m\nConcinna/12/40\nhttp://maps.secondlife.com/secondlife/Region 28/1/2/3\nPlaces/like/this");
    var q = plain?.Points ?? [];
    Check("22. a cruise's plain card: a point a line, in the region's metres", q.Count == 4 && q.All(x => !x.Global) && q[0] is { Region: "Atelier", X: 36, Y: 222, Z: 21 } && q[1].Region == "Bay City" && q[3].Z == null, string.Join(" | ", q));
    if (q.Count == 4) Check("22. its words and its metres, each left out or not", q[1] is { Words: "Mind the crane, it swings!", Within: 20 } && q[2] is { Words: "Weir.", Within: 25 } && q[0].Words == "", string.Join(" | ", q));
    Check("22. points run together on one line, as pasted into a one-line box", WaypointCard.Parse("Atelier/36/222/21 Atelier/40/180/21 Bay City/216/119/21 Route 9 Rez/1/2/3 Atelier/30/220/21,end of the walk")?.Points
        is [{ Region: "Atelier", X: 36 }, _, { Region: "Bay City", Y: 119 }, { Region: "Route 9 Rez" }, { X: 30, Words: "end of the walk." }], "");
    Check("22. two places in a sentence aren't a card", WaypointCard.Parse("Meet at Atelier/12/12/20 or at Region 28/1/2/3 at six") == null, "");
    Check("22. a route, a note or one place isn't a card", WaypointCard.Parse("//go xyz 1,2\n//go xyz 3,4") == null && WaypointCard.Parse("Meet at Atelier/12/12/20") == null && WaypointCard.Parse("Atelier/12/12/20") == null, "");
}

// 23. A flight steered (Walk/FlySteering.cs) on models of the blind tester's carpet, which swung 14 m either side with the
// steering before it, and on vehicles unlike it.
{
    var winding = Carpet.Winding();
    foreach (var c in Carpet.Hers)
        if (c.Fly(winding, aside: 6) is var f) Check($"23. {c.Name}: along bends within 2.5 m nine tenths of the way, and 6 at most", f.Done && f.Most9 <= 2.5 && f.Most <= 6, Carpet.Said(f));
    foreach (var c in Carpet.Others)
        if (c.Fly(winding, aside: 6) is var f) Check($"23. {c.Name}: nine tenths within {(c.Name == "ice" ? 8 : 4)} m", f.Done && f.Most9 <= (c.Name == "ice" ? 8 : 4), Carpet.Said(f));
    var hop = new DriveTrack([new(1000, 1000, 8), new(1000.4, 1000, 0), new(1060, 1000, 0), new(1060, 1000, 12), new(1070, 1000, 0, Wait: 3), new(1080, 1000, 5)]).AsFlown();
    Check("23. a crossing's moment with no pace isn't crept through, a stop is still one", hop.Points[1].V == 8 && hop.Points[2].V == 12 && hop.Points[4].V == 0, string.Join(" ", hop.Points.Select(p => p.V)));
}

// 24. A card of several loops (Walk/RouteLoops.cs), as the maker of the blind tester's trails writes them.
{
    string[] L(string t) => t.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
    var ridge = L("# Ridge Trail (yellow loops)\nTwo loops from one map.\n\n## Loop 1: Atelier (about 1 km)\nStarts in Atelier at 46, 124, 40.\nThe rezzer.\n//go xyz 46.3,123.8,39.8\nA fir on your right.\n//go xyz 60,130,39\n//pause 20\n\n"
        + "## Loop 2: Concinna (about 900 m)\nStarts in Concinna at 60, 75, 31: teleport there by its name \"Concinna\".\nThe south beach.\n//go xyz 60.6,74.7,31.5\n//go xyz 86,69.4,31.4");
    var two = RouteLoops.Of(ridge);
    Check("24. two loops, under their headings", two is [{ Short: "Loop 1" }, { Short: "Loop 2", Title: "Loop 2: Concinna (about 900 m)" }], string.Join(" | ", two.Select(l => l.Title)));
    foreach (var asked in new[] { "loop 2", "Loop 2", "2", "part 2", "concinna", "Loop 2: Concinna (about 900 m)" })
        Check($"24. \"{asked}\" is the second", RouteLoops.Find(two, asked)?.Short == "Loop 2", RouteLoops.Find(two, asked)?.Title ?? "none");
    foreach (var asked in new[] { "loop 3", "900", "about", "", "0" }) Check($"24. \"{asked}\" is none", RouteLoops.Find(two, asked) == null, RouteLoops.Find(two, asked)?.Title ?? "");
    var second = RouteLoops.Lines(ridge, two[1]);
    Check("24. the second by itself: its own start, notes and steps", second.Count == 5 && second[1].StartsWith("Starts in Concinna") && second.Count(Sojourn.Access.Commands.IsCommand) == 2, string.Join(" | ", second));
    var back = await RouteReverse.ReverseAsync(second, namer);
    Check("24. and backwards, ending where it starts", back.Lines is { } b && b.Last(Sojourn.Access.Commands.IsCommand).StartsWith("//go xyz 60") , back.Why ?? string.Join(" | ", back.Lines!));

    var parts = L("# Snowy trail\nStarts in Atelier at 76, 81, 21, by the horse rezzer. A greeter pops up.\n//go xyz 76,81,21.2\n## Part 1: north-west\n//go xyz 58,88,21.2\n## Part 2: south-west\nThe woods.\n//go xyz 80,68,21.4\n//go xyz 94,42,21.5");
    var three = RouteLoops.Of(parts);
    Check("24. a loop that doesn't say its start gets it from the card", RouteLoops.Lines(parts, three[1]) is [_, _, "Starts in Atelier at 80, 68, 21.4.", "//go xyz 80,68,21.4", _], string.Join(" | ", RouteLoops.Lines(parts, three[1])));
    var over = parts.Select(l => l == "//go xyz 58,88,21.2" ? "//go xyz 262,88,21.2" : l).ToArray();
    Check("24. but not after a walk over a border", !RouteLoops.Lines(over, RouteLoops.Of(over)[1]).Any(l => l.StartsWith("Starts in")), "");
    var tp = L("## North\n//tp Bay City/12/30/22\n//go xyz 14,30\n## South\n//go xyz 14,20");
    Check("24. a teleport says the region too", RouteLoops.Lines(tp, RouteLoops.Of(tp)[1]).Contains("Starts in Bay City at 14, 20."), "");
    Check("24. loops with no numbers: the second, and by a word", RouteLoops.Find(RouteLoops.Of(tp), "2")?.Title == "South" && RouteLoops.Find(RouteLoops.Of(tp), "south")?.Title == "South", "");
    Check("24. one heading, or one with no steps under it, is one route", RouteLoops.Of(L("# A\n## Loop 1\n//go xyz 1,2")).Count == 0 && RouteLoops.Of(L("## About\nWords.\n## Way\n//go xyz 1,2")).Count == 0, "");
    Check("24. starts as people write them", RouteLoops.Starts.Match("Starts in Echoe Cave, at 133, 139, 22.").Groups[1].Value == "Echoe Cave" && RouteLoops.Starts.Match("Starts in Phearsom at 96, 198, 1468, the town square.").Groups[4].Value == "1468", "");
    Check("24. one written by hand isn't taken for the recorder's", RouteWay.Of(second) == null, "");
    Check("24. what's typed, as a card and a loop", RouteLoops.Asked("Ridge Trail, loop 2").First() == ("Ridge Trail", "loop 2") && RouteLoops.Asked("Ridge Trail loop 2").First() == ("Ridge Trail", "loop 2")
        && RouteLoops.Asked("Astoria 2").Contains(("Astoria", "2")) && !RouteLoops.Asked("Ridge Trail").Any(), string.Join(" | ", RouteLoops.Asked("Astoria 2")));
    Check("24. a heading read without its number signs", RouteLoops.Words("## Loop 1: Atelier") == "Loop 1: Atelier" && RouteLoops.Words("A #hash inside") == "A #hash inside", "");
}

// 25. A route the other way than it was recorded (Walk/RouteOtherWay.cs): a drive walked, and a walk ridden.
{
    // a ride out of Atelier's east side into Atelier East and on, with a bend, a hill and a stop, seat and rezzer first
    var pts = new List<DriveTrack.Point>();
    for (int i = 0; i <= 120; i++) pts.Add(new(AX + 200 + i, AY + 100, 1.5f, Wait: i == 40 ? 12 : 0, Z: 30));
    for (int i = 1; i <= 80; i++) pts.Add(new(AX + 320, AY + 100 + i, 1.5f, Z: 30 + i / 8f));
    var ride = new DriveTrack(pts);
    var lines = new List<string> { "Starts in Atelier, at 196, 100, 30.", "Two friends on a road.", "//go xyz 199,100", "//touch Horse Rezzer", "//pause 3", "//sit Magic", "//touch Magic", "//pause 2",
        ride.Line(A), "//touch Magic", "//stand", "The cafe is on your left.", "//go xyz 70,185,40" };
    var on = RouteOtherWay.Walked(lines);
    var made = on.Lines ?? [];
    Check("25. a drive walked: only walks left, its notes kept", made.Count(Sojourn.Access.Commands.IsCommand) is > 5 and < 14 && made.Where(Sojourn.Access.Commands.IsCommand).All(l => l.StartsWith("//go xyz")) && made.Contains("The cafe is on your left."), Show(made));
    var went = PlacesOf(made, A);
    double OffTrack((double X, double Y) q) => ride.Points.Min(r => Math.Sqrt((r.X - q.X) * (r.X - q.X) + (r.Y - q.Y) * (r.Y - q.Y)));
    Check("25. its points are on the track, over the border too", went.Skip(1).SkipLast(1).All(q => OffTrack((q.X, q.Y)) < 1) && went.Any(q => q.X > AX + 256), string.Join(" ", went.Select(q => Pt((q.X, q.Y)))));
    double worst = 0;
    for (int i = 2; i + 1 < went.Count; i++)
        for (double f = 0; f <= 1; f += 0.1) worst = Math.Max(worst, OffTrack((went[i - 1].X + (went[i].X - went[i - 1].X) * f, went[i - 1].Y + (went[i].Y - went[i - 1].Y) * f)));
    Check("25. and so is the way between them", worst < 1.4, $"{worst:0.0} m off");
    Check("25. its end, and the walk after it, as they were", Near((went[^2].X, went[^2].Y), (AX + 320, AY + 180)) && Near((went[^1].X, went[^1].Y), (AX + 256 + 70, AY + 185)), $"{Pt((went[^2].X, went[^2].Y))} {Pt((went[^1].X, went[^1].Y))}");
    Check("25. the climb in its heights", made.Any(l => l.EndsWith(",40") || l.Contains(",180,4") || l.Contains(",180,39")), Show(made));
    // a jump: 6 m in the air over a 12 m gap, the track at 30 m either side
    var hop = new List<DriveTrack.Point>();
    for (int i = 0; i <= 60; i++) hop.Add(new(AX + 100 + i, AY + 50, 12f, Air: i is > 24 and < 36, Z: i is > 24 and < 36 ? 30 + 6 * MathF.Sin((i - 24) / 12f * MathF.PI) : 30));
    var hopped = RouteOtherWay.Walked(["Starts in Atelier, at 99, 50, 30.", "//sit Bike", new DriveTrack(hop).Line(A), "//stand"]);
    var heights = (hopped.Lines ?? []).Where(l => l.StartsWith("//go xyz ")).Select(l => l[9..].Split(',') is [_, _, var z] ? float.Parse(z, CultureInfo.InvariantCulture) : (float?)null).ToList();
    Check("25. a jump walked: no point at the height it flew", hopped.Jumps == 1 && heights.All(z => z is null or < 31), Show(hopped.Lines ?? []));
    Check("25. a route on foot has nothing to turn", RouteOtherWay.Walked(["//go xyz 1,2", "//go xyz 9,9"]).Lines == null, "");
    var air = new DriveTrack(pts.Select(q => q with { Fly = true }).ToList());
    Check("25. nor one flown", RouteOtherWay.Walked([air.Line(A)]) is { Lines: null, Why: { } w } && w.Contains("flown"), "");
    var door = RouteOtherWay.Walked(["//go xyz 5,5", "//touch Door", "//pause 3", "//go xyz 9,5", "//sit Magic", ride.Line(A), "//touch Gate", "//go xyz 90,185"]).Lines!;
    Check("25. a door before the vehicle, and a gate touched off it, stay", door.Contains("//touch Door") && door.Contains("//touch Gate") && !door.Contains("//sit Magic"), Show(door));

    var trail = new List<string> { "Starts in Atelier, at 200, 100, 30.", "The start.", "//go xyz 200,100", "//go xyz 202,100", "//go xyz 230,100", "A stream here.", "//go xyz 258,100", "//go xyz 40,100", "//pause 20", "//go xyz 40,140,33", "The end." };
    var r = RouteOtherWay.Ridden(trail, AX, AY);
    Check("25. a walk ridden: every place in the grid's metres, over the border", r.OnFootFrom == null && r.Points.All(q => q.Global) && Near((r.Points[^1].X, r.Points[^1].Y), (AX + 256 + 40, AY + 140)) && r.Points.Any(q => Near((q.X, q.Y), (AX + 230, AY + 100))),
        string.Join(" ", r.Points.Select(q => $"{q.Region}:{Pt((q.X, q.Y))}")));
    Check("25. its notes where they stand, points apart", r.Points.Any(q => q.There == "A stream here." && Near((q.X, q.Y), (AX + 230, AY + 100))) && r.Points[^1].There == "The end." && r.Points.Zip(r.Points.Skip(1)).All(q => Math.Abs(q.First.X - q.Second.X) + Math.Abs(q.First.Y - q.Second.Y) >= 6 || q.First.There.Length > 0),
        string.Join(" | ", r.Points.Select(q => $"{Pt((q.X, q.Y))} {q.There}")));
    var part = RouteOtherWay.Ridden([.. trail, "//sit Bench", "//go xyz 40,150"], AX, AY);
    Check("25. up to where it needs her on foot", part.OnFootFrom == 9 && Near((part.Points[^1].X, part.Points[^1].Y), (AX + 296, AY + 140)), $"{part.OnFootFrom}; {Pt((part.Points[^1].X, part.Points[^1].Y))}");
    var both = RouteOtherWay.Ridden(lines, AX, AY);
    Check("25. a route with a drive in it ridden through", both.OnFootFrom == null && both.Metres is > 180 and < 260, $"{both.OnFootFrom}; {both.Metres:0} m; {string.Join(" ", both.Points.Select(q => Pt((q.X, q.Y))))}");
}

// 26. A hole a drive fell into and was lifted out of (DriveTrack.Falls), as the blind tester's at a region's corner.
{
    DriveTrack.Point P(double x, double y, float v, float z, int w = 0, bool air = false) => new(AX + x, AY + y, v, air, w, z);
    List<DriveTrack.Point> Road(double from, double to, float v = 13) => Enumerable.Range(0, (int)((to - from) / 8) + 1).Select(i => P(from + i * 8, 4, v, 66)).ToList();
    List<DriveTrack.Point> fell = [.. Road(100, 252), P(253.5, 3.5, 9, 66), P(258, 3.5, 1, 66), P(256.4, 2.2, 2.7f, 63), P(256.8, 1, 1, 63), P(256.4, 0.3, 0, 63, 48), P(256.3, 0.2, 0.3f, 63),
        P(256.4, 0.6, 0.4f, 63), P(256.7, 0.1, 0, 63, 20), P(257, 0.8, 1, 65, 0, true), P(270, 3, 4, 66, 0, true), P(275, 3.5, 4, 66), P(290, 4, 0, 66, 45), .. Road(296, 400)];
    var played = new DriveTrack(fell).Played(out var changes);
    Check("26. a fall is driven past: said in the log, the road straight on", changes.Any(c => c.StartsWith("fell off")) && played.Points.All(p => p.Z >= 65) && played.Points.All(p => p.Y >= AY + 3), string.Join("; ", changes) + " " + string.Join(" ", played.Points.Select(p => $"{p.X - AX:0},{p.Y - AY:0.0},{p.Z}")));
    Check("26. at a driving pace, no wait or jump left there", played.Points.Where(p => p.X > AX + 245 && p.X < AX + 280).All(p => p.V >= 3 && p.Wait == 0 && !p.Air), string.Join(" ", played.Points.Where(p => p.X > AX + 240 && p.X < AX + 300).Select(p => $"{p.X - AX:0}:{p.V}")));
    Check("26. the stop on the road after it stays", played.Points.Any(p => p.Wait == 45), "");
    var valley = new DriveTrack([.. Enumerable.Range(0, 20).Select(i => P(i * 5, 0, 5, 40 - i / 2)), P(100, 0, 0, 30, 60), .. Enumerable.Range(1, 20).Select(i => P(100 + i * 5, 0, 5, 30 + i / 2))]).Played(out var none);
    Check("26. a stop at the bottom of a valley isn't one", !none.Any(c => c.StartsWith("fell off")) && valley.Points.Any(p => p.Wait == 60), string.Join("; ", none));
    var curb = new DriveTrack([.. Road(0, 96), P(100, 1, 0, 65, 60), P(106, 4, 3, 66), .. Road(112, 200)]).Played(out none);
    Check("26. nor a wait by the road", !none.Any(c => c.StartsWith("fell off")), string.Join("; ", none));
    var jump = new DriveTrack([.. Road(0, 96), P(104, 4, 13, 70, 0, true), P(120, 4, 13, 70, 0, true), P(130, 4, 9, 62), P(140, 4, 0, 62, 60), .. Enumerable.Range(1, 20).Select(i => P(140 + i * 8, 4, 8, 62))]).Played(out none);
    Check("26. nor a jump down with a stop after it", !none.Any(c => c.StartsWith("fell off")), string.Join("; ", none));
}

// 27. A route's end recorded again: the old one cut where the new one starts (RouteJoin), as the blind tester's with its tunnel swum over.
{
    string Shown(IEnumerable<string>? l) => l == null ? "none" : string.Join(" | ", l);
    // a ride over the border, 200 m east along y 100, each 10 m a point, climbing to 40 at its end
    var pts = Enumerable.Range(0, 21).Select(i => new DriveTrack.Point(AX + 200 + i * 10, AY + 100, 2, Z: 30 + i / 2)).ToList();
    List<string> old = ["Starts in Atelier, at 200, 100, 30.", "//sit Magic", new DriveTrack(pts).Line(A), "The end of the loop.", "//stand", "//go xyz 150,105"];
    (double X, double Y, float? Z) End(List<string> l) { var p = RouteReverse.Parse(l, AX, AY, lenient: true).Places[^1]; return (p.X, p.Y, p.Z); }

    var cut = RouteJoin.Cut(old, AX, AY, AX + 317, AY + 102, 36);
    Check("27. a drive cut over the border, where the new one starts", cut.Lines is { Count: 3 } c1 && c1[0] == old[0] && c1[1] == old[1] && End(c1) is var e1 && Math.Abs(e1.X - AX - 317) < 0.6 && Math.Abs(e1.Y - AY - 100) < 0.2, Shown(cut.Lines) + cut.Why);
    Check("27. how much is kept, and how far off", cut.Metres is > 116 and < 118 && cut.Whole is > 200 and < 280 && cut.Off is > 1.9 and < 2.1 && cut.Step == 2, $"{cut.Metres} of {cut.Whole}, {cut.Off} off, step {cut.Step}");
    Check("27. on a road above it: not that one", RouteJoin.Cut(old, AX, AY, AX + 317, AY + 102, 50) is { Lines: null, Why: not null } or { Metres: < 100 or > 130 }, "");
    var high = RouteJoin.Cut(old, AX, AY, AX + 317, AY + 102, 50);
    Check("27. near it only at another height: said so", high is { Lines: null, Why: { } w0 } && w0.Contains("below it") && w0.Contains("within 6 metres"), high.Why ?? "");
    List<string> joined = [.. old, RouteParts.GoesOn("The new piece")];
    var walked = RouteParts.OnFoot(joined);
    Check("27. walked, its go-on line says the next is walked too", RouteParts.GoesOnFrom(walked) == ("The new piece", false, true) && RouteParts.Marker(walked, walked.Count - 1)
        && RouteParts.GoesOnFrom(joined) == ("The new piece", false, false) && RouteParts.OnFoot(old) == old, walked[^1]);
    Check("27. too far off its way", RouteJoin.Cut(old, AX, AY, AX + 317, AY + 160, 36) is { Lines: null, Why: { } w1 } && w1.Contains("has to start within 25"), "");
    Check("27. where the old one starts, nothing would be left", RouteJoin.Cut(old, AX, AY, AX + 201, AY + 100, 30) is { Lines: null, Why: { } w2 } && w2.Contains("nothing of it"), "");

    List<string> walk = ["Starts in Atelier, at 230, 50, 30.", "//go xyz 250,50", "The gate.", "//touch Gate", "//go xyz 280,50", "Its other side.", "//go xyz 24,90", "//go xyz 60,90"];
    var on = RouteJoin.Cut(walk, AX, AY, AX + 283, AY + 70, null);
    Check("27. a walk cut mid-step, in the region it's in by then", on.Lines is { Count: 7 } c2 && c2[..6].SequenceEqual(walk[..6]) && c2[6] == "//go xyz 24.5,70" || on.Lines is { } c3 && Math.Abs(End(c3).Y - AY - 70) < 1.5 && Math.Abs(End(c3).X - AX - 280) < 2, Shown(on.Lines) + on.Why);
    on = RouteJoin.Cut(walk, AX, AY, AX + 248, AY + 51, null);
    Check("27. what's done after the cut isn't kept", on.Lines != null && !on.Lines.Any(l => l.Contains("touch") || l.Contains("gate")), Shown(on.Lines));
    Check("27. past a teleport elsewhere it can't be told", RouteJoin.Cut(["Starts in Atelier, at 10, 10, 30.", "//go xyz 40,10", "//tp Bay City/50/50/30", "//go xyz 90,50"], AX, AY, BX + 80, BY + 50, null) is { Lines: null }, "");
}

// 28. The height a step far off is teleported to, resumed or skipped to from another region (Commands.StepHeight), over
// routes as the recorder writes them: a height only where it changes, so a walk's point without one is at the last given.
{
    float? H(List<string> l, int i, float? carry = null) => Sojourn.Access.Commands.StepHeight(l, i, carry);
    string Hs(float? h) => h is { } v ? v.ToString("0.0", CultureInfo.InvariantCulture) : "none";
    // up on a platform, flat: no walk gives a height, the start does
    var sky = RouteRecorder.LinesOf([Go(A, 100, 100, 2000), Go(A, 120, 100, 2000), Go(A, 140, 110, 2000.3f), Go(A, 160, 130, 2000)]);
    Check("28. a flat route up on a platform: the start's height", H(sky, sky.Count - 1) is 2000, $"{Hs(H(sky, sky.Count - 1))}: {Show(sky)}");
    // a skybox, a step down, a teleport elsewhere to the ground, flat walks there: the teleport's, not the skybox's
    var down = RouteRecorder.LinesOf([Go(A, 100, 100, 2000), Go(A, 110, 100, 1990), Go(A, 120, 100, 1990), S(K.Teleport, Bay, 50, 60, 25), Go(Bay, 70, 60, 25), Go(Bay, 90, 60, 25.5f)]);
    Check("28. after a teleport elsewhere: its height", H(down, down.Count - 1) is 25, $"{Hs(H(down, down.Count - 1))}: {Show(down)}");
    Check("28. before it, the step down's", H(down, 3) is 1990, $"{Hs(H(down, 3))}: {Show(down)}");
    // a teleport within the region (//go tp xyz), then flat
    var within = RouteRecorder.LinesOf([Go(A, 100, 100, 22), Go(A, 110, 100, 22), S(K.Teleport, A, 50, 50, 300), Go(A, 60, 50, 300)]);
    Check("28. after a teleport within the region: its height", H(within, within.Count - 1) is 300, $"{Hs(H(within, within.Count - 1))}: {Show(within)}");
    // a point with its own, and one without it paused with a carried height
    Check("28. a point with its own height: that", H(down, 2) is 1990 && down[2].EndsWith(",1990"), $"{Hs(H(down, 2))}: {Show(down)}");
    Check("28. paused with a height carried for its line: that", H(sky, sky.Count - 1, 2001.5f) is 2001.5f, Hs(H(sky, sky.Count - 1, 2001.5f)));
    // driven, stood up, walked on: the drive's end
    var hill = new DriveTrack([new(AX + 100, AY + 100, 0, Z: 22), new(AX + 140, AY + 100, 8, Z: 30), new(AX + 180, AY + 100, 0, Z: 41)]);
    var drove = RouteRecorder.LinesOf([Go(A, 98, 100, 22), S(K.Sit, A, 99, 100, 22.5f, "Kart"), S(K.Drive, A, 180, 100, 41.5f, "Kart", track: hill),
        S(K.Stand, A, 181, 101, 41), Go(A, 190, 101, 41)]);
    Check("28. driven up a hill and stood up: the drive's end", H(drove, drove.Count - 1) is 41, $"{Hs(H(drove, drove.Count - 1))}: {Show(drove)}");
    // a drive without heights (recorded before 2026-12-06, or by hand): none, not the height before it (Neon's audit, 2027-01-01)
    List<string> flat = ["Starts in Atelier, at 98, 100, 22.", "//go xyz 98,100,22", "//sit Kart", "//drive 80 metres, about 12 seconds: 100,100,0 140,100,8 180,100,0", "//stand", "//go xyz 190,101"];
    Check("28. past a drive recorded without heights: none (her own)", H(flat, flat.Count - 1) == null, Hs(H(flat, flat.Count - 1)));
    // a later loop's own start, written by hand; a hand-written route; a landmark's teleport
    List<string> loops = ["Starts in Atelier, at 10, 10, 22.", "//go xyz 20,10", "Starts in Concinna, at 30, 30, 40.", "//go xyz 40,30", "//go xyz 50,30"];
    Check("28. in a later loop: its start's height", H(loops, 4) is 40 && H(loops, 1) is 22, $"{Hs(H(loops, 4))}, {Hs(H(loops, 1))}");
    List<string> hand = ["//go xyz 20,10", "//go xyz 40,30"], mark = ["Starts in Atelier, at 10, 10, 22.", "//go xyz 20,10", "//tp Home", "//go xyz 50,30"];
    Check("28. a hand-written route, or past a landmark's teleport: none (her own)", H(hand, 1) == null && H(mark, 3) == null, $"{Hs(H(hand, 1))}, {Hs(H(mark, 3))}");
}

// 29. Drives that meet one after another, as one (DriveTrack.JoinMeeting): the route recorder HUD's pages (tools/routehud),
// the second read in the region the first ended in.
{
    List<string> pages =
    [
        "Starts in Atelier, at 200, 100, 30.",
        "//drive 120 metres, about 20 seconds: 200,100,0,z30 250,100,6 300,100,6.2,z31 320,110,6",
        "//drive 90 metres, about 15 seconds: 64,110,6,z31 90,120,5.5 150,130,6,z33",
        "A note.",
        "//drive 20 metres, about 4 seconds: 150,130,0 170,130,5",
    ];
    var j = DriveTrack.JoinMeeting(pages);
    var one = j.Count > 1 ? DriveTrack.Parse(j[1].Split(' ').Skip(1), A) : null;
    Check("29. two pages that meet are one drive; a note between keeps the next apart", j.Count == 4 && j[2] == "A note." && j[3] == pages[4], string.Join(" | ", j));
    Check("29. the second page's points moved into the first's region", j.Count > 1 && j[1].EndsWith(" 320,110,6 346,120,5.5 406,130,6,z33") && one is { Points.Count: 6 }
        && one.Points[^1].X == AX + 406 && one.Points[^1].Z == 33, j.Count > 1 ? j[1] : "");
    List<string> apart = ["//drive 50 metres, about 9 seconds: 10,10,0 60,10,6", "//drive 50 metres, about 9 seconds: 64,10,0 110,10,6"];
    Check("29. drives that don't meet stay two", DriveTrack.JoinMeeting(apart).SequenceEqual(apart), "");
    List<string> flownPair = ["//drive 50 metres, about 9 seconds: 10,10,0,f 60,10,6", "//drive 50 metres, about 9 seconds: 60,10,6 110,10,6"];
    Check("29. a flown drive isn't joined", DriveTrack.JoinMeeting(flownPair).Count == 2, "");
    List<string> height = ["//drive 50 metres, about 9 seconds: 10,10,0,z20 60,10,6", "//drive 50 metres, about 9 seconds: 60,10,6,z24 110,10,6"];
    Check("29. the second's height carried onto its next point", DriveTrack.JoinMeeting(height) is [var h] && h.EndsWith(" 60,10,6 110,10,6,z24"), string.Join(" | ", DriveTrack.JoinMeeting(height)));
}

// 30. A seat that says Page Up flies it (WalkMode.PageUpFliesIn): the blind tester's riding horse said so as she sat on it, and
// "Page Up on many vehicles" for a gear sent it up in the air at 30 m/s. Others' words for it, and a car's gears.
{
    string[] flies = ["Please turn off your AO. Press accept to wear the HUD. Click to adjust position, change seats, or change driver. Hold PgUp to fly; press PgUp and PgDn at once to stop flying.",
        "Page Up to fly up, Page Down to come down", "To fly, press PAGE UP", "PgUp: fly", "Tap Pg Up twice to start flying"];
    string[] not = ["Page Up shifts up a gear, Page Down shifts down", "PgUp gear up / PgDn gear down", "Fly safe! Thanks for riding.",
        "Press Page Up to start the engine. Enjoy the flight deck tour.", "", "Gear 1"];
    foreach (var f in flies) Check($"30. says Page Up flies it: {f[..Math.Min(f.Length, 40)]}", WalkMode.PageUpFliesIn(f));
    foreach (var f in not) Check($"30. doesn't: {f}", !WalkMode.PageUpFliesIn(f));
    Check("30. nothing at all", !WalkMode.PageUpFliesIn(null));
    // and whether it says Page Up and Page Down together land it (said when the app lets go of it in the air, 2027-01-01)
    string[] lands = [flies[0], "Press PgDn + PgUp to land", "To stop flying, press Page Up and Page Down together", "PAGE UP & PAGE DOWN: land"];
    string[] notLands = [flies[1], flies[2], "Page Up to fly up, Page Down to come down and land", "PgUp and PgDn change gear", "", "Stop flying with Home"];
    foreach (var f in lands) Check($"30. says both keys land it: {f[..Math.Min(f.Length, 40)]}", WalkMode.BothLandIn(f));
    foreach (var f in notLands) Check($"30. doesn't say both keys land it: {f}", !WalkMode.BothLandIn(f));
}

Console.WriteLine(failed == 0 ? "all passed" : $"{failed} failed");
return failed;
