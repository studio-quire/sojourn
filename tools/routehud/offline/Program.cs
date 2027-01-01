// tools/routehud/offline/check.py's other half: the app's own DriveTrack.FromSamples and JoinMeeting. On stdin, "F X Y"
// (the frame's corner, the grid's metres), "S T X Y Z" (a sample: ms, the grid's metres), "L LINE" (a //drive line to
// join), "GO"; on stdout, for each GO, "APP LINE" (the samples' drive, in the frame's metres), "JOIN LINE" (the lines
// joined) and "END". Written by Claude Opus 5.5, 2026-12-31.
using System.Globalization;
using LibreMetaverse;
using Sojourn.Access.Walk;

var inv = CultureInfo.InvariantCulture;
ulong frame = 0;
var samples = new List<DriveTrack.Sample>();
var lines = new List<string>();
string? l;
while ((l = Console.ReadLine()) != null)
{
    var f = l.Split(' ');
    if (l.StartsWith("F ")) frame = Utils.UIntsToLong(uint.Parse(f[1]), uint.Parse(f[2]));
    else if (l.StartsWith("S "))
        samples.Add(new DriveTrack.Sample(long.Parse(f[1]), double.Parse(f[2], inv), double.Parse(f[3], inv), false, float.Parse(f[4], inv)));
    else if (l.StartsWith("L ")) lines.Add(l[2..]);
    else if (l == "GO")
    {
        if (samples.Count > 0) Console.WriteLine("APP " + (DriveTrack.FromSamples(samples)?.Line(frame) ?? "none"));
        foreach (var j in lines.Count > 0 ? DriveTrack.JoinMeeting(lines) : []) Console.WriteLine("JOIN " + j);
        (samples, lines) = (new(), new());
        Console.WriteLine("END");
    }
}
