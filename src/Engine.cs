// Turns key edges into gestures (tap / hold / double / chord), picks the binding from the profile of the app in front,
// and runs actions on one worker thread (COM-initialized, so audio calls never block input). Feedback comes back to
// the UI thread for the OSD and the settings page.
//
// Gestures, per key:
//  - a key with only a Tap binding and no chords fires on key down (knob turns feel instant);
//  - otherwise the tap fires on release, a Hold fires after HoldMs while still down, a Double needs two taps
//    within DoubleMs;
//  - chord "A+B": while A is down, pressing B fires A+B's Tap immediately and A's own tap/hold is cancelled.
using System.Collections.Concurrent;
using System.Text.Json;
using static Dial.Native;

namespace Dial;

public readonly record struct Feedback(string Text, int? Percent = null);

static class Engine
{
    public const uint WM_FEEDBACK = WM_APP + 2;
    const nuint T_HOLD = 100, T_DOUBLE = 200; // + key index 0..11

    public static volatile bool Paused;
    public static string LastProfile = "Default";
    static nint hwnd;

    sealed class KeyState { public bool Down, Fired, Modifier, Chorded, PendingDouble; public long DownAt; }
    static readonly KeyState[] keys = Enumerable.Range(0, 12).Select(_ => new KeyState()).ToArray();
    static readonly List<int> held = new(); // indexes, oldest first

    static readonly BlockingCollection<(Act act, string key, string gesture)> work = new();
    static readonly ConcurrentQueue<(Feedback fb, Act act, string key, string gesture)> done = new();

    static int Index(string key) => int.Parse(key.AsSpan(1)) - 13;
    static string Name(int i) => $"F{i + 13}";

    public static void Start(nint window)
    {
        hwnd = window;
        new Thread(Worker) { IsBackground = true, Name = "dial-actions" }.Start();
    }

    // ---- input side (UI thread) ----

    public static void OnKey(string key, bool down)
    {
        int i = Index(key);
        var s = keys[i];
        if (down && s.Down) return; // auto-repeat
        if (!down && !s.Down) return;
        Server.Publish($$"""{"t":"key","key":"{{key}}","down":{{(down ? "true" : "false")}}}""");
        if (Log.Debug) Log.Write($"key {key} {(down ? "down" : "up")}");

        if (down)
        {
            s.Down = true; s.Fired = s.Modifier = s.Chorded = false; s.DownAt = Environment.TickCount64;
            // newest held key that has a chord with this one wins
            for (int h = held.Count - 1; h >= 0; h--)
            {
                var chord = $"{Name(held[h])}+{key}";
                if (Find(chord) is { Tap: { } act })
                {
                    keys[held[h]].Modifier = true;
                    KillTimer(hwnd, T_HOLD + (nuint)held[h]);
                    s.Chorded = true;
                    held.Add(i);
                    Fire(act, chord, "tap");
                    return;
                }
            }
            held.Add(i);
            var b = Find(key);
            if (b is null) return;
            bool immediate = b.Hold is null && b.Double is null && !IsModifier(key);
            if (immediate) { s.Fired = true; if (b.Tap is { } tap) Fire(tap, key, "tap"); return; }
            if (b.Hold is not null) SetTimer(hwnd, T_HOLD + (nuint)i, (uint)Math.Clamp(Settings.Current.HoldMs, 150, 3000), 0);
            return;
        }

        s.Down = false;
        held.Remove(i);
        KillTimer(hwnd, T_HOLD + (nuint)i);
        if (s.Fired || s.Modifier || s.Chorded) return;
        var bind = Find(key);
        if (bind is null) return;
        if (bind.Double is { } dbl)
        {
            if (s.PendingDouble) { s.PendingDouble = false; KillTimer(hwnd, T_DOUBLE + (nuint)i); Fire(dbl, key, "double"); }
            else { s.PendingDouble = true; SetTimer(hwnd, T_DOUBLE + (nuint)i, (uint)Math.Clamp(Settings.Current.DoubleMs, 100, 1000), 0); }
            return;
        }
        if (bind.Tap is { } t) Fire(t, key, "tap");
    }

    /// <summary>Hold / double-tap timers (UI thread). False if the id is not ours.</summary>
    public static bool OnTimer(nuint id)
    {
        if (id >= T_HOLD && id < T_HOLD + 12)
        {
            KillTimer(hwnd, id);
            int i = (int)(id - T_HOLD);
            var s = keys[i];
            if (s.Down && !s.Fired && !s.Modifier && Find(Name(i))?.Hold is { } hold) { s.Fired = true; Fire(hold, Name(i), "hold"); }
            return true;
        }
        if (id >= T_DOUBLE && id < T_DOUBLE + 12)
        {
            KillTimer(hwnd, id);
            int i = (int)(id - T_DOUBLE);
            if (keys[i].PendingDouble) { keys[i].PendingDouble = false; if (Find(Name(i))?.Tap is { } tap) Fire(tap, Name(i), "tap"); }
            return true;
        }
        return false;
    }

    /// <summary>Forget held keys (after sleep, a lost key-up would otherwise leave a key stuck as a modifier).</summary>
    public static void Reset()
    {
        held.Clear();
        for (int i = 0; i < keys.Length; i++) { keys[i] = new KeyState(); KillTimer(hwnd, T_HOLD + (nuint)i); KillTimer(hwnd, T_DOUBLE + (nuint)i); }
    }

