// Osd: a small Windows 11-style flyout (glyph + text + optional progress bar) at the bottom centre of the cursor's
// monitor. Neutral monochrome (violet accent on the volume bar only), Fira Code text, follows the system app theme.
// Rendered into a premultiplied 32-bit DIB and shown with UpdateLayeredWindow (per-pixel alpha = anti-aliased rounded
// panel at ~88% opacity with opaque content, constant alpha = fade). No blur on purpose (no DWM backdrop). All calls on the UI thread.
// Never takes focus, never blocks clicks.
using System.Runtime.InteropServices;

namespace Dial;

static unsafe class Osd
{
    const int HideMs = 1400, FadeInMs = 120, FadeOutMs = 180, FadeTickMs = 15;
    // Panel: Win11 corner radius (px at 96 dpi) and background opacity (~88%; content stays opaque).
    const int Radius = 8, PanelAlpha = 224;
    const nuint HideTimerId = 1, FadeTimerId = 2;
    const string ClassName = "DialOsd";

    // ---- Win32 -------------------------------------------------------------------------------------------------

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int Cx, Cy; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public uint cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
    [StructLayout(LayoutKind.Sequential)] struct BLENDFUNCTION { public byte Op, Flags, Alpha, Format; }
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
    const uint WM_ERASEBKGND = 0x14, WM_MOUSEACTIVATE = 0x21, WM_NCHITTEST = 0x84, WM_TIMER = 0x113;
    const int MA_NOACTIVATE = 3, HTTRANSPARENT = -1;
    const int SW_HIDE = 0, SW_SHOWNOACTIVATE = 4;
    const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOACTIVATE = 0x10;
    static readonly nint HWND_TOPMOST = -1;
    const uint ULW_ALPHA = 2;
    const uint DT_LEFT = 0, DT_CENTER = 1, DT_RIGHT = 2, DT_VCENTER = 4, DT_SINGLELINE = 0x20, DT_NOPREFIX = 0x800, DT_END_ELLIPSIS = 0x8000;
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
    [DllImport("user32.dll", ExactSpelling = true)] static extern int UpdateLayeredWindow(nint hwnd, nint dst, POINT* ptDst, SIZE* size, nint src, POINT* ptSrc, uint key, BLENDFUNCTION* blend, uint flags);
    [DllImport("user32.dll", ExactSpelling = true)] static extern int FillRect(nint dc, RECT* r, nint brush);
    [DllImport("user32.dll", ExactSpelling = true)] static extern int DrawTextW(nint dc, char* text, int len, RECT* r, uint fmt);
    [DllImport("user32.dll", ExactSpelling = true)] static extern nint SetThreadDpiAwarenessContext(nint ctx);
    [DllImport("kernel32.dll", ExactSpelling = true)] static extern nint GetModuleHandleW(char* name);
    [DllImport("gdi32.dll", ExactSpelling = true)] static extern nint CreateCompatibleDC(nint dc);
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
    [DllImport("gdi32.dll", ExactSpelling = true)] static extern int GdiFlush();
    [DllImport("gdi32.dll", ExactSpelling = true)] static extern nint AddFontMemResourceEx(void* data, uint len, nint reserved, uint* count);
    [DllImport("gdi32.dll", ExactSpelling = true)] static extern int RemoveFontMemResourceEx(nint h);
    [DllImport("shcore.dll", ExactSpelling = true)] static extern int GetDpiForMonitor(nint mon, int type, uint* dx, uint* dy);
    [DllImport("advapi32.dll", ExactSpelling = true)] static extern int RegGetValueW(nint key, char* sub, char* value, uint flags, uint* type, void* data, uint* size);
    // GDI+ flat API: anti-aliased rounded shapes.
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

    struct Theme { public uint Bg, Border, Fg, Dim, Track, Fill; public int BorderAlpha; }
    struct Metrics { public int W, H, NumW, TextW, Pad, GlyphBox, Gap; public uint Dpi; }

    // Window state: 0 hidden, 1 shown/fading in, 2 fading out.
    static nint _hwnd, _hinst, _srcDc, _srcBmp, _srcOld;
    static bool _classRegistered, _gdipReady, _wndFailed;
    static int _state, _alpha, _fadeFrom, _fadeTo, _fadeMs, _w, _h;
    static long _fadeStart;
    static readonly Dictionary<uint, nint> Fonts = new(), GlyphFonts = new();

