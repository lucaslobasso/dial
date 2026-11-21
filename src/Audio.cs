// Core Audio: master/per-app volume, mute, default-device switching. All calls come from one MTA worker thread.
// COM is source-generated (GeneratedComInterface), so it works under Native AOT without reflection.
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Dial;

static partial class Audio
{
    const int Render = 0, Capture = 1;
    const int Console = 0, Multimedia = 1, Communications = 2;
    const int StateActive = 1;

    static readonly Guid ClsidEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    static readonly Guid ClsidPolicyConfig = new("870af99c-171d-4f9e-af0d-e63df40c2bc9");
    static readonly Guid IidEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    static readonly Guid IidPolicyConfig = new("f8679f50-850a-41cf-9c72-430f290290c8");
    static readonly Guid IidEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");
    static readonly Guid IidSessionManager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
    static readonly PropertyKey FriendlyName = new() { Fmtid = new("a45c254e-df1c-4efd-8020-67d146a850e0"), Pid = 14 };

    static readonly StrategyBasedComWrappers Wrappers = new();
    static IMMDeviceEnumerator? _enum;

    sealed class Fail(string message) : Exception(message);

    // ---- public API ----

    public static Feedback ChangeVolume(string? target, int step)
    {
        try
        {
            if (target == null)
            {
                var ep = Activate<IAudioEndpointVolume>(DefaultDevice(Render), IidEndpointVolume);
                ep.GetMasterVolumeLevelScalar(out float cur);
                int pct = Math.Clamp((int)Math.Round(cur * 100) + step, 0, 100);
                if (step != 0) ep.SetMasterVolumeLevelScalar(pct / 100f, 0);
                if (step > 0) ep.SetMute(0, 0);
                ep.GetMute(out int muted);
                return muted != 0 ? new("Muted", pct) : new($"Volume {pct}%", pct);
            }
            var (vols, name) = Resolve(target);
            vols[0].GetMasterVolume(out float c);
            int p = Math.Clamp((int)Math.Round(c * 100) + step, 0, 100);
            foreach (var v in vols)
            {
                if (step != 0) v.SetMasterVolume(p / 100f, 0);
                if (step > 0) v.SetMute(0, 0);
            }
            vols[0].GetMute(out int m);
            return m != 0 ? new($"{name} muted", p) : new($"{name} {p}%", p);
        }
        catch (Fail f) { return new(f.Message); }
        catch (Exception e) { Log.Write("Audio.ChangeVolume: " + e); return new("Volume unavailable"); }
    }

    public static Feedback ToggleMute(string? target)
    {
        try
        {
            if (target == null)
            {
                var ep = Activate<IAudioEndpointVolume>(DefaultDevice(Render), IidEndpointVolume);
                ep.GetMute(out int m);
                ep.SetMute(m != 0 ? 0 : 1, 0);
                if (m == 0) return new("Muted");
                ep.GetMasterVolumeLevelScalar(out float cur);
                int pct = (int)Math.Round(cur * 100);
                return new($"Volume {pct}%", pct);
            }
            var (vols, name) = Resolve(target);
            vols[0].GetMute(out int am);
            int now = am != 0 ? 0 : 1;
            foreach (var v in vols) v.SetMute(now, 0);
            if (now == 1) return new($"{name} muted");
            vols[0].GetMasterVolume(out float c);
            int p = (int)Math.Round(c * 100);
            return new($"{name} {p}%", p);
        }
        catch (Fail f) { return new(f.Message); }
        catch (Exception e) { Log.Write("Audio.ToggleMute: " + e); return new("Mute unavailable"); }
    }

    public static Feedback ToggleMicMute()
    {
        try
        {
            var ep = Activate<IAudioEndpointVolume>(DefaultDevice(Capture), IidEndpointVolume);
            ep.GetMute(out int m);
            ep.SetMute(m != 0 ? 0 : 1, 0);
            return new(m != 0 ? "Mic on" : "Mic muted");
        }
        catch (Fail f) { return new(f.Message); }
        catch (Exception e) { Log.Write("Audio.ToggleMicMute: " + e); return new("Mic unavailable"); }
    }