    static bool IsModifier(string key)
    {
        var prefix = key + "+";
        foreach (var p in Settings.Current.Profiles)
            foreach (var k in p.Keys.Keys)
                if (k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>The binding for a key or chord: the first app profile matching the foreground process that has it,
    /// else the default profile (the first one without apps).</summary>
    static Binding? Find(string key)
    {
        var cfg = Settings.Current;
        string fg = ForegroundProcess();
        foreach (var p in cfg.Profiles)
        {
            if (p.Apps.Count == 0 || !p.Apps.Any(a => string.Equals(a.Trim().Replace(".exe", "", StringComparison.OrdinalIgnoreCase), fg, StringComparison.OrdinalIgnoreCase))) continue;
            if (p.Keys.TryGetValue(key, out var b)) { LastProfile = p.Name; return b; }
        }
        var def = cfg.Profiles.FirstOrDefault(p => p.Apps.Count == 0);
        LastProfile = def?.Name ?? "Default";
        return def is not null && def.Keys.TryGetValue(key, out var d) ? d : null;
    }

    static void Fire(Act act, string key, string gesture)
    {
        if (act.Type == "none") return;
        if (Log.Debug) Log.Write($"fire {key} {gesture} {act.Type} {act.Target}");
        work.Add((act, key, gesture));
    }

    /// <summary>Runs an action from the settings page's Test button.</summary>
    public static void Test(Act act) => work.Add((act, "test", "test"));

    // ---- action side (worker thread) ----

    static void Worker()
    {
        CoInitializeEx(0, COINIT_MULTITHREADED);
        foreach (var (act, key, gesture) in work.GetConsumingEnumerable())
        {
            Feedback fb;
            try { fb = Run(act); }
            catch (Exception e) { Log.Write($"action {act.Type}: {e.Message}"); fb = new Feedback($"Failed: {act.Type}"); }
            done.Enqueue((fb, act, key, gesture));
            PostMessageW(hwnd, WM_FEEDBACK, 0, 0);
        }
    }

    public static Feedback Run(Act a)
    {
        var list = a.List ?? [];
        switch (a.Type)
        {
            case "media": return Send.Media(a.Target ?? "playPause");
            case "volume": return Audio.ChangeVolume(Blank(a.Target), a.Step ?? 2);
            case "mute": return Audio.ToggleMute(Blank(a.Target));
            case "micMute": return Audio.ToggleMicMute();
            case "audioCycle": return Audio.CycleDefault(a.Flow ?? "render", list);
            case "audioSet": return Audio.SetDefault(a.Flow ?? "render", a.Target ?? "");
            case "display": return Display.SetTopology(a.Target ?? "extend");
            case "displayCycle": return Display.CycleTopology(list.Count > 0 ? list : ["extend", "internal", "external"]);
            case "rotate": return Display.Rotate(a.Target ?? "1", list.Count > 0 ? list : ["0", "90"]);
            case "run": return Send.Run(a.Target ?? "", a.Args);
            case "keys": return Send.Keys(a.Target ?? "");
            case "text": return Send.Text(a.Target ?? "");
            case "lock": return Lock(a.Target);
            case "none": return new Feedback("");
            default: return new Feedback($"Unknown action: {a.Type}");
        }
    }

    /// <summary>The "lock" action (worker thread): the change itself runs on the UI thread, which owns the hook. The
    /// OSD comes from this feedback, so the UI side stays quiet.</summary>
    static Feedback Lock(string? target)
    {
        int mode = (target ?? "toggle").Trim().ToLowerInvariant() switch { "on" => 1, "off" => 0, "toggle" or "" => 2, _ => -1 };
        if (mode < 0) return new Feedback($"Unknown lock target: {target}");
        return Program.RequestLock(mode, quiet: true) switch
        {
            true => new Feedback("Keys locked"),
            false => new Feedback("Keys unlocked"),
            null => new Feedback("Couldn't change the key lock"),
        };
    }

    static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    /// <summary>UI thread: show what the worker finished.</summary>
    public static void OnFeedback()
    {
        while (done.TryDequeue(out var r))
        {
            var text = r.act.Label is { Length: > 0 } l ? l : r.fb.Text;
            if (text.Length > 0 && Settings.Current.Osd) Osd.Show(text, r.fb.Percent);
            Server.Publish($$"""{"t":"fire","key":"{{r.key}}","gesture":"{{r.gesture}}","text":"{{JsonEncodedText.Encode(text)}}"}""");
        }
    }

    // ---- status for the settings page (any thread) ----

    static bool padCached;
    static long padCheckedAt = -10_000;

    public static string StatusJson()
    {
        if (Environment.TickCount64 - padCheckedAt > 3000)
        {
            try { padCached = Pad.IsConnected(Convert.ToUInt16(Settings.Current.Vid, 16), Convert.ToUInt16(Settings.Current.Pid, 16)); }
            catch { padCached = false; }
            padCheckedAt = Environment.TickCount64;
        }
        return $$"""{"pad":{{(padCached ? "true" : "false")}},"profile":"{{JsonEncodedText.Encode(LastProfile)}}","paused":{{(Paused ? "true" : "false")}},"locked":{{(Input.Locked ? "true" : "false")}},"mode":"{{(Settings.Current.Swallow ? "hook" : "raw")}}","version":"{{typeof(Engine).Assembly.GetName().Version?.ToString(3)}}","accent":{{Accent.Json()}}}""";
    }
}
