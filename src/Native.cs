// Win32 interop for the core (window, message loop, hook, raw input, tray). Modules keep their own P/Invokes.
// All blittable, so Native AOT needs no runtime marshalling.
using System.Runtime.InteropServices;

namespace Dial;

[StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
[StructLayout(LayoutKind.Sequential)] struct MSG { public nint Hwnd; public uint Message; public nint WParam, LParam; public uint Time; public POINT Pt; }

[StructLayout(LayoutKind.Sequential)]
unsafe struct WNDCLASSEXW
{
    public uint cbSize, style;
    public delegate* unmanaged<nint, uint, nint, nint, nint> lpfnWndProc;
    public int cbClsExtra, cbWndExtra;
    public nint hInstance, hIcon, hCursor, hbrBackground;
    public char* lpszMenuName, lpszClassName;
    public nint hIconSm;
}

[StructLayout(LayoutKind.Sequential)] struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public nint dwExtraInfo; }
[StructLayout(LayoutKind.Sequential)] struct RAWINPUTDEVICE { public ushort usUsagePage, usUsage; public uint dwFlags; public nint hwndTarget; }
[StructLayout(LayoutKind.Sequential)] struct RAWINPUTHEADER { public uint dwType, dwSize; public nint hDevice, wParam; }
[StructLayout(LayoutKind.Sequential)] struct RAWKEYBOARD { public ushort MakeCode, Flags, Reserved, VKey; public uint Message, ExtraInformation; }

[StructLayout(LayoutKind.Sequential)]
unsafe struct NOTIFYICONDATAW
{
    public uint cbSize;
    public nint hWnd;
    public uint uID, uFlags, uCallbackMessage;
    public nint hIcon;
    public fixed char szTip[128];
    public uint dwState, dwStateMask;
    public fixed char szInfo[256];
    public uint uVersion;
    public fixed char szInfoTitle[64];
    public uint dwInfoFlags;
    public Guid guidItem;
    public nint hBalloonIcon;
}

static unsafe class Native
{
    public const uint WM_DESTROY = 0x2, WM_CLOSE = 0x10, WM_QUIT = 0x12, WM_TIMER = 0x113, WM_COMMAND = 0x111, WM_INPUT = 0xFF,
        WM_LBUTTONUP = 0x202, WM_LBUTTONDBLCLK = 0x203, WM_RBUTTONUP = 0x205, WM_CONTEXTMENU = 0x7B, WM_POWERBROADCAST = 0x218, WM_SETTINGCHANGE = 0x1A, WM_APP = 0x8000;
    public const int WH_KEYBOARD_LL = 13;
    public const uint LLKHF_INJECTED = 0x10, LLKHF_UP = 0x80;
    public const uint RIDEV_INPUTSINK = 0x100, RIDEV_REMOVE = 0x1, RID_INPUT = 0x10000003, RIM_TYPEKEYBOARD = 1, RIDI_DEVICENAME = 0x20000007;
    public const ushort RI_KEY_BREAK = 1;
    public const uint QS_ALLINPUT = 0x4FF, MWMO_INPUTAVAILABLE = 0x4, INFINITE = 0xFFFFFFFF, PM_REMOVE = 1;
    public const uint FILE_NOTIFY_CHANGE_FILE_NAME = 0x1, FILE_NOTIFY_CHANGE_LAST_WRITE = 0x10;
    public const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
    public const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_SHOWTIP = 0x80;
    public const uint NIN_SELECT = 0x400, NIN_KEYSELECT = 0x401;
    public const uint MF_STRING = 0, MF_SEPARATOR = 0x800, MF_CHECKED = 0x8, MF_GRAYED = 0x1;
    public const uint TPM_RETURNCMD = 0x100, TPM_RIGHTBUTTON = 0x2, TPM_BOTTOMALIGN = 0x20;
    public const nint HWND_MESSAGE = -3;
    public const uint PBT_APMRESUMEAUTOMATIC = 0x12;
    public const uint COINIT_MULTITHREADED = 0;

