// Osd: a small Windows 11-style flyout (text + optional progress bar) at the bottom centre of the cursor's monitor.
// All calls on the UI thread (the one running the message loop). Never takes focus, never blocks clicks.
using System.Runtime.InteropServices;

namespace Dial;

static unsafe class Osd
{
    const int HideMs = 1200;
    const nuint TimerId = 1;
    const string ClassName = "DialOsd";

    // ---- Win32 -------------------------------------------------------------------------------------------------

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int Cx, Cy; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public uint cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
    [StructLayout(LayoutKind.Sequential)] struct PAINTSTRUCT { public nint hdc; public int fErase; public RECT rcPaint; public int fRestore, fIncUpdate; public fixed byte rgbReserved[32]; }
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER
    {
        public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct WNDCLASSEXW
    {
        public uint cbSize, style;
        public delegate* unmanaged<nint, uint, nint, nint, nint> lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public nint hInstance, hIcon, hCursor, hbrBackground;
        public char* lpszMenuName, lpszClassName;
        public nint hIconSm;
    }
    [StructLayout(LayoutKind.Sequential)] struct GdiplusStartupInput { public uint Version; public nint Callback; public int SuppressBackgroundThread, SuppressExternalCodecs; }

    const uint WS_POPUP = 0x80000000;
    const uint WS_EX_TOPMOST = 0x8, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000;
    const uint WM_PAINT = 0xF, WM_ERASEBKGND = 0x14, WM_MOUSEACTIVATE = 0x21, WM_NCHITTEST = 0x84, WM_TIMER = 0x113;
    const int MA_NOACTIVATE = 3, HTTRANSPARENT = -1;
    const int SW_HIDE = 0, SW_SHOWNOACTIVATE = 4;
    const uint SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;
    static readonly nint HWND_TOPMOST = -1;
    const uint LWA_ALPHA = 2;
    const uint DT_LEFT = 0, DT_RIGHT = 2, DT_VCENTER = 4, DT_SINGLELINE = 0x20, DT_NOPREFIX = 0x800, DT_END_ELLIPSIS = 0x8000;
    const uint SRCCOPY = 0xCC0020;
    const int TRANSPARENT = 1;
    const uint MONITOR_DEFAULTTONEAREST = 2;
    static readonly nint DPI_PER_MONITOR_V2 = -4;

    [DllImport("user32.dll", ExactSpelling = true)] static extern ushort RegisterClassExW(WNDCLASSEXW* wc);
    [DllImport("user32.dll", ExactSpelling = true)] static extern nint CreateWindowExW(uint exStyle, char* cls, char* title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint inst, nint param);
    [DllImport("user32.dll", ExactSpelling = true)] static extern nint DefWindowProcW(nint hwnd, uint msg, nint wp, nint lp);
    [DllImport("user32.dll", ExactSpelling = true)] static extern int ShowWindow(nint hwnd, int cmd);
    [DllImport("user32.dll", ExactSpelling = true)] static extern int SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll", ExactSpelling = true)] static extern nuint SetTimer(nint hwnd, nuint id, uint ms, nint proc);
    [DllImport("user32.dll", ExactSpelling = true)] static extern int KillTimer(nint hwnd, nuint id);
    [DllImport("user32.dll", ExactSpelling = true)] static extern int GetCursorPos(POINT* p);
    [DllImport("user32.dll", ExactSpelling = true)] static extern nint MonitorFromPoint(POINT p, uint flags);
    [DllImport("user32.dll", ExactSpelling = true)] static extern int GetMonitorInfoW(nint mon, MONITORINFO* mi);
    [DllImport("user32.dll", ExactSpelling = true)] static extern nint BeginPaint(nint hwnd, PAINTSTRUCT* ps);
    [DllImport("user32.dll", ExactSpelling = true)] static extern int EndPaint(nint hwnd, PAINTSTRUCT* ps);
    [DllImport("user32.dll", ExactSpelling = true)] static extern int InvalidateRect(nint hwnd, RECT* r, int erase);
    [DllImport("user32.dll", ExactSpelling = true)] static extern int UpdateWindow(nint hwnd);
    [DllImport("user32.dll", ExactSpelling = true)] static extern int SetLayeredWindowAttributes(nint hwnd, uint key, byte alpha, uint flags);
    [DllImport("user32.dll", ExactSpelling = true)] static extern int GetClientRect(nint hwnd, RECT* r);
    [DllImport("user32.dll", ExactSpelling = true)] static extern int FillRect(nint dc, RECT* r, nint brush);
    [DllImport("user32.dll", ExactSpelling = true)] static extern int DrawTextW(nint dc, char* text, int len, RECT* r, uint fmt);
    [DllImport("user32.dll", ExactSpelling = true)] static extern nint SetThreadDpiAwarenessContext(nint ctx);
    [DllImport("kernel32.dll", ExactSpelling = true)] static extern nint GetModuleHandleW(char* name);
    [DllImport("gdi32.dll", ExactSpelling = true)] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll", ExactSpelling = true)] static extern nint CreateCompatibleBitmap(nint dc, int w, int h);
    [DllImport("gdi32.dll", ExactSpelling = true)] static extern nint CreateDIBSection(nint dc, BITMAPINFOHEADER* bi, uint usage, void** bits, nint section, uint offset);
    [DllImport("gdi32.dll", ExactSpelling = true)] static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll", ExactSpelling = true)] static extern int DeleteObject(nint obj);
    [DllImport("gdi32.dll", ExactSpelling = true)] static extern int DeleteDC(nint dc);
    [DllImport("gdi32.dll", ExactSpelling = true)] static extern nint CreateSolidBrush(uint color);
    [DllImport("gdi32.dll", ExactSpelling = true)] static extern nint CreateFontW(int h, int w, int esc, int orient, int weight, uint italic, uint underline, uint strike, uint charset, uint outPrec, uint clipPrec, uint quality, uint pitch, char* face);
    [DllImport("gdi32.dll", ExactSpelling = true)] static extern int GetTextFaceW(nint dc, int count, char* buf);
    [DllImport("gdi32.dll", ExactSpelling = true)] static extern int GetTextExtentPoint32W(nint dc, char* s, int len, SIZE* size);
    [DllImport("gdi32.dll", ExactSpelling = true)] static extern int SetBkMode(nint dc, int mode);
    [DllImport("gdi32.dll", ExactSpelling = true)] static extern uint SetTextColor(nint dc, uint color);
    [DllImport("gdi32.dll", ExactSpelling = true)] static extern int BitBlt(nint dst, int x, int y, int w, int h, nint src, int sx, int sy, uint rop);
    [DllImport("gdi32.dll", ExactSpelling = true)] static extern int GdiFlush();
    [DllImport("shcore.dll", ExactSpelling = true)] static extern int GetDpiForMonitor(nint mon, int type, uint* dx, uint* dy);
    [DllImport("dwmapi.dll", ExactSpelling = true)] static extern int DwmSetWindowAttribute(nint hwnd, uint attr, void* val, uint size);
    [DllImport("dwmapi.dll", ExactSpelling = true)] static extern int DwmGetColorizationColor(uint* color, int* opaque);
    [DllImport("advapi32.dll", ExactSpelling = true)] static extern int RegGetValueW(nint key, char* sub, char* value, uint flags, uint* type, void* data, uint* size);
    // GDI+ flat API: anti-aliased rounded shapes (GDI alone gives jagged 4 px bars).
    [DllImport("gdiplus.dll", ExactSpelling = true)] static extern int GdiplusStartup(nuint* token, GdiplusStartupInput* input, void* output);
    [DllImport("gdiplus.dll", ExactSpelling = true)] static extern int GdipCreateFromHDC(nint dc, nint* g);
    [DllImport("gdiplus.dll", ExactSpelling = true)] static extern int GdipDeleteGraphics(nint g);
    [DllImport("gdiplus.dll", ExactSpelling = true)] static extern int GdipSetSmoothingMode(nint g, int mode);
    [DllImport("gdiplus.dll", ExactSpelling = true)] static extern int GdipCreateSolidFill(uint argb, nint* brush);
    [DllImport("gdiplus.dll", ExactSpelling = true)] static extern int GdipDeleteBrush(nint brush);
    [DllImport("gdiplus.dll", ExactSpelling = true)] static extern int GdipCreatePath(int fillMode, nint* path);
    [DllImport("gdiplus.dll", ExactSpelling = true)] static extern int GdipDeletePath(nint path);
    [DllImport("gdiplus.dll", ExactSpelling = true)] static extern int GdipAddPathArc(nint path, float x, float y, float w, float h, float start, float sweep);
    [DllImport("gdiplus.dll", ExactSpelling = true)] static extern int GdipClosePathFigure(nint path);
    [DllImport("gdiplus.dll", ExactSpelling = true)] static extern int GdipFillPath(nint g, nint brush, nint path);

    // ---- State -------------------------------------------------------------------------------------------------

    struct Theme { public uint Bg, Fg, Track, Fill, Border; }
    struct Metrics { public int W, H, NumW; public uint Dpi; }

    static nint _hwnd, _hinst;
    static bool _classRegistered, _gdipReady, _wndFailed;
    static string _text = "";
    static int _pct = -1;
    static Metrics _m;
    static Theme _theme;
    static readonly Dictionary<uint, nint> Fonts = new();

    // ---- Public API --------------------------------------------------------------------------------------------

    public static void Show(string text, int? percent = null)
    {
        var prevCtx = SetThreadDpiAwarenessContext(DPI_PER_MONITOR_V2);
        try
        {
            if (_hwnd == 0 && !EnsureWindow()) return;

            _text = text ?? "";
            _pct = percent is int p ? Math.Clamp(p, 0, 100) : -1;
            _theme = ReadTheme(out _);

            POINT cur; GetCursorPos(&cur);
            var mon = MonitorFromPoint(cur, MONITOR_DEFAULTTONEAREST);
            MONITORINFO mi = default; mi.cbSize = (uint)sizeof(MONITORINFO);
            GetMonitorInfoW(mon, &mi);
            uint dpi = 96, dy;
            if (GetDpiForMonitor(mon, 0, &dpi, &dy) != 0 || dpi == 0) dpi = 96;

            var m = Measure(dpi, _text, _pct >= 0);
            int workW = mi.rcWork.Right - mi.rcWork.Left;
            if (m.W > workW) m.W = workW;
            _m = m;
            int x = mi.rcWork.Left + (workW - m.W) / 2;
            int y = mi.rcWork.Bottom - m.H - Px(48, dpi);

            SetWindowPos(_hwnd, HWND_TOPMOST, x, y, m.W, m.H, SWP_NOACTIVATE | SWP_SHOWWINDOW);
            ShowWindow(_hwnd, SW_SHOWNOACTIVATE);
            InvalidateRect(_hwnd, null, 0);
            UpdateWindow(_hwnd);
            SetTimer(_hwnd, TimerId, HideMs, 0); // same id: restarts the countdown
        }
        catch (Exception e) { Log.Write("Osd.Show: " + e.Message); }
        finally { if (prevCtx != 0) SetThreadDpiAwarenessContext(prevCtx); }
    }

    public static void Hide()
    {
        try
        {
            if (_hwnd == 0) return;
            KillTimer(_hwnd, TimerId);
            ShowWindow(_hwnd, SW_HIDE);
        }
        catch (Exception e) { Log.Write("Osd.Hide: " + e.Message); }
    }

    /// <summary>Paints the same layout into a DIB on a neutral backdrop and writes a .png (or .bmp). 0 = ok.</summary>
    public static int RenderToFile(string path, string text, int? percent, bool light, uint dpi)
    {
        nint dc = 0, bmp = 0, old = 0;
        try
        {
            if (dpi == 0) dpi = 96;
            int pct = percent is int p ? Math.Clamp(p, 0, 100) : -1;
            var theme = ThemeFor(light, DefaultAccent(), out _);
            var m = Measure(dpi, text ?? "", pct >= 0);
            int margin = Px(24, dpi), W = m.W + 2 * margin, H = m.H + 2 * margin;

            dc = CreateCompatibleDC(0);
            var bi = new BITMAPINFOHEADER { biSize = (uint)sizeof(BITMAPINFOHEADER), biWidth = W, biHeight = -H, biPlanes = 1, biBitCount = 32 };
            void* bits;
            bmp = CreateDIBSection(dc, &bi, 0, &bits, 0, 0);
            if (bmp == 0) return 2;
            old = SelectObject(dc, bmp);

            // Backdrop: a flat "wallpaper" so the rounded flyout and its border are visible.
            var back = CreateSolidBrush(light ? Rgb(0xB9, 0xCB, 0xDD) : Rgb(0x1A, 0x26, 0x33));
            RECT all = new() { Left = 0, Top = 0, Right = W, Bottom = H };
            FillRect(dc, &all, back); DeleteObject(back);

            int r = Px(8, dpi);
            GdipEnsure();
            FillRound(dc, margin, margin, m.W, m.H, r, theme.Border);
            FillRound(dc, margin + 1, margin + 1, m.W - 2, m.H - 2, r - 1, theme.Bg);
            Draw(dc, margin, margin, m, text ?? "", pct, theme);
            GdiFlush();

            // BGRA (alpha untouched by GDI) -> opaque RGB rows.
            var px = (byte*)bits;
            var rgb = new byte[W * H * 3];
            for (int i = 0, j = 0; i < W * H; i++, j += 3) { rgb[j] = px[i * 4 + 2]; rgb[j + 1] = px[i * 4 + 1]; rgb[j + 2] = px[i * 4]; }
            File.WriteAllBytes(path, path.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase) ? EncodeBmp(rgb, W, H) : EncodePng(rgb, W, H));
            return 0;
        }
        catch (Exception e) { Log.Write("Osd.RenderToFile: " + e.Message); return 1; }
        finally
        {
            if (old != 0) SelectObject(dc, old);
            if (bmp != 0) DeleteObject(bmp);
            if (dc != 0) DeleteDC(dc);
        }
    }

