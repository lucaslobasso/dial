// Settings: %APPDATA%\Dial\config.json (DIAL_DIR moves it). Source-generated JSON, so Native AOT needs no reflection.
// Keys are named by what the pad sends ("F13".."F24"); a chord is "F17+F14" (hold F17, press F14).
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dial;

static class Paths
{
    public static readonly string App = Environment.GetEnvironmentVariable("DIAL_DIR") is { Length: > 0 } d
        ? d : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Dial");
    public static string ConfigFile => Path.Combine(App, "config.json");
    public static string LogFile => Path.Combine(App, "dial.log");
}

public sealed class Config
{
    public int Version { get; set; } = 1;
    /// <summary>USB ids of the pad (hex). Only keys from this device trigger actions.</summary>
    public string Vid { get; set; } = "FEED";
    public string Pid { get; set; } = "6060";
    /// <summary>Show the on-screen display after an action.</summary>
    public bool Osd { get; set; } = true;
    /// <summary>Hide F13-F24 from other apps while Dial runs, so the pad's keys never reach the focused window.</summary>
    public bool Swallow { get; set; } = true;
    /// <summary>Accent colour (OSD volume bar, settings page): "system" = the Windows accent, "violet", or "#rrggbb".</summary>
    public string Accent { get; set; } = "system";
    public int HoldMs { get; set; } = 450;
    public int DoubleMs { get; set; } = 250;
    /// <summary>Local port of the settings page (http://127.0.0.1:port/).</summary>
    public int Port { get; set; } = 7350;
    /// <summary>Friendly names for keys, shown in the UI and the OSD: { "F13": "Key 1" }.</summary>
    public Dictionary<string, string> Names { get; set; } = new();
    /// <summary>The first profile whose Apps contains the foreground process wins; a profile with no Apps is the default.
    /// A key missing from an app profile falls back to the default profile.</summary>
    public List<Profile> Profiles { get; set; } = new();
}

public sealed class Profile
{
    public string Name { get; set; } = "Default";
    /// <summary>Process names without .exe, case-insensitive. Empty = the default profile.</summary>
    public List<string> Apps { get; set; } = new();
    public Dictionary<string, Binding> Keys { get; set; } = new();
}

public sealed class Binding
{
    public Act? Tap { get; set; }
    public Act? Hold { get; set; }
    public Act? Double { get; set; }
}

/// <summary>One action. Type picks the meaning of the other fields:
/// media        Target = playPause | next | prev | stop
/// volume       Step = +/- percent; Target = null (master) | "@foreground" | process name
/// mute         Target = null (master) | "@foreground" | process name
/// micMute      toggles mute on the default recording device
/// audioCycle   Flow = render | capture; List = device name parts to cycle through (empty = all active devices)
/// audioSet     Flow = render | capture; Target = device name part
/// display      Target = extend | internal | external | clone
/// displayCycle List = modes to cycle through
/// rotate       Target = monitor number ("1", "2") or name part; List = orientations to cycle ("0","90","180","270")
/// run          Target = exe / file / URL / .lnk; Args = arguments
/// keys         Target = combo, e.g. "ctrl+shift+esc", "win+v", "shift+f8"
/// text         Target = text to type
/// lock         Target = on | off | toggle (default): key lock (Win, Alt+Tab, Alt+Esc; Ctrl+Esc switches windows)
/// none         does nothing (in an app profile: blocks the default profile's binding)</summary>
public sealed class Act
{
    public string Type { get; set; } = "none";
    public string? Target { get; set; }
    public string? Args { get; set; }
    public int? Step { get; set; }
    public string? Flow { get; set; }
    public List<string>? List { get; set; }
    /// <summary>Optional OSD text instead of the action's own message.</summary>
    public string? Label { get; set; }

    public static Act Of(string type, string? target = null, int? step = null, string? flow = null, List<string>? list = null, string? args = null) =>
        new() { Type = type, Target = target, Step = step, Flow = flow, List = list, Args = args };
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(Config))]
[JsonSerializable(typeof(Act))]
partial class DialJson : JsonSerializerContext;

static class Settings
{
    public static Config Current = Defaults();
    static DateTime stamp;

