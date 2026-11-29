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
            // Absolute, so it means the same thing when Explorer (another current directory) starts it.
            if (pathLike) target = Path.GetFullPath(target);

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

            // UIAccess / raised integrity: start it through Explorer so it doesn't inherit Dial's token.
            // Explorer's ShellExecute is fire-and-forget and shows its own error box, so a bare name that doesn't
            // resolve goes the ShellExecuteEx way (no UI, "Not found" feedback) instead.
            if (ShellLaunch.Wanted && (isUrl || pathLike || ShellLaunch.Resolvable(file)))
            {
                int hr = ShellLaunch.Exec(file, args, dir, show);
                if (hr >= 0) return new Feedback("Started " + name);
                Log.Write("Run \"" + target + "\": shell launch failed 0x" + hr.ToString("X8") + ", falling back to ShellExecuteEx");
            }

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

    /// <summary>
    /// Opens a file / program / URL like ShellExecuteW(0, null, file, args, null, SW_SHOWNORMAL) (tray menu: config,
    /// log, settings page), but through Explorer when Dial has UIAccess, so the browser / editor doesn't inherit it.
    /// Never throws; false when it couldn't be started.
    /// </summary>
    public static bool Open(string file, string? args = null)
    {
        bool com = false;
        try
        {
            com = CoInitializeEx(0, 0x2 | 0x4) >= 0;
            if (ShellLaunch.Wanted)
            {
                int hr = ShellLaunch.Exec(file, args, "", SW_SHOWNORMAL);
                if (hr >= 0) return true;
                Log.Write("Open \"" + file + "\": shell launch failed 0x" + hr.ToString("X8") + ", falling back to ShellExecuteEx");
            }
            fixed (char* pf = file) fixed (char* pa = args)
            {
                var info = new SHELLEXECUTEINFOW
                {
                    cbSize = (uint)sizeof(SHELLEXECUTEINFOW), fMask = SEE_MASK_NOASYNC,
                    lpFile = pf, lpParameters = pa, nShow = SW_SHOWNORMAL,
                };
                if (ShellExecuteExW(&info) != 0) return true;
                Log.Write("Open \"" + file + "\": ShellExecuteEx error " + Marshal.GetLastWin32Error());
                return false;
            }
        }
        catch (Exception e) { Log.Write("Open: " + e); return false; }
        finally { if (com) CoUninitialize(); }
    }

    /// <summary>
    /// Launch through the desktop shell (Explorer): IShellWindows.FindWindowSW(desktop) -> IServiceProvider ->
    /// IShellBrowser -> active IShellView -> background IDispatch (IShellFolderViewDual) -> Application
    /// (IShellDispatch2) -> ShellExecute. Explorer then calls ShellExecuteEx itself, so the child gets Explorer's
    /// token (no UIAccess, medium integrity, not elevated) and Explorer's environment, exactly like a Start menu or
    /// desktop launch, with full ShellExecute semantics (verbs, args, working dir, documents, URLs).
    /// Used only when Dial's token has UIAccess or runs above medium integrity. DIAL_FORCE_SHELL_LAUNCH=1 forces it
    /// in any build (tests: a -p:UiAccess=false copy can exercise this path; the child's parent becomes explorer.exe).
    /// The interfaces are dual (IDispatch-derived) and called through their vtables with function pointers: AOT-safe,
    /// no IDispatch::Invoke, no reflection, and each slot is explicit instead of 30+ placeholder methods. Slot numbers
    /// are from the Windows SDK C vtables (ExDisp.h, ShlDisp.h, ShObjIdl_core.h, servprov.h): IUnknown = 0-2,
    /// IDispatch = 3-6, IOleWindow = 3-4.
    /// </summary>
    static class ShellLaunch
    {
        public static readonly bool Wanted = Detect();

        static bool Detect()
        {
            try
            {
                if (Environment.GetEnvironmentVariable("DIAL_FORCE_SHELL_LAUNCH") == "1") { Log.Write("Run: shell launch forced (DIAL_FORCE_SHELL_LAUNCH)"); return true; }
                nint tok;
                if (OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &tok) == 0) return false;
                try
                {
                    uint ui = 0, len;
                    bool uiAccess = GetTokenInformation(tok, TokenUIAccess, &ui, 4, &len) != 0 && ui != 0;
                    uint rid = 0;
                    byte* buf = stackalloc byte[64];
                    if (GetTokenInformation(tok, TokenIntegrityLevel, buf, 64, &len) != 0)
                    {
                        nint sid = *(nint*)buf; // TOKEN_MANDATORY_LABEL.Label.Sid
                        byte n = *GetSidSubAuthorityCount(sid);
                        if (n > 0) rid = *GetSidSubAuthority(sid, (uint)(n - 1));
                    }
                    bool want = uiAccess || rid > SECURITY_MANDATORY_MEDIUM_RID;
                    if (want) Log.Write("Run: launching through Explorer (UIAccess " + uiAccess + ", integrity 0x" + rid.ToString("X") + ")");
                    return want;
                }
                finally { CloseHandle(tok); }
            }
            catch (Exception e) { Log.Write("ShellLaunch.Detect: " + e.Message); return false; }
        }

        /// <summary>HRESULT of IShellDispatch2::ShellExecute (or of the step that failed). Never throws.</summary>
        public static int Exec(string file, string? args, string dir, int show)
        {
            nint windows = 0, disp = 0, sp = 0, browser = 0, view = 0, bg = 0, folderView = 0, app = 0, shell = 0;
            nint bFile = 0, bArgs = 0, bDir = 0, bOp = 0;
            try
            {
                Guid clsid = ClsidShellWindows, iid = IidShellWindows;
                int hr = CoCreateInstance(&clsid, 0, CLSCTX_ALL, &iid, &windows);
                if (hr < 0) return Fail("CoCreateInstance(ShellWindows)", hr);

                VARIANT loc = new() { vt = VT_I4, i4 = CSIDL_DESKTOP }, root = default;
                int hwnd;
                hr = ((delegate* unmanaged<nint, VARIANT*, VARIANT*, int, int*, int, nint*, int>)Slot(windows, 15))
                    (windows, &loc, &root, SWC_DESKTOP, &hwnd, SWFO_NEEDDISPATCH, &disp); // FindWindowSW
                if (hr < 0 || disp == 0) return Fail("FindWindowSW", hr < 0 ? hr : E_FAIL);

                if ((hr = QI(disp, IidServiceProvider, &sp)) < 0) return Fail("QI IServiceProvider", hr);
                Guid sid = SidTopLevelBrowser, iidBrowser = IidShellBrowser;
                hr = ((delegate* unmanaged<nint, Guid*, Guid*, nint*, int>)Slot(sp, 3))(sp, &sid, &iidBrowser, &browser); // QueryService
                if (hr < 0 || browser == 0) return Fail("QueryService(TopLevelBrowser)", hr < 0 ? hr : E_FAIL);

                hr = ((delegate* unmanaged<nint, nint*, int>)Slot(browser, 15))(browser, &view); // QueryActiveShellView
                if (hr < 0 || view == 0) return Fail("QueryActiveShellView", hr < 0 ? hr : E_FAIL);

                Guid iidDispatch = IidDispatch;
                hr = ((delegate* unmanaged<nint, uint, Guid*, nint*, int>)Slot(view, 15))(view, SVGIO_BACKGROUND, &iidDispatch, &bg); // GetItemObject
                if (hr < 0 || bg == 0) return Fail("GetItemObject(background)", hr < 0 ? hr : E_FAIL);

                if ((hr = QI(bg, IidShellFolderViewDual, &folderView)) < 0) return Fail("QI IShellFolderViewDual", hr);
                hr = ((delegate* unmanaged<nint, nint*, int>)Slot(folderView, 7))(folderView, &app); // get_Application
                if (hr < 0 || app == 0) return Fail("get_Application", hr < 0 ? hr : E_FAIL);

                if ((hr = QI(app, IidShellDispatch2, &shell)) < 0) return Fail("QI IShellDispatch2", hr);

                bFile = Marshal.StringToBSTR(file);
                VARIANT vArgs = default, vDir = default, vShow = new() { vt = VT_I4, i4 = show };
                if (!string.IsNullOrEmpty(args)) { bArgs = Marshal.StringToBSTR(args); vArgs = new() { vt = VT_BSTR, p = bArgs }; }
                if (dir.Length > 0) { bDir = Marshal.StringToBSTR(dir); vDir = new() { vt = VT_BSTR, p = bDir }; }
                // Empty operation = the default verb, like lpVerb = null in ShellExecuteEx.
                bOp = Marshal.StringToBSTR("");
                VARIANT vOp = new() { vt = VT_BSTR, p = bOp };
                // VARIANTs by value: the x64 ABI passes each (24 bytes) as a pointer to a caller copy; the function
                // pointer signature takes care of that.
                hr = ((delegate* unmanaged<nint, nint, VARIANT, VARIANT, VARIANT, VARIANT, int>)Slot(shell, 31))
                    (shell, bFile, vArgs, vDir, vOp, vShow); // ShellExecute
                if (hr < 0) return Fail("IShellDispatch2.ShellExecute", hr);
                return hr;
            }
            catch (Exception e) { Log.Write("ShellLaunch: " + e.Message); return E_FAIL; }
            finally
            {
                foreach (var b in (ReadOnlySpan<nint>)[bFile, bArgs, bDir, bOp]) if (b != 0) Marshal.FreeBSTR(b);
                foreach (var o in (ReadOnlySpan<nint>)[shell, app, folderView, bg, view, browser, sp, disp, windows]) if (o != 0) Marshal.Release(o);
            }
        }

        /// <summary>
        /// Whether a bare name (no path) would resolve the way ShellExecuteEx resolves it: a protocol ("ms-settings:x"),
        /// a file on the search path (Dial's folder, system folders, PATH; ".exe" added when there's no extension), or
        /// an App Paths entry (HKCU, then HKLM).
        /// </summary>
        public static bool Resolvable(string name)
        {
            if (name.Contains(':')) return true;
            char* buf = stackalloc char[520];
            fixed (char* pn = name) fixed (char* pe = ".exe")
                if (SearchPathW(null, pn, pe, 520, buf, null) != 0) return true;
            string key = @"Software\Microsoft\Windows\CurrentVersion\App Paths\" + name;
            foreach (var k in (ReadOnlySpan<string>)[key, key + ".exe"])
                fixed (char* pk = k)
                    foreach (var hive in (ReadOnlySpan<nint>)[HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE])
                    {
                        uint size = 0;
                        if (RegGetValueW(hive, pk, null, RRF_RT_REG_SZ | RRF_RT_REG_EXPAND_SZ | RRF_NOEXPAND, null, null, &size) == 0) return true;
                    }
            Log.Write("ShellLaunch: \"" + name + "\" doesn't resolve, using ShellExecuteEx");
            return false;
        }

        static int Fail(string step, int hr) { Log.Write("ShellLaunch: " + step + " failed 0x" + hr.ToString("X8")); return hr; }

        static nint Slot(nint obj, int i) => (*(nint**)obj)[i];

        static int QI(nint obj, Guid iid, nint* ppv) => ((delegate* unmanaged<nint, Guid*, nint*, int>)Slot(obj, 0))(obj, &iid, ppv);

        /// <summary>x64 VARIANT (24 bytes): vt + 3 reserved words, then the 16-byte value union.</summary>
        [StructLayout(LayoutKind.Explicit, Size = 24)]
        struct VARIANT
        {
            [FieldOffset(0)] public ushort vt;
            [FieldOffset(8)] public int i4;
            [FieldOffset(8)] public nint p;
        }

        const ushort VT_I4 = 3, VT_BSTR = 8;
        const int CSIDL_DESKTOP = 0, SWC_DESKTOP = 8, SWFO_NEEDDISPATCH = 1;
        const uint SVGIO_BACKGROUND = 0, CLSCTX_ALL = 0x17, TOKEN_QUERY = 8;
        const int TokenIntegrityLevel = 25, TokenUIAccess = 26;
        const uint SECURITY_MANDATORY_MEDIUM_RID = 0x2000;
        const int E_FAIL = unchecked((int)0x80004005);
        const uint RRF_RT_REG_SZ = 0x2, RRF_RT_REG_EXPAND_SZ = 0x4, RRF_NOEXPAND = 0x10000000;
        static readonly nint HKEY_CURRENT_USER = unchecked((nint)(int)0x80000001), HKEY_LOCAL_MACHINE = unchecked((nint)(int)0x80000002);

        static readonly Guid ClsidShellWindows = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
        static readonly Guid IidShellWindows = new("85CB6900-4D95-11CF-960C-0080C7F4EE85");
        static readonly Guid IidServiceProvider = new("6D5140C1-7436-11CE-8034-00AA006009FA");
        static readonly Guid SidTopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
        static readonly Guid IidShellBrowser = new("000214E2-0000-0000-C000-000000000046");
        static readonly Guid IidDispatch = new("00020400-0000-0000-C000-000000000046");
        static readonly Guid IidShellFolderViewDual = new("E7A1AF80-4D96-11CF-960C-0080C7F4EE85");
        static readonly Guid IidShellDispatch2 = new("A4C6892C-3BA9-11D2-9DEA-00C04FB16162");

        [DllImport("ole32.dll", ExactSpelling = true)] static extern int CoCreateInstance(Guid* clsid, nint outer, uint ctx, Guid* iid, nint* ppv);
        [DllImport("kernel32.dll", ExactSpelling = true)] static extern nint GetCurrentProcess();
        [DllImport("advapi32.dll", ExactSpelling = true)] static extern int OpenProcessToken(nint process, uint access, nint* token);
        [DllImport("advapi32.dll", ExactSpelling = true)] static extern int GetTokenInformation(nint token, int cls, void* info, uint len, uint* retLen);
        [DllImport("advapi32.dll", ExactSpelling = true)] static extern byte* GetSidSubAuthorityCount(nint sid);
        [DllImport("advapi32.dll", ExactSpelling = true)] static extern uint* GetSidSubAuthority(nint sid, uint index);
        [DllImport("kernel32.dll", ExactSpelling = true)] static extern uint SearchPathW(char* path, char* file, char* ext, uint len, char* buf, char** filePart);
        [DllImport("advapi32.dll", ExactSpelling = true)] static extern int RegGetValueW(nint key, char* sub, char* value, uint flags, uint* type, void* data, uint* size);
    }
}