    // ---- Window ------------------------------------------------------------------------------------------------

    static bool EnsureWindow()
    {
        if (_wndFailed) return false;
        try
        {
            _hinst = GetModuleHandleW(null);
            fixed (char* cls = ClassName)
            {
                if (!_classRegistered)
                {
                    var wc = new WNDCLASSEXW
                    {
                        cbSize = (uint)sizeof(WNDCLASSEXW), lpfnWndProc = &WndProc, hInstance = _hinst, lpszClassName = cls,
                    };
                    if (RegisterClassExW(&wc) == 0) { Log.Write("Osd: RegisterClassEx failed"); _wndFailed = true; return false; }
                    _classRegistered = true;
                }
                _hwnd = CreateWindowExW(WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_LAYERED,
                    cls, null, WS_POPUP, 0, 0, 10, 10, 0, 0, _hinst, 0);
            }
            if (_hwnd == 0) { Log.Write("Osd: CreateWindowEx failed"); _wndFailed = true; return false; }
            SetLayeredWindowAttributes(_hwnd, 0, 245, LWA_ALPHA);
            uint pref = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(_hwnd, 33, &pref, 4);
            GdipEnsure();
            return true;
        }
        catch (Exception e) { Log.Write("Osd.EnsureWindow: " + e.Message); _wndFailed = true; return false; }
    }

