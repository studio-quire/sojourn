using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sojourn.Access;

/// <summary>Why an update didn't happen, in words for the person.</summary>
public sealed class UpdateFailed(string words, Exception? why = null) : Exception(words, why);

/// <summary>The newest release on the front door. Files: the signed list of its files, or null (a release before
/// 2026-12-25, or a list not uploaded): then only its page can be offered.</summary>
public sealed record Release(string Version, string Page, string? List, IReadOnlyDictionary<string, string> Assets);

/// <summary>How far an update has got: what it's doing, and the bytes done of those to do.</summary>
public sealed record UpdateProgress(UpdateStep Step, long Done, long Total)
{
    public int Percent => Total <= 0 ? 0 : (int)Math.Min(100, Done * 100 / Total);
}

public enum UpdateStep { Asking, Checking, Downloading, Building }

/// <summary>
/// A newer build made from the one that's running and what's new in the release's zip (docs/access-app.md > Updating
/// itself). Beside each zip the release has a small list, signed with the studio's update key, of every file in the build:
/// its SHA-256 and where in the zip it is. Files this build already has are linked into the new folder; the rest are
/// fetched by asking GitHub for just their bytes of the zip. SojournAccess.exe, which holds .NET and every library and changes
/// each time, is listed in pieces (<see cref="Pieces"/>), so what didn't change inside it is copied from the exe
/// that's running: about 15 MB fetched rather than 310. Every file is checked against the list before the new build is
/// named as the one to run. All on a thread of its own at Windows' background priority, in small buffers, on a PC that
/// may have half a gigabyte free. What was fetched stays until the build is made, so a dropped connection, a quit or a
/// power cut costs nothing twice. Claude Opus 5.6, 2026-12-25.
/// </summary>
public sealed class Updater
{
    public const string Newest = "https://api.github.com/repos/studio-quire/sojourn-access/releases/latest";
    /// <summary>The update key's public half, the VR app's too (Sojourn.Launcher's Updates.cs; tools/package.py keeps the key).</summary>
    public const string PublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE2D50nwbtjTgPVZeHswojKgL3KyPc0bIjO8S58NDj3Sp7iH7UBsaWBCe5vlzy+wTU7Jg/yFu/4W3BXpHt4rPETA==";
    const int MiB = 1 << 20;

    static readonly HttpClient Http = MakeHttp();

    readonly Builds _builds;
    readonly Action<string> _log;
    readonly string _newest;
    readonly ECDsa _key = ECDsa.Create();
    volatile UpdateProgress _progress = new(UpdateStep.Asking, 0, 0);

    public UpdateProgress Progress => _progress;
    /// <summary>The connection is down and being tried again.</summary>
    public bool Waiting { get; private set; }

