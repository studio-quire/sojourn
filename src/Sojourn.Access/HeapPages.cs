using System.Runtime.InteropServices;

namespace Sojourn.Access;

/// <summary>
/// Where the managed heap's pages are: in the working set, out of it but still in RAM, or paged out
/// (<see cref="HeapReturn"/> asks before it holds every thread: a collection that meets a paged-out page waits for the
/// disk with all of them). The collector reserves one range for the heap, so the committed blocks of the allocation any
/// managed object is in are the heap (its own bookkeeping, a few percent more, is elsewhere and not counted), and
/// QueryWorkingSetEx says where each page is. For a page out of the working set it has two bits that aren't documented
/// (Location in phnt's MEMORY_WORKING_SET_EX_BLOCK: 0 never written or all zeros, 1 still in RAM, 2 in the page file,
/// Windows' compressed memory most likely among it); whether this Windows fills them in is tried on a page of our own, and if
/// not, every page out of the working set counts as paged out. Claude Opus 5.5, 2026-12-06.
/// </summary>
static class HeapPages
{
    const int PageSize = 4096, Chunk = 4096;   // (pages asked about at once: the array stays off the large object heap)
    static readonly Lazy<bool> Located = new(LocationFilledIn);

    /// <param name="Committed">bytes; <paramref name="In"/> of them in the working set, <paramref name="Near"/> out of it but costing no disk</param>
    /// <param name="Out">bytes paged out, in <paramref name="Runs"/> of neighbouring pages</param>
    public sealed record Reading(long Committed, long In, long Near, long Out, List<(nint At, int Pages)> Runs);

    public static Reading? Read()
    {
        nint heap;
        var pin = GCHandle.Alloc(new byte[1], GCHandleType.Pinned);
        try
        {
            if (VirtualQuery(pin.AddrOfPinnedObject(), out var m, Marshal.SizeOf<MemoryInfo>()) == 0) return null;
            heap = m.AllocationBase;
        }
        finally { pin.Free(); }
        long committed = 0, inSet = 0, near = 0, paged = 0;
        var runs = new List<(nint At, int Pages)>();
        var pages = new PageInfo[Chunk];
        int entry = Marshal.SizeOf<PageInfo>();
        for (nint at = heap; VirtualQuery(at, out var m, Marshal.SizeOf<MemoryInfo>()) != 0 && m.AllocationBase == heap; at = m.Base + m.Size)
        {
            if (m.State != MemCommit) continue;
            committed += m.Size;
            for (long off = 0; off < m.Size; off += (long)Chunk * PageSize)
            {
                int n = (int)Math.Min(Chunk, (m.Size - off) / PageSize);
                for (int i = 0; i < n; i++) pages[i].At = m.Base + (nint)(off + (long)i * PageSize);
                if (!QueryWorkingSetEx(-1, pages, n * entry)) return null;
                for (int i = 0; i < n; i++)
                {
                    var f = pages[i].Flags;
                    if ((f & 1) != 0) inSet += PageSize;
                    else if (Located.Value && Location(f) != InPageFile) near += PageSize;
                    else
                    {
                        paged += PageSize;
                        if (runs.Count > 0 && runs[^1] is var (first, count) && first + (nint)count * PageSize == pages[i].At) runs[^1] = (first, count + 1);
                        else runs.Add((pages[i].At, 1));
                    }
                }
            }
        }
        return new Reading(committed, inSet, near, paged, runs);
    }

    /// <summary>Reads the paged-out pages back into RAM on the calling thread, the others running on, until done or
    /// <paramref name="goOn"/> (asked every 16 pages) says no. ReadProcessMemory because a collection meanwhile may let
    /// go of a page, which it answers with a failure where a plain read would crash.</summary>
    public static void ReadBack(Reading r, Func<bool> goOn)
    {
        int n = 0;
        foreach (var (at, count) in r.Runs)
            for (int i = 0; i < count; i++)
            {
                if (n++ % 16 == 0 && !goOn()) return;
                ReadProcessMemory(-1, at + (nint)i * PageSize, out _, 1, out _);
            }
    }