    [UnmanagedCallersOnly]
    static nint WndProc(nint hwnd, uint msg, nint wp, nint lp)
    {
        try
        {
            switch (msg)
            {
                case WM_ERASEBKGND: return 1;
                case WM_MOUSEACTIVATE: return MA_NOACTIVATE;
                case WM_NCHITTEST: return HTTRANSPARENT;
                case WM_TIMER:
                    if ((nuint)wp == TimerId) Hide();
                    return 0;
                case WM_PAINT:
                    PaintWindow(hwnd);
                    return 0;
            }
        }
        catch (Exception e) { Log.Write("Osd.WndProc: " + e.Message); }
        return DefWindowProcW(hwnd, msg, wp, lp);
    }

    static void PaintWindow(nint hwnd)
    {
        PAINTSTRUCT ps;
        var hdc = BeginPaint(hwnd, &ps);
        nint mem = 0, bmp = 0, old = 0;
        try
        {
            RECT rc; GetClientRect(hwnd, &rc);
            int w = rc.Right, h = rc.Bottom;
            if (w <= 0 || h <= 0) return;
            mem = CreateCompatibleDC(hdc);
            bmp = CreateCompatibleBitmap(hdc, w, h);
            old = SelectObject(mem, bmp);
            var br = CreateSolidBrush(_theme.Bg);
            FillRect(mem, &rc, br); DeleteObject(br);
            Draw(mem, 0, 0, _m, _text, _pct, _theme);
            BitBlt(hdc, 0, 0, w, h, mem, 0, 0, SRCCOPY);
        }
        finally
        {
            if (old != 0) SelectObject(mem, old);
            if (bmp != 0) DeleteObject(bmp);
            if (mem != 0) DeleteDC(mem);
            EndPaint(hwnd, &ps);
        }
    }