    /// <summary>After `Dial.exe --pad apply` the 8 matrix positions send F13-F20. The defaults reproduce the old chain
    /// (VIA macros -> PowerToys DisplaySwitch / display64 rotate -> SoundSwitch). Old layer 1 (hold the knob = F17) =
    /// F17 chords.</summary>
    public static Config Defaults()
    {
        var c = new Config();
        c.Names = new()
        {
            // physical layout (confirmed by pressing): knob on top, keys 1-4 left to right below it
            ["F16"] = "Key 1", ["F15"] = "Key 2", ["F14"] = "Key 3", ["F13"] = "Key 4", ["F17"] = "Knob press",
            ["F18"] = "Knob right", ["F19"] = "Knob left", ["F20"] = "Extra",
        };
        List<string> outputs = ["WH-1000XM3", "Jaybird Vista", "Odyssey G40B", "Front Speaker", "Ultrawide", "Speakers (M-Audio M-Track)", "FIIO BTR11", "In-Ears"];
        List<string> mics = ["Headset (WH-1000XM3)", "Headset (Jaybird Vista)", "Microphone (Logitech", "Webcam (Logitech", "Microphone (M-Audio M-Track)", "NVIDIA Broadcast"];
        var keys = new Dictionary<string, Binding>
        {
            ["F13"] = new() { Tap = Act.Of("display", "internal") },
            ["F14"] = new() { Tap = Act.Of("display", "extend") },
            ["F15"] = new() { Tap = Act.Of("rotate", "1", list: ["0", "90"]), Hold = Act.Of("rotate", "2", list: ["0", "90"]) },
            ["F16"] = new() { Tap = Act.Of("media", "playPause"), Hold = Act.Of("micMute") },
            ["F18"] = new() { Tap = Act.Of("volume", step: 2) },
            ["F19"] = new() { Tap = Act.Of("volume", step: -2) },
            ["F20"] = new() { Tap = Act.Of("display", "external") },
            ["F17+F13"] = new() { Tap = Act.Of("display", "external") },
            ["F17+F14"] = new() { Tap = Act.Of("audioCycle", flow: "capture", list: mics) },
            ["F17+F15"] = new() { Tap = Act.Of("audioCycle", flow: "render", list: outputs) },
            ["F17+F16"] = new() { Tap = Act.Of("mute") },
            ["F17+F18"] = new() { Tap = Act.Of("media", "next") },
            ["F17+F19"] = new() { Tap = Act.Of("media", "prev") },
            // turn the knob while pressing it: volume of the app in front
            ["F16+F18"] = new() { Tap = Act.Of("volume", "@foreground", step: 4) },
            ["F16+F19"] = new() { Tap = Act.Of("volume", "@foreground", step: -4) },
        };
        c.Profiles.Add(new Profile { Name = "Default", Keys = keys });
        return c;
    }

    /// <summary>The configured port, read without writing anything (for `--lock` in a second process).</summary>
    public static int ReadPort()
    {
        try
        {
            if (File.Exists(Paths.ConfigFile) && JsonSerializer.Deserialize(File.ReadAllText(Paths.ConfigFile), DialJson.Default.Config) is { } c) return c.Port;
        }
        catch { }
        return new Config().Port;
    }

    /// <summary>Loads the config if the file changed; writes the defaults on first run. True when it changed.</summary>
    public static bool Load()
    {
        try
        {
            if (!File.Exists(Paths.ConfigFile)) Save(Defaults());
            var t = File.GetLastWriteTimeUtc(Paths.ConfigFile);
            if (t == stamp) return false;
            var c = JsonSerializer.Deserialize(File.ReadAllText(Paths.ConfigFile), DialJson.Default.Config);
            if (c is null) return false;
            if (c.Profiles.Count == 0) c.Profiles = Defaults().Profiles;
            c.Accent = Dial.Accent.Normalize(c.Accent);
            Current = c;
            stamp = t;
            Log.Write($"config: loaded {c.Profiles.Count} profile(s)");
            return true;
        }
        catch (Exception e)
        {
            Log.Write($"config: {e.Message} (keeping the previous one)");
            return false;
        }
    }

    public static string ToJson(Config c) => JsonSerializer.Serialize(c, DialJson.Default.Config);

    /// <summary>Parses JSON from the settings page. Null + error when it is not a valid config.</summary>
    public static Config? Parse(string json, out string? error)
    {
        try
        {
            error = null;
            var c = JsonSerializer.Deserialize(json, DialJson.Default.Config);
            if (c is null) error = "empty config";
            else c.Accent = Dial.Accent.Normalize(c.Accent);
            return c;
        }
        catch (JsonException e) { error = e.Message; return null; }
    }

    public static void Save(Config c)
    {
        Directory.CreateDirectory(Paths.App);
        var tmp = Paths.ConfigFile + ".tmp";
        File.WriteAllText(tmp, ToJson(c));
        File.Move(tmp, Paths.ConfigFile, true);
    }
}
