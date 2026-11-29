// Dial: a Windows companion for the DOIO 4-key + knob pad. The pad sends F13-F20 (`Dial.exe --pad apply`), Dial turns
// them into actions. One UI thread, event-driven: it sleeps in MsgWaitForMultipleObjectsEx until a key arrives, the
// config folder changes, or the tray is clicked. Actions run on Engine's worker thread.
// `Dial.exe --lock on|off|toggle|status` asks the running copy (same DIAL_DIR, so same port) to lock keys (Game mode).
using System.Runtime.InteropServices;
using static Dial.Native;

namespace Dial;

static unsafe class Program
{
    const nuint T_DEBOUNCE = 1, T_TRIM = 2, T_WATCHDOG = 3;
    const uint WM_TRAY = WM_APP + 1, WM_LOCK = WM_APP + 3;
    const nuint CMD_SETTINGS = 1, CMD_PAUSE = 2, CMD_CONFIG = 3, CMD_LOG = 4, CMD_UNLOCK = 5, CMD_EXIT = 9;
    const string WindowClass = "DialHost";

    public static nint Hwnd;
    static nint watch, icon, trayIcon;
    static uint wmTaskbarCreated, wmOpenSettings;

    static int Main(string[] args)
    {
        if (args is ["--pad", ..]) return Pad.Cli(args[1..]);
        if (args is ["--lock", ..]) return LockCli(args.Length == 2 ? args[1] : "");
        if (args is ["--version"]) { AttachConsole(0xFFFFFFFF); Console.WriteLine(typeof(Program).Assembly.GetName().Version?.ToString(3)); return 0; }
        if (args is ["--render-tray-preview", ..]) { AttachConsole(0xFFFFFFFF); return TrayIcon.RenderPreview(args.Length > 1 ? args[1] : "."); }
        bool openSettings = args is ["--settings"];

        wmOpenSettings = RegisterWindowMessageW("Dial.OpenSettings");
        CreateMutexW(0, 0, @"Local\Dial." + (Environment.GetEnvironmentVariable("DIAL_DIR") is { Length: > 0 } ? "Custom" : "Singleton"));
        if (GetLastError() == 183 /* ERROR_ALREADY_EXISTS */)
        {
            // second launch (e.g. the Start menu shortcut): open the settings of the running copy
            var other = FindWindowW(WindowClass, null);
            if (other != 0) PostMessageW(other, wmOpenSettings, 0, 0);
            return 0;
        }

        Settings.Load();
        CreateHost();
        ApplyMenuTheme(Hwnd);
        Engine.Start(Hwnd);
        Input.Start(Hwnd);
        Server.Start(Settings.Current.Port);
        AddTray();
        SetTimer(Hwnd, T_WATCHDOG, 30_000, 0);
        ArmWatch();
        Log.Write($"start {typeof(Program).Assembly.GetName().Version?.ToString(3)}: {(Settings.Current.Swallow ? "hook" : "raw input")}, settings {Server.Url}");
        if (openSettings) OpenSettings();
        ScheduleTrim();

        while (true)
        {
            nint h = watch;
            uint n = h != 0 ? 1u : 0u;
            uint r = MsgWaitForMultipleObjectsEx(n, &h, INFINITE, QS_ALLINPUT, MWMO_INPUTAVAILABLE);
            if (r < n)
            {
                if (FindNextChangeNotification(watch) == 0) ArmWatch();
                SetTimer(Hwnd, T_DEBOUNCE, 250, 0);
            }
            else if (r == n)
            {
                while (PeekMessageW(out var msg, 0, 0, 0, PM_REMOVE) != 0)
                {
                    if (msg.Message == WM_QUIT) { Shutdown(); return 0; }
                    TranslateMessage(msg);
                    DispatchMessageW(msg);
                }
            }
            else ArmWatch();
        }
    }

