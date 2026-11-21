// The DOIO pad (QMK + VIA raw HID, usage page 0xFF60 / usage 0x61). Reads and writes the keymap and macro buffer by
// raw buffer position (0x12/0x13, 0x0E/0x0F), because the matrix size is unknown. `Dial.exe --pad dump|backup|apply|restore`.
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Dial;

static unsafe class Pad
{
    const int Positions = 8;        // keys + knob (3 states) per layer
    const int ChunkMax = 28;        // VIA buffer commands carry at most 28 data bytes
    const int WriteChunkMax = 24;
    const int TimeoutMs = 1000;

    // ---------------------------------------------------------------- public API

    public static bool IsConnected(ushort vid = 0xFEED, ushort pid = 0x6060) => FindPath(vid, pid) is not null;

    /// <summary>Saves keymap + macro buffer + protocol + layer count to a JSON file.</summary>
    public static void Backup(string path)
    {
        using var d = OpenOrThrow();
        var s = ReadState(d);
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteString("vid", "FEED");
            w.WriteString("pid", "6060");
            w.WriteNumber("protocol", s.Protocol);
            w.WriteNumber("layers", s.Layers);
            w.WriteNumber("positions", Positions);
            w.WriteStartArray("keymap");
            for (int l = 0; l < s.Layers; l++)
            {
                w.WriteStartArray();
                for (int p = 0; p < Positions; p++) w.WriteStringValue(Code(s.Keymap, l, p).ToString("x4"));
                w.WriteEndArray();
            }
            w.WriteEndArray();
            w.WriteString("macros", Convert.ToHexString(s.Macros).ToLowerInvariant());
            w.WriteString("savedAt", DateTime.Now.ToString("o"));
            w.WriteEndObject();
        }
        File.WriteAllBytes(path, ms.ToArray());
        Log.Write($"pad: backup written to {path}");
    }

    /// <summary>Layer 0 = F13..F20, layers 1..3 = transparent. Macros untouched. Verified by reading back.</summary>
    public static void ApplyFKeys()
    {
        using var d = OpenOrThrow();
        int layers = GetLayers(d);
        var map = new byte[layers * Positions * 2];
        for (int l = 0; l < layers; l++)
            for (int p = 0; p < Positions; p++)
            {
                ushort code = l == 0 ? (ushort)(0x0068 + p) : (ushort)0x0001;
                int o = (l * Positions + p) * 2;
                map[o] = (byte)(code >> 8);
                map[o + 1] = (byte)code;
            }
        WriteBuffer(d, 0x13, 0, map);
        VerifyKeymap(d, map);
        Log.Write("pad: F13-F20 applied");
    }

    /// <summary>Puts back a Backup() file: keymap, and the macro buffer only if it differs.</summary>
    public static void Restore(string path)
    {
        byte[] map, macros;
        int layers;
        using (var doc = JsonDocument.Parse(File.ReadAllText(path)))
        {
            var root = doc.RootElement;
            layers = root.GetProperty("layers").GetInt32();
            var km = root.GetProperty("keymap");
            if (km.GetArrayLength() != layers) throw new InvalidOperationException("Backup file is inconsistent (layer count).");
            map = new byte[layers * Positions * 2];
            int l = 0;
            foreach (var layer in km.EnumerateArray())
            {
                if (layer.GetArrayLength() != Positions) throw new InvalidOperationException("Backup file is inconsistent (positions).");
                int p = 0;
                foreach (var v in layer.EnumerateArray())
                {
                    ushort code = Convert.ToUInt16(v.GetString(), 16);
                    int o = (l * Positions + p) * 2;
                    map[o] = (byte)(code >> 8);
                    map[o + 1] = (byte)code;
                    p++;
                }
                l++;
            }
            macros = Convert.FromHexString(root.GetProperty("macros").GetString() ?? "");
        }
        using var d = OpenOrThrow();
        if (GetLayers(d) != layers) throw new InvalidOperationException($"Backup has {layers} layers, the pad has {GetLayers(d)}.");
        var cur = ReadState(d);
        if (cur.Macros.Length != macros.Length) throw new InvalidOperationException("Backup macro buffer size differs from the pad's.");
        WriteBuffer(d, 0x13, 0, map);
        VerifyKeymap(d, map);
        if (!cur.Macros.AsSpan().SequenceEqual(macros))
        {
            WriteBuffer(d, 0x0F, 0, macros);
            if (!ReadBuffer(d, 0x0E, 0, macros.Length).AsSpan().SequenceEqual(macros))
                throw new InvalidOperationException("Macro buffer read back differs from what was written.");
        }
        Log.Write($"pad: restored from {path}");
    }

    /// <summary>Readable keymap and macros.</summary>
    public static string Dump()
    {
        using var d = OpenOrThrow();
        var s = ReadState(d);
        var sb = new StringBuilder();
        sb.AppendLine($"DOIO pad  VIA protocol {s.Protocol}, {s.Layers} layers, {s.Macros.Length} bytes of macros");
        for (int l = 0; l < s.Layers; l++)
        {
            sb.Append($"Layer {l}:");
            for (int p = 0; p < Positions; p++)
            {
                ushort c = Code(s.Keymap, l, p);
                sb.Append($"  [{p}] {KeyName(c)}");
            }
            sb.AppendLine();
        }
        var macros = SplitMacros(s.Macros);
        sb.AppendLine("Macros:");
        bool any = false;
        for (int i = 0; i < macros.Count; i++)
        {
            if (macros[i].Length == 0) continue;
            any = true;
            sb.AppendLine($"  M{i}: {DecodeMacro(macros[i])}");
        }
        if (!any) sb.AppendLine("  (none)");
        return sb.ToString().TrimEnd();
    }

    /// <summary>Args after "--pad": dump | backup &lt;file&gt; | apply [backupFile] | restore &lt;file&gt;. Returns 0 / 1.</summary>
    public static int Cli(string[] args)
    {
        AttachConsole(0xFFFFFFFF);
        try
        {
            if (args.Length > 0 && args[0] == "--pad") args = args[1..];
            string cmd = args.Length > 0 ? args[0].ToLowerInvariant() : "";
            switch (cmd)
            {
                case "dump":
                    Console.WriteLine(Dump());
                    return 0;
                case "backup":
                    if (args.Length < 2) return Fail("usage: --pad backup <file>");
                    Backup(args[1]);
                    Console.WriteLine($"Backup written: {Path.GetFullPath(args[1])}");
                    return 0;
                case "apply":
                {
                    string file = args.Length > 1 ? args[1]
                        : Path.Combine(Paths.App, $"pad-backup-{DateTime.Now:yyyyMMdd-HHmmss}.json");
                    Backup(file);
                    Console.WriteLine($"Backup written: {Path.GetFullPath(file)}");
                    ApplyFKeys();
                    Console.WriteLine("Applied: layer 0 = F13..F20, layers 1-3 transparent (verified).");
                    Console.WriteLine(Dump());
                    return 0;
                }
                case "restore":
                    if (args.Length < 2) return Fail("usage: --pad restore <file>");
                    Restore(args[1]);
                    Console.WriteLine("Restored (verified).");
                    return 0;
                default:
                    return Fail("usage: --pad dump | backup <file> | apply [backupFile] | restore <file>");
            }
        }
        catch (Exception e)
        {
            return Fail(e.Message);
        }
    }

    static int Fail(string msg)
    {
        Console.Error.WriteLine(msg);
        Log.Write("pad: " + msg);
        return 1;
    }

    // ---------------------------------------------------------------- VIA protocol

    sealed class State
    {
        public int Protocol, Layers;
        public byte[] Keymap = [];
        public byte[] Macros = [];
    }

    static ushort Code(byte[] map, int layer, int pos) { int o = (layer * Positions + pos) * 2; return (ushort)((map[o] << 8) | map[o + 1]); }

    static Dev OpenOrThrow()
    {
        var path = FindPath(0xFEED, 0x6060) ?? throw new InvalidOperationException("DOIO pad (FEED:6060, VIA interface) not found.");
        return Dev.Open(path) ?? throw new InvalidOperationException("Could not open the DOIO pad's VIA interface (in use?).");
    }

    static int GetLayers(Dev d)
    {
        var r = d.Transact(0x11);
        int n = r[1];
        if (n is < 1 or > 16) throw new InvalidOperationException($"Unexpected layer count {n}.");
        return n;
    }

    static State ReadState(Dev d)
    {
        var s = new State();
        var r = d.Transact(0x01);
        s.Protocol = (r[1] << 8) | r[2];
        s.Layers = GetLayers(d);
        s.Keymap = ReadBuffer(d, 0x12, 0, s.Layers * Positions * 2);
        r = d.Transact(0x0D);
        int size = (r[1] << 8) | r[2];
        if (size > 16384) throw new InvalidOperationException($"Unexpected macro buffer size {size}.");
        s.Macros = ReadBuffer(d, 0x0E, 0, size);
        return s;
    }

    static byte[] ReadBuffer(Dev d, byte cmd, int offset, int length)
    {
        var res = new byte[length];
        for (int done = 0; done < length;)
        {
            int n = Math.Min(ChunkMax, length - done);
            int o = offset + done;
            var r = d.Transact(cmd, (byte)(o >> 8), (byte)o, (byte)n);
            Array.Copy(r, 4, res, done, n);
            done += n;
        }
        return res;
    }

    static void WriteBuffer(Dev d, byte cmd, int offset, byte[] data)
    {
        for (int done = 0; done < data.Length;)
        {
            // This DOIO firmware drops the last 2 bytes of a full 28-byte write (verified on the pad), so writes use 24.
            int n = Math.Min(WriteChunkMax, data.Length - done);
            int o = offset + done;
            var args = new byte[3 + n];
            args[0] = (byte)(o >> 8); args[1] = (byte)o; args[2] = (byte)n;
            Array.Copy(data, done, args, 3, n);
            d.Transact(cmd, args);
            done += n;
        }
    }

    static void VerifyKeymap(Dev d, byte[] expected)
    {
        var back = ReadBuffer(d, 0x12, 0, expected.Length);
        for (int i = 0; i < expected.Length; i++)
            if (back[i] != expected[i])
            {
                int pos = i / 2;
                throw new InvalidOperationException(
                    $"Keymap verify failed at layer {pos / Positions} position {pos % Positions}: wrote {expected[i & ~1]:x2}{expected[i | 1]:x2}, read {back[i & ~1]:x2}{back[i | 1]:x2}.");
            }
    }

    // ---------------------------------------------------------------- decoding

    static string KeyName(ushort c)
    {
        if (c == 0x0000) return "KC_NO";
        if (c == 0x0001) return "KC_TRNS";
        if (c >= 0x5F12 && c <= 0x5F21) return "M" + (c - 0x5F12);
        switch (c & 0xFF00)
        {
            case 0x5000: return $"TO({c & 0xFF})";
            case 0x5100: return $"MO({c & 0xFF})";
            case 0x5200: return $"DF({c & 0xFF})";
            case 0x5300: return $"TG({c & 0xFF})";
            case 0x5800: return $"TT({c & 0xFF})";
        }
        if (c <= 0x00FF)
        {
            switch (c)
            {
                case 0xA8: return "KC_MUTE";
                case 0xA9: return "KC_VOLU";
                case 0xAA: return "KC_VOLD";
                case 0xAB: return "KC_MNXT";
                case 0xAC: return "KC_MPRV";
                case 0xAD: return "KC_MSTP";
                case 0xAE: return "KC_MPLY";
            }
            var n = UsageName((byte)c);
            if (n is not null) return n;
        }
        return "0x" + c.ToString("X4");
    }

    /// <summary>HID keyboard usage to a short name, or null when it is not one we know.</summary>
    static string? UsageName(byte u)
    {
        if (u >= 0x04 && u <= 0x1D) return ((char)('A' + u - 0x04)).ToString();
        if (u >= 0x1E && u <= 0x26) return ((char)('1' + u - 0x1E)).ToString();
        if (u == 0x27) return "0";
        if (u >= 0x3A && u <= 0x45) return "F" + (u - 0x3A + 1);
        if (u >= 0x68 && u <= 0x73) return "F" + (u - 0x68 + 13);
        switch (u)
        {
            case 0x28: return "Enter";
            case 0x29: return "Esc";
            case 0x2A: return "Backspace";
            case 0x2B: return "Tab";
            case 0x2C: return "Space";
            case 0x4F: return "Right";
            case 0x50: return "Left";
            case 0x51: return "Down";
            case 0x52: return "Up";
            case 0xE0: return "Ctrl";
            case 0xE1: return "Shift";
            case 0xE2: return "Alt";
            case 0xE3: return "Win";
            case 0xE4: return "RCtrl";
            case 0xE5: return "RShift";
            case 0xE6: return "RAlt";
            case 0xE7: return "RWin";
        }
        return null;
    }

    static string UsageOrHex(byte u) => UsageName(u) ?? "0x" + u.ToString("X2");

    static List<byte[]> SplitMacros(byte[] buf)
    {
        var list = new List<byte[]>();
        int start = 0;
        for (int i = 0; i < buf.Length; i++)
            if (buf[i] == 0)
            {
                list.Add(buf[start..i]);
                start = i + 1;
            }
        return list;
    }

    static string DecodeMacro(byte[] m)
    {
        var parts = new List<string>();
        var held = new List<byte>();
        var text = new StringBuilder();
        void FlushText()
        {
            if (text.Length > 0) { parts.Add("\"" + text + "\""); text.Clear(); }
        }
        for (int i = 0; i < m.Length; i++)
        {
            byte b = m[i];
            if (b >= 1 && b <= 3 && i + 1 < m.Length)
            {
                FlushText();
                byte k = m[++i];
                // down K immediately followed by up K is a tap; other downs stay held (shown as a chord) until their up
                bool tap = b == 1 || (b == 2 && i + 2 < m.Length && m[i + 1] == 3 && m[i + 2] == k);
                if (tap)
                {
                    if (b == 2) i += 2;
                    var names = new List<string>();
                    foreach (var h in held) names.Add(UsageOrHex(h));
                    names.Add(UsageOrHex(k));
                    parts.Add(string.Join("+", names));
                }
                else if (b == 2) held.Add(k);
                else held.Remove(k);
            }
            else if (b >= 0x20 && b < 0x7F) text.Append((char)b);
            else { FlushText(); parts.Add("0x" + b.ToString("X2")); }
        }
        FlushText();
        return string.Join(", ", parts);
    }

    // ---------------------------------------------------------------- HID device

    static string? FindPath(ushort vid, ushort pid)
    {
        HidD_GetHidGuid(out Guid g);
        nint set = SetupDiGetClassDevsW(&g, null, 0, 0x12); // DIGCF_PRESENT | DIGCF_DEVICEINTERFACE
        if (set == -1) return null;
        try
        {
            for (uint i = 0; ; i++)
            {
                SpDeviceInterfaceData did = default;
                did.cbSize = (uint)sizeof(SpDeviceInterfaceData);
                if (SetupDiEnumDeviceInterfaces(set, 0, &g, i, &did) == 0) break;
                SetupDiGetDeviceInterfaceDetailW(set, &did, null, 0, out uint need, null);
                if (need == 0) continue;
                byte* buf = (byte*)NativeMemory.AllocZeroed(need);
                try
                {
                    *(uint*)buf = (uint)(sizeof(nint) == 8 ? 8 : 6);
                    if (SetupDiGetDeviceInterfaceDetailW(set, &did, buf, need, out _, null) == 0) continue;
                    string path = new((char*)(buf + 4));
                    if (Matches(path, vid, pid)) return path;
                }
                finally { NativeMemory.Free(buf); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return null;
    }

    static bool Matches(string path, ushort vid, ushort pid)
    {
        nint h;
        fixed (char* p = path) h = CreateFileW(p, 0, 3, 0, 3, 0, 0);
        if (h == -1) return false;
        try
        {
            HiddAttributes a = default;
            a.Size = (uint)sizeof(HiddAttributes);
            if (HidD_GetAttributes(h, &a) == 0 || a.Vid != vid || a.Pid != pid) return false;
            if (HidD_GetPreparsedData(h, out nint pp) == 0) return false;
            try
            {
                byte* caps = stackalloc byte[64];
                if (HidP_GetCaps(pp, caps) != 0x00110000) return false; // HIDP_STATUS_SUCCESS
                ushort usage = *(ushort*)caps, page = *(ushort*)(caps + 2);
                return page == 0xFF60 && usage == 0x61;
            }
            finally { HidD_FreePreparsedData(pp); }
        }
        finally { CloseHandle(h); }
    }

    sealed class Dev : IDisposable
    {
        nint handle, ev;

        public static Dev? Open(string path)
        {
            nint h;
            fixed (char* p = path) h = CreateFileW(p, 0xC0000000, 3, 0, 3, 0x40000000, 0); // R|W, share R|W, overlapped
            if (h == -1) return null;
            return new Dev { handle = h, ev = CreateEventW(0, 1, 0, null) };
        }

        /// <summary>Sends a 32-byte VIA command and returns the 32-byte answer. Throws when nothing answers.</summary>
        public byte[] Transact(byte cmd, params byte[] args)
        {
            byte* w = stackalloc byte[33];
            byte* r = stackalloc byte[33];
            for (int i = 0; i < 33; i++) { w[i] = 0; r[i] = 0; }
            w[1] = cmd;
            for (int i = 0; i < args.Length && i < 30; i++) w[2 + i] = args[i];
            if (!Io(true, w, 33)) throw new InvalidOperationException("Write to the pad failed or timed out.");
            if (!Io(false, r, 33)) throw new InvalidOperationException("The pad did not answer (timeout).");
            var res = new byte[32];
            for (int i = 0; i < 32; i++) res[i] = r[1 + i];
            if (res[0] != cmd) throw new InvalidOperationException($"Unexpected answer to command 0x{cmd:x2} (got 0x{res[0]:x2}).");
            return res;
        }

        bool Io(bool write, byte* buf, int len)
        {
            Overlapped ov = default;
            ov.hEvent = ev;
            ResetEvent(ev);
            uint n;
            int ok = write ? WriteFile(handle, buf, (uint)len, out n, &ov) : ReadFile(handle, buf, (uint)len, out n, &ov);
            if (ok == 0)
            {
                if (Marshal.GetLastPInvokeError() != 997) return false; // ERROR_IO_PENDING
                if (WaitForSingleObject(ev, TimeoutMs) != 0)
                {
                    CancelIoEx(handle, &ov);
                    GetOverlappedResult(handle, &ov, out n, 1); // wait so the buffers outlive the request
                    return false;
                }
                if (GetOverlappedResult(handle, &ov, out n, 0) == 0) return false;
            }
            return n >= (uint)len;
        }

        public void Dispose()
        {
            if (handle != 0) CloseHandle(handle);
            if (ev != 0) CloseHandle(ev);
            handle = ev = 0;
        }
    }

    // ---------------------------------------------------------------- Win32

    [StructLayout(LayoutKind.Sequential)]
    struct SpDeviceInterfaceData { public uint cbSize; public Guid InterfaceClassGuid; public uint Flags; public nuint Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    struct HiddAttributes { public uint Size; public ushort Vid, Pid, Version; }

    [StructLayout(LayoutKind.Sequential)]
    struct Overlapped { public nuint Internal, InternalHigh; public uint Offset, OffsetHigh; public nint hEvent; }

    [DllImport("hid.dll", ExactSpelling = true)] static extern void HidD_GetHidGuid(out Guid g);
    [DllImport("hid.dll", ExactSpelling = true)] static extern int HidD_GetAttributes(nint h, HiddAttributes* a);
    [DllImport("hid.dll", ExactSpelling = true)] static extern int HidD_GetPreparsedData(nint h, out nint pp);
    [DllImport("hid.dll", ExactSpelling = true)] static extern int HidD_FreePreparsedData(nint pp);
    [DllImport("hid.dll", ExactSpelling = true)] static extern int HidP_GetCaps(nint pp, byte* caps);

    [DllImport("setupapi.dll", ExactSpelling = true)] static extern nint SetupDiGetClassDevsW(Guid* g, char* enumerator, nint hwnd, uint flags);
    [DllImport("setupapi.dll", ExactSpelling = true)] static extern int SetupDiEnumDeviceInterfaces(nint set, nint info, Guid* g, uint index, SpDeviceInterfaceData* d);
    [DllImport("setupapi.dll", ExactSpelling = true)] static extern int SetupDiGetDeviceInterfaceDetailW(nint set, SpDeviceInterfaceData* d, byte* detail, uint size, out uint need, void* info);
    [DllImport("setupapi.dll", ExactSpelling = true)] static extern int SetupDiDestroyDeviceInfoList(nint set);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)] static extern nint CreateFileW(char* name, uint access, uint share, nint sec, uint disp, uint flags, nint template);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)] static extern int WriteFile(nint h, byte* buf, uint len, out uint written, Overlapped* ov);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)] static extern int ReadFile(nint h, byte* buf, uint len, out uint read, Overlapped* ov);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)] static extern nint CreateEventW(nint sec, int manual, int initial, char* name);
    [DllImport("kernel32.dll", ExactSpelling = true)] static extern int ResetEvent(nint ev);
    [DllImport("kernel32.dll", ExactSpelling = true)] static extern uint WaitForSingleObject(nint h, uint ms);
    [DllImport("kernel32.dll", ExactSpelling = true)] static extern int CancelIoEx(nint h, Overlapped* ov);
    [DllImport("kernel32.dll", ExactSpelling = true)] static extern int GetOverlappedResult(nint h, Overlapped* ov, out uint n, int wait);
    [DllImport("kernel32.dll", ExactSpelling = true)] static extern int CloseHandle(nint h);
    [DllImport("kernel32.dll", ExactSpelling = true)] static extern int AttachConsole(uint pid);
}
