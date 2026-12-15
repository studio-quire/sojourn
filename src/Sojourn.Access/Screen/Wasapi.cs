using System.Runtime.InteropServices;

namespace Sojourn.Access.Screen;

// Windows' Core Audio, as much of it as a screen played here needs (ScreenSound.cs): the render endpoints' audio sessions
// (whose process, its volumes) and a process tree's loopback capture. Every call is made from an MTA thread of
// ScreenSound's own, never the window's. Claude Opus 5.5, 2026-12-14.

enum EDataFlow { Render, Capture, All }
enum ERole { Console, Multimedia, Communications }

[ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCo { }

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDeviceEnumerator
{
    void EnumAudioEndpoints(EDataFlow flow, uint stateMask, out IMMDeviceCollection devices);
    void GetDefaultAudioEndpoint(EDataFlow flow, ERole role, out IMMDevice device);
    void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
    void RegisterEndpointNotificationCallback(IntPtr client);
    void UnregisterEndpointNotificationCallback(IntPtr client);
}

[ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDeviceCollection
{
    void GetCount(out uint count);
    void Item(uint index, out IMMDevice device);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDevice
{
    void Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    void OpenPropertyStore(uint access, out IntPtr store);
    void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    void GetState(out uint state);
}

[ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioSessionManager2
{
    void GetAudioSessionControl(IntPtr sessionGuid, uint flags, out IntPtr control);
    void GetSimpleAudioVolume(IntPtr sessionGuid, uint flags, out IntPtr volume);
    void GetSessionEnumerator(out IAudioSessionEnumerator e);
    void RegisterSessionNotification(IAudioSessionNotification n);
    void UnregisterSessionNotification(IAudioSessionNotification n);
    void RegisterDuckNotification(IntPtr id, IntPtr n);
    void UnregisterDuckNotification(IntPtr n);
}

[ComImport, Guid("641DD20B-4D41-49CC-ABA3-174B9477BB08"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioSessionNotification
{
    [PreserveSig] int OnSessionCreated(IAudioSessionControl2 session);
}

[ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioSessionEnumerator
{
    void GetCount(out int count);
    void GetSession(int index, out IAudioSessionControl2 session);
}

[ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioSessionControl2
{
    void GetState(out int state);
    void GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
    void SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, ref Guid ctx);
    void GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
    void SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid ctx);
    void GetGroupingParam(out Guid g);
    void SetGroupingParam(ref Guid g, ref Guid ctx);
    void RegisterAudioSessionNotification(IntPtr n);
    void UnregisterAudioSessionNotification(IntPtr n);
    void GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
    void GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
    [PreserveSig] int GetProcessId(out uint pid);
    [PreserveSig] int IsSystemSoundsSession();
    void SetDuckingPreference(int optOut);
}

[ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ISimpleAudioVolume
{
    void SetMasterVolume(float level, ref Guid ctx);
    void GetMasterVolume(out float level);
    void SetMute(int mute, ref Guid ctx);
    void GetMute(out int mute);
}

[ComImport, Guid("1C158861-B533-4B30-B1CF-E853E51C59B8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IChannelAudioVolume
{
    void GetChannelCount(out uint count);
    void SetChannelVolume(uint index, float level, ref Guid ctx);
    void GetChannelVolume(uint index, out float level);
    void SetAllVolumes(uint count, [MarshalAs(UnmanagedType.LPArray)] float[] levels, ref Guid ctx);
    void GetAllVolumes(uint count, [MarshalAs(UnmanagedType.LPArray), Out] float[] levels);
}

[ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioClient
{
    void Initialize(int shareMode, uint flags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
    void GetBufferSize(out uint frames);
    void GetStreamLatency(out long latency);
    void GetCurrentPadding(out uint padding);
    [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
    void GetMixFormat(out IntPtr format);
    void GetDevicePeriod(out long def, out long min);
    void Start();
    void Stop();
    void Reset();
    void SetEventHandle(IntPtr h);
    void GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
}

[ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioCaptureClient
{
    [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devPos, out ulong qpcPos);
    [PreserveSig] int ReleaseBuffer(uint frames);
    [PreserveSig] int GetNextPacketSize(out uint frames);
}

[ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IActivateAudioInterfaceAsyncOperation
{
    void GetActivateResult(out int hr, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
}

[ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IActivateAudioInterfaceCompletionHandler
{
    void ActivateCompleted(IActivateAudioInterfaceAsyncOperation op);
}

[ComImport, Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAgileObject { }

[StructLayout(LayoutKind.Sequential)]
struct WaveFormatEx
{
    public ushort Tag, Channels;
    public uint Rate, BytesPerSec;
    public ushort BlockAlign, Bits, Size;
}

[StructLayout(LayoutKind.Explicit, Size = 24)]
struct PropVariantBlob
{
    [FieldOffset(0)] public ushort Vt;
    [FieldOffset(8)] public uint Size;
    [FieldOffset(16)] public IntPtr Data;
}

[StructLayout(LayoutKind.Sequential)]
struct ProcessLoopbackParams
{
    public int ActivationType;   // AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK = 1
    public uint TargetProcessId;
    public int Mode;             // PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE = 0
}

sealed class ActivationDone : IActivateAudioInterfaceCompletionHandler, IAgileObject
{
    public readonly ManualResetEventSlim Done = new();
    public int Hr;
    public object? Iface;

    public void ActivateCompleted(IActivateAudioInterfaceAsyncOperation op)
    {
        try { op.GetActivateResult(out Hr, out Iface!); }
        catch (Exception e) { Hr = e.HResult; }
        Done.Set();
    }
}

static class Wasapi
{
    public const uint ClsctxAll = 0x17, DeviceActive = 1;
    public const uint StreamLoopback = 0x00020000, StreamAutoConvertPcm = 0x80000000, StreamSrcDefaultQuality = 0x08000000;
    public const uint BufferSilent = 0x2;
    public static readonly Guid AudioClient = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
    public static readonly Guid CaptureClient = new("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
    public static readonly Guid SessionManager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");

    [DllImport("Mmdevapi.dll", ExactSpelling = true, PreserveSig = true)]
    static extern int ActivateAudioInterfaceAsync([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid iid, IntPtr activationParams,
        IActivateAudioInterfaceCompletionHandler handler, out IActivateAudioInterfaceAsyncOperation op);

    public static IMMDeviceEnumerator Enumerator() => (IMMDeviceEnumerator)new MMDeviceEnumeratorCo();

    /// <summary>Every active render endpoint's session manager.</summary>
    public static List<IAudioSessionManager2> SessionManagers()
    {
        var all = new List<IAudioSessionManager2>();
        Enumerator().EnumAudioEndpoints(EDataFlow.Render, DeviceActive, out var devices);
        devices.GetCount(out uint n);
        for (uint i = 0; i < n; i++)
        {
            try
            {
                devices.Item(i, out var d);
                var iid = SessionManager2;
                d.Activate(ref iid, ClsctxAll, IntPtr.Zero, out var o);
                all.Add((IAudioSessionManager2)o);
            }
            catch (COMException) { }   // (a device going away as it's listed)
        }
        return all;
    }

    /// <summary>What a process tree plays, as an IAudioClient to initialise for loopback (Windows 10 2004 and later;
    /// anything older refuses it).</summary>
    public static unsafe IAudioClient ProcessLoopback(uint pid)
    {
        var p = new ProcessLoopbackParams { ActivationType = 1, TargetProcessId = pid, Mode = 0 };
        var pv = new PropVariantBlob { Vt = 65 /* VT_BLOB */, Size = (uint)sizeof(ProcessLoopbackParams), Data = (IntPtr)(&p) };
        var done = new ActivationDone();
        var iid = AudioClient;
        int hr = ActivateAudioInterfaceAsync("VAD\\Process_Loopback", ref iid, (IntPtr)(&pv), done, out var op);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
        if (!done.Done.Wait(5000)) throw new TimeoutException("Windows didn't answer the capture's activation in 5 s");
        GC.KeepAlive(op);
        if (done.Hr < 0) Marshal.ThrowExceptionForHR(done.Hr);
        return (IAudioClient)done.Iface!;
    }

    /// <summary>Float stereo at the rate given (the caller frees it with Marshal.FreeHGlobal).</summary>
    public static unsafe IntPtr FloatStereo(int rate)
    {
        var f = (WaveFormatEx*)Marshal.AllocHGlobal(sizeof(WaveFormatEx));
        *f = new WaveFormatEx { Tag = 3 /* IEEE float */, Channels = 2, Rate = (uint)rate, Bits = 32, BlockAlign = 8, BytesPerSec = (uint)rate * 8, Size = 0 };
        return (IntPtr)f;
    }
}
