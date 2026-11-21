// Tray icon, drawn at runtime with GDI+ (flat API) at the exact small-icon size of the taskbar's monitor: the badge of
// the favicon and dial.ico, a #1F1F1F disc with the white ring + tick glyph (the settings page's navbar logo), the
// same on both taskbar themes. On a dark taskbar a 1 px #3A3A3A rim keeps the disc edge visible (fainter at 16 px).
// The glyph table is pixel-tuned for the common sizes and matches tools/make-icons.py (dial.ico).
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
    [DllImport("gdiplus.dll", ExactSpelling = true)] static extern int GdipSetPixelOffsetMode(nint g, int mode);
    [DllImport("gdiplus.dll", ExactSpelling = true)] static extern int GdipCreateSolidFill(uint argb, nint* brush);
    [DllImport("gdiplus.dll", ExactSpelling = true)] static extern int GdipDeleteBrush(nint brush);
    [DllImport("gdiplus.dll", ExactSpelling = true)] static extern int GdipFillEllipse(nint g, nint brush, float x, float y, float w, float h);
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

    // size: (glyph outer diameter, ring stroke, tick width, tick top offset from the glyph top, tick length), px.
    // 16/20/24 = tools/make-icons.py TUNED (dial.ico; 16/20 use whole-pixel strokes so GDI+ keeps them crisp); 32 and others = favicon proportions (ring r 9.6 + 2.2 stroke
    // in a 32 box, tick 9.6..13.6 with round caps).
    static (float d, float ring, float tw, float top, float len) Geometry(int s)
    {
        switch (s)
        {
            case 16: return (12, 2, 2, 2, 4);
            case 20: return (14, 2, 2, 3, 4);
            case 24: return (16, 2, 2, 2.5f, 4.5f);
            case 32: return (21, 2, 2, 3, 6);
        }
        float k = s / 32f;
        return (21.4f * k, 2.2f * k, 2.2f * k, 3.2f * k, 6.2f * k);
    }

    /// <summary>Draws the badge into a 32-bpp premultiplied GDI+ bitmap (caller disposes it), or 0 on failure.
    /// lightTaskbar only decides the rim (dark taskbars get one).</summary>
    static nint Draw(int s, bool lightTaskbar)
    {
        Ensure();
        if (!ready) return 0;
        nint bmp = 0, g = 0, pen = 0, tick = 0, brush = 0;
        try
        {
            if (GdipCreateBitmapFromScan0(s, s, 0, 0xE200B /* PixelFormat32bppPARGB */, null, &bmp) != 0) return 0;
            if (GdipGetImageGraphicsContext(bmp, &g) != 0) { GdipDisposeImage(bmp); return 0; }
            GdipSetSmoothingMode(g, 4);     // AntiAlias
            GdipSetPixelOffsetMode(g, 4);   // Half: coordinates are pixel edges, like the supersampled dial.ico
            // disc (+ rim on a dark taskbar: rim colour full size, disc inset by 1 px)
            float inset = 0;
            if (!lightTaskbar)
            {
                uint rim = s >= 20 ? 0xFF3A3A3Au : 0xFF2E2E2Eu;
                if (GdipCreateSolidFill(rim, &brush) == 0) { GdipFillEllipse(g, brush, 0, 0, s, s); GdipDeleteBrush(brush); brush = 0; }
                inset = 1;
            }
            if (GdipCreateSolidFill(0xFF1F1F1Fu, &brush) != 0) { GdipDisposeImage(bmp); return 0; }
            GdipFillEllipse(g, brush, inset, inset, s - 2 * inset, s - 2 * inset);
            // glyph: white ring + tick, centred
            var (d, ring, tw, top, len) = Geometry(s);
            float c = s / 2f, x0 = c - d / 2;
            if (GdipCreatePen1(0xFFFFFFFFu, ring, 2 /* UnitPixel */, &pen) != 0) { GdipDisposeImage(bmp); return 0; }
            GdipDrawEllipse(g, pen, x0 + ring / 2, x0 + ring / 2, d - ring, d - ring);
            if (GdipCreatePen1(0xFFFFFFFFu, tw, 2, &tick) == 0)
            {
                GdipSetPenStartCap(tick, 2); GdipSetPenEndCap(tick, 2); // round
                GdipDrawLine(g, tick, c, x0 + top + tw / 2, c, x0 + top + len - tw / 2);
            }
            nint b = bmp; bmp = 0;
            return b;
        }
        finally
        {
            if (brush != 0) GdipDeleteBrush(brush);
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
