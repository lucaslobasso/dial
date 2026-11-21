// Tray glyph, drawn at runtime with GDI+ (flat API) at the exact small-icon size of the taskbar's monitor, in the
// taskbar theme colour (like Windows' own tray glyphs): near-black on a light taskbar, white on a dark one.
// The glyph is the navbar logo of the settings page: a ring with a short vertical tick (knob marker). The stroke
// table is pixel-tuned for the common sizes; tools/make-icons.py uses the same proportions for dial.ico.
using System.Runtime.InteropServices;

namespace Dial;

static unsafe class TrayIcon
{
    [StructLayout(LayoutKind.Sequential)] struct GdiplusStartupInput { public uint Version; public nint Callback; public int SuppressBackgroundThread, SuppressExternalCodecs; }

    [DllImport("gdiplus.dll", ExactSpelling = true)] static extern int GdiplusStartup(nuint* token, GdiplusStartupInput* input, void* output);
    [DllImport("gdiplus.dll", ExactSpelling = true)] static extern int GdipCreateBitmapFromScan0(int w, int h, int stride, int format, byte* scan0, nint* bmp);
    [DllImport("gdiplus.dll", ExactSpelling = true)] static extern int GdipGetImageGraphicsContext(nint img, nint* g);
    [DllImport("gdiplus.dll", ExactSpelling = true)] static extern int GdipDeleteGraphics(nint g);
    [DllImport("gdiplus.dll", ExactSpelling = true)] static extern int GdipDisposeImage(nint img);
    [DllImport("gdiplus.dll", ExactSpelling = true)] static extern int GdipSetSmoothingMode(nint g, int mode);
    [DllImport("gdiplus.dll", ExactSpelling = true)] static extern int GdipCreatePen1(uint argb, float width, int unit, nint* pen);
    [DllImport("gdiplus.dll", ExactSpelling = true)] static extern int GdipDeletePen(nint pen);
    [DllImport("gdiplus.dll", ExactSpelling = true)] static extern int GdipSetPenStartCap(nint pen, int cap);
    [DllImport("gdiplus.dll", ExactSpelling = true)] static extern int GdipSetPenEndCap(nint pen, int cap);
    [DllImport("gdiplus.dll", ExactSpelling = true)] static extern int GdipDrawEllipse(nint g, nint pen, float x, float y, float w, float h);
    [DllImport("gdiplus.dll", ExactSpelling = true)] static extern int GdipDrawLine(nint g, nint pen, float x1, float y1, float x2, float y2);
    [DllImport("gdiplus.dll", ExactSpelling = true)] static extern int GdipCreateHICONFromBitmap(nint bmp, nint* hicon);
    [DllImport("gdiplus.dll", ExactSpelling = true)] static extern int GdipSaveImageToFile(nint img, char* file, Guid* encoder, void* parms);
    [DllImport("user32.dll", ExactSpelling = true)] static extern int DestroyIcon(nint icon);
    [DllImport("user32.dll", ExactSpelling = true)] static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("user32.dll", ExactSpelling = true)] static extern nint MonitorFromPoint(POINT p, uint flags);
    [DllImport("shcore.dll", ExactSpelling = true)] static extern int GetDpiForMonitor(nint mon, int type, uint* dx, uint* dy);
    [DllImport("advapi32.dll", ExactSpelling = true)] static extern int RegGetValueW(nint key, char* sub, char* value, uint flags, uint* type, void* data, uint* size);

    static bool ready;

    static void Ensure()
    {
        if (ready) return;
        nuint token; var inp = new GdiplusStartupInput { Version = 1 };
        ready = GdiplusStartup(&token, &inp, null) == 0;
    }

    /// <summary>True when the taskbar uses the light theme (glyph must be dark).</summary>
    public static bool TaskbarIsLight()
    {
        uint val = 0, size = 4;
        fixed (char* sub = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize")
        fixed (char* name = "SystemUsesLightTheme")
            if (RegGetValueW(unchecked((nint)(int)0x80000001) /* HKCU */, sub, name, 0x10 /* RRF_RT_REG_DWORD */, null, &val, &size) != 0) return false;
        return val != 0;
    }

    /// <summary>Small-icon size for the primary monitor (where the taskbar is), at its current DPI.</summary>
    public static int SmallIconSize()
    {
        uint dpi = 96;
        nint mon = MonitorFromPoint(default, 1 /* MONITOR_DEFAULTTOPRIMARY */);
        if (mon != 0) { uint dx, dy; if (GetDpiForMonitor(mon, 0, &dx, &dy) == 0 && dx != 0) dpi = dx; }
        int s = GetSystemMetricsForDpi(49 /* SM_CXSMICON */, dpi);
        return s >= 8 ? s : 16;
    }

    // size: (margin, ring stroke, tick width, tick top offset from glyph top, tick length), px
    static (float m, float ring, float tw, float top, float len) Geometry(int s)
    {
        switch (s)
        {
            case 16: return (1, 1.5f, 2, 2.0f, 4);
            case 20: return (1, 2, 2, 2.5f, 5);
            case 24: return (1, 2, 2, 2.5f, 6);
            case 32: return (2, 2.5f, 2.5f, 3.5f, 8);
        }
        float m = MathF.Round(s / 16f), d = s - 2 * m, r = d * 0.0875f;   // navbar proportions
        return (m, r, r, d * 0.125f, d * 0.275f);
    }

    /// <summary>Draws the glyph into a 32-bpp premultiplied GDI+ bitmap (caller disposes it), or 0 on failure.</summary>
    static nint Draw(int s, bool light)
    {
        Ensure();
        if (!ready) return 0;
        nint bmp = 0, g = 0, pen = 0, tick = 0;
        try
        {
            if (GdipCreateBitmapFromScan0(s, s, 0, 0xE200B /* PixelFormat32bppPARGB */, null, &bmp) != 0) return 0;
            if (GdipGetImageGraphicsContext(bmp, &g) != 0) { GdipDisposeImage(bmp); return 0; }
            GdipSetSmoothingMode(g, 4); // AntiAlias
            uint argb = light ? 0xFF1A1A1Au : 0xFFFFFFFFu;
            var (m, ring, tw, top, len) = Geometry(s);
            float d = s - 2 * m;
            if (GdipCreatePen1(argb, ring, 2 /* UnitPixel */, &pen) != 0) { GdipDisposeImage(bmp); return 0; }
            GdipDrawEllipse(g, pen, m + ring / 2, m + ring / 2, d - ring, d - ring);
            if (GdipCreatePen1(argb, tw, 2, &tick) == 0)
            {
                GdipSetPenStartCap(tick, 2); GdipSetPenEndCap(tick, 2); // round
                float x = s / 2f;
                GdipDrawLine(g, tick, x, m + top + tw / 2, x, m + top + len - tw / 2);
            }
            nint b = bmp; bmp = 0;
            return b;
        }
        finally
        {
            if (tick != 0) GdipDeletePen(tick);
            if (pen != 0) GdipDeletePen(pen);
            if (g != 0) GdipDeleteGraphics(g);
            if (bmp != 0) GdipDisposeImage(bmp);
        }
    }

    /// <summary>A new HICON for the current DPI and taskbar theme (caller DestroyIcons it), or 0 on failure.</summary>
    public static nint Create()
    {
        int s = SmallIconSize();
        nint bmp = Draw(s, TaskbarIsLight());
        if (bmp == 0) return 0;
        nint hicon = 0;
        if (GdipCreateHICONFromBitmap(bmp, &hicon) != 0) hicon = 0;
        GdipDisposeImage(bmp);
        return hicon;
    }

    public static void Destroy(nint hicon) { if (hicon != 0) DestroyIcon(hicon); }

    /// <summary>Debug CLI: writes tray-{size}-{light|dark}.png (theme = taskbar theme) for the preview sheet.</summary>
    public static int RenderPreview(string dir)
    {
        Directory.CreateDirectory(dir);
        var png = new Guid("557CF406-1A04-11D3-9A73-0000F81EF32E");
        foreach (int s in new[] { 16, 20, 24, 32, 48 })
            foreach (bool light in new[] { false, true })
            {
                nint bmp = Draw(s, light);
                if (bmp == 0) { Console.Error.WriteLine("draw failed"); return 1; }
                fixed (char* f = Path.Combine(dir, $"tray-{s}-{(light ? "light" : "dark")}.png"))
                    if (GdipSaveImageToFile(bmp, f, &png, null) != 0) { Console.Error.WriteLine("save failed"); return 1; }
                GdipDisposeImage(bmp);
            }
        return 0;
    }
}