    // ---- Public API --------------------------------------------------------------------------------------------

    public static void Show(string text, int? percent = null)
    {
        var prevCtx = SetThreadDpiAwarenessContext(DPI_PER_MONITOR_V2);
        try
        {
            if (_hwnd == 0 && !EnsureWindow()) return;

            text ??= "";
            int pct = percent is int p ? Math.Clamp(p, 0, 100) : -1;
            var theme = ThemeFor(!AppsUseLightTheme());

            POINT cur; GetCursorPos(&cur);
            var mon = MonitorFromPoint(cur, MONITOR_DEFAULTTONEAREST);
            MONITORINFO mi = default; mi.cbSize = (uint)sizeof(MONITORINFO);
            GetMonitorInfoW(mon, &mi);
            uint dpi = 96, dy;
            if (GetDpiForMonitor(mon, 0, &dpi, &dy) != 0 || dpi == 0) dpi = 96;

            int workW = mi.rcWork.Right - mi.rcWork.Left;
            var m = Measure(dpi, text, pct >= 0, workW - Px(24, dpi));
            ReleaseSource();
            nint dc, bmp, old;
            if (!Render(m, text, pct, theme, &dc, &bmp, &old, out _)) return;
            _srcDc = dc; _srcBmp = bmp; _srcOld = old;
            _w = m.W; _h = m.H;
            int x = mi.rcWork.Left + (workW - m.W) / 2;
            int y = mi.rcWork.Bottom - m.H - Px(56, dpi);

            // A fresh show fades in; an update while visible keeps the current alpha (no re-fade).
            if (_state == 0) { _alpha = 0; _state = 1; StartFade(255, FadeInMs); }
            else if (_state == 2) { _state = 1; StartFade(255, FadeInMs); }

            Present(x, y, true);
            SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            ShowWindow(_hwnd, SW_SHOWNOACTIVATE);
            SetTimer(_hwnd, HideTimerId, HideMs, 0); // same id: restarts the countdown
        }
        catch (Exception e) { Log.Write("Osd.Show: " + e.Message); }
        finally { if (prevCtx != 0) SetThreadDpiAwarenessContext(prevCtx); }
    }

    public static void Hide()
    {
        try
        {
            if (_hwnd == 0) return;
            KillTimer(_hwnd, HideTimerId);
            KillTimer(_hwnd, FadeTimerId);
            _state = 0; _alpha = 0;
            ShowWindow(_hwnd, SW_HIDE);
        }
        catch (Exception e) { Log.Write("Osd.Hide: " + e.Message); }
    }

