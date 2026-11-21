// Display control for Dial: screen topology (extend / one screen / duplicate) and per-monitor rotation.
// Raw Win32 (user32 display APIs), blittable structs only, no reflection. Public methods never throw.
using System.Runtime.InteropServices;

namespace Dial;

static unsafe class Display
{
    // ---- public API ----

    /// <summary>mode: extend | internal | external | clone (what DisplaySwitch.exe does).</summary>
    public static Feedback SetTopology(string mode)
    {
        try
        {
            string key = (mode ?? "").Trim().ToLowerInvariant();
            if (!TopologyOf(key, out uint topo, out string label)) return new Feedback("Unknown display mode: " + mode);
            uint flags = (DryRun ? SDC_VALIDATE : SDC_APPLY) | topo;
            int rc = SetDisplayConfig(0, null, 0, null, flags);
            LastResult = rc;
            if (rc != 0) { Log.Write($"Display: SetDisplayConfig({key}) failed: {rc}"); return new Feedback($"Display change failed ({rc})"); }
            return new Feedback(label);
        }
        catch (Exception e) { Log.Write("Display.SetTopology: " + e.Message); return new Feedback("Display change failed"); }
    }

    /// <summary>Next mode in <paramref name="modes"/> after the current topology (wraps; unknown current -> first).</summary>
    public static Feedback CycleTopology(IReadOnlyList<string> modes)
    {
        try
        {
            if (modes == null || modes.Count == 0) return new Feedback("No display modes set");
            string? cur = CurrentTopology();
            int i = -1;
            for (int k = 0; k < modes.Count; k++)
                if (string.Equals(modes[k]?.Trim(), cur, StringComparison.OrdinalIgnoreCase)) { i = k; break; }
            return SetTopology(modes[(i + 1) % modes.Count]);
        }
        catch (Exception e) { Log.Write("Display.CycleTopology: " + e.Message); return new Feedback("Display change failed"); }
    }

    /// <summary>monitor: "1"/"2" (Windows display number) or part of the friendly name. orientations: "0","90","180","270".</summary>
    public static Feedback Rotate(string monitor, IReadOnlyList<string> orientations)
    {
        try
        {
            var degs = new List<int>();
            if (orientations != null)
                foreach (var o in orientations)
                    if (int.TryParse(o?.Trim(), out int d) && (d is 0 or 90 or 180 or 270)) degs.Add(d);
            if (degs.Count == 0) { degs.Add(0); degs.Add(90); }

            string spec = (monitor ?? "").Trim();
            var mons = ActiveMonitors();
            Mon? m = null;
            if (int.TryParse(spec, out int num))
            {
                foreach (var x in mons) if (x.Num == num) m = x;
                if (m == null) return new Feedback($"Screen {num} is off");
            }
            else if (spec.Length > 0)
            {
                foreach (var x in mons) if (x.Name.Contains(spec, StringComparison.OrdinalIgnoreCase)) { m = x; break; }
                if (m == null) return new Feedback($"Monitor not found: {spec}");
            }
            else return new Feedback("No monitor set");

            var mon = m.Value;
            DEVMODEW dm = default;
            if (!Current(mon.Gdi, &dm)) return new Feedback($"Screen {mon.Num} is off");

            int curDeg = (int)dm.dmDisplayOrientation * 90;
            int idx = degs.IndexOf(curDeg);
            int next = degs[(idx + 1) % degs.Count];
            uint newO = (uint)(next / 90);

            bool curPortrait = (dm.dmDisplayOrientation & 1) == 1, newPortrait = (newO & 1) == 1;
            if (curPortrait != newPortrait) (dm.dmPelsWidth, dm.dmPelsHeight) = (dm.dmPelsHeight, dm.dmPelsWidth);
            dm.dmDisplayOrientation = newO;
            dm.dmFields |= DM_DISPLAYORIENTATION | DM_PELSWIDTH | DM_PELSHEIGHT;

            int rc;
            fixed (char* dev = mon.Gdi) rc = ChangeDisplaySettingsExW(dev, &dm, 0, DryRun ? CDS_TEST : CDS_UPDATEREGISTRY, 0);
            LastResult = rc;
            if (rc != 0) { Log.Write($"Display: rotate {mon.Gdi} to {next} failed: {rc}"); return new Feedback($"Screen {mon.Num}: rotate failed ({rc})"); }
            return new Feedback($"Screen {mon.Num}: {OrientationText(newO)}");
        }
        catch (Exception e) { Log.Write("Display.Rotate: " + e.Message); return new Feedback("Rotate failed"); }
    }