    // ---- Layout and drawing ------------------------------------------------------------------------------------

    static int Px(int v96, uint dpi) => (int)Math.Round(v96 * dpi / 96.0);

    static nint FontFor(uint dpi)
    {
        if (Fonts.TryGetValue(dpi, out var f)) return f;
        int h = -(int)Math.Round(10.5 * dpi / 72.0);
        f = MakeFont(h, "Segoe UI Variable Text");
        if (!FaceIs(f, "Segoe UI Variable Text")) { DeleteObject(f); f = MakeFont(h, "Segoe UI"); }
        Fonts[dpi] = f;
        return f;
    }

    static nint MakeFont(int height, string face)
    {
        fixed (char* p = face) return CreateFontW(height, 0, 0, 0, 600 /*FW_SEMIBOLD*/, 0, 0, 0, 1, 0, 0, 5 /*CLEARTYPE_QUALITY*/, 0, p);
    }

    static bool FaceIs(nint font, string face)
    {
        var dc = CreateCompatibleDC(0);
        var old = SelectObject(dc, font);
        char* buf = stackalloc char[64];
        int n = GetTextFaceW(dc, 64, buf);
        SelectObject(dc, old); DeleteDC(dc);
        return n > 0 && new string(buf).Equals(face, StringComparison.OrdinalIgnoreCase);
    }

