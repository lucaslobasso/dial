// Accent: Dial's one colour (OSD volume bar, settings page --accent). Config `accent`: "system" (default) follows the
// Windows accent, "violet" is Dial's own, "#rrggbb" is custom. System shades come from HKCU\...\Explorer\Accent
// AccentPalette (8 RGBA entries: Light3, Light2, Light1, Accent, Dark1, Dark2, Dark3, unused) with Win11's convention:
// dark theme uses a light shade (Light2), light theme a dark one (Dark1), stepping one shade further while the contrast
// against that theme's backgrounds (OSD panel + page) is under 3:1. Without a palette the DWM accent colour is mixed
// toward white / black instead; last resort violet. Re-read on WM_SETTINGCHANGE "ImmersiveColorSet",
// WM_DWMCOLORIZATIONCOLORCHANGED and config reloads; Current is swapped atomically (read from any thread).
namespace Dial;

static unsafe class Accent
{
    /// <summary>Colours as 0xRRGGBB. OnX = text/tick colour on a filled accent element.</summary>
    public sealed record Shades(uint Dark, uint Light, uint OnDark, uint OnLight, string Source);

    const uint VioletDark = 0xA68BFF, VioletLight = 0x6D4FE0;
    static readonly Shades Violet = new(VioletDark, VioletLight, 0x120A2B, 0xFFFFFF, "violet");
    // Backgrounds each theme's accent must stand out from: OSD panel and the page's bg / surface.
    static readonly uint[] DarkBgs = { 0x1F1F1F, 0x09090B, 0x111113 }, LightBgs = { 0xFAFAFA, 0xF4F4F5, 0xFFFFFF };

    static Shades? _cur;
    public static Shades Current => _cur ??= First();

    static Shades First()
    {
        var a = Compute(Settings.Current.Accent);
        Log.Write($"accent: {a.Source} dark {Hex(a.Dark)} light {Hex(a.Light)}");
        return a;
    }

    /// <summary>The shade for a theme as a GDI COLORREF (0x00BBGGRR).</summary>
    public static uint ColorRef(bool dark)
    {
        uint c = dark ? Current.Dark : Current.Light;
        return ((c & 0xFF) << 16) | (c & 0xFF00) | ((c >> 16) & 0xFF);
    }

    /// <summary>Recomputes; true (and publishes an SSE "accent" event) when it changed.</summary>
    public static bool Refresh()
    {
        var next = Compute(Settings.Current.Accent);
        if (next == _cur) return false;
        _cur = next;
        Log.Write($"accent: {next.Source} dark {Hex(next.Dark)} light {Hex(next.Light)}");
        Server.Publish($$"""{"t":"accent","accent":{{Json()}}}""");
        return true;
    }

    public static string Json()
    {
        var a = Current;
        return $$"""{"source":"{{a.Source}}","dark":"{{Hex(a.Dark)}}","light":"{{Hex(a.Light)}}","onDark":"{{Hex(a.OnDark)}}","onLight":"{{Hex(a.OnLight)}}"}""";
    }

    public static string Hex(uint c) => "#" + c.ToString("x6");

    /// <summary>Config value check: "system", "violet" or "#rrggbb" (lower-cased); anything else = "system" + log.</summary>
    public static string Normalize(string? v)
    {
        var s = (v ?? "").Trim().ToLowerInvariant();
        if (s is "system" or "violet" || ParseHex(s) is not null) return s;
        Log.Write($"config: accent \"{v}\" is not system, violet or #rrggbb; using system");
        return "system";
    }

    static uint? ParseHex(string s) =>
        s.Length == 7 && s[0] == '#' && uint.TryParse(s.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out var c) ? c : null;