    public static Feedback CycleDefault(string flow, IReadOnlyList<string>? names)
    {
        try
        {
            int f = FlowOf(flow);
            var list = new List<(string Id, string Name)>();
            foreach (var d in Devices(f))
                if (names == null || names.Count == 0 || names.Any(n => n.Length > 0 && d.Name.Contains(n, StringComparison.OrdinalIgnoreCase)))
                    list.Add(d);
            if (list.Count == 0) throw new Fail(f == Render ? "No matching output" : "No matching mic");
            string? cur = TryDefaultId(f);
            int idx = list.FindIndex(d => d.Id == cur);
            var next = list[(idx + 1) % list.Count];
            Set(next.Id);
            return new($"{(f == Render ? "Output" : "Mic")}: {next.Name}");
        }
        catch (Fail x) { return new(x.Message); }
        catch (Exception e) { Log.Write("Audio.CycleDefault: " + e); return new("Device switch failed"); }
    }

    public static Feedback SetDefault(string flow, string name)
    {
        try
        {
            int f = FlowOf(flow);
            foreach (var d in Devices(f))
                if (d.Name.Contains(name, StringComparison.OrdinalIgnoreCase))
                {
                    Set(d.Id);
                    return new($"{(f == Render ? "Output" : "Mic")}: {d.Name}");
                }
            throw new Fail($"No device \"{name}\"");
        }
        catch (Fail x) { return new(x.Message); }
        catch (Exception e) { Log.Write("Audio.SetDefault: " + e); return new("Device switch failed"); }
    }

    public static List<(string Name, bool IsDefault)> ListDevices(string flow)
    {
        var res = new List<(string, bool)>();
        try
        {
            int f = FlowOf(flow);
            string? def = TryDefaultId(f);
            foreach (var d in Devices(f)) res.Add((d.Name, d.Id == def));
        }
        catch (Exception e) { Log.Write("Audio.ListDevices: " + e); }
        return res;
    }

    // ---- helpers ----

    static int FlowOf(string flow) => flow.Equals("capture", StringComparison.OrdinalIgnoreCase) ? Capture : Render;

    static IMMDeviceEnumerator Enumerator()
    {
        if (_enum != null) return _enum;
        Marshal.ThrowExceptionForHR(CoCreateInstance(ClsidEnumerator, 0, 23, IidEnumerator, out nint p));
        try { return _enum = (IMMDeviceEnumerator)Wrappers.GetOrCreateObjectForComInstance(p, CreateObjectFlags.None); }
        finally { Marshal.Release(p); }
    }

    static IMMDevice DefaultDevice(int flow)
    {
        try { Enumerator().GetDefaultAudioEndpoint(flow, Console, out var d); return d; }
        catch (COMException) { throw new Fail(flow == Render ? "No output device" : "No microphone"); }
    }

    static string? TryDefaultId(int flow)
    {
        try { DefaultDevice(flow).GetId(out string id); return id; }
        catch (Fail) { return null; }
    }

    static List<(string Id, string Name)> Devices(int flow)
    {
        var res = new List<(string, string)>();
        Enumerator().EnumAudioEndpoints(flow, StateActive, out var coll);
        coll.GetCount(out uint n);
        for (uint i = 0; i < n; i++)
        {
            coll.Item(i, out var dev);
            dev.GetId(out string id);
            res.Add((id, NameOf(dev)));
        }
        return res;
    }

    static string NameOf(IMMDevice dev)
    {
        dev.OpenPropertyStore(0, out var store);
        store.GetValue(FriendlyName, out var pv);
        try { return pv.Vt == 31 && pv.P != 0 ? Marshal.PtrToStringUni(pv.P) ?? "" : ""; }
        finally { PropVariantClear(ref pv); }
    }