    const int StillInRam = 1, InPageFile = 2;
    static int Location(nint flags) => (int)(flags >> 22) & 3;

    static bool LocationFilledIn()
    {
        nint page = VirtualAlloc(0, PageSize, MemCommit | MemReserve, PageReadWrite);
        if (page == 0) return false;
        try
        {
            Marshal.WriteInt32(page, 1);
            VirtualUnlock(page, PageSize);   // (a page that wasn't locked: it leaves the working set, still in RAM)
            var info = new[] { new PageInfo { At = page } };
            return QueryWorkingSetEx(-1, info, Marshal.SizeOf<PageInfo>()) && (info[0].Flags & 1) == 0 && Location(info[0].Flags) == StillInRam;
        }
        finally { VirtualFree(page, 0, MemRelease); }
    }

    // --- the page file's disk -------------------------------------------------------------------------------------------

    /// <summary>"C:, a spinning disk" for each drive with a page file, by whether Windows says its disk has a seek
    /// penalty (no admin rights needed).</summary>
    public static string PageFileDisks()
    {
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management");
        var drives = (key?.GetValue("ExistingPageFiles") as string[] ?? [])
            .Select(f => f.Replace(@"\??\", "")).Where(f => f.Length > 2 && f[1] == ':').Select(f => f[..2].ToUpperInvariant()).Distinct().ToList();
        return drives.Count == 0 ? "none found" : string.Join("; ", drives.Select(d => $"{d}, " + SeekPenalty(d) switch
        {
            true => "a spinning disk",
            false => "a solid-state disk",
            null => "a disk Windows doesn't tell the kind of",
        }));
    }

    static bool? SeekPenalty(string drive)
    {
        using var volume = CreateFile($@"\\.\{drive}", 0, 3 /* shared */, 0, 3 /* existing */, 0, 0);
        if (volume.IsInvalid) return null;
        var query = new PropertyQuery { Property = 7 /* StorageDeviceSeekPenaltyProperty */ };
        return DeviceIoControl(volume, 0x2D1400 /* IOCTL_STORAGE_QUERY_PROPERTY */, ref query, Marshal.SizeOf<PropertyQuery>(),
            out var answer, Marshal.SizeOf<SeekPenaltyAnswer>(), out int got, 0) && got >= Marshal.SizeOf<SeekPenaltyAnswer>() ? answer.Penalty != 0 : null;
    }

    const uint MemCommit = 0x1000, MemReserve = 0x2000, MemRelease = 0x8000, PageReadWrite = 4;

    [StructLayout(LayoutKind.Sequential)] struct MemoryInfo { public nint Base, AllocationBase; public uint AllocationProtect; public ushort Partition; public nint Size; public uint State, Protect, Type; }
    [StructLayout(LayoutKind.Sequential)] struct PageInfo { public nint At, Flags; }
    [StructLayout(LayoutKind.Sequential)] struct PropertyQuery { public int Property, Type; public int Extra; }
    [StructLayout(LayoutKind.Sequential)] struct SeekPenaltyAnswer { public int Version, Size; public byte Penalty; }

    [DllImport("kernel32.dll")] static extern nint VirtualQuery(nint at, out MemoryInfo info, nint length);
    [DllImport("kernel32.dll")] static extern nint VirtualAlloc(nint at, nint size, uint type, uint protect);
    [DllImport("kernel32.dll")] static extern bool VirtualFree(nint at, nint size, uint type);
    [DllImport("kernel32.dll")] static extern bool VirtualUnlock(nint at, nint size);
    [DllImport("kernel32.dll")] static extern bool ReadProcessMemory(nint process, nint at, out byte value, nint size, out nint read);
    [DllImport("psapi.dll")] static extern bool QueryWorkingSetEx(nint process, [In, Out] PageInfo[] pages, int size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle device, uint code, ref PropertyQuery query, int querySize,
        out SeekPenaltyAnswer answer, int answerSize, out int returned, nint overlapped);
}