    /// <summary>Paints the same flyout over a flat backdrop and writes a .png (or .bmp). 0 = ok.</summary>
    public static int RenderToFile(string path, string text, int? percent, bool light, uint dpi)
    {
        nint dc = 0, bmp = 0, old = 0;
        try
        {
            if (dpi == 0) dpi = 96;
            int pct = percent is int p ? Math.Clamp(p, 0, 100) : -1;
            var theme = ThemeFor(!light);
            var m = Measure(dpi, text ?? "", pct >= 0, int.MaxValue / 2);
            if (!Render(m, text ?? "", pct, theme, &dc, &bmp, &old, out var bits)) return 2;

            int margin = Px(28, dpi), W = m.W + 2 * margin, H = m.H + 2 * margin;
            int br = light ? 0xCF : 0x16, bg = light ? 0xD3 : 0x1A, bb = light ? 0xDB : 0x22;
            var rgb = new byte[W * H * 3];
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    int o = (y * W + x) * 3, r = br, g = bg, b = bb;
                    int sx = x - margin, sy = y - margin;
                    if (sx >= 0 && sy >= 0 && sx < m.W && sy < m.H)
                    {
                        byte* s = bits + (sy * m.W + sx) * 4;
                        int ia = 255 - s[3];
                        b = s[0] + (b * ia + 127) / 255; g = s[1] + (g * ia + 127) / 255; r = s[2] + (r * ia + 127) / 255;
                    }
                    rgb[o] = (byte)r; rgb[o + 1] = (byte)g; rgb[o + 2] = (byte)b;
                }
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
                    if ((nuint)wp == HideTimerId)
                    {
                        KillTimer(hwnd, HideTimerId);
                        if (_state == 1) { _state = 2; StartFade(0, FadeOutMs); }
                    }
                    else if ((nuint)wp == FadeTimerId) FadeTick();
                    return 0;
            }
        }
        catch (Exception e) { Log.Write("Osd.WndProc: " + e.Message); }
        return DefWindowProcW(hwnd, msg, wp, lp);
    }

    static void StartFade(int to, int fullMs)
    {
        _fadeFrom = _alpha; _fadeTo = to;
        _fadeMs = Math.Max(1, fullMs * Math.Abs(to - _alpha) / 255);
        _fadeStart = Environment.TickCount64;
        SetTimer(_hwnd, FadeTimerId, FadeTickMs, 0);
    }

    static void FadeTick()
    {
        long el = Environment.TickCount64 - _fadeStart;
        bool done = el >= _fadeMs;
        _alpha = done ? _fadeTo : _fadeFrom + (int)((_fadeTo - _fadeFrom) * el / _fadeMs);
        if (done) KillTimer(_hwnd, FadeTimerId);
        if (done && _state == 2) { _state = 0; _alpha = 0; ShowWindow(_hwnd, SW_HIDE); return; }
        Present(0, 0, false);
    }

    /// <summary>Pushes the current bitmap with the current alpha to the window (and moves it when move is true).</summary>
    static void Present(int x, int y, bool move)
    {
        if (_srcDc == 0) return;
        POINT dst = new() { X = x, Y = y }, srcPt = default;
        SIZE sz = new() { Cx = _w, Cy = _h };
        BLENDFUNCTION bf = new() { Op = 0, Flags = 0, Alpha = (byte)Math.Clamp(_alpha, 0, 255), Format = 1 /*AC_SRC_ALPHA*/ };
        UpdateLayeredWindow(_hwnd, 0, move ? &dst : null, &sz, _srcDc, &srcPt, 0, &bf, ULW_ALPHA);
    }

    static void ReleaseSource()
    {
        if (_srcDc == 0) return;
        if (_srcOld != 0) SelectObject(_srcDc, _srcOld);
        if (_srcBmp != 0) DeleteObject(_srcBmp);
        DeleteDC(_srcDc);
        _srcDc = _srcBmp = _srcOld = 0;
    }

    // ---- Layout and drawing ------------------------------------------------------------------------------------

    static int Px(int v96, uint dpi) => (int)Math.Round(v96 * dpi / 96.0);

    // Text font: Fira Code (the settings page font), embedded and loaded privately; an installed Fira Code also
    // matches; else Segoe UI Variable as before. GDI groups families by the legacy name, so the face is "Fira Code
    // Medium" (asking "Fira Code" at weight 500 snaps to Regular/Bold). DrawText applies no ligatures.
    const string FiraRes = "FiraCode-500.ttf", FiraFace = "Fira Code Medium";
    const int FiraWeight = 500;
    static nint _fontMem;
    static bool _fontTried;

    static nint FontFor(uint dpi)
    {
        if (Fonts.TryGetValue(dpi, out var f)) return f;
        LoadFont();
        // grayscale anti-aliasing (not ClearType): the text is drawn over a translucent panel with its own alpha
        f = MakeFont(-(int)Math.Round(FiraPt * dpi / 72.0), FiraFace, FiraWeight, 4);
        if (!FaceIs(f, FiraFace))
        {
            DeleteObject(f);
            int h = -(int)Math.Round(10.5 * dpi / 72.0);
            f = MakeFont(h, "Segoe UI Variable Text", 600, 4);
            if (!FaceIs(f, "Segoe UI Variable Text")) { DeleteObject(f); f = MakeFont(h, "Segoe UI", 600, 4); }
        }
        Fonts[dpi] = f;
        return f;
    }

    const double FiraPt = 10;

    /// <summary>Registers the embedded Fira Code for this process only (no install). Failure = fallback fonts.</summary>
    static void LoadFont()
    {
        if (_fontTried) return;
        _fontTried = true;
        try
        {
            using var s = typeof(Osd).Assembly.GetManifestResourceStream(FiraRes);
            if (s is null) { Log.Write("Osd: font resource missing"); return; }
            var data = new byte[s.Length];
            s.ReadExactly(data);
            uint n;
            fixed (byte* p = data) _fontMem = AddFontMemResourceEx(p, (uint)data.Length, 0, &n);
            if (_fontMem == 0) Log.Write("Osd: AddFontMemResourceEx failed");
        }
        catch (Exception e) { Log.Write("Osd.LoadFont: " + e.Message); }
    }

    /// <summary>On exit: drops the cached fonts and the private Fira Code registration.</summary>
    public static void Shutdown()
    {
        try
        {
            foreach (var f in Fonts.Values) DeleteObject(f);
            Fonts.Clear();
            if (_fontMem != 0) { RemoveFontMemResourceEx(_fontMem); _fontMem = 0; }
        }
        catch { }
    }

    /// <summary>Icon font at 16 px (scaled), or 0 when neither Segoe Fluent Icons nor Segoe MDL2 Assets is installed.</summary>
    static nint GlyphFontFor(uint dpi)
    {
        if (GlyphFonts.TryGetValue(dpi, out var f)) return f;
        int h = -Px(16, dpi);
        f = MakeFont(h, "Segoe Fluent Icons", 400, 4);
        if (!FaceIs(f, "Segoe Fluent Icons"))
        {
            DeleteObject(f);
            f = MakeFont(h, "Segoe MDL2 Assets", 400, 4);
            if (!FaceIs(f, "Segoe MDL2 Assets")) { DeleteObject(f); f = 0; }
        }
        GlyphFonts[dpi] = f;
        return f;
    }

    static nint MakeFont(int height, string face, int weight, uint quality = 5)
    {
        fixed (char* p = face) return CreateFontW(height, 0, 0, 0, weight, 0, 0, 0, 1, 0, 0, quality /*5 = CLEARTYPE, 4 = ANTIALIASED*/, 0, p);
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

    static bool Has(string t, string prefix) => t.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    static bool Has2(string t, string part) => t.Contains(part, StringComparison.OrdinalIgnoreCase);

    /// <summary>Segoe icon code point for the text (generic glyph when nothing matches).</summary>
    static char GlyphFor(string t)
    {
        if (Has(t, "Keys locked")) return '';   // Lock
        if (Has(t, "Keys unlocked")) return ''; // Unlock
        if (Has(t, "Mic")) return Has2(t, "mute") || Has2(t, "off") ? '' : '';
        if (Has(t, "Muted")) return '';
        if (Has(t, "Volume") || Has(t, "Output")) return '';
        if (Has2(t, "portrait") || Has2(t, "landscape") || Has2(t, "rotat")) return '';
        if (Has(t, "Screen") || Has(t, "Extend") || Has(t, "Duplicate")) return '';
        if (Has(t, "Next")) return '';
        if (Has(t, "Prev")) return '';
        if (Has(t, "Pause")) return '';
        if (Has(t, "Play")) return '';
        return '';
    }

    static Metrics Measure(uint dpi, string text, bool hasPct, int maxW)
    {
        var dc = CreateCompatibleDC(0);
        var old = SelectObject(dc, FontFor(dpi));
        int tw = TextWidth(dc, text), nw = hasPct ? TextWidth(dc, "100") : 0;
        SelectObject(dc, old); DeleteDC(dc);
        int pad = Px(22, dpi), gap = Px(16, dpi);
        int gb = GlyphFontFor(dpi) != 0 ? Px(20, dpi) + Px(10, dpi) : 0;
        int need = pad * 2 + gb + tw + (hasPct ? nw + gap : 0);
        // grows with the text up to 480 px (monospace is wide), then the text ellipsizes (DT_END_ELLIPSIS)
        int w = Math.Min(Math.Max(Px(236, dpi), need), Math.Min(maxW, Px(480, dpi)));
        return new Metrics { W = w, H = Px(52, dpi), NumW = nw, TextW = tw, Pad = pad, GlyphBox = gb, Gap = gap, Dpi = dpi };
    }

    /// <summary>
    /// Renders the flyout into a new top-down 32-bit DIB (premultiplied alpha: translucent rounded panel, opaque content).
    /// The caller owns dc/bmp/old and releases them.
    /// </summary>
    static bool Render(in Metrics m, string text, int pct, in Theme t, nint* pdc, nint* pbmp, nint* pold, out byte* bits)
    {
        bits = null;
        GdipEnsure();
        uint dpi = m.Dpi;
        int W = m.W, H = m.H;
        var dc = CreateCompatibleDC(0);
        var bi = new BITMAPINFOHEADER { biSize = (uint)sizeof(BITMAPINFOHEADER), biWidth = W, biHeight = -H, biPlanes = 1, biBitCount = 32 };
        void* pv;
        var bmp = CreateDIBSection(dc, &bi, 0, &pv, 0, 0);
        if (bmp == 0) { DeleteDC(dc); return false; }
        var old = SelectObject(dc, bmp);
        *pdc = dc; *pbmp = bmp; *pold = old;
        bits = (byte*)pv;
        var px = bits;
        int n = W * H, bw = Math.Max(1, Px(1, dpi));
        float r = Px(Radius, dpi);

        // Pass 1: outer and inner (1 px inset) rounded-rect coverage; the ring between them carries the border.
        Fill(dc, 0, 0, W, H, 0); FillRound(dc, 0, 0, W, H, r, 0xFFFFFF);
        var outer = Coverage(px, n);
        Fill(dc, 0, 0, W, H, 0); FillRound(dc, bw, bw, W - 2 * bw, H - 2 * bw, r - bw, 0xFFFFFF);
        var inner = Coverage(px, n);
        // Pass 2: content coverage (all elements white). Pass 3 (left in the DIB): content in its colours on black,
        // which is already premultiplied by that same coverage (grayscale anti-aliasing in both passes).
        var white = new Theme { Fg = 0xFFFFFF, Dim = 0xFFFFFF, Track = 0xFFFFFF, Fill = 0xFFFFFF };
        Fill(dc, 0, 0, W, H, 0); Draw(dc, m, text, pct, white);
        var content = Coverage(px, n);
        Fill(dc, 0, 0, W, H, 0);
        Draw(dc, m, text, pct, t);
        GdiFlush();

        // Composite (premultiplied, 0..255 fixed point): translucent panel, border over it, opaque content on top.
        int pa = Opacity(), ba = t.BorderAlpha;
        int bgR = (int)(t.Bg & 0xFF), bgG = (int)((t.Bg >> 8) & 0xFF), bgB = (int)((t.Bg >> 16) & 0xFF);
        int brR = (int)(t.Border & 0xFF), brG = (int)((t.Border >> 8) & 0xFF), brB = (int)((t.Border >> 16) & 0xFF);
        for (int i = 0; i < n; i++)
        {
            int o = i * 4;
            int a = Mul(pa, outer[i]);                                  // panel alpha
            int cb = Math.Max(0, Mul(pa, outer[i] - inner[i]));          // ring, scaled like the panel
            int rb = Mul(bgB, a), rg = Mul(bgG, a), rr = Mul(bgR, a);
            int k = Mul(ba, cb);                                         // border over panel
            rb = Mul(brB, k) + Mul(rb, 255 - k); rg = Mul(brG, k) + Mul(rg, 255 - k); rr = Mul(brR, k) + Mul(rr, 255 - k);
            a = k + Mul(a, 255 - k);
            int c = content[i];                                          // opaque content over everything
            rb = px[o] + Mul(rb, 255 - c); rg = px[o + 1] + Mul(rg, 255 - c); rr = px[o + 2] + Mul(rr, 255 - c);
            a = c + Mul(a, 255 - c);
            px[o] = (byte)Math.Min(rb, a); px[o + 1] = (byte)Math.Min(rg, a); px[o + 2] = (byte)Math.Min(rr, a); px[o + 3] = (byte)a;
        }
        return true;
    }

    static int Mul(int a, int b) => (a * b + 127) / 255;

    /// <summary>Coverage (max channel) per pixel of white shapes drawn on black into the DIB.</summary>
    static byte[] Coverage(byte* px, int n)
    {
        GdiFlush();
        var cov = new byte[n];
        for (int i = 0; i < n; i++) { byte* p = px + i * 4; cov[i] = Math.Max(p[0], Math.Max(p[1], p[2])); }
        return cov;
    }

    /// <summary>Panel opacity: translucent unless Windows transparency effects are off (then opaque).</summary>
    static int Opacity() => TransparencyEnabled() ? PanelAlpha : 255;

    static bool TransparencyEnabled()
    {
        try
        {
            uint val = 1, size = 4;
            fixed (char* sub = "Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize")
            fixed (char* name = "EnableTransparency")
                if (RegGetValueW(unchecked((nint)(int)0x80000001), sub, name, 0x10 /*RRF_RT_REG_DWORD*/, null, &val, &size) == 0)
                    return val != 0;
        }
        catch { }
        return true;
    }

    static void Fill(nint dc, int x, int y, int w, int h, uint color)
    {
        var br = CreateSolidBrush(color);
        RECT rc = new() { Left = x, Top = y, Right = x + w, Bottom = y + h };
        FillRect(dc, &rc, br); DeleteObject(br);
    }

    static void DrawStr(nint dc, string s, RECT rc, uint fmt)
    {
        if (s.Length == 0) return;
        fixed (char* p = s) DrawTextW(dc, p, s.Length, &rc, fmt | DT_SINGLELINE | DT_NOPREFIX);
    }

    /// <summary>Paints glyph, text, number and bar into dc (background already filled).</summary>
    static void Draw(nint dc, in Metrics m, string text, int pct, in Theme t)
    {
        uint dpi = m.Dpi;
        bool bar = pct >= 0;
        int pad = m.Pad;
        // Row holding glyph + text + number. With a bar the row sits above it; without, it is centred in the panel.
        int rowTop = bar ? Px(9, dpi) : 0, rowH = bar ? Px(21, dpi) : m.H;
        int nudge = Px(0, dpi); // optical vertical correction for Segoe text

        SetBkMode(dc, TRANSPARENT);
        int left = pad;
        var gf = m.GlyphBox != 0 ? GlyphFontFor(dpi) : 0;
        if (gf != 0)
        {
            var old = SelectObject(dc, gf);
            SetTextColor(dc, t.Fg);
            char g = GlyphFor(text);
            DrawStr(dc, g.ToString(), new RECT { Left = left, Top = rowTop + Px(1, dpi), Right = left + Px(20, dpi), Bottom = rowTop + rowH + Px(1, dpi) }, DT_CENTER | DT_VCENTER);
            SelectObject(dc, old);
            left += m.GlyphBox;
        }

        var fo = SelectObject(dc, FontFor(dpi));
        int right = m.W - pad;
        if (bar)
        {
            SetTextColor(dc, t.Dim);
            DrawStr(dc, pct.ToString(), new RECT { Left = right - m.NumW, Top = rowTop + nudge, Right = right, Bottom = rowTop + rowH + nudge }, DT_RIGHT | DT_VCENTER);
        }
        SetTextColor(dc, t.Fg);
        DrawStr(dc, text, new RECT { Left = left, Top = rowTop + nudge, Right = right - (bar ? m.NumW + m.Gap : 0), Bottom = rowTop + rowH + nudge }, DT_LEFT | DT_VCENTER | DT_END_ELLIPSIS);
        SelectObject(dc, fo);

        if (bar)
        {
            int bh = Math.Max(Px(4, dpi), 2), bx = pad, bwid = m.W - 2 * pad, by = Px(35, dpi);
            FillRound(dc, bx, by, bwid, bh, bh / 2f, t.Track);
            if (pct > 0)
            {
                int fw = Math.Max((int)Math.Round(bwid * pct / 100.0), bh);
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

    // ---- Theme (neutral monochrome, no accent) -----------------------------------------------------------------

    static uint Rgb(int r, int g, int b) => (uint)(r | (g << 8) | (b << 16));

    internal static bool AppsUseLightTheme()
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

    // Border = colour + alpha drawn over the panel (dark: white 10%, light: black 8%). Track is pre-blended over Bg
    // and drawn opaque, like the rest of the content. Fill (volume bar progress) = Dial's violet accent, the only colour.
    static Theme ThemeFor(bool dark) => dark
        ? new Theme { Bg = Rgb(0x1F, 0x1F, 0x1F), Border = Rgb(0xFF, 0xFF, 0xFF), BorderAlpha = 26, Fg = Rgb(0xF5, 0xF5, 0xF5), Dim = Rgb(0xA3, 0xA3, 0xA3), Track = Rgb(0x3A, 0x3A, 0x3A), Fill = Rgb(0xA6, 0x8B, 0xFF) }
        : new Theme { Bg = Rgb(0xFA, 0xFA, 0xFA), Border = Rgb(0x00, 0x00, 0x00), BorderAlpha = 20, Fg = Rgb(0x17, 0x17, 0x17), Dim = Rgb(0x73, 0x73, 0x73), Track = Rgb(0xE1, 0xE1, 0xE1), Fill = Rgb(0x6D, 0x4F, 0xE0) };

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
