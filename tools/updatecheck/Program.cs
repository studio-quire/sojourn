// tools/updatecheck.py's hands on Builds and Updater.
//   updatecheck DATA FOLDER VERSION update FEED KEY    as the build VERSION in FOLDER: its newest release fetched and made
//                                                      (KEY: the public key its list is signed with, the studio's when left out)
//   updatecheck DATA FOLDER VERSION start|trying|up|back    what Builds says or does
using Sojourn.Access;

var builds = new Builds(args[0], new Build(args[2], args[1]));
switch (args[3])
{
    case "update":
    {
        var u = args.Length > 5 ? new Updater(builds, Console.WriteLine, args[4], args[5]) : new Updater(builds, Console.WriteLine, args[4]);
        var r = await u.NewestAsync();
        using var tick = new Timer(_ => Console.WriteLine($"at {u.Progress.Step} {u.Progress.Done} of {u.Progress.Total}{(u.Waiting ? " waiting" : "")}"), null, 0, 500);
        try
        {
            var b = await u.Run(r, bytes => Console.WriteLine($"to download {bytes}"), CancellationToken.None);
            Console.WriteLine($"made {b.Version} in {b.Folder}; peak {Environment.WorkingSet >> 20} MB");
            return 0;
        }
        catch (UpdateFailed e) { Console.WriteLine($"failed: {e.Message}"); return 1; }
    }
    case "start": Console.WriteLine(builds.ToStart()?.Folder ?? "me"); break;
    case "trying": builds.Trying(builds.ToStart()!); break;
    case "up": builds.Up(); break;
    case "back": builds.GoBack(); break;
    default: return 2;
}
return 0;