    static int TextWidth(nint dc, string s)
    {
        if (s.Length == 0) return 0;
        SIZE sz;
        fixed (char* p = s) GetTextExtentPoint32W(dc, p, s.Length, &sz);
        return sz.Cx;
    }

    static Metrics Measure(uint dpi, string text, bool hasPct)
    {
        var dc = CreateCompatibleDC(0);
        var old = SelectObject(dc, FontFor(dpi));
        int tw = TextWidth(dc, text), nw = hasPct ? TextWidth(dc, "100") : 0;
        SelectObject(dc, old); DeleteDC(dc);
        int pad = Px(16, dpi);
        int need = pad * 2 + tw + (hasPct ? nw + Px(16, dpi) : 0);
        return new Metrics { W = Math.Max(Px(260, dpi), need), H = Px(56, dpi), NumW = nw, Dpi = dpi };
    }

    /// <summary>Paints text (and bar) into dc with the flyout's top-left at (ox, oy). Background is already filled.</summary>
    static void Draw(nint dc, int ox, int oy, in Metrics m, string text, int pct, in Theme t)
    {
        uint dpi = m.Dpi;
        int pad = Px(16, dpi);
        bool bar = pct >= 0;
        int rowTop = bar ? Px(12, dpi) : 0, rowH = bar ? Px(20, dpi) : m.H;

        var old = SelectObject(dc, FontFor(dpi));
        SetBkMode(dc, TRANSPARENT);
        SetTextColor(dc, t.Fg);
        if (bar)
        {
            var num = pct.ToString();
            RECT nr = new() { Left = ox + m.W - pad - m.NumW, Top = oy + rowTop, Right = ox + m.W - pad, Bottom = oy + rowTop + rowH };
            fixed (char* p = num) DrawTextW(dc, p, num.Length, &nr, DT_RIGHT | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX);
        }
        RECT tr = new() { Left = ox + pad, Top = oy + rowTop, Right = ox + m.W - pad - (bar ? m.NumW + Px(16, dpi) : 0), Bottom = oy + rowTop + rowH };
        fixed (char* p = text) DrawTextW(dc, p, text.Length, &tr, DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX | DT_END_ELLIPSIS);
        SelectObject(dc, old);

        if (bar)
        {
            int bh = Math.Max(Px(4, dpi), 2), bx = ox + pad, bw = m.W - 2 * pad, by = oy + Px(40, dpi);
            FillRound(dc, bx, by, bw, bh, bh / 2f, t.Track);
            if (pct > 0)
            {
                int fw = Math.Max((int)Math.Round(bw * pct / 100.0), bh);
                FillRound(dc, bx, by, fw, bh, bh / 2f, t.Fill);
            }
        }
    }