    // user32
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)] public static extern ushort RegisterClassExW(WNDCLASSEXW* wc);
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern nint CreateWindowExW(uint exStyle, string cls, string name, uint style, int x, int y, int w, int h, nint parent, nint menu, nint inst, nint param);
    [DllImport("user32.dll", ExactSpelling = true)] public static extern nint DefWindowProcW(nint h, uint m, nint w, nint l);
    [DllImport("user32.dll", ExactSpelling = true)] public static extern int DestroyWindow(nint h);
    [DllImport("user32.dll", ExactSpelling = true)] public static extern void PostQuitMessage(int code);
    [DllImport("user32.dll", ExactSpelling = true)] public static extern int PostMessageW(nint h, uint m, nint w, nint l);
    [DllImport("user32.dll", ExactSpelling = true)] public static extern int PeekMessageW(out MSG msg, nint h, uint min, uint max, uint remove);
    [DllImport("user32.dll", ExactSpelling = true)] public static extern int TranslateMessage(in MSG msg);
    [DllImport("user32.dll", ExactSpelling = true)] public static extern nint DispatchMessageW(in MSG msg);
    [DllImport("user32.dll", ExactSpelling = true)] public static extern uint MsgWaitForMultipleObjectsEx(uint n, nint* handles, uint ms, uint wake, uint flags);
    [DllImport("user32.dll", ExactSpelling = true)] public static extern nuint SetTimer(nint h, nuint id, uint ms, nint proc);
    [DllImport("user32.dll", ExactSpelling = true)] public static extern int KillTimer(nint h, nuint id);
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    public static extern nint SetWindowsHookExW(int id, delegate* unmanaged<int, nint, nint, nint> fn, nint mod, uint tid);
    [DllImport("user32.dll", ExactSpelling = true)] public static extern int UnhookWindowsHookEx(nint h);
    [DllImport("user32.dll", ExactSpelling = true)] public static extern nint CallNextHookEx(nint h, int code, nint w, nint l);
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)] public static extern int RegisterRawInputDevices(RAWINPUTDEVICE* d, uint n, uint size);
    [DllImport("user32.dll", ExactSpelling = true)] public static extern uint GetRawInputData(nint h, uint cmd, void* data, uint* size, uint headerSize);
    [DllImport("user32.dll", ExactSpelling = true)] public static extern uint GetRawInputDeviceInfoW(nint dev, uint cmd, char* data, uint* size);
    [DllImport("user32.dll", ExactSpelling = true)] public static extern nint GetForegroundWindow();
    [DllImport("user32.dll", ExactSpelling = true)] public static extern uint GetWindowThreadProcessId(nint h, out uint pid);
    [DllImport("user32.dll", ExactSpelling = true)] public static extern nint CreatePopupMenu();
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] public static extern int AppendMenuW(nint m, uint flags, nuint id, string? text);
    [DllImport("user32.dll", ExactSpelling = true)] public static extern int TrackPopupMenuEx(nint m, uint flags, int x, int y, nint h, nint p);
    [DllImport("user32.dll", ExactSpelling = true)] public static extern int DestroyMenu(nint m);
    [DllImport("user32.dll", ExactSpelling = true)] public static extern int SetForegroundWindow(nint h);
    [DllImport("user32.dll", ExactSpelling = true)] public static extern int GetCursorPos(out POINT p);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] public static extern nint FindWindowW(string cls, string? name);
    [DllImport("user32.dll", ExactSpelling = true)] public static extern nint LoadIconW(nint inst, nint name);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll", ExactSpelling = true)] public static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll", ExactSpelling = true)] public static extern uint SendInput(uint n, Send.INPUT* inputs, int cb);
    [DllImport("user32.dll", ExactSpelling = true)] public static extern uint MapVirtualKeyW(uint code, uint mapType);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    public static extern nint SendMessageTimeoutW(nint h, uint msg, nint w, nint l, uint flags, uint ms, out nint result);

    // kernel32
    [DllImport("kernel32.dll", ExactSpelling = true)] public static extern nint GetModuleHandleW(char* name);
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] public static extern nint CreateMutexW(nint attr, int owner, string name);
    [DllImport("kernel32.dll", ExactSpelling = true)] public static extern uint GetLastError();
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] public static extern nint FindFirstChangeNotificationW(string path, int subtree, uint filter);
    [DllImport("kernel32.dll", ExactSpelling = true)] public static extern int FindNextChangeNotification(nint h);
    [DllImport("kernel32.dll", ExactSpelling = true)] public static extern int FindCloseChangeNotification(nint h);
    [DllImport("kernel32.dll", ExactSpelling = true)] public static extern nint GetCurrentProcess();
    [DllImport("kernel32.dll", ExactSpelling = true)] public static extern int SetProcessWorkingSetSize(nint p, nint min, nint max);
    [DllImport("kernel32.dll", ExactSpelling = true)] public static extern int AttachConsole(uint pid);
    [DllImport("kernel32.dll", ExactSpelling = true)] public static extern nint OpenProcess(uint access, int inherit, uint pid);
    [DllImport("kernel32.dll", ExactSpelling = true)] public static extern int CloseHandle(nint h);
    [DllImport("kernel32.dll", ExactSpelling = true)] public static extern int QueryFullProcessImageNameW(nint p, uint flags, char* name, ref uint size);

    // shell32 / ole32
    [DllImport("shell32.dll", ExactSpelling = true)] public static extern int Shell_NotifyIconW(uint msg, NOTIFYICONDATAW* data);
    [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    public static extern nint ShellExecuteW(nint h, string? verb, string file, string? args, string? dir, int show);
    [DllImport("ole32.dll", ExactSpelling = true)] public static extern int CoInitializeEx(nint reserved, uint flags);

    // ---- dark context menus (undocumented uxtheme ordinals, Windows 10 1903+; every step is optional) ----

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] static extern nint LoadLibraryW(string name);
    [DllImport("kernel32.dll", ExactSpelling = true)] static extern nint GetProcAddress(nint module, nint ordinal);

    static nint uxtheme;
    static bool uxthemeTried;

    static nint UxOrdinal(int ordinal)
    {
        if (!uxthemeTried) { uxthemeTried = true; uxtheme = LoadLibraryW("uxtheme.dll"); }
        return uxtheme == 0 ? 0 : GetProcAddress(uxtheme, ordinal); // an ordinal is passed as the low word of the name
    }

    /// <summary>Makes the tray menu follow the system app theme: SetPreferredAppMode (135, ForceDark 2 / ForceLight 3),
    /// AllowDarkModeForWindow (133) on the host window, FlushMenuThemes (136). Call at startup and on
    /// WM_SETTINGCHANGE "ImmersiveColorSet".</summary>
    public static void ApplyMenuTheme(nint hwnd)
    {
        try
        {
            bool dark = !Osd.AppsUseLightTheme();
            if (UxOrdinal(135) is var setMode and not 0) ((delegate* unmanaged<int, int>)setMode)(dark ? 2 : 3);
            if (hwnd != 0 && UxOrdinal(133) is var allow and not 0) ((delegate* unmanaged<nint, int, int>)allow)(hwnd, dark ? 1 : 0);
            if (UxOrdinal(136) is var flush and not 0) ((delegate* unmanaged<void>)flush)();
        }
        catch (Exception e) { Log.Write("menu theme: " + e.Message); }
    }

    public static void Copy(string s, char* dst, int cap)
    {
        int n = Math.Min(s.Length, cap - 1);
        for (int i = 0; i < n; i++) dst[i] = s[i];
        dst[n] = '\0';
    }

    /// <summary>Process name (no .exe) owning the foreground window, "" if unknown. Works for elevated apps too
    /// (PROCESS_QUERY_LIMITED_INFORMATION).</summary>
    public static string ForegroundProcess()
    {
        var h = GetForegroundWindow();
        if (h == 0) return "";
        GetWindowThreadProcessId(h, out uint pid);
        if (pid == 0) return "";
        nint p = OpenProcess(0x1000, 0, pid);
        if (p == 0) return "";
        try
        {
            char* buf = stackalloc char[520];
            uint size = 520;
            if (QueryFullProcessImageNameW(p, 0, buf, ref size) == 0) return "";
            return Path.GetFileNameWithoutExtension(new string(buf, 0, (int)size));
        }
        finally { CloseHandle(p); }
    }
}