    /// <param name="newest">stands in for GitHub's answer about the newest release (tests); what it offers still has to be signed</param>
    public Updater(Builds builds, Action<string> log, string? newest = null, string key = PublicKey)
    {
        (_builds, _log, _newest) = (builds, log, newest ?? Newest);
        _key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key), out _);
    }

    static HttpClient MakeHttp()
    {
        var h = new HttpClient(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(20) }) { Timeout = TimeSpan.FromSeconds(40) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("SojournAccess");
        return h;
    }

    /// <summary>The newest release. Throws what HttpClient and JSON do when GitHub doesn't answer as it should.</summary>
    public async Task<Release> NewestAsync()
    {
        var o = JsonNode.Parse(await Http.GetStringAsync(_newest)) as JsonObject ?? throw new JsonException("no release");
        var version = ((string?)o["tag_name"])?.TrimStart('v') ?? throw new JsonException("no tag");
        var assets = (o["assets"] as JsonArray ?? new()).OfType<JsonObject>()
            .ToDictionary(a => (string)a["name"]!, a => (string)a["browser_download_url"]!);
        return new Release(version, (string?)o["html_url"] ?? $"https://github.com/studio-quire/sojourn-access/releases/tag/v{version}",
            assets.GetValueOrDefault($"SojournAccess-{version}-win-x64.update"), assets);
    }

    // --- the list ----------------------------------------------------------------------------------------------------------

    /// <summary>A stretch of a file: where its deflated bytes are in the zip, and what they come out as.</summary>
    sealed record Part(long At, long Packed, long Size, string Sha);
    sealed record Listed(string Path, long Size, string Sha, IReadOnlyList<Part> Parts);

    /// <summary>The list, taken only with the studio's signature: a line of base64 (ECDSA P-256, r and s) over every byte
    /// after it, which are gzipped JSON (tools/access.py update_list writes it).</summary>
    (string Zip, List<Listed> Files) ReadList(byte[] signed, string version)
    {
        int line = Array.IndexOf(signed, (byte)'\n');
        bool ours = false;
        try { ours = line > 0 && _key.VerifyData(signed.AsSpan(line + 1), Convert.FromBase64String(Encoding.ASCII.GetString(signed, 0, line)), HashAlgorithmName.SHA256); }
        catch (FormatException) { }
        if (!ours) throw new UpdateFailed("What GitHub sent isn't signed by Studio Quire, so none of it was used.");
        using var gz = new GZipStream(new MemoryStream(signed, line + 1, signed.Length - line - 1), CompressionMode.Decompress);
        using var doc = JsonDocument.Parse(gz);
        var root = doc.RootElement;
        if (root.GetProperty("app").GetString() != "SojournAccess" || root.GetProperty("version").GetString() != version)
            throw new UpdateFailed("The newest release's list of files is for another build, so none of it was used.");
        var files = new List<Listed>();
        foreach (var f in root.GetProperty("files").EnumerateArray())
        {
            // [path, size, sha256, where in the zip, [[packed, size, sha256], ...]]: the parts one after another from there
            var path = f[0].GetString()!;
            if (Path.IsPathRooted(path) || path.Contains(':') || path.Split('/', '\\').Contains("..")) throw new UpdateFailed("The newest release's list of files isn't right, so none of it was used.");
            long at = f[3].GetInt64();
            var parts = new List<Part>();
            foreach (var p in f[4].EnumerateArray())
            {
                parts.Add(new Part(at, p[0].GetInt64(), p[1].GetInt64(), p.GetArrayLength() > 2 ? p[2].GetString()! : f[2].GetString()!));
                at += p[0].GetInt64();
            }
            files.Add(new Listed(path.Replace('/', '\\'), f[1].GetInt64(), f[2].GetString()!, parts));
        }
        return (root.GetProperty("zip").GetString()!, files);
    }

    // --- the update --------------------------------------------------------------------------------------------------------

    /// <summary>Makes the release's build and names it as the one to run, on this thread (Run gives it one). What fails is
    /// an UpdateFailed, or an OperationCanceledException when stopped; either way what runs now is untouched.</summary>
    /// <param name="sized">told the bytes to download, once that's known</param>
    Build Make(Release r, Action<long> sized, CancellationToken stop)
    {
        var clock = Stopwatch.StartNew();
        Directory.CreateDirectory(_builds.Dir);
        using var alone = OneAtATime();
        if (r.List == null) throw new UpdateFailed("That build can't be fetched from here.");
        var list = Path.Combine(_builds.Dir, $"{r.Version}.update");
        foreach (var old in Directory.EnumerateFileSystemEntries(_builds.Dir, "0.*"))   // another version's leavings
            if (!Path.GetFileName(old).StartsWith(r.Version + ".", StringComparison.Ordinal)) Remove(old);
        if (!File.Exists(list)) Fetch(r.List, 0, null, list, _ => { }, stop);
        (string Zip, List<Listed> Files) l;
        try { l = ReadList(File.ReadAllBytes(list), r.Version); }
        catch (Exception e) when (e is UpdateFailed or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            File.Delete(list);
            throw e as UpdateFailed ?? new UpdateFailed("The newest release's list of files can't be read.", e);
        }
        if (!r.Assets.TryGetValue(l.Zip, out var zip)) throw new UpdateFailed("The newest release's files aren't all on GitHub yet. Try again in a while.");

        // what's here already, linked into the new folder (a second name for the same file: no room taken, nothing read)
        // (a build that didn't start, or that she went back from, got again: every file read again, whatever the records say)
        bool again = _builds.Read().Skip == r.Version;
        var folder = _builds.FreeFolder();
        Directory.CreateDirectory(folder);
        // (from another drive they're copied, so there has to be room before that begins)
        if (!string.Equals(Path.GetPathRoot(folder), Path.GetPathRoot(_builds.Me.Folder), StringComparison.OrdinalIgnoreCase)) Room(l.Files.Sum(f => f.Size));
        var here = Kept.Of(folder, forget: true);
        var mine = Kept.Of(_builds.Me.Folder, _builds.Dir);
        if (again) (here, mine) = (new(), new());
        var now = new Kept();
        var wanted = new List<Listed>();
        long todo = l.Files.Sum(f => f.Size), done = 0, copied = 0;
        foreach (var f in l.Files)
        {
            stop.ThrowIfCancellationRequested();
            _progress = new(UpdateStep.Checking, done, todo);
            done += f.Size;
            var to = Path.Combine(folder, f.Path);
            var from = Path.Combine(_builds.Me.Folder, f.Path);
            if (here.Has(f.Path, f.Sha, to)) { }
            else if (mine.Has(f.Path, f.Sha, from) || Same(from, f, stop)) copied += Take(from, to);
            else { wanted.Add(f); continue; }
            now.Add(f.Path, f.Sha, to);
        }

        // what isn't: which pieces, and where in the zip they are
        var plan = new List<(Listed File, List<(Part Part, long? Here)> Parts)>();
        foreach (var f in wanted)
        {
            var from = Path.Combine(_builds.Me.Folder, f.Path);
            var have = f.Parts.Count > 1 && File.Exists(from) ? PiecesOf(from, stop) : new();
            plan.Add((f, f.Parts.Select(p => (p, have.TryGetValue(p.Sha, out var at) ? at : (long?)null)).ToList()));
        }
        var spans = Spans(plan.SelectMany(p => p.Parts).Where(p => p.Here == null).Select(p => p.Part));
        var got = Path.Combine(_builds.Dir, $"{r.Version}.got");
        Directory.CreateDirectory(got);
        string SpanFile((long At, long Length) s) => Path.Combine(got, $"{s.At}-{s.Length}");
        long down = spans.Sum(s => s.Length), had = spans.Sum(s => LengthOf(SpanFile(s)));
        long write = wanted.Sum(f => f.Size) + down - had;
        _log($"update: {r.Version} from {_builds.Me.Version} into {folder}: {l.Files.Count - wanted.Count} files here already ({copied:N0} bytes of them copied, not linked), {wanted.Count} to make, "
             + $"{down:N0} bytes to download in {spans.Count} stretches ({had:N0} of them here), {write:N0} to write; {clock.Elapsed.TotalSeconds:0.0} s so far");
        Room(write);

        sized(down - had);
        done = 0;
        foreach (var s in spans)
        {
            long before = done;
            Fetch(zip, s.At, s.Length, SpanFile(s), n => _progress = new(UpdateStep.Downloading, before + n, down), stop);
            done += s.Length;
        }

        todo = wanted.Sum(f => f.Size);
        done = 0;
        foreach (var (f, parts) in plan)
        {
            var to = Path.Combine(folder, f.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            try { Join(f, parts, Path.Combine(_builds.Me.Folder, f.Path), to + ".new", spans, SpanFile, n => _progress = new(UpdateStep.Building, done += n, todo), stop); }
            catch (Exception e) when (e is InvalidDataException or EndOfStreamException)
            {
                Remove(got);   // (all of it fetched afresh the next time)
                Remove(list);
                throw new UpdateFailed("What came from GitHub isn't what Studio Quire published, so it wasn't used.", e);
            }
            File.Move(to + ".new", to, overwrite: true);
            now.Add(f.Path, f.Sha, to);
        }

        // nothing in the folder but what's listed, and all of that
        var listed = l.Files.Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            if (!listed.Contains(Path.GetRelativePath(folder, f))) File.Delete(f);
        if (l.Files.FirstOrDefault(f => LengthOf(Path.Combine(folder, f.Path)) != f.Size) is { } missing)
            throw new UpdateFailed("A file of the new build went missing as it was made. An antivirus program may have taken it.", new IOException(missing.Path));
        stop.ThrowIfCancellationRequested();
        now.Save(folder);
        var build = new Build(r.Version, folder);
        _builds.Installed(build);
        Remove(got);
        Remove(list);
        _log($"update: {r.Version} is ready, {clock.Elapsed.TotalSeconds:0.0} s in all");
        return build;
    }

    /// <summary>Make, on a thread that Windows gives the processor, the disk and memory only when nothing else wants
    /// them.</summary>
    public Task<Build> Run(Release r, Action<long> sized, CancellationToken stop)
    {
        var made = new TaskCompletionSource<Build>(TaskCreationOptions.RunContinuationsAsynchronously);
        new Thread(() =>
        {
            SetThreadPriority(GetCurrentThread(), THREAD_MODE_BACKGROUND_BEGIN);
            _hurry = _hurried = false;   // (this run's own three minutes)
            // on a disk that's never idle, background reads can wait half a second each, and there may be thousands
            using var enough = new System.Threading.Timer(_ => _hurry = true, null, TimeSpan.FromMinutes(3), Timeout.InfiniteTimeSpan);
            try { made.SetResult(Make(r, sized, stop)); }
            catch (OperationCanceledException) { made.SetCanceled(CancellationToken.None); }
            catch (UpdateFailed e)
            {
                _log($"update: {e.Message} {e.InnerException}");
                made.SetException(e);
            }
            catch (Exception e)
            {
                _log($"update: {e}");
                made.SetException(new UpdateFailed(e is IOException or UnauthorizedAccessException ? $"Windows wouldn't let it finish: {e.Message}"
                    : $"Something went wrong ({e.GetType().Name}); it's in the log.", e));
            }
        }) { IsBackground = true, Name = "update" }.Start();
        return made.Task;
    }

    volatile bool _hurry, _hurried;

    void Unhurried()
    {
        if (!_hurry || _hurried) return;
        _hurried = true;
        SetThreadPriority(GetCurrentThread(), THREAD_MODE_BACKGROUND_END);
        SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_BELOW_NORMAL);
        _log("update: three minutes in, no longer at background priority");
    }

    void Room(long bytes)
    {
        var drive = Path.GetPathRoot(Path.GetFullPath(_builds.Dir))!;
        long free = new DriveInfo(drive).AvailableFreeSpace, needed = bytes + 200L * MiB;
        if (free < needed) throw new UpdateFailed($"There isn't room for it on drive {drive.TrimEnd('\\', ':')}: it needs {Words(needed)} free, and {Words(free)} is.");
    }

    FileStream OneAtATime()
    {
        try { return new FileStream(Path.Combine(_builds.Dir, "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
        catch (IOException e) { throw new UpdateFailed("Another window of Sojourn Access is already getting it.", e); }
    }

    // --- files -------------------------------------------------------------------------------------------------------------

    /// <summary>The files of a folder as they were when last checked or made here (builds/1.json for builds/1): one whose
    /// size and time are still those needn't be read again, which matters on a hard disk with 8,600 of them.</summary>
    sealed class Kept
    {
        Dictionary<string, (string Sha, long Size, long Time)> _of = new(StringComparer.OrdinalIgnoreCase);

        /// <param name="builds">where updates' folders are: any other has no record</param>
        public static Kept Of(string folder, string? builds = null, bool forget = false)
        {
            var k = new Kept();
            folder = folder.TrimEnd('\\');
            if (builds != null && !folder.StartsWith(builds + "\\", StringComparison.OrdinalIgnoreCase)) return k;
            var file = folder + ".json";
            try
            {
                if (File.Exists(file))
                    foreach (var (path, v) in JsonSerializer.Deserialize<Dictionary<string, JsonElement[]>>(File.ReadAllBytes(file))!)
                        k._of[path] = (v[0].GetString()!, v[1].GetInt64(), v[2].GetInt64());
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidOperationException or IndexOutOfRangeException) { k._of.Clear(); }
            // (about to be changed: until it's all there again, what's in it is known only by reading it)
            if (forget) File.Delete(file);
            return k;
        }

        public bool Has(string path, string sha, string file) => _of.TryGetValue(path, out var was) && was.Sha == sha
            && new FileInfo(file) is { Exists: true } f && f.Length == was.Size && f.LastWriteTimeUtc.Ticks == was.Time;

        public void Add(string path, string sha, string file)
        {
            var f = new FileInfo(file);
            _of[path] = (sha, f.Length, f.LastWriteTimeUtc.Ticks);
        }

        public void Save(string folder) => File.WriteAllBytes(folder + ".json",
            JsonSerializer.SerializeToUtf8Bytes(_of.ToDictionary(p => p.Key, p => new object[] { p.Value.Sha, p.Value.Size, p.Value.Time })));
    }

    static long LengthOf(string file) => new FileInfo(file) is { Exists: true } f ? f.Length : 0;

    bool Same(string file, Listed f, CancellationToken stop)
    {
        if (new FileInfo(file) is not { Exists: true } i || i.Length != f.Size) return false;
        using var s = OpenRead(file);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buf = new byte[128 << 10];
        for (int n; (n = s.Read(buf)) > 0;)
        {
            stop.ThrowIfCancellationRequested();
            sha.AppendData(buf, 0, n);
        }
        Unhurried();
        return Hex(sha) == f.Sha;
    }

    static FileStream OpenRead(string file) => new(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1, FileOptions.SequentialScan);
    static string Hex(IncrementalHash h) => Convert.ToHexStringLower(h.GetHashAndReset());

    // (the long form of a path: past 260 characters, as Python's packages can be in here, Windows takes no other)
    static bool Link(string from, string to) => CreateHardLink(@"\\?\" + Path.GetFullPath(to), @"\\?\" + Path.GetFullPath(from), 0);

    /// <summary>A file here already given its place in the new folder: linked, or copied where Windows can't link it. The
    /// bytes copied.</summary>
    static long Take(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        if (!File.Exists(to) && Link(from, to)) return 0;
        var part = to + ".new";
        File.Delete(part);
        bool linked = Link(from, part);
        if (!linked) File.Copy(from, part);
        File.Move(part, to, overwrite: true);
        return linked ? 0 : new FileInfo(to).Length;
    }

    static readonly byte[] ProgramStart = { 0x4D, 0x5A, 0x90, 0, 3, 0, 0, 0 };

    /// <summary>A file's pieces: cut before each program or library inside it (SojournAccess.exe is .NET's and ours one after
    /// another, uncompressed, each beginning with the same eight bytes), and after a mebibyte where none begins sooner.
    /// tools/access.py cuts a release's exe the same way, so a library that hasn't changed is the same piece in both,
    /// wherever in the file it now is.</summary>
    static IEnumerable<(long At, ReadOnlyMemory<byte> Bytes)> Pieces(Stream s)
    {
        var buf = new byte[MiB + 8];
        int have = 0;
        long at = 0;
        while (true)
        {
            for (int n; have < buf.Length && (n = s.Read(buf, have, buf.Length - have)) > 0;) have += n;
            if (have == 0) yield break;
            int next = have > 1 ? buf.AsSpan(1, have - 1).IndexOf(ProgramStart) + 1 : 0;
            int piece = next > 0 ? next : Math.Min(have, MiB);
            yield return (at, buf.AsMemory(0, piece));
            at += piece;
            have -= piece;
            Buffer.BlockCopy(buf, piece, buf, 0, have);
        }
    }

    /// <summary>Where each piece of a file is in it, by its SHA-256.</summary>
    Dictionary<string, long> PiecesOf(string file, CancellationToken stop)
    {
        var at = new Dictionary<string, long>();
        using var s = OpenRead(file);
        foreach (var p in Pieces(s))
        {
            stop.ThrowIfCancellationRequested();
            Unhurried();
            at.TryAdd(Convert.ToHexStringLower(SHA256.HashData(p.Bytes.Span)), p.At);
        }
        return at;
    }

    /// <summary>The stretches of the zip that hold these parts, neighbours as one (a request costs more than the few
    /// bytes between them).</summary>
    static List<(long At, long Length)> Spans(IEnumerable<Part> parts)
    {
        var spans = new List<(long At, long Length)>();
        foreach (var p in parts.OrderBy(p => p.At))
            if (spans.Count > 0 && spans[^1] is var last && p.At - (last.At + last.Length) <= 32 << 10) spans[^1] = (last.At, Math.Max(last.Length, p.At + p.Packed - last.At));
            else spans.Add((p.At, p.Packed));
        return spans;
    }

    /// <summary>A file put together from the exe that's running and what was fetched, on the disk for good, and the one
    /// listed: else InvalidDataException.</summary>
    void Join(Listed f, List<(Part Part, long? Here)> parts, string mine, string to, List<(long At, long Length)> spans,
        Func<(long, long), string> spanFile, Action<int> wrote, CancellationToken stop)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var own = parts.Any(p => p.Here != null) ? new FileStream(mine, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1) : null;
        var buf = new byte[128 << 10];
        using (var o = new FileStream(to, FileMode.Create, FileAccess.Write, FileShare.None, 1))
        {
            void Copy(Stream s, long size)
            {
                for (long left = size; left > 0;)
                {
                    stop.ThrowIfCancellationRequested();
                    Unhurried();
                    int n = s.Read(buf, 0, (int)Math.Min(left, buf.Length));
                    if (n == 0) throw new EndOfStreamException(f.Path);
                    sha.AppendData(buf, 0, n);
                    o.Write(buf, 0, n);
                    left -= n;
                    wrote(n);
                }
            }
            foreach (var (p, here) in parts)
            {
                if (here is { } at)
                {
                    own!.Position = at;
                    Copy(own, p.Size);
                    continue;
                }
                var span = spans.Last(s => s.At <= p.At);
                using var z = new FileStream(spanFile(span), FileMode.Open, FileAccess.Read, FileShare.Read, 1);
                z.Position = p.At - span.At;
                if (parts.Count == 1)
                {
                    using var whole = new DeflateStream(z, CompressionMode.Decompress);
                    Copy(whole, p.Size);
                    continue;
                }
                // one piece of a longer deflate stream, which was flushed at its end: closed with an empty last block
                var packed = new byte[p.Packed + 2];
                z.ReadExactly(packed, 0, (int)p.Packed);
                packed[^2] = 3;
                using var piece = new DeflateStream(new MemoryStream(packed), CompressionMode.Decompress);
                Copy(piece, p.Size);
            }
            o.Flush(flushToDisk: true);
        }
        if (Hex(sha) != f.Sha) throw new InvalidDataException($"{f.Path} isn't the file listed");
    }

    static void Remove(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); else File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>"14 MB", "1.2 GB".</summary>
    public static string Words(long bytes) => bytes >= 1_000_000_000
        ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{bytes / 1e9:0.#} GB") : $"{Math.Max(1, bytes / 1_000_000)} MB";

    // --- fetching ----------------------------------------------------------------------------------------------------------

    /// <summary>length bytes of what's at url from one place in it (null: all of it) into a file, going on from what the
    /// file has, through dropped connections, until nine tries in a row have brought nothing (some three minutes, more where each hangs).</summary>
    void Fetch(string url, long at, long? length, string to, Action<long> had, CancellationToken stop)
    {
        var part = length == null ? to + ".part" : to;
        if (length == null) File.Delete(part);
        for (int tries = 0; ;)
        {
            long have = LengthOf(part);
            if (have > length) { File.Delete(part); have = 0; }
            had(have);
            if (have == length) return;
            try
            {
                using var ask = new HttpRequestMessage(HttpMethod.Get, url);
                if (length is { } whole) ask.Headers.Range = new RangeHeaderValue(at + have, at + whole - 1);
                using var r = Http.Send(ask, HttpCompletionOption.ResponseHeadersRead, stop);
                if (r.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone) throw new UpdateFailed("That build isn't on GitHub any more. A newer one may be on its way.");
                r.EnsureSuccessStatusCode();
                if (length != null && (r.StatusCode != HttpStatusCode.PartialContent || r.Content.Headers.ContentRange?.From != at + have))
                    throw new UpdateFailed("Something between here and GitHub won't send part of a file, so it can't be fetched from here.");
                using var s = r.Content.ReadAsStream(stop);
                using var o = new FileStream(part, FileMode.Append, FileAccess.Write, FileShare.Read, 1);
                var buf = new byte[64 << 10];
                while (true)
                {
                    using var stall = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    stall.CancelAfter(TimeSpan.FromSeconds(30));
                    int n = s.ReadAsync(buf, stall.Token).AsTask().GetAwaiter().GetResult();
                    if (n == 0) break;
                    if (have + n > (length ?? 16L * MiB)) throw new UpdateFailed("GitHub sent more than was asked for, so none of it was used.");
                    o.Write(buf, 0, n);
                    had(have += n);
                    Waiting = false;
                    if (length != null) tries = 0;
                }
                if (have < (length ?? r.Content.Headers.ContentLength ?? 0)) throw new HttpRequestException("cut short");
                if (length != null) return;
                o.Dispose();
                File.Move(part, to, overwrite: true);
                return;
            }
            catch (Exception e) when (e is HttpRequestException or HttpIOException or IOException { InnerException: System.Net.Sockets.SocketException } or OperationCanceledException && !stop.IsCancellationRequested)
            {
                _log($"update: the download stopped at {have:N0} bytes ({e.GetType().Name}: {e.Message})");
                if (++tries > 8) throw new UpdateFailed("The connection to GitHub keeps dropping.", e);
                Waiting = true;
                if (length == null) File.Delete(part);
                if (stop.WaitHandle.WaitOne(TimeSpan.FromSeconds(Math.Min(30, 1 << tries)))) stop.ThrowIfCancellationRequested();
            }
        }
    }

    const int THREAD_MODE_BACKGROUND_BEGIN = 0x10000, THREAD_MODE_BACKGROUND_END = 0x20000, THREAD_PRIORITY_BELOW_NORMAL = -1;
    [DllImport("kernel32.dll")] static extern nint GetCurrentThread();
    [DllImport("kernel32.dll")] static extern bool SetThreadPriority(nint thread, int priority);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateHardLinkW")] static extern bool CreateHardLink(string link, string file, nint attributes);
}