    // ---- GDI+ helpers ------------------------------------------------------------------------------------------

    static void GdipEnsure()
    {
        if (_gdipReady) return;
        nuint token; var inp = new GdiplusStartupInput { Version = 1 };
        _gdipReady = GdiplusStartup(&token, &inp, null) == 0;
    }

    static void FillRound(nint dc, int x, int y, int w, int h, float r, uint colorRef)
    {
        if (!_gdipReady || w <= 0 || h <= 0) return;
        nint g = 0, brush = 0, path = 0;
        try
        {
            if (GdipCreateFromHDC(dc, &g) != 0) return;
            GdipSetSmoothingMode(g, 4); // AntiAlias
            uint argb = 0xFF000000 | ((colorRef & 0xFF) << 16) | (colorRef & 0xFF00) | ((colorRef >> 16) & 0xFF);
            GdipCreateSolidFill(argb, &brush);
            GdipCreatePath(0, &path);
            float d = Math.Min(r * 2, Math.Min(w, h));
            GdipAddPathArc(path, x, y, d, d, 180, 90);
            GdipAddPathArc(path, x + w - d, y, d, d, 270, 90);
            GdipAddPathArc(path, x + w - d, y + h - d, d, d, 0, 90);
            GdipAddPathArc(path, x, y + h - d, d, d, 90, 90);
            GdipClosePathFigure(path);
            GdipFillPath(g, brush, path);
        }
        finally
        {
            if (path != 0) GdipDeletePath(path);
            if (brush != 0) GdipDeleteBrush(brush);
            if (g != 0) GdipDeleteGraphics(g); // flushes into the DC
        }
    }

    // ---- Theme -------------------------------------------------------------------------------------------------

    static uint Rgb(int r, int g, int b) => (uint)(r | (g << 8) | (b << 16));

    static uint DefaultAccent() => Rgb(0x60, 0xCD, 0xFF);

    static bool AppsUseLightTheme()
    {
        try
        {
            uint val = 0, size = 4;
            fixed (char* sub = "Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize")
            fixed (char* name = "AppsUseLightTheme")
                if (RegGetValueW(unchecked((nint)(int)0x80000001), sub, name, 0x10 /*RRF_RT_REG_DWORD*/, null, &val, &size) == 0)
                    return val != 0;
        }
        catch { }
        return false;
    }

    static uint SystemAccent()
    {
        uint c; int opaque;
        if (DwmGetColorizationColor(&c, &opaque) != 0) return DefaultAccent();
        return Rgb((int)((c >> 16) & 0xFF), (int)((c >> 8) & 0xFF), (int)(c & 0xFF));
    }

    static Theme ReadTheme(out bool light)
    {
        light = AppsUseLightTheme();
        return ThemeFor(light, SystemAccent(), out _);
    }

    static Theme ThemeFor(bool light, uint accent, out bool l)
    {
        l = light;
        int r = (int)(accent & 0xFF), g = (int)((accent >> 8) & 0xFF), b = (int)((accent >> 16) & 0xFF);
        // On dark, a very dark accent vanishes against the track: lift it towards white.
        if (!light && (r * 299 + g * 587 + b * 114) / 1000 < 110) { r += (255 - r) * 4 / 10; g += (255 - g) * 4 / 10; b += (255 - b) * 4 / 10; }
        uint fill = Rgb(r, g, b);
        return light
            ? new Theme { Bg = Rgb(0xF3, 0xF3, 0xF3), Fg = Rgb(0x1A, 0x1A, 0x1A), Track = Rgb(0xD0, 0xD0, 0xD0), Fill = fill, Border = Rgb(0xD6, 0xD6, 0xD6) }
            : new Theme { Bg = Rgb(0x20, 0x20, 0x20), Fg = Rgb(0xFF, 0xFF, 0xFF), Track = Rgb(0x3A, 0x3A, 0x3A), Fill = fill, Border = Rgb(0x3C, 0x3C, 0x3C) };
    }