    static void Set(string id)
    {
        Marshal.ThrowExceptionForHR(CoCreateInstance(ClsidPolicyConfig, 0, 23, IidPolicyConfig, out nint p));
        try
        {
            var pc = (IPolicyConfig)Wrappers.GetOrCreateObjectForComInstance(p, CreateObjectFlags.None);
            pc.SetDefaultEndpoint(id, Console);
            pc.SetDefaultEndpoint(id, Multimedia);
            pc.SetDefaultEndpoint(id, Communications);
        }
        finally { Marshal.Release(p); }
    }

    static T Activate<T>(IMMDevice dev, in Guid iid) where T : class
    {
        dev.Activate(iid, 23, 0, out nint p);
        try { return (T)Wrappers.GetOrCreateObjectForComInstance(p, CreateObjectFlags.None); }
        finally { Marshal.Release(p); }
    }

    static string ProcName(uint pid)
    {
        try { return Process.GetProcessById((int)pid).ProcessName; }
        catch { return ""; }
    }

    static string Pretty(string n) => n.Length == 0 ? n : char.ToUpperInvariant(n[0]) + n[1..];

    // Sessions of the default render device for the target process, or same-named processes (browsers, UWP).
    static (List<ISimpleAudioVolume> Vols, string Name) Resolve(string target)
    {
        var mgr = Activate<IAudioSessionManager2>(DefaultDevice(Render), IidSessionManager2);
        mgr.GetSessionEnumerator(out var en);
        en.GetCount(out int n);
        var sess = new List<(uint Pid, ISimpleAudioVolume Vol)>();
        for (int i = 0; i < n; i++)
        {
            en.GetSession(i, out var c);
            c.GetProcessId(out uint pid);
            if (pid != 0) sess.Add((pid, (ISimpleAudioVolume)c));
        }

        string name;
        Func<(uint Pid, ISimpleAudioVolume Vol), bool> match;
        if (target == "@foreground")
        {
            uint fpid = ForegroundPid();
            if (fpid == 0) throw new Fail("No foreground app");
            name = ProcName(fpid);
            if (sess.Any(s => s.Pid == fpid)) match = s => s.Pid == fpid;
            else match = s => string.Equals(ProcName(s.Pid), name, StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            name = target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? target[..^4] : target;
            match = s => string.Equals(ProcName(s.Pid), name, StringComparison.OrdinalIgnoreCase);
        }
        var vols = sess.Where(match).Select(s => s.Vol).ToList();
        if (vols.Count == 0) throw new Fail($"{Pretty(name)} has no audio");
        return (vols, Pretty(name));
    }

    static uint _childOf, _childPid;

    static uint ForegroundPid()
    {
        nint hwnd = GetForegroundWindow();
        if (hwnd == 0) return 0;
        GetWindowThreadProcessId(hwnd, out uint pid);
        // UWP windows live in ApplicationFrameHost; the app itself owns a child window
        if (pid != 0 && ProcName(pid).Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
        {
            _childOf = pid; _childPid = 0;
            unsafe { EnumChildWindows(hwnd, (nint)(delegate* unmanaged<nint, nint, int>)&ChildCb, 0); }
            if (_childPid != 0) return _childPid;
        }
        return pid;
    }

    [UnmanagedCallersOnly]
    static int ChildCb(nint hwnd, nint lParam)
    {
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid != 0 && pid != _childOf) { _childPid = pid; return 0; }
        return 1;
    }

    // ---- Win32 ----

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid clsid, nint outer, uint ctx, in Guid iid, out nint ppv);
    [LibraryImport("ole32.dll")]
    private static partial int PropVariantClear(ref PropVariant pv);
    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();
    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumChildWindows(nint parent, nint proc, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    internal struct PropertyKey { public Guid Fmtid; public uint Pid; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PropVariant { public ushort Vt, R1, R2, R3; public nint P, P2; }

    // ---- COM (vtable order matters; unused methods keep placeholder signatures) ----

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16), Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    internal partial interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        void GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        void GetDevice(string id, out IMMDevice device);
        void RegisterEndpointNotificationCallback(nint client);
        void UnregisterEndpointNotificationCallback(nint client);
    }