    static void CreateHost()
    {
        nint inst = GetModuleHandleW(null);
        icon = LoadIconW(inst, 32512 /* the exe's first icon resource */);
        if (icon == 0) icon = LoadIconW(0, 32512);
        fixed (char* cls = WindowClass)
        {
            var wc = new WNDCLASSEXW { cbSize = (uint)sizeof(WNDCLASSEXW), lpfnWndProc = &WndProc, hInstance = inst, lpszClassName = cls, hIcon = icon };
            RegisterClassExW(&wc);
        }
        // a hidden top-level window (not message-only): it must receive TaskbarCreated and power broadcasts
        Hwnd = CreateWindowExW(0x80 /* WS_EX_TOOLWINDOW */, WindowClass, "Dial", 0, 0, 0, 0, 0, 0, 0, inst, 0);
        wmTaskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        // UIAccess raises our integrity above Explorer's, so UIPI would drop what medium-IL processes send us: tray
        // clicks, TaskbarCreated, the second-instance poke, theme/accent broadcasts. Let exactly those through.
        foreach (uint m in new[] { WM_TRAY, wmTaskbarCreated, wmOpenSettings, 0x1Au /* WM_SETTINGCHANGE */, 0x320u /* WM_DWMCOLORIZATIONCOLORCHANGED */ })
            if (m != 0) ChangeWindowMessageFilterEx(Hwnd, m, 1 /* MSGFLT_ALLOW */, 0);
        Osd.LogUiAccess();
    }

    [DllImport("user32.dll", ExactSpelling = true)] static extern int ChangeWindowMessageFilterEx(nint hwnd, uint msg, uint action, nint info);

    [UnmanagedCallersOnly]
    static nint WndProc(nint h, uint msg, nint w, nint l)
    {
        try
        {
            switch (msg)
            {
                case WM_INPUT: Input.OnRawInput(l); break;
                case Input.WM_PADKEY: Engine.OnKey(Input.KeyName((uint)w), l != 0); return 0;
                case WM_LOCK: return ApplyLock((int)w & 0xF, quiet: ((int)w & 0x10) != 0) ? 1 : 0;
                case Engine.WM_FEEDBACK: Engine.OnFeedback(); ScheduleTrim(); return 0;
                case WM_TIMER: OnTimer((nuint)w); return 0;
                case WM_TRAY:
                    // NOTIFYICON_VERSION_4 sends both the mouse message and NIN_SELECT / WM_CONTEXTMENU for one click,
                    // so react to exactly one of each: double-click opens the settings, right-click the menu.
                    uint ev = (uint)(l & 0xFFFF);
                    if (ev is WM_LBUTTONDBLCLK or NIN_KEYSELECT) OpenSettings();
                    else if (ev == WM_CONTEXTMENU) ShowMenu();
                    return 0;
                case WM_POWERBROADCAST:
                    if ((uint)w == PBT_APMRESUMEAUTOMATIC) { Engine.Reset(); Input.ResetKeys(); Input.Start(Hwnd); }
                    break;
                case WM_DESTROY: PostQuitMessage(0); return 0;
                case 0x7E /* WM_DISPLAYCHANGE */:
                case 0x2E0 /* WM_DPICHANGED */: RefreshTrayIcon(); break;
                case 0x1A /* WM_SETTINGCHANGE */:
                    if (l != 0 && new string((char*)l) == "ImmersiveColorSet") { RefreshTrayIcon(); ApplyMenuTheme(Hwnd); Accent.Refresh(); } // theme or accent switched
                    break;
                case 0x320 /* WM_DWMCOLORIZATIONCOLORCHANGED */:
                    Accent.Refresh();
                    break;
                default:
                    if (msg == wmTaskbarCreated && msg != 0) AddTray(); // Explorer restarted
                    else if (msg == wmOpenSettings && msg != 0) OpenSettings();
                    break;
            }
        }
        catch (Exception e) { Log.Write($"wndproc {msg:x}: {e.Message}"); }
        return DefWindowProcW(h, msg, w, l);
    }

