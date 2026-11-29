// Key edges from the pad, delivered to Engine.OnKey on the UI thread.
// Tested on this machine: when a low-level hook blocks a key, raw input never sees it, so the two modes are exclusive.
//  - Swallow (default): a WH_KEYBOARD_LL hook takes physical (non-injected) F13-F24 and hides them from every app.
//    Only the pad sends those keys here, so the device is not checked.
//  - No swallow: raw input (RIDEV_INPUTSINK) filtered to the pad's VID/PID; the keys also reach the focused app.
//
// Key lock (`Dial.exe --lock on`, Game mode): the same hook (installed while locked even when Swallow is off) blocks
// physical Win, Alt+Tab, Alt+Esc, and turns Ctrl+Esc into a held Alt+Tab (tap = previous window, hold Ctrl + tap Esc =
// cycle, Shift reverses). It never blocks F13-F24, so raw input keeps seeing the pad. In memory only: a restart unlocks.
using System.Runtime.InteropServices;
using static Dial.Native;
using INPUT = Dial.Send.INPUT;

namespace Dial;

static unsafe class Input
{
    const uint VK_F13 = 0x7C, VK_F24 = 0x87;
    const uint VK_TAB = 0x09, VK_ESCAPE = 0x1B, VK_LWIN = 0x5B, VK_RWIN = 0x5C,
        VK_LSHIFT = 0xA0, VK_RSHIFT = 0xA1, VK_LCONTROL = 0xA2, VK_RCONTROL = 0xA3, VK_LMENU = 0xA4, VK_RMENU = 0xA5;
    static nint hook, hwnd;
    static bool rawOn;
    static readonly Dictionary<nint, bool> padDevice = new();
    /// <summary>Tests only (DIAL_ACCEPT_INJECTED=1): synthetic F13-F24 from SendInput act like the pad, and synthetic
    /// keys without Send.Marker count as physical for the key lock.</summary>
    static readonly bool AcceptInjected = Environment.GetEnvironmentVariable("DIAL_ACCEPT_INJECTED") == "1";

    // Key lock state. Only touched on the UI thread (the hook runs there too), so no locking.
    public static bool Locked { get; private set; }
    static bool swallowPad, switching;
    static bool lCtrl, rCtrl, lAlt, rAlt, lShift, rShift;      // physical modifier state, as the hook saw it
    static bool winBlocked, tabBlocked, escBlocked;             // a blocked down whose up must be blocked too

    /// <summary>Hook -> host window: a swallowed pad key edge (wParam = vk, lParam = 1 down / 0 up).</summary>
    public const uint WM_PADKEY = WM_APP + 8;

    public static string KeyName(uint vk) => $"F{vk - VK_F13 + 13}";
    public static bool IsPadVk(uint vk) => vk is >= VK_F13 and <= VK_F24;

    /// <summary>(Re)applies the input mode from the config. Safe to call again (resume, config change, watchdog,
    /// lock change).</summary>
    public static void Start(nint window)
    {
        hwnd = window;
        Stop();
        swallowPad = Settings.Current.Swallow;
        if (swallowPad || Locked)
        {
            hook = SetWindowsHookExW(WH_KEYBOARD_LL, &HookProc, GetModuleHandleW(null), 0);
            if (hook == 0) Log.Write($"input: hook failed ({GetLastError()})");
        }
        if (!swallowPad)
        {
            var rid = new RAWINPUTDEVICE { usUsagePage = 1, usUsage = 6, dwFlags = RIDEV_INPUTSINK, hwndTarget = hwnd };
            rawOn = RegisterRawInputDevices(&rid, 1, (uint)sizeof(RAWINPUTDEVICE)) != 0;
            if (!rawOn) Log.Write($"input: raw input failed ({GetLastError()})");
        }
        if (Log.Debug) Log.Write($"input: {(swallowPad ? (hook != 0 ? "hook" : "none") : rawOn ? "raw input" : "none")}{(Locked ? $", lock hook {(hook != 0 ? "on" : "FAILED")}" : "")}");
    }