    /// <summary>Active monitors, e.g. "1: Odyssey G40B — 1920×1080, landscape", ordered by number.</summary>
    public static List<string> ListMonitors()
    {
        var res = new List<string>();
        try
        {
            foreach (var m in ActiveMonitors())
            {
                DEVMODEW dm = default;
                string info = Current(m.Gdi, &dm) ? $"{dm.dmPelsWidth}\u00D7{dm.dmPelsHeight}, {OrientationText(dm.dmDisplayOrientation)}" : "off";
                res.Add($"{m.Num}: {m.Name} \u2014 {info}");
            }
        }
        catch (Exception e) { Log.Write("Display.ListMonitors: " + e.Message); }
        return res;
    }

    // ---- test hooks (the app never sets these) ----
    /// <summary>DIAL_DISPLAY_DRYRUN=1: validate topology/rotation changes without applying them (tests).</summary>
    internal static readonly bool DryRun = Environment.GetEnvironmentVariable("DIAL_DISPLAY_DRYRUN") == "1";
    internal static int LastResult;
    internal static string? CurrentTopology()
    {
        try
        {
            uint topo;
            if (!Query(QDC_DATABASE_CURRENT, out _, out _, &topo)) return null;
            return topo switch { SDC_TOPOLOGY_INTERNAL => "internal", SDC_TOPOLOGY_CLONE => "clone", SDC_TOPOLOGY_EXTEND => "extend", SDC_TOPOLOGY_EXTERNAL => "external", _ => null };
        }
        catch { return null; }
    }

    // ---- helpers ----

    static string OrientationText(uint o) => o switch { 1 => "portrait", 2 => "landscape (flipped)", 3 => "portrait (flipped)", _ => "landscape" };

    static bool TopologyOf(string key, out uint topo, out string label)
    {
        switch (key)
        {
            case "extend": topo = SDC_TOPOLOGY_EXTEND; label = "Extend"; return true;
            case "internal": topo = SDC_TOPOLOGY_INTERNAL; label = "Screen 1 only"; return true;
            case "external": topo = SDC_TOPOLOGY_EXTERNAL; label = "Screen 2 only"; return true;
            case "clone": topo = SDC_TOPOLOGY_CLONE; label = "Duplicate"; return true;
        }
        topo = 0; label = ""; return false;
    }

    readonly record struct Mon(int Num, string Gdi, string Name);

    static bool Current(string gdi, DEVMODEW* dm)
    {
        *dm = default;
        dm->dmSize = (ushort)sizeof(DEVMODEW);
        fixed (char* dev = gdi) return EnumDisplaySettingsExW(dev, ENUM_CURRENT_SETTINGS, dm, 0) != 0;
    }

