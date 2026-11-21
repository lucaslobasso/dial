// Send: synthesize input and launch things. Called from a worker thread; public methods never throw.
using System.Runtime.InteropServices;
using System.Text;

namespace Dial;

static unsafe class Send
{
    /// <summary>dwExtraInfo of every injected key ("DIA1"), so Dial's own keyboard hook can ignore them.</summary>
    public const nint Marker = 0x44494131;

    // ---- Win32 -------------------------------------------------------------------------------------------------

    /// <summary>x64 INPUT: type + pad, then a union (MOUSEINPUT is the largest at 32 bytes). Only the keyboard member is used.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    internal struct INPUT
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public ushort wVk;
        [FieldOffset(10)] public ushort wScan;
        [FieldOffset(12)] public uint dwFlags;
        [FieldOffset(16)] public uint time;
        [FieldOffset(24)] public nint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SHELLEXECUTEINFOW
    {
        public uint cbSize, fMask;
        public nint hwnd;
        public char* lpVerb, lpFile, lpParameters, lpDirectory;
        public int nShow;
        public nint hInstApp, lpIDList;
        public char* lpClass;
        public nint hkeyClass;
        public uint dwHotKey;
        public nint hIcon, hProcess;
    }

    const uint INPUT_KEYBOARD = 1;
    const uint KEYEVENTF_EXTENDEDKEY = 1, KEYEVENTF_KEYUP = 2, KEYEVENTF_UNICODE = 4;
    const ushort VK_RETURN = 0x0D;
    const uint SEE_MASK_NOCLOSEPROCESS = 0x40, SEE_MASK_NOASYNC = 0x100, SEE_MASK_FLAG_NO_UI = 0x400;
    const int SW_HIDE = 0, SW_SHOWNORMAL = 1;

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)] static extern uint SendInput(uint n, INPUT* inputs, int cb);
    [DllImport("user32.dll", ExactSpelling = true)] static extern uint MapVirtualKeyW(uint code, uint mapType);
    [DllImport("shell32.dll", ExactSpelling = true, SetLastError = true)] static extern int ShellExecuteExW(SHELLEXECUTEINFOW* info);
    [DllImport("ole32.dll", ExactSpelling = true)] static extern int CoInitializeEx(nint reserved, uint flags);
    [DllImport("ole32.dll", ExactSpelling = true)] static extern void CoUninitialize();
    [DllImport("kernel32.dll", ExactSpelling = true)] static extern int CloseHandle(nint h);

    // ---- Key table ---------------------------------------------------------------------------------------------

    readonly record struct Key(ushort Vk, bool Ext, string Name);

    // Modifiers in the order they are pressed and shown.
    static readonly (string Name, ushort Vk, bool Ext)[] Mods =
    {
        ("Ctrl", 0xA2, false), ("Shift", 0xA0, false), ("Alt", 0xA4, false), ("Win", 0x5B, true),
    };

    static readonly Dictionary<string, Key> KeyTable = BuildKeys();

    static Dictionary<string, Key> BuildKeys()
    {
        var d = new Dictionary<string, Key>(StringComparer.OrdinalIgnoreCase);
        void Add(Key k, params string[] names) { foreach (var n in names) d[n] = k; }
        for (char c = 'a'; c <= 'z'; c++) d[c.ToString()] = new Key((ushort)('A' + (c - 'a')), false, char.ToUpperInvariant(c).ToString());
        for (char c = '0'; c <= '9'; c++) d[c.ToString()] = new Key(c, false, c.ToString());
        for (int i = 1; i <= 24; i++) d["f" + i] = new Key((ushort)(0x6F + i), false, "F" + i);
        Add(new Key(0x1B, false, "Esc"), "esc", "escape");
        Add(new Key(0x0D, false, "Enter"), "enter", "return");
        Add(new Key(0x20, false, "Space"), "space");
        Add(new Key(0x09, false, "Tab"), "tab");
        Add(new Key(0x08, false, "Backspace"), "backspace", "bksp");
        Add(new Key(0x25, true, "Left"), "left");
        Add(new Key(0x26, true, "Up"), "up");
        Add(new Key(0x27, true, "Right"), "right");
        Add(new Key(0x28, true, "Down"), "down");
        Add(new Key(0x24, true, "Home"), "home");
        Add(new Key(0x23, true, "End"), "end");
        Add(new Key(0x21, true, "PgUp"), "pgup", "pageup");
        Add(new Key(0x22, true, "PgDn"), "pgdn", "pagedown");
        Add(new Key(0x2D, true, "Ins"), "ins", "insert");
        Add(new Key(0x2E, true, "Del"), "del", "delete");
        Add(new Key(0x2C, true, "PrintScreen"), "printscreen", "prtsc", "prtscr");
        Add(new Key(0xB3, false, "Play/Pause"), "playpause", "mediaplaypause", "mediaplay");
        Add(new Key(0xB0, false, "Next track"), "nexttrack", "medianext");
        Add(new Key(0xB1, false, "Previous track"), "prevtrack", "mediaprev");
        Add(new Key(0xB2, false, "Stop"), "mediastop");
        Add(new Key(0xAF, false, "Volume up"), "volumeup", "volup");
        Add(new Key(0xAE, false, "Volume down"), "volumedown", "voldown");
        Add(new Key(0xAD, false, "Mute"), "mute", "volumemute");
        return d;
    }

    static int ModIndex(string t) => t.ToLowerInvariant() switch
    {
        "ctrl" or "control" => 0,
        "shift" => 1,
        "alt" => 2,
        "win" or "windows" or "super" or "meta" => 3,
        _ => -1,
    };

    // ---- Parsing -----------------------------------------------------------------------------------------------

    static bool TryParse(string? combo, out bool[] mods, out Key key, out string pretty, out string? error)
    {
        mods = new bool[4]; key = default; pretty = ""; error = null;
        if (string.IsNullOrWhiteSpace(combo)) { error = "Empty key combo"; return false; }
        var parts = combo.Split('+', StringSplitOptions.TrimEntries);
        bool haveKey = false;
        for (int i = 0; i < parts.Length; i++)
        {
            var p = parts[i];
            if (p.Length == 0) { error = "Empty part in \"" + combo + "\""; return false; }
            bool last = i == parts.Length - 1;
            int m = ModIndex(p);
            if (m >= 0 && !last) { mods[m] = true; continue; }
            if (!last) { error = "Unknown modifier \"" + p + "\""; return false; }
            if (m >= 0) { error = "\"" + combo + "\" has no key, only modifiers"; return false; }
            if (!KeyTable.TryGetValue(p, out key)) { error = "Unknown key \"" + p + "\""; return false; }
            haveKey = true;
        }
        if (!haveKey) { error = "No key in \"" + combo + "\""; return false; }
        if (mods[0] && mods[2] && key.Vk == 0x2E) { error = "Ctrl+Alt+Del can't be sent (the system reserves it)"; return false; }
        var sb = new StringBuilder();
        for (int i = 0; i < 4; i++) if (mods[i]) sb.Append(Mods[i].Name).Append('+');
        sb.Append(key.Name);
        pretty = sb.ToString();
        return true;
    }

    // ---- Input building ----------------------------------------------------------------------------------------

    static INPUT Vk(ushort vk, bool ext, bool up) => new()
    {
        type = INPUT_KEYBOARD, wVk = vk, wScan = (ushort)MapVirtualKeyW(vk, 0),
        dwFlags = (ext ? KEYEVENTF_EXTENDEDKEY : 0) | (up ? KEYEVENTF_KEYUP : 0), dwExtraInfo = Marker,
    };

    static INPUT Uni(char c, bool up) => new()
    {
        type = INPUT_KEYBOARD, wVk = 0, wScan = c,
        dwFlags = KEYEVENTF_UNICODE | (up ? KEYEVENTF_KEYUP : 0), dwExtraInfo = Marker,
    };

    static INPUT[] BuildFrom(bool[] mods, Key key)
    {
        var l = new List<INPUT>(10);
        for (int i = 0; i < 4; i++) if (mods[i]) l.Add(Vk(Mods[i].Vk, Mods[i].Ext, false));
        l.Add(Vk(key.Vk, key.Ext, false));
        l.Add(Vk(key.Vk, key.Ext, true));
        for (int i = 3; i >= 0; i--) if (mods[i]) l.Add(Vk(Mods[i].Vk, Mods[i].Ext, true));
        return l.ToArray();
    }

    /// <summary>The INPUT array Keys() would send (empty when the combo is invalid). For tests.</summary>
    internal static INPUT[] Build(string combo) =>
        TryParse(combo, out var m, out var k, out _, out _) ? BuildFrom(m, k) : Array.Empty<INPUT>();

    static uint Inject(INPUT[] inputs)
    {
        uint sent = 0;
        fixed (INPUT* p = inputs)
        {
            // Chunk long text; the chunk size is even so a down/up pair is never split.
            const int chunk = 256;
            for (int i = 0; i < inputs.Length; i += chunk)
            {
                int n = Math.Min(chunk, inputs.Length - i);
                sent += SendInput((uint)n, p + i, sizeof(INPUT));
            }
        }
        return sent;
    }

    // ---- Public API --------------------------------------------------------------------------------------------

    public static string? ValidateCombo(string combo)
    {
        try { return TryParse(combo, out _, out _, out _, out var err) ? null : err; }
        catch (Exception e) { Log.Write("ValidateCombo: " + e.Message); return "Invalid key combo"; }
    }

    public static Feedback Keys(string combo)
    {
        try
        {
            if (!TryParse(combo, out var mods, out var key, out var pretty, out var err)) { Log.Write("Keys \"" + combo + "\": " + err); return new Feedback(err!); }
            var inputs = BuildFrom(mods, key);
            if (Inject(inputs) != inputs.Length) { Log.Write("Keys \"" + combo + "\": SendInput injected fewer events (blocked by UIPI?)"); return new Feedback("Couldn't send " + pretty); }
            return new Feedback(pretty);
        }
        catch (Exception e) { Log.Write("Keys: " + e); return new Feedback("Couldn't send keys"); }
    }

    public static Feedback Text(string text)
    {
        try
        {
            if (string.IsNullOrEmpty(text)) return new Feedback("Nothing to type");
            var l = new List<INPUT>(text.Length * 2);
            int chars = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') continue; // CRLF = one Enter
                if (c == '\n' || c == '\r') { l.Add(Vk(VK_RETURN, false, false)); l.Add(Vk(VK_RETURN, false, true)); chars++; continue; }
                // Surrogate pairs go out as two units, each with its own down/up (the target reassembles them).
                if (!char.IsLowSurrogate(c)) chars++;
                l.Add(Uni(c, false)); l.Add(Uni(c, true));
            }
            var arr = l.ToArray();
            if (Inject(arr) != arr.Length) { Log.Write("Text: SendInput injected fewer events"); return new Feedback("Couldn't type text"); }
            return new Feedback(chars == 1 ? "Typed 1 character" : "Typed " + chars + " characters");
        }
        catch (Exception e) { Log.Write("Text: " + e); return new Feedback("Couldn't type text"); }
    }

    public static Feedback Media(string what)
    {
        try
        {
            (ushort vk, string label) = (what ?? "").Trim().ToLowerInvariant() switch
            {
                "playpause" or "play/pause" or "play" or "pause" => ((ushort)0xB3, "Play/Pause"),
                "next" or "nexttrack" => ((ushort)0xB0, "Next track"),
                "prev" or "previous" or "prevtrack" => ((ushort)0xB1, "Previous track"),
                "stop" => ((ushort)0xB2, "Stop"),
                _ => ((ushort)0, ""),
            };
            if (vk == 0) { Log.Write("Media: unknown action \"" + what + "\""); return new Feedback("Unknown media action: " + what); }
            var arr = new[] { Vk(vk, false, false), Vk(vk, false, true) };
            if (Inject(arr) != 2) { Log.Write("Media: SendInput failed"); return new Feedback("Couldn't send " + label); }
            return new Feedback(label);
        }
        catch (Exception e) { Log.Write("Media: " + e); return new Feedback("Couldn't send media key"); }
    }

    public static Feedback Run(string target, string? args)
    {
        bool com = false;
        try
        {
            target = Environment.ExpandEnvironmentVariables((target ?? "").Trim().Trim('"'));
            args = string.IsNullOrWhiteSpace(args) ? null : Environment.ExpandEnvironmentVariables(args);
            if (target.Length == 0) return new Feedback("Nothing to run");

            bool isUrl = target.Contains("://") || target.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)
                         || target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase);
            bool pathLike = !isUrl && (Path.IsPathRooted(target) || target.IndexOfAny(['\\', '/']) >= 0);
            if (pathLike && !File.Exists(target) && !Directory.Exists(target))
                return new Feedback("Not found: " + Path.GetFileName(target));

            string file = target, dir = "";
            int show = SW_SHOWNORMAL;
            string name;
            if (isUrl)
                name = Uri.TryCreate(target, UriKind.Absolute, out var u) && u.Host.Length > 0 ? u.Host : target;
            else
            {
                name = Path.GetFileNameWithoutExtension(target.TrimEnd('\\', '/'));
                if (name.Length == 0) name = target;
                if (File.Exists(target)) dir = Path.GetDirectoryName(Path.GetFullPath(target)) ?? "";
            }

            if (target.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase))
            {
                file = "powershell.exe";
                args = "-NoProfile -ExecutionPolicy Bypass -File \"" + target + "\"" + (args is null ? "" : " " + args);
                show = SW_HIDE;
            }

            com = CoInitializeEx(0, 0x2 | 0x4) >= 0; // apartment threaded + no OLE1 DDE; S_FALSE if already initialised

            int ok, err;
            fixed (char* pf = file) fixed (char* pa = args) fixed (char* pd = dir)
            {
                var info = new SHELLEXECUTEINFOW
                {
                    cbSize = (uint)sizeof(SHELLEXECUTEINFOW),
                    fMask = SEE_MASK_NOCLOSEPROCESS | SEE_MASK_NOASYNC | SEE_MASK_FLAG_NO_UI,
                    lpFile = pf, lpParameters = pa, lpDirectory = dir.Length > 0 ? pd : null, nShow = show,
                };
                ok = ShellExecuteExW(&info);
                err = Marshal.GetLastWin32Error();
                if (ok != 0 && info.hProcess != 0) CloseHandle(info.hProcess);
            }
            if (ok == 0)
            {
                Log.Write("Run \"" + target + "\": ShellExecuteEx error " + err);
                return err is 2 or 3 or 1155 ? new Feedback("Not found: " + (pathLike ? Path.GetFileName(target) : target)) : new Feedback("Couldn't start " + name);
            }
            return new Feedback("Started " + name);
        }
        catch (Exception e) { Log.Write("Run: " + e); return new Feedback("Couldn't start " + target); }
        finally { if (com) CoUninitialize(); }
    }
}
