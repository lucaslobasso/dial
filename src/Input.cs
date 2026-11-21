// Key edges from the pad, delivered to Engine.OnKey on the UI thread.
// Tested on this machine: when a low-level hook blocks a key, raw input never sees it, so the two modes are exclusive.
//  - Swallow (default): a WH_KEYBOARD_LL hook takes physical (non-injected) F13-F24 and hides them from every app.
//    Only the pad sends those keys here, so the device is not checked.
//  - No swallow: raw input (RIDEV_INPUTSINK) filtered to the pad's VID/PID; the keys also reach the focused app.
using System.Runtime.InteropServices;
using static Dial.Native;

namespace Dial;

static unsafe class Input
{
    const uint VK_F13 = 0x7C, VK_F24 = 0x87;
    static nint hook, hwnd;
    static bool rawOn;
    static readonly Dictionary<nint, bool> padDevice = new();
    /// <summary>Tests only (DIAL_ACCEPT_INJECTED=1): synthetic F13-F24 from SendInput act like the pad.</summary>
    static readonly bool AcceptInjected = Environment.GetEnvironmentVariable("DIAL_ACCEPT_INJECTED") == "1";

    public static string KeyName(uint vk) => $"F{vk - VK_F13 + 13}";
    public static bool IsPadVk(uint vk) => vk is >= VK_F13 and <= VK_F24;

    /// <summary>(Re)applies the input mode from the config. Safe to call again (resume, config change, watchdog).</summary>
    public static void Start(nint window)
    {
        hwnd = window;
        Stop();
        if (Settings.Current.Swallow)
        {
            hook = SetWindowsHookExW(WH_KEYBOARD_LL, &HookProc, GetModuleHandleW(null), 0);
            if (hook == 0) Log.Write($"input: hook failed ({GetLastError()})");
        }
        else
        {
            var rid = new RAWINPUTDEVICE { usUsagePage = 1, usUsage = 6, dwFlags = RIDEV_INPUTSINK, hwndTarget = hwnd };
            rawOn = RegisterRawInputDevices(&rid, 1, (uint)sizeof(RAWINPUTDEVICE)) != 0;
            if (!rawOn) Log.Write($"input: raw input failed ({GetLastError()})");
        }
        if (Log.Debug) Log.Write($"input: {(hook != 0 ? "hook" : rawOn ? "raw input" : "none")}");
    }

    public static void Stop()
    {
        if (hook != 0) { UnhookWindowsHookEx(hook); hook = 0; }
        if (rawOn)
        {
            var rid = new RAWINPUTDEVICE { usUsagePage = 1, usUsage = 6, dwFlags = RIDEV_REMOVE, hwndTarget = 0 };
            RegisterRawInputDevices(&rid, 1, (uint)sizeof(RAWINPUTDEVICE));
            rawOn = false;
        }
    }

    [UnmanagedCallersOnly]
    static nint HookProc(int code, nint wParam, nint lParam)
    {
        if (code == 0)
        {
            var k = (KBDLLHOOKSTRUCT*)lParam;
            bool physical = (k->flags & LLKHF_INJECTED) == 0 || (AcceptInjected && k->dwExtraInfo != Send.Marker);
            if (IsPadVk(k->vkCode) && physical && !Engine.Paused)
            {
                // Never do slow work here: Windows drops hooks that take too long. Engine.OnKey only updates state.
                try { Engine.OnKey(KeyName(k->vkCode), (k->flags & LLKHF_UP) == 0); } catch (Exception e) { Log.Write("input: " + e.Message); }
                return 1;
            }
        }
        return CallNextHookEx(0, code, wParam, lParam);
    }

    /// <summary>WM_INPUT handler (raw input mode).</summary>
    public static void OnRawInput(nint lParam)
    {
        uint size = 0;
        GetRawInputData(lParam, RID_INPUT, null, &size, (uint)sizeof(RAWINPUTHEADER));
        if (size == 0 || size > 256) return;
        byte* buf = stackalloc byte[(int)size];
        if (GetRawInputData(lParam, RID_INPUT, buf, &size, (uint)sizeof(RAWINPUTHEADER)) != size) return;
        var head = (RAWINPUTHEADER*)buf;
        if (head->dwType != RIM_TYPEKEYBOARD) return;
        var kb = (RAWKEYBOARD*)(buf + sizeof(RAWINPUTHEADER));
        if (!IsPadVk(kb->VKey) || Engine.Paused || !IsPad(head->hDevice)) return;
        Engine.OnKey(KeyName(kb->VKey), (kb->Flags & RI_KEY_BREAK) == 0);
    }

    static bool IsPad(nint device)
    {
        if (device == 0) return false; // injected
        if (padDevice.TryGetValue(device, out bool yes)) return yes;
        uint len = 0;
        GetRawInputDeviceInfoW(device, RIDI_DEVICENAME, null, &len);
        string name = "";
        if (len is > 0 and < 1024)
        {
            char* s = stackalloc char[(int)len];
            if ((int)GetRawInputDeviceInfoW(device, RIDI_DEVICENAME, s, &len) > 0) name = new string(s);
        }
        var c = Settings.Current;
        yes = name.Contains($"VID_{c.Vid}&PID_{c.Pid}", StringComparison.OrdinalIgnoreCase);
        padDevice[device] = yes;
        return yes;
    }
}
