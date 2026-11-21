// Dial: a Windows companion for the DOIO 4-key + knob pad. The pad sends F13-F20 (`Dial.exe --pad apply`), Dial turns
// them into actions. One UI thread, event-driven: it sleeps in MsgWaitForMultipleObjectsEx until a key arrives, the
// config folder changes, or the tray is clicked. Actions run on Engine's worker thread.
using System.Runtime.InteropServices;
using static Dial.Native;

namespace Dial;

static unsafe class Program
{
    const nuint T_DEBOUNCE = 1, T_TRIM = 2, T_WATCHDOG = 3;
    const uint WM_TRAY = WM_APP + 1;
    const nuint CMD_SETTINGS = 1, CMD_PAUSE = 2, CMD_CONFIG = 3, CMD_LOG = 4, CMD_EXIT = 9;
    const string WindowClass = "DialHost";

    public static nint Hwnd;
    static nint watch, icon;
    static uint wmTaskbarCreated, wmOpenSettings;

    static int Main(string[] args)
    {
        if (args is ["--pad", ..]) return Pad.Cli(args[1..]);
        if (args is ["--version"]) { AttachConsole(0xFFFFFFFF); Console.WriteLine(typeof(Program).Assembly.GetName().Version?.ToString(3)); return 0; }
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
        Engine.Start(Hwnd);
        Input.Start(Hwnd);
        Server.Start(Settings.Current.Port);
        AddTray();
        SetTimer(Hwnd, T_WATCHDOG, 10 * 60_000, 0);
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
    }

    [UnmanagedCallersOnly]
    static nint WndProc(nint h, uint msg, nint w, nint l)
    {
        try
        {
            switch (msg)
            {
                case WM_INPUT: Input.OnRawInput(l); break;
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
                    if ((uint)w == PBT_APMRESUMEAUTOMATIC) { Engine.Reset(); Input.Start(Hwnd); }
                    break;
                case WM_DESTROY: PostQuitMessage(0); return 0;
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
                if (Settings.Load() && Settings.Current.Swallow != swallow) Input.Start(Hwnd);
                break;
            case T_WATCHDOG: Input.Start(Hwnd); break; // Windows silently drops a hook that once timed out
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
        nid.hIcon = icon;
        Copy(Engine.Paused ? "Dial (paused)" : "Dial", nid.szTip, 128);
        Shell_NotifyIconW(NIM_DELETE, &nid);
        if (Shell_NotifyIconW(NIM_ADD, &nid) == 0) { Log.Write("tray: could not add the icon"); return; }
        nid.uVersion = 4;
        Shell_NotifyIconW(NIM_SETVERSION, &nid);
    }

    static void UpdateTip()
    {
        var nid = TrayData();
        nid.uFlags = NIF_TIP | NIF_SHOWTIP;
        Copy(Engine.Paused ? "Dial (paused)" : "Dial", nid.szTip, 128);
        Shell_NotifyIconW(NIM_MODIFY, &nid);
    }

    static void ShowMenu()
    {
        var m = CreatePopupMenu();
        AppendMenuW(m, MF_STRING, CMD_SETTINGS, "Settings…");
        AppendMenuW(m, MF_STRING | (Engine.Paused ? MF_CHECKED : 0), CMD_PAUSE, "Pause");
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
            case CMD_CONFIG: ShellExecuteW(0, null, "notepad.exe", $"\"{Paths.ConfigFile}\"", null, 1); break;
            case CMD_LOG: ShellExecuteW(0, null, "notepad.exe", $"\"{Paths.LogFile}\"", null, 1); break;
            case CMD_EXIT: DestroyWindow(Hwnd); break;
        }
    }

    static long lastOpen = -10_000;

    /// <summary>Opens the settings page; ignores repeats within 1.5 s so one gesture never opens two tabs.</summary>
    static void OpenSettings()
    {
        if (Environment.TickCount64 - lastOpen < 1500) return;
        lastOpen = Environment.TickCount64;
        ShellExecuteW(0, null, Server.Url, null, null, 1);
    }

    static void Shutdown()
    {
        Input.Stop();
        Server.Stop();
        var nid = TrayData();
        Shell_NotifyIconW(NIM_DELETE, &nid);
        if (watch != 0) FindCloseChangeNotification(watch);
        Log.Write("exit");
    }
}
