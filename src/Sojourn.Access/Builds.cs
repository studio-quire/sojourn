using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sojourn.Access;

/// <summary>A build in a folder of its own: one she unzipped, or one an update put under the data folder.</summary>
public sealed record Build(string Version, string Folder)
{
    [JsonIgnore] public string Exe => Path.Combine(Folder, "SojournAccess.exe");
    [JsonIgnore] public bool There => File.Exists(Exe);

    public bool Same(Build? o) => o != null && string.Equals(Path.GetFullPath(Folder).TrimEnd('\\'), Path.GetFullPath(o.Folder).TrimEnd('\\'),
        StringComparison.OrdinalIgnoreCase);

    public bool NewerThan(Build? o) => o == null || Newer(Version, o.Version);
    public static bool Newer(string a, string b) =>
        System.Version.TryParse(a, out var x) && System.Version.TryParse(b, out var y) && x > y;
}

/// <summary>What builds/state.json holds.</summary>
/// <param name="Use">the build that runs, whichever SojournAccess.exe she opens</param>
/// <param name="Before">the one it took over from: what a failed start falls back to, and Go back goes to</param>
/// <param name="Skip">a build gone back from, by her or because it didn't start: not run, and not offered by itself again</param>
/// <param name="Tries">starts of Use since one last got as far as its login window</param>
/// <param name="Failed">a build that didn't start, until she's been told</param>
/// <param name="Fresh">Use came by an update she hasn't been in world with yet</param>
public sealed record BuildState(Build? Use = null, Build? Before = null, string? Skip = null, int Tries = 0, string? Failed = null, bool Fresh = false);

/// <summary>
/// Which build runs. An update (Updater.cs) never touches the build that's running nor the folder she unzipped: it makes a
/// whole build beside them, in builds/1 or builds/2 under the data folder, and only once every file is there and is the
/// published one does state.json name it. Any build she opens, that first folder's or a pinned one, looks here first and
/// starts the one named (Program.HandedOver), so she goes on opening Sojourn Access as she always has, and an old folder
/// can't leave her on an old build unknowing. A build that twice doesn't get as far as its login window is given up for the
/// one before it. Without a readable state.json, each build just runs. Claude Opus 5.6.
/// </summary>
public sealed class Builds
{
    public Build Me { get; }
    public string Dir { get; }
    string StateFile => Path.Combine(Dir, "state.json");
    /// <summary>A name of this data folder's own, for the locks its builds share.</summary>
    public string Lock { get; }

    public Builds(string baseDir, Build me)
    {
        Me = me;
        Dir = Path.Combine(baseDir, "builds");
        Lock = "Local\\SojournAccessBuilds-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Dir.ToLowerInvariant())))[..16];
    }

    public BuildState Read()
    {
        try { return JsonSerializer.Deserialize<BuildState>(File.ReadAllBytes(StateFile)) ?? new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    /// <summary>The state changed, whole or not at all, whatever other windows of the app do and wherever the power goes.</summary>
    public BuildState Change(Func<BuildState, BuildState> to)
    {
        using var one = new Mutex(false, Lock);
        bool held;
        try { held = one.WaitOne(TimeSpan.FromSeconds(10)); } catch (AbandonedMutexException) { held = true; }
        if (!held) throw new IOException("another window of Sojourn Access is still writing which build runs");
        try
        {
            // (there but not to be read just now: never written over with the little that's known then)
            if (File.Exists(StateFile)) using (File.OpenRead(StateFile)) { }
            var was = Read();
            var now = to(was);
            if (now == was) return was;
            Directory.CreateDirectory(Dir);
            var part = StateFile + ".new";
            using (var f = File.Create(part))
            {
                JsonSerializer.Serialize(f, now, new JsonSerializerOptions { WriteIndented = true });
                f.Flush(flushToDisk: true);
            }
            File.Move(part, StateFile, overwrite: true);
            return now;
        }
        finally { one.ReleaseMutex(); }
    }

    // --- starting ----------------------------------------------------------------------------------------------------------

    /// <summary>The build to start instead of this one, or null: this one runs.</summary>
    public Build? ToStart()
    {
        while (true)
        {
            var s = Read();
            if (s.Use is not { There: true } u || u.Same(Me) || !(u.NewerThan(Me) || s.Skip == Me.Version)) return null;
            if (s.Tries < 2) return u;
            GiveUp(u);
        }
    }

    public void Trying(Build b) => Change(s => b.Same(s.Use) ? s with { Tries = s.Tries + 1 } : s);

    /// <summary>It doesn't start: the one before it from now on, or whichever she opens where that's gone.</summary>
    public void GiveUp(Build b) => Change(s => b.Same(s.Use)
        ? new(Use: s.Before is { There: true } ? s.Before : null, Skip: b.Version, Failed: b.Version) : s);

    /// <summary>This build got as far as its login window. One newer than the build named (a zip she fetched by hand) is
    /// the one that runs from now on.</summary>
    public void Up() => Change(s => Me.Same(s.Use) ? s with { Tries = 0 }
        : s.Skip != Me.Version && (s.Use is not { There: true } || Me.NewerThan(s.Use)) ? new(Use: Me, Before: s.Use is { There: true } ? s.Use : null)
        : s);

    // --- an update ---------------------------------------------------------------------------------------------------------

    /// <summary>A folder for a new build, no longer named by the state: neither this build's, nor the one Go back goes to (an
    /// update that's stopped or fails leaves her that), nor one another window runs.</summary>
    public string FreeFolder()
    {
        for (int i = 1; ; i++)
        {
            var b = new Build("0", Path.Combine(Dir, i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            if (b.Same(Me) || b.Same(Read().Before) || InUse(b.Exe)) continue;
            Change(s => b.Same(s.Use) ? s with { Use = Me, Tries = 0 } : s);
            return b.Folder;
        }
    }

    static bool InUse(string exe)
    {
        if (!File.Exists(exe)) return false;
        try { using var f = new FileStream(exe, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return false; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }   // (a running program can't be opened to write)
    }

    public void Installed(Build b) => Change(_ => new(Use: b, Before: Me, Fresh: true));

    /// <summary>A newer build that's here and will run at the next start, or null.</summary>
    public Build? Waiting => Read().Use is { There: true } u && !u.Same(Me) && u.NewerThan(Me) ? u : null;

    /// <summary>What Go back goes to, or null.</summary>
    public Build? BackTo => Read() is { Before: { There: true } b } s && Me.Same(s.Use) ? b : null;

    public void GoBack() => Change(s => Me.Same(s.Use) && s.Before is { There: true } b ? new(Use: b, Skip: Me.Version, Fresh: true) : s);
}