    static Shades Compute(string? setting)
    {
        try
        {
            var s = (setting ?? "system").Trim().ToLowerInvariant();
            if (s == "violet") return Violet;
            if (ParseHex(s) is uint custom) return new(custom, custom, OnColor(custom), OnColor(custom), "custom");
            if (Palette() is uint[] p)
            {
                // dark: Light2 -> Light3; light: Dark1 -> Dark2 -> Dark3 (step while < 3:1)
                uint d = Pick(new[] { p[1], p[0] }, DarkBgs), l = Pick(new[] { p[4], p[5], p[6] }, LightBgs);
                return new(d, l, OnColor(d), OnColor(l), "system");
            }
            if (DwmAccent() is uint baseColor)
            {
                uint d = Mixed(baseColor, 0xFFFFFF, DarkBgs), l = Mixed(baseColor, 0x000000, LightBgs);
                return new(d, l, OnColor(d), OnColor(l), "system");
            }
        }
        catch (Exception e) { Log.Write("accent: " + e.Message); }
        return Violet;
    }

    /// <summary>First shade with >= 3:1 against every background, else the last (most contrasting) one.</summary>
    static uint Pick(uint[] steps, uint[] bgs)
    {
        foreach (var c in steps) if (MinContrast(c, bgs) >= 3) return c;
        return steps[^1];
    }

    /// <summary>The base colour mixed toward `toward` in 10% steps (from 30% for white, 10% for black) until >= 3:1.</summary>
    static uint Mixed(uint c, uint toward, uint[] bgs)
    {
        for (int pct = toward == 0 ? 10 : 30; pct <= 90; pct += 10)
        {
            uint m = Mix(c, toward, pct / 100.0);
            if (MinContrast(m, bgs) >= 3) return m;
        }
        return Mix(c, toward, 0.9);
    }

    static uint Mix(uint a, uint b, double t)
    {
        int Ch(int sh) => (int)Math.Round(((a >> sh) & 0xFF) * (1 - t) + ((b >> sh) & 0xFF) * t);
        return (uint)((Ch(16) << 16) | (Ch(8) << 8) | Ch(0));
    }

    /// <summary>Black or white text, whichever contrasts more with the filled accent.</summary>
    static uint OnColor(uint c) => Contrast(c, 0xFFFFFF) >= Contrast(c, 0x000000) ? 0xFFFFFFu : 0x000000u;

    static double MinContrast(uint c, uint[] bgs) { double m = double.MaxValue; foreach (var b in bgs) m = Math.Min(m, Contrast(c, b)); return m; }

    public static double Contrast(uint a, uint b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    static double Luminance(uint c)
    {
        static double Lin(uint v) { double s = v / 255.0; return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        return 0.2126 * Lin((c >> 16) & 0xFF) + 0.7152 * Lin((c >> 8) & 0xFF) + 0.0722 * Lin(c & 0xFF);
    }

    [System.Runtime.InteropServices.DllImport("advapi32.dll", ExactSpelling = true)]
    static extern int RegGetValueW(nint key, char* sub, char* value, uint flags, uint* type, void* data, uint* size);
    static readonly nint HKCU = unchecked((nint)(int)0x80000001);

    /// <summary>AccentPalette as 0xRRGGBB x 7 (Light3 .. Dark3), or null.</summary>
    static uint[]? Palette()
    {
        byte* b = stackalloc byte[32];
        uint size = 32;
        fixed (char* sub = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent")
        fixed (char* name = "AccentPalette")
            if (RegGetValueW(HKCU, sub, name, 0x8 /* RRF_RT_REG_BINARY */, null, b, &size) != 0 || size < 28) return null;
        var p = new uint[7];
        for (int i = 0; i < 7; i++) p[i] = (uint)((b[i * 4] << 16) | (b[i * 4 + 1] << 8) | b[i * 4 + 2]);
        return p;
    }

    /// <summary>HKCU\Software\Microsoft\Windows\DWM AccentColor (ABGR) as 0xRRGGBB, or null.</summary>
    static uint? DwmAccent()
    {
        uint v = 0, size = 4;
        fixed (char* sub = @"Software\Microsoft\Windows\DWM")
        fixed (char* name = "AccentColor")
            if (RegGetValueW(HKCU, sub, name, 0x10 /* RRF_RT_REG_DWORD */, null, &v, &size) != 0) return null;
        return ((v & 0xFF) << 16) | (v & 0xFF00) | ((v >> 16) & 0xFF);
    }
}