    // ---- Image encoders (BMP and a dependency-free PNG with stored deflate blocks) -----------------------------

    static byte[] EncodeBmp(byte[] rgb, int w, int h)
    {
        int stride = (w * 3 + 3) & ~3, size = 54 + stride * h;
        var o = new byte[size];
        o[0] = (byte)'B'; o[1] = (byte)'M';
        BitConverter.TryWriteBytes(o.AsSpan(2), size);
        BitConverter.TryWriteBytes(o.AsSpan(10), 54);
        BitConverter.TryWriteBytes(o.AsSpan(14), 40);
        BitConverter.TryWriteBytes(o.AsSpan(18), w);
        BitConverter.TryWriteBytes(o.AsSpan(22), -h); // top-down
        BitConverter.TryWriteBytes(o.AsSpan(26), (short)1);
        BitConverter.TryWriteBytes(o.AsSpan(28), (short)24);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int s = (y * w + x) * 3, d = 54 + y * stride + x * 3;
                o[d] = rgb[s + 2]; o[d + 1] = rgb[s + 1]; o[d + 2] = rgb[s];
            }
        return o;
    }

    static byte[] EncodePng(byte[] rgb, int w, int h)
    {
        var raw = new byte[(w * 3 + 1) * h];
        for (int y = 0; y < h; y++) Buffer.BlockCopy(rgb, y * w * 3, raw, y * (w * 3 + 1) + 1, w * 3);
        var z = new MemoryStream();
        z.WriteByte(0x78); z.WriteByte(0x01);
        for (int pos = 0; pos < raw.Length;)
        {
            int n = Math.Min(65535, raw.Length - pos);
            z.WriteByte((byte)(pos + n >= raw.Length ? 1 : 0));
            z.WriteByte((byte)n); z.WriteByte((byte)(n >> 8)); z.WriteByte((byte)~n); z.WriteByte((byte)(~n >> 8));
            z.Write(raw, pos, n); pos += n;
        }
        uint a = 1, b = 0;
        foreach (var by in raw) { a = (a + by) % 65521; b = (b + a) % 65521; }
        uint adler = (b << 16) | a;
        z.WriteByte((byte)(adler >> 24)); z.WriteByte((byte)(adler >> 16)); z.WriteByte((byte)(adler >> 8)); z.WriteByte((byte)adler);

        var o = new MemoryStream();
        o.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        WriteBE(ihdr, 0, (uint)w); WriteBE(ihdr, 4, (uint)h); ihdr[8] = 8; ihdr[9] = 2;
        Chunk(o, "IHDR", ihdr); Chunk(o, "IDAT", z.ToArray()); Chunk(o, "IEND", []);
        return o.ToArray();
    }

    static void WriteBE(byte[] b, int i, uint v) { b[i] = (byte)(v >> 24); b[i + 1] = (byte)(v >> 16); b[i + 2] = (byte)(v >> 8); b[i + 3] = (byte)v; }

    static uint[]? _crc;
    static void Chunk(Stream o, string type, byte[] data)
    {
        if (_crc is null)
        {
            _crc = new uint[256];
            for (uint n = 0; n < 256; n++) { uint c = n; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1; _crc[n] = c; }
        }
        var len = new byte[4]; WriteBE(len, 0, (uint)data.Length); o.Write(len);
        var tb = new byte[] { (byte)type[0], (byte)type[1], (byte)type[2], (byte)type[3] };
        o.Write(tb); o.Write(data);
        uint crc = 0xFFFFFFFF;
        foreach (var x in tb) crc = _crc[(crc ^ x) & 0xFF] ^ (crc >> 8);
        foreach (var x in data) crc = _crc[(crc ^ x) & 0xFF] ^ (crc >> 8);
        var cb = new byte[4]; WriteBE(cb, 0, crc ^ 0xFFFFFFFF); o.Write(cb);
    }
}