    // QueryDisplayConfig with the buffer-size retry loop; returns the active paths (or database-current topology).
    static bool Query(uint flags, out PATH_INFO[] paths, out MODE_INFO[] modes, uint* topology)
    {
        paths = []; modes = [];
        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (GetDisplayConfigBufferSizes(flags, out uint np, out uint nm) != 0) return false;
            var p = new PATH_INFO[Math.Max(np, 1u)];
            var m = new MODE_INFO[Math.Max(nm, 1u)];
            int rc;
            fixed (PATH_INFO* pp = p) fixed (MODE_INFO* mp = m) rc = QueryDisplayConfig(flags, ref np, pp, ref nm, mp, topology);
            if (rc == 122) continue; // ERROR_INSUFFICIENT_BUFFER: the config changed between the two calls
            if (rc != 0) return false;
            paths = p[..(int)np]; modes = m[..(int)nm];
            return true;
        }
        return false;
    }

    static List<Mon> ActiveMonitors()
    {
        var res = new List<Mon>();
        if (!Query(QDC_ONLY_ACTIVE_PATHS, out var paths, out _, null)) return res;
        var seen = new HashSet<int>();
        foreach (var p in paths)
        {
            SOURCE_NAME s = default;
            s.type = 1; s.size = (uint)sizeof(SOURCE_NAME); s.adapter = p.srcAdapter; s.id = p.srcId;
            if (DisplayConfigGetDeviceInfo(&s) != 0) continue;
            string gdi = new string(s.name);
            const string pre = @"\\.\DISPLAY";
            if (!gdi.StartsWith(pre, StringComparison.OrdinalIgnoreCase) || !int.TryParse(gdi.AsSpan(pre.Length), out int num)) continue;
            if (!seen.Add(num)) continue;

            TARGET_NAME t = default;
            t.type = 2; t.size = (uint)sizeof(TARGET_NAME); t.adapter = p.tgtAdapter; t.id = p.tgtId;
            string name = DisplayConfigGetDeviceInfo(&t) == 0 ? new string(t.friendly) : "";
            if (name.Length == 0) name = "Display " + num;
            res.Add(new Mon(num, gdi, name));
        }
        res.Sort((a, b) => a.Num.CompareTo(b.Num));
        return res;
    }

    // ---- Win32 ----

    const uint SDC_TOPOLOGY_INTERNAL = 1, SDC_TOPOLOGY_CLONE = 2, SDC_TOPOLOGY_EXTEND = 4, SDC_TOPOLOGY_EXTERNAL = 8;
    const uint SDC_VALIDATE = 0x40, SDC_APPLY = 0x80;
    const uint QDC_ONLY_ACTIVE_PATHS = 2, QDC_DATABASE_CURRENT = 4;
    const uint DM_DISPLAYORIENTATION = 0x80, DM_PELSWIDTH = 0x80000, DM_PELSHEIGHT = 0x100000;
    const uint CDS_UPDATEREGISTRY = 1, CDS_TEST = 2;
    const uint ENUM_CURRENT_SETTINGS = 0xFFFFFFFF;

    [StructLayout(LayoutKind.Sequential)] internal struct LUID { public uint Low; public int High; }

    // DISPLAYCONFIG_PATH_INFO, 72 bytes
    [StructLayout(LayoutKind.Sequential)]
    internal struct PATH_INFO
    {
        public LUID srcAdapter; public uint srcId, srcModeIdx, srcStatus;
        public LUID tgtAdapter; public uint tgtId, tgtModeIdx, outputTech, rotation, scaling, refreshNum, refreshDen, scanline, targetAvailable, tgtStatus;
        public uint flags;
    }

    // DISPLAYCONFIG_MODE_INFO, 64 bytes (the union is never read, only passed through)
    [StructLayout(LayoutKind.Sequential, Size = 64)]
    internal struct MODE_INFO { public uint infoType, id; public LUID adapter; }

    [StructLayout(LayoutKind.Sequential)]
    struct SOURCE_NAME { public uint type, size; public LUID adapter; public uint id; public fixed char name[32]; }

    [StructLayout(LayoutKind.Sequential)]
    struct TARGET_NAME
    {
        public uint type, size; public LUID adapter; public uint id;
        public uint flags, outputTech; public ushort manufacturer, product; public uint connector;
        public fixed char friendly[64]; public fixed char path[128];
    }

    // DEVMODEW, 220 bytes, display flavour of the union (position + orientation)
    [StructLayout(LayoutKind.Sequential)]
    internal struct DEVMODEW
    {
        public fixed char dmDeviceName[32];
        public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public uint dmFields;
        public int dmPositionX, dmPositionY;
        public uint dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        public fixed char dmFormName[32];
        public ushort dmLogPixels;
        public uint dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency,
            dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    internal static int SizeOfDevMode => sizeof(DEVMODEW);
    internal static int SizeOfPath => sizeof(PATH_INFO);
    internal static int SizeOfMode => sizeof(MODE_INFO);

    [DllImport("user32.dll", ExactSpelling = true)] static extern int SetDisplayConfig(uint numPaths, PATH_INFO* paths, uint numModes, MODE_INFO* modes, uint flags);
    [DllImport("user32.dll", ExactSpelling = true)] static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPaths, out uint numModes);
    [DllImport("user32.dll", ExactSpelling = true)] static extern int QueryDisplayConfig(uint flags, ref uint numPaths, PATH_INFO* paths, ref uint numModes, MODE_INFO* modes, uint* topology);
    [DllImport("user32.dll", ExactSpelling = true)] static extern int DisplayConfigGetDeviceInfo(void* header);
    [DllImport("user32.dll", ExactSpelling = true)] static extern int EnumDisplaySettingsExW(char* device, uint mode, DEVMODEW* dm, uint flags);
    [DllImport("user32.dll", ExactSpelling = true)] static extern int ChangeDisplaySettingsExW(char* device, DEVMODEW* dm, nint hwnd, uint flags, nint param);
}