    [GeneratedComInterface, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
    internal partial interface IMMDeviceCollection
    {
        void GetCount(out uint count);
        void Item(uint index, out IMMDevice device);
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16), Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    internal partial interface IMMDevice
    {
        void Activate(in Guid iid, uint clsCtx, nint activationParams, out nint iface);
        void OpenPropertyStore(int access, out IPropertyStore store);
        void GetId(out string id);
        void GetState(out int state);
    }

    [GeneratedComInterface, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99")]
    internal partial interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        void GetValue(in PropertyKey key, out PropVariant value);
        void SetValue(in PropertyKey key, in PropVariant value);
        void Commit();
    }

    [GeneratedComInterface, Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    internal partial interface IAudioEndpointVolume
    {
        void RegisterControlChangeNotify(nint notify);
        void UnregisterControlChangeNotify(nint notify);
        void GetChannelCount(out uint count);
        void SetMasterVolumeLevel(float db, nint ctx);
        void SetMasterVolumeLevelScalar(float level, nint ctx);
        void GetMasterVolumeLevel(out float db);
        void GetMasterVolumeLevelScalar(out float level);
        void SetChannelVolumeLevel(uint ch, float db, nint ctx);
        void SetChannelVolumeLevelScalar(uint ch, float level, nint ctx);
        void GetChannelVolumeLevel(uint ch, out float db);
        void GetChannelVolumeLevelScalar(uint ch, out float level);
        void SetMute(int mute, nint ctx);
        void GetMute(out int mute);
    }

    [GeneratedComInterface, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F")]
    internal partial interface IAudioSessionManager2
    {
        void GetAudioSessionControl(nint groupId, uint flags, out nint control);
        void GetSimpleAudioVolume(nint groupId, uint flags, out nint volume);
        void GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [GeneratedComInterface, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8")]
    internal partial interface IAudioSessionEnumerator
    {
        void GetCount(out int count);
        void GetSession(int index, out IAudioSessionControl2 session);
    }

    [GeneratedComInterface, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d")]
    internal partial interface IAudioSessionControl2
    {
        void GetState(out int state);
        void GetDisplayName(nint name);
        void SetDisplayName(nint name, nint ctx);
        void GetIconPath(nint path);
        void SetIconPath(nint path, nint ctx);
        void GetGroupingParam(nint g);
        void SetGroupingParam(nint g, nint ctx);
        void RegisterAudioSessionNotification(nint n);
        void UnregisterAudioSessionNotification(nint n);
        void GetSessionIdentifier(nint id);
        void GetSessionInstanceIdentifier(nint id);
        void GetProcessId(out uint pid);
        void IsSystemSoundsSession();
        void SetDuckingPreference(int optOut);
    }

    [GeneratedComInterface, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8")]
    internal partial interface ISimpleAudioVolume
    {
        void SetMasterVolume(float level, nint ctx);
        void GetMasterVolume(out float level);
        void SetMute(int mute, nint ctx);
        void GetMute(out int mute);
    }

    // Undocumented, stable since Win7.
    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16), Guid("f8679f50-850a-41cf-9c72-430f290290c8")]
    internal partial interface IPolicyConfig
    {
        void GetMixFormat(nint a, nint b);
        void GetDeviceFormat(nint a, int b, nint c);
        void ResetDeviceFormat(nint a);
        void SetDeviceFormat(nint a, nint b, nint c);
        void GetProcessingPeriod(nint a, int b, nint c, nint d);
        void SetProcessingPeriod(nint a, nint b);
        void GetShareMode(nint a, nint b);
        void SetShareMode(nint a, nint b);
        void GetPropertyValue(nint a, int b, nint c, nint d);
        void SetPropertyValue(nint a, int b, nint c, nint d);
        void SetDefaultEndpoint(string deviceId, int role);
        void SetEndpointVisibility(nint a, int b);
    }
}