    static void OnTimer(nuint id)
    {
        if (Engine.OnTimer(id)) return;
        switch (id)
        {
            case T_DEBOUNCE:
                KillTimer(Hwnd, T_DEBOUNCE);
                bool swallow = Settings.Current.Swallow;
                if (Settings.Load())
                {
                    if (Settings.Current.Swallow != swallow) Input.Start(Hwnd);
                    Accent.Refresh();
                }
                break;
            case T_WATCHDOG: Input.Rehook(); break; // Windows silently drops a hook that once timed out
            case T_TRIM:
                KillTimer(Hwnd, T_TRIM);
                GC.Collect();
                SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1);
                break;
        }
    }

    static void ScheduleTrim() => SetTimer(Hwnd, T_TRIM, 5_000, 0);

    static void ArmWatch()
    {
        if (watch != 0) FindCloseChangeNotification(watch);
        Directory.CreateDirectory(Paths.App);
        var h = FindFirstChangeNotificationW(Paths.App, 0, FILE_NOTIFY_CHANGE_FILE_NAME | FILE_NOTIFY_CHANGE_LAST_WRITE);
        watch = h == -1 ? 0 : h;
    }

    // ---- tray ----

    static NOTIFYICONDATAW TrayData()
    {
        var nid = new NOTIFYICONDATAW { cbSize = (uint)sizeof(NOTIFYICONDATAW), hWnd = Hwnd, uID = 1 };
        return nid;
    }

    static void AddTray()
    {
        var nid = TrayData();
        nid.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP;
        nid.uCallbackMessage = WM_TRAY;
        SetTrayIcon();
        nid.hIcon = trayIcon != 0 ? trayIcon : icon;
        Copy(Tip(), nid.szTip, 128);
        Shell_NotifyIconW(NIM_DELETE, &nid);
        if (Shell_NotifyIconW(NIM_ADD, &nid) == 0) { Log.Write("tray: could not add the icon"); return; }
        nid.uVersion = 4;
        Shell_NotifyIconW(NIM_SETVERSION, &nid);
    }

    static string GlyphInfo() => $"{TrayIcon.SmallIconSize()}px badge{(TrayIcon.TaskbarIsLight() ? "" : " + rim")}";

    // (Re)draw the glyph for the current DPI + taskbar theme; the previous HICON is destroyed.
    static void SetTrayIcon()
    {
        nint fresh = TrayIcon.Create(), old = trayIcon;
        trayIcon = fresh;
        TrayIcon.Destroy(old);
        Log.Write("tray: glyph " + (fresh != 0 ? GlyphInfo() : "draw failed, exe icon"));
    }

    static void RefreshTrayIcon()
    {
        var nid = TrayData();
        nid.uFlags = NIF_ICON;
        nint old = trayIcon, fresh = TrayIcon.Create();
        nid.hIcon = fresh != 0 ? fresh : icon;
        trayIcon = fresh;
        Shell_NotifyIconW(NIM_MODIFY, &nid);
        TrayIcon.Destroy(old);
        Log.Write("tray: glyph refreshed " + (fresh != 0 ? GlyphInfo() : "(exe icon)"));
    }

    static void UpdateTip()
    {
        var nid = TrayData();
        nid.uFlags = NIF_TIP | NIF_SHOWTIP;
        Copy(Tip(), nid.szTip, 128);
        Shell_NotifyIconW(NIM_MODIFY, &nid);
    }

    static string Tip() => "Dial" + (Engine.Paused && Input.Locked ? " (paused, keys locked)" : Engine.Paused ? " (paused)" : Input.Locked ? " (keys locked)" : "");

    static void ShowMenu()
    {
        var m = CreatePopupMenu();
        AppendMenuW(m, MF_STRING, CMD_SETTINGS, "Settings…");
        AppendMenuW(m, MF_STRING | (Engine.Paused ? MF_CHECKED : 0), CMD_PAUSE, "Pause");
        if (Input.Locked) AppendMenuW(m, MF_STRING, CMD_UNLOCK, "Unlock keys"); // escape hatch for `--lock on`
        AppendMenuW(m, MF_SEPARATOR, 0, null);
        AppendMenuW(m, MF_STRING, CMD_CONFIG, "Open config file");
        AppendMenuW(m, MF_STRING, CMD_LOG, "Open log");
        AppendMenuW(m, MF_SEPARATOR, 0, null);
        AppendMenuW(m, MF_STRING, CMD_EXIT, "Exit");
        GetCursorPos(out var p);
        SetForegroundWindow(Hwnd); // or the menu would not close when clicking elsewhere
        int cmd = TrackPopupMenuEx(m, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_BOTTOMALIGN, p.X, p.Y, Hwnd, 0);
        DestroyMenu(m);
        switch ((nuint)cmd)
        {
            case CMD_SETTINGS: OpenSettings(); break;
            case CMD_PAUSE: Engine.Paused = !Engine.Paused; Engine.Reset(); UpdateTip(); break;
            case CMD_UNLOCK: ApplyLock(0); break;
            case CMD_CONFIG: Send.Open("notepad.exe", $"\"{Paths.ConfigFile}\""); break;
            case CMD_LOG: Send.Open("notepad.exe", $"\"{Paths.LogFile}\""); break;
            case CMD_EXIT: DestroyWindow(Hwnd); break;
        }
    }

    static long lastOpen = -10_000;

    /// <summary>Opens the settings page; ignores repeats within 1.5 s so one gesture never opens two tabs.</summary>
    static void OpenSettings()
    {
        if (Environment.TickCount64 - lastOpen < 1500) return;
        lastOpen = Environment.TickCount64;
        Send.Open(Server.Url);
    }

    // ---- key lock ----

    /// <summary>UI thread. 0 off, 1 on, 2 toggle, 3 status. Returns the lock state afterwards.</summary>
    static bool ApplyLock(int mode, bool quiet = false)
    {
        bool on = mode switch { 0 => false, 1 => true, 2 => !Input.Locked, _ => Input.Locked };
        if (Input.SetLock(on))
        {
            if (Settings.Current.Osd && !quiet) Osd.Show(on ? "Keys locked" : "Keys unlocked");
            UpdateTip();
            Server.Publish($$"""{"t":"lock","locked":{{(on ? "true" : "false")}}}""");
        }
        return Input.Locked;
    }

    /// <summary>Any thread (HTTP server, action worker): runs ApplyLock on the UI thread. Null when it did not answer.
    /// Quiet = no OSD (the "lock" action shows its own feedback).</summary>
    public static bool? RequestLock(int mode, bool quiet = false)
    {
        if (SendMessageTimeoutW(Hwnd, WM_LOCK, mode | (quiet ? 0x10 : 0), 0, 0x2 /* SMTO_ABORTIFHUNG */, 3000, out var r) == 0) return null;
        return r != 0;
    }

    /// <summary>`--lock on|off|toggle|status`: forwards to the running copy over its local HTTP server (the port in this
    /// DIAL_DIR's config). Exit 0 when it answered (prints "locked" / "unlocked"), 1 otherwise.</summary>
    static int LockCli(string mode)
    {
        AttachConsole(0xFFFFFFFF);
        mode = mode.ToLowerInvariant();
        if (mode is not ("on" or "off" or "toggle" or "status"))
        {
            Console.Error.WriteLine("usage: Dial.exe --lock on|off|toggle|status");
            return 1;
        }
        int port = Settings.ReadPort();
        try
        {
            using var c = new System.Net.Sockets.TcpClient();
            if (!c.ConnectAsync("127.0.0.1", port).Wait(3000)) throw new TimeoutException("connect timed out");
            c.ReceiveTimeout = c.SendTimeout = 5000;
            var ns = c.GetStream();
            string req = mode == "status"
                ? $"GET /api/lock HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nConnection: close\r\n\r\n"
                : $"POST /api/lock HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nX-Dial: 1\r\nContent-Type: text/plain\r\nContent-Length: {mode.Length}\r\nConnection: close\r\n\r\n{mode}";
            ns.Write(System.Text.Encoding.ASCII.GetBytes(req));
            using var reader = new StreamReader(ns, System.Text.Encoding.UTF8);
            string resp = reader.ReadToEnd();
            if (!resp.StartsWith("HTTP/1.1 200")) { Console.Error.WriteLine("dial: " + resp.Split('\n')[0].Trim()); return 1; }
            bool locked = resp.Contains("\"locked\":true");
            Console.WriteLine(locked ? "locked" : "unlocked");
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"dial: no running instance on port {port} ({(e is AggregateException a ? a.InnerException?.Message : e.Message)})");
            return 1;
        }
    }

    static void Shutdown()
    {
        Input.ResetKeys(); // never leave the injected Alt of a Ctrl+Esc switch held
        Input.Stop();
        Server.Stop();
        Osd.Shutdown();
        var nid = TrayData();
        Shell_NotifyIconW(NIM_DELETE, &nid);
        TrayIcon.Destroy(trayIcon); trayIcon = 0;
        if (watch != 0) FindCloseChangeNotification(watch);
        Log.Write("exit");
    }
}