    /// <summary>Watchdog (UI thread): Windows silently removes an LL hook that once timed out and doesn't say so. Put
    /// a fresh hook in first, then drop the old one, so pad keys are never unswallowed in between; no log unless it
    /// fails or DIAL_DEBUG.</summary>
    public static void Rehook()
    {
        if (!(swallowPad || Locked)) return;      // raw input only: nothing to drop
        if (hook == 0) { Start(hwnd); return; } // the last install failed: retry
        nint fresh = SetWindowsHookExW(WH_KEYBOARD_LL, &HookProc, GetModuleHandleW(null), 0);
        if (fresh == 0) { Log.Write($"input: re-hook failed ({GetLastError()})"); return; } // keep the old one
        UnhookWindowsHookEx(hook);
        hook = fresh;
        if (Log.Debug) Log.Write("input: re-hooked");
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

    /// <summary>UI thread. Turns the key lock on or off; true when the state changed.</summary>
    public static bool SetLock(bool on)
    {
        if (on == Locked) return false;
        Locked = on;
        if (on)
        {
            // the hook only tracks modifiers while installed: start from what Windows thinks is held now
            lCtrl = Held(VK_LCONTROL); rCtrl = Held(VK_RCONTROL); lAlt = Held(VK_LMENU); rAlt = Held(VK_RMENU);
            lShift = Held(VK_LSHIFT); rShift = Held(VK_RSHIFT);
        }
        else EndSwitch();
        if (!swallowPad || hook == 0) Start(hwnd); // install the hook for the lock / remove it again (raw input mode)
        Log.Write(on ? "lock: keys locked" : "lock: keys unlocked");
        return true;
    }

    /// <summary>After sleep a key-up may be lost: forget held modifiers and close the switcher.</summary>
    public static void ResetKeys()
    {
        EndSwitch();
        lCtrl = rCtrl = lAlt = rAlt = lShift = rShift = false;
        winBlocked = tabBlocked = escBlocked = false;
    }

    static bool Held(uint vk) => (GetAsyncKeyState((int)vk) & 0x8000) != 0;

    /// <summary>Leaves the Ctrl+Esc switcher: releases the injected Alt (commits the selection).</summary>
    static void EndSwitch()
    {
        if (!switching) return;
        switching = false;
        INPUT* i = stackalloc INPUT[1];
        i[0] = Key(VK_LMENU, true);
        SendInput(1, i, sizeof(INPUT));
        if (Log.Debug) Log.Write("lock: switch end (inject Alt up)");
    }

    static INPUT Key(uint vk, bool up) => new()
    {
        type = 1 /* INPUT_KEYBOARD */, wVk = (ushort)vk, wScan = (ushort)MapVirtualKeyW(vk, 0),
        dwFlags = (up ? 2u /* KEYEVENTF_KEYUP */ : 0) | (vk == VK_RCONTROL ? 1u /* EXTENDEDKEY */ : 0), dwExtraInfo = Send.Marker,
    };

    [UnmanagedCallersOnly]
    static nint HookProc(int code, nint wParam, nint lParam)
    {
        if (code == 0)
        {
            var k = (KBDLLHOOKSTRUCT*)lParam;
            bool physical = (k->flags & LLKHF_INJECTED) == 0 || (AcceptInjected && k->dwExtraInfo != Send.Marker);
            if (physical)
            {
                uint vk = k->vkCode;
                if (IsPadVk(vk))
                {
                    if (swallowPad && !Engine.Paused)
                    {
                        // No work here at all: a slow LL hook makes Windows pass the key through (a lost knob tick) and
                        // eventually drop the hook. Post the edge; WndProc runs Engine.OnKey in order, after this returns.
                        PostMessageW(hwnd, WM_PADKEY, (nint)vk, (k->flags & LLKHF_UP) == 0 ? 1 : 0);
                        return 1;
                    }
                }
                else if (LockKey(vk, (k->flags & LLKHF_UP) == 0)) return 1;
            }
        }
        return CallNextHookEx(0, code, wParam, lParam);
    }

    /// <summary>Key lock for one physical non-pad key edge; true = block it. No allocation, no I/O (unless DIAL_DEBUG).</summary>
    static bool LockKey(uint vk, bool down)
    {
        switch (vk)
        {
            case VK_LCONTROL or VK_RCONTROL:
                if (vk == VK_LCONTROL) lCtrl = down; else rCtrl = down;
                if (!switching) return false;
                if (down) return true; // auto-repeat: the OS must not see Ctrl again (Ctrl+Alt+Tab = sticky switcher)
                EndSwitch();           // Ctrl released: commit the selection
                return true;           // its down was already released by the injected Ctrl up
            case VK_LMENU: lAlt = down; return false;
            case VK_RMENU: rAlt = down; return false;
            case VK_LSHIFT: lShift = down; return false;
            case VK_RSHIFT: rShift = down; return false;
            case VK_LWIN or VK_RWIN:
                if (down) { if (!Locked) return false; winBlocked = true; Trace("Win down blocked"); return true; }
                if (!winBlocked) return false;
                winBlocked = false; Trace("Win up blocked");
                return true;
            case VK_TAB:
                if (down) { if (!Locked || !(lAlt || rAlt)) return false; tabBlocked = true; Trace("Alt+Tab blocked"); return true; }
                if (!tabBlocked) return false;
                tabBlocked = false;
                return true;
            case VK_ESCAPE:
                if (!down)
                {
                    if (!escBlocked) return false;
                    escBlocked = false;
                    return true;
                }
                if (!Locked) return false;
                if (switching) { escBlocked = true; Inject(false); return true; }
                // Ctrl+Shift+Esc stays Task Manager; plain Ctrl+Esc (Start) becomes the switcher
                if ((lCtrl || rCtrl) && !(lShift || rShift)) { escBlocked = true; Inject(true); return true; }
                if (lAlt || rAlt) { escBlocked = true; Trace("Alt+Esc blocked"); return true; }
                return false;
        }
        return false;
    }

    /// <summary>Ctrl+Esc: first press opens the switcher (Ctrl up, Alt down, Tab), later presses move it (Tab; with
    /// Shift held physically, the OS reads Shift+Alt+Tab and goes back).</summary>
    static void Inject(bool first)
    {
        INPUT* i = stackalloc INPUT[5];
        uint n = 0;
        if (first)
        {
            if (lCtrl) i[n++] = Key(VK_LCONTROL, true);
            if (rCtrl) i[n++] = Key(VK_RCONTROL, true);
            i[n++] = Key(VK_LMENU, false);
            switching = true;
        }
        i[n++] = Key(VK_TAB, false);
        i[n++] = Key(VK_TAB, true);
        uint sent = SendInput(n, i, sizeof(INPUT));
        if (Log.Debug) Trace(first ? $"Ctrl+Esc: switch start (inject Ctrl up, Alt down, Tab) sent {sent}/{n}" : $"Ctrl+Esc: next{(lShift || rShift ? " (Shift = back)" : "")} sent {sent}/{n}");
    }

    static void Trace(string s) { if (Log.Debug) Log.Write("lock: " + s); }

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
