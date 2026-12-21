using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.WindowsAndMessaging;

namespace WWKeyMouse;

/// <summary>
/// "Một con trỏ" khi điều khiển qua Parsec. Parsec không truyền con trỏ phần cứng vào video: máy khách vẽ HÌNH con trỏ
/// của máy chủ tại vị trí chuột của chính máy khách, nên con trỏ di bằng phím trên máy chủ là vô hình.
/// Trong lúc chế độ chuột bật: mọi con trỏ hệ thống thành trong suốt (Parsec vẽ hình trong suốt ⇒ con trỏ phía khách
/// biến mất) và một cửa sổ phủ (layered, xuyên chuột, không nhận tiêu điểm) vẽ ĐÚNG HÌNH con trỏ Windows đang dùng
/// (mũi tên, I-beam, bàn tay... theo bộ con trỏ và cỡ người dùng chọn) tại chỗ con trỏ thật - cửa sổ thì có trong video.
/// KHÔNG dùng "vệt con trỏ" (con trỏ phần mềm): Parsec coi như con trỏ ẩn, chuyển sang chuột tương đối ⇒ giật,
/// không bấm được nút nổi của Parsec.
/// </summary>
internal static unsafe class PointerOverlay
{
    public const nuint Timer = 4;
    /// <summary>Theo con trỏ khi nó bị dời/đổi hình bằng cách khác (chuột phía Parsec, app tự dời, rê qua liên kết).</summary>
    private const int PollMs = 16;
    private const int TopmostEvery = 30; // nhịp poll - đặt lại lên trên cùng (menu/thanh tác vụ có thể vừa đè lên)

    private sealed class Shape(uint[] px, int w, int h, int hotX, int hotY)
    {
        public readonly uint[] Px = px;
        public readonly int W = w, H = h, HotX = hotX, HotY = hotY;
    }

    /// <summary>Mọi hình con trỏ hệ thống (OCR_*): mũi tên, I-beam, chờ, chữ thập, đổi cỡ, cấm, bàn tay, trợ giúp...</summary>
    private static readonly uint[] SystemCursors = [32512, 32513, 32514, 32515, 32516, 32642, 32643, 32644, 32645, 32646, 32648, 32649, 32650, 32651];
    /// <summary>Handle của từng hình hệ thống (không đổi khi SetSystemCursor thay ruột) và ảnh GỐC chụp trước khi làm trong suốt.</summary>
    private static readonly HCURSOR[] Slots = new HCURSOR[SystemCursors.Length];
    private static readonly Shape?[] Originals = new Shape?[SystemCursors.Length];
    private static Shape _arrowArt = null!;

    private static HWND _wnd, _owner, _under;
    private static bool _on, _drawn, _native, _external;
    private static int _ticks;
    /// <summary>Tới mốc này, con trỏ đổi chỗ được coi là do chính lõi (SendInput xử lý trễ hơn lúc gọi Follow).</summary>
    private static long _selfMoveUntil;
    private const int SelfMoveGraceMs = 150;
    private static HCURSOR _shownCursor, _customCursor;
    private static Shape? _shape, _customShape;
    private static System.Drawing.Point _at, _lastPos;

    public static void Create(HWND owner, HINSTANCE hInst)
    {
        _owner = owner;
        RestoreSystemCursors(); // lần trước lõi bị giết giữa chừng thì con trỏ còn trong suốt
        for (int i = 0; i < SystemCursors.Length; i++)
        {
            Slots[i] = PInvoke.LoadCursor(HINSTANCE.Null, (PCWSTR)(char*)SystemCursors[i]);
            if (!Slots[i].IsNull) Originals[i] = Render(Slots[i]);
        }
        uint dpi = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 14393) ? PInvoke.GetDpiForSystem() : 96;
        int size = (int)Math.Round(32 * dpi / 96.0), tip = (int)Math.Round(size / 20.0);
        _arrowArt = new Shape(PointerArt.Render(size), size, size, tip, tip); // khi không đọc được ảnh con trỏ

        fixed (char* cls = "WWKeyMousePointer")
        {
            var wc = new WNDCLASSEXW { cbSize = (uint)sizeof(WNDCLASSEXW), lpfnWndProc = &WndProc, hInstance = hInst, lpszClassName = cls };
            if (PInvoke.RegisterClassEx(&wc) == 0) return;
            _wnd = PInvoke.CreateWindowEx(
                WINDOW_EX_STYLE.WS_EX_LAYERED | WINDOW_EX_STYLE.WS_EX_TRANSPARENT | WINDOW_EX_STYLE.WS_EX_TOPMOST
                | WINDOW_EX_STYLE.WS_EX_TOOLWINDOW | WINDOW_EX_STYLE.WS_EX_NOACTIVATE,
                cls, null, WINDOW_STYLE.WS_POPUP, 0, 0, 1, 1, HWND.Null, HMENU.Null, hInst, null);
        }
    }

    public static void Show()
    {
        if (_on || _wnd.IsNull) return;
        _on = true;
        _shownCursor = default;
        _native = false;
        _external = false;
        _under = default;
        _selfMoveUntil = Environment.TickCount64 + SelfMoveGraceMs; // _lastPos cũ - lần đọc đầu không tính là chuột thật
        BlankSystemCursors();
        Update();
        PInvoke.SetTimer(_owner, Timer, PollMs, null);
    }

    public static void Hide()
    {
        if (!_on) return;
        _on = false;
        PInvoke.KillTimer(_owner, Timer);
        HideWindow();
        if (!_native) RestoreSystemCursors();
    }

    /// <summary>Ngay sau khi lõi dời con trỏ - không chờ nhịp poll, để hình không trễ con trỏ thật.</summary>
    public static void Follow()
    {
        if (!_on) return;
        _selfMoveUntil = Environment.TickCount64 + SelfMoveGraceMs;
        if (_external) { _external = false; _under = default; } // lại di bằng phím ⇒ về con trỏ vẽ
        Update();
    }

    public static void OnTimer()
    {
        if (!_on) return;
        if (++_ticks % TopmostEvery == 0 && _drawn)
            PInvoke.SetWindowPos(_wnd, HWND.HWND_TOPMOST, 0, 0, 0, 0,
                SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
        Update();
    }

    private static void Update()
    {
        var ci = new CURSORINFO { cbSize = (uint)sizeof(CURSORINFO) };
        if (!PInvoke.GetCursorInfo(ref ci))
        {
            // Con trỏ nằm trên cửa sổ quyền cao hơn lõi (app admin, bàn phím ảo...): Windows không cho đọc vị trí/hình
            // ⇒ lớp phủ đứng im sai chỗ. Trả con trỏ thật tới khi đọc lại được.
            _under = default;
            SetNative(true);
            return;
        }
        // App chủ động ẩn con trỏ (game, video toàn màn hình) ⇒ ẩn theo.
        if ((ci.flags & CURSORINFO_FLAGS.CURSOR_SHOWING) == 0 || ci.hCursor.IsNull) { HideWindow(); return; }

        var p = ci.ptScreenPos;
        // Chuột thật vừa dời con trỏ (chuột máy khách Parsec, chuột cắm vào máy): con trỏ trong suốt làm Parsec coi
        // như con trỏ bị ẩn ⇒ giấu chuột phía khách, chuyển chuột tương đối, không dùng được. Trả con trỏ thật tới khi
        // lại di bằng phím (Follow).
        bool moved = p != _lastPos;
        _lastPos = p;
        if (moved && !_external && Environment.TickCount64 > _selfMoveUntil) _external = true;
        if (_external) { SetNative(true); return; }
        if (!TrackUnder(p)) return;
        if (ci.hCursor != _shownCursor || !_drawn)
        {
            _shownCursor = ci.hCursor;
            _shape = ShapeFor(ci.hCursor);
            Draw(_shape, p);
        }
        else if (p != _at)
        {
            _at = p;
            var dst = new System.Drawing.Point(p.X - _shape!.HotX, p.Y - _shape.HotY);
            PInvoke.UpdateLayeredWindow(_wnd, default(HDC), &dst, null, default(HDC), null, (COLORREF)0, null, 0); // chỉ dời, không vẽ lại
        }
    }

    /// <summary>
    /// Cửa sổ dưới con trỏ ở dải z (band) cao hơn mọi cửa sổ topmost thường - ô xem trước/tooltip thanh tác vụ, Start,
    /// Search, bàn phím ảo... - thì lớp phủ không bao giờ nổi lên trên được ⇒ trả con trỏ thật (luôn vẽ trên cùng)
    /// cho tới khi con trỏ rời đi. Cửa sổ thường mới hiện (tooltip, menu) thì đặt lại topmost ngay, không chờ nhịp.
    /// Trả về false khi đang dùng con trỏ thật.
    /// </summary>
    private static bool TrackUnder(System.Drawing.Point p)
    {
        // Lớp phủ trả HTTRANSPARENT (WndProc) nên WindowFromPoint từ chính thread này bỏ qua nó.
        // Không dùng ChildWindowFromPointEx(desktop): nó không thấy cửa sổ dải cao.
        var root = PInvoke.GetAncestor(PInvoke.WindowFromPoint(p), GET_ANCESTOR_FLAGS.GA_ROOT);
        if (root == _under) return !_native;
        _under = root;
        bool above = BandOf(root) > ZbidDesktop;
        if (above != _native) SetNative(above);
        else if (!above && _drawn)
            PInvoke.SetWindowPos(_wnd, HWND.HWND_TOPMOST, 0, 0, 0, 0,
                SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
        return !_native;
    }

    /// <summary>true = trả con trỏ thật, ẩn lớp phủ; false = con trỏ trong suốt + lớp phủ.</summary>
    private static void SetNative(bool native)
    {
        if (native == _native) return;
        _native = native;
        if (native) { HideWindow(); RestoreSystemCursors(); }
        else { BlankSystemCursors(); _shownCursor = default; }
    }

    /// <summary>ZBID_DESKTOP: dải của mọi cửa sổ app thường (kể cả topmost) - cũng là dải của lớp phủ.</summary>
    private const uint ZbidDesktop = 1;
    private static bool _noBandApi;

    /// <summary>GetWindowBand không có trong tài liệu (có từ Windows 8); thiếu thì coi như dải thường.</summary>
    private static uint BandOf(HWND h)
    {
        if (h.IsNull || _noBandApi) return ZbidDesktop;
        try { uint band; return GetWindowBand(h, &band) != 0 ? band : ZbidDesktop; }
        catch (EntryPointNotFoundException) { _noBandApi = true; return ZbidDesktop; }
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowBand(HWND hwnd, uint* band);

    private static Shape ShapeFor(HCURSOR h)
    {
        int i = Array.IndexOf(Slots, h);
        if (i >= 0) return Originals[i] ?? _arrowArt;
        // Con trỏ riêng của app (không phải hình hệ thống nên không bị làm trong suốt): vẽ chính nó.
        if (h != _customCursor) { _customCursor = h; _customShape = Render(h); }
        return _customShape ?? _arrowArt;
    }

    private static void Draw(Shape s, System.Drawing.Point p)
    {
        _at = p;
        var screen = PInvoke.GetDC(HWND.Null);
        var mem = PInvoke.CreateCompatibleDC(screen);
        var dib = CreateDib(mem, s.W, s.H, out uint* bits);
        if (!dib.IsNull)
        {
            s.Px.AsSpan().CopyTo(new Span<uint>(bits, s.W * s.H));
            var old = PInvoke.SelectObject(mem, dib);
            var sz = new SIZE(s.W, s.H);
            var src = new System.Drawing.Point(0, 0);
            var dst = new System.Drawing.Point(p.X - s.HotX, p.Y - s.HotY);
            var blend = new BLENDFUNCTION { BlendOp = 0 /* AC_SRC_OVER */, SourceConstantAlpha = 255, AlphaFormat = 1 /* AC_SRC_ALPHA */ };
            PInvoke.UpdateLayeredWindow(_wnd, screen, &dst, &sz, mem, &src, (COLORREF)0, &blend, UPDATE_LAYERED_WINDOW_FLAGS.ULW_ALPHA);
            PInvoke.SelectObject(mem, old);
            PInvoke.DeleteObject(dib);
        }
        PInvoke.DeleteDC(mem);
        PInvoke.ReleaseDC(HWND.Null, screen);
        if (!_drawn)
        {
            _drawn = true;
            PInvoke.SetWindowPos(_wnd, HWND.HWND_TOPMOST, 0, 0, 0, 0,
                SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW);
        }
    }

    private static void HideWindow()
    {
        if (!_drawn) return;
        _drawn = false;
        PInvoke.ShowWindow(_wnd, SHOW_WINDOW_CMD.SW_HIDE);
    }

    /// <summary>
    /// Ảnh BGRA nhân trước alpha của một con trỏ bất kỳ (màu có alpha, đơn sắc, cỡ người dùng chọn): vẽ lên nền đen và
    /// nền trắng; alpha = 255 − (trắng − đen), màu = bản trên nền đen. Điểm đảo màu (con trỏ đơn sắc) thành trắng đặc.
    /// </summary>
    private static Shape? Render(HCURSOR h)
    {
        ICONINFO ii;
        if (!PInvoke.GetIconInfo((HICON)h.Value, &ii)) return null;
        BITMAP bm;
        int ok = PInvoke.GetObject(ii.hbmMask, sizeof(BITMAP), &bm);
        int w = bm.bmWidth, hgt = ii.hbmColor.IsNull ? bm.bmHeight / 2 : bm.bmHeight;
        int hotX = (int)ii.xHotspot, hotY = (int)ii.yHotspot;
        PInvoke.DeleteObject(ii.hbmMask);
        if (!ii.hbmColor.IsNull) PInvoke.DeleteObject(ii.hbmColor);
        if (ok == 0 || w <= 0 || hgt <= 0 || w > 256 || hgt > 256) return null;

        var black = DrawOn(h, w, hgt, 0x000000);
        var white = DrawOn(h, w, hgt, 0xFFFFFF);
        if (black is null || white is null) return null;
        var px = new uint[w * hgt];
        for (int i = 0; i < px.Length; i++)
        {
            uint b = black[i], wt = white[i];
            int a = 255 - (int)((wt >> 8 & 0xFF) - (b >> 8 & 0xFF)); // kênh xanh lá đại diện
            if (a <= 0) continue;
            if (a > 255) { px[i] = 0xFFFFFFFF; continue; } // điểm đảo màu
            uint r = Math.Min(b >> 16 & 0xFF, (uint)a), g = Math.Min(b >> 8 & 0xFF, (uint)a), bl = Math.Min(b & 0xFF, (uint)a);
            px[i] = (uint)a << 24 | r << 16 | g << 8 | bl;
        }
        return new Shape(px, w, hgt, hotX, hotY);
    }

    private static uint[]? DrawOn(HCURSOR h, int w, int hgt, uint background)
    {
        var mem = PInvoke.CreateCompatibleDC(default(HDC));
        var dib = CreateDib(mem, w, hgt, out uint* bits);
        if (dib.IsNull) { PInvoke.DeleteDC(mem); return null; }
        new Span<uint>(bits, w * hgt).Fill(background);
        var old = PInvoke.SelectObject(mem, dib);
        PInvoke.DrawIconEx(mem, 0, 0, (HICON)h.Value, w, hgt, 0, HBRUSH.Null, DI_FLAGS.DI_NORMAL);
        PInvoke.GdiFlush();
        var result = new Span<uint>(bits, w * hgt).ToArray();
        PInvoke.SelectObject(mem, old);
        PInvoke.DeleteObject(dib);
        PInvoke.DeleteDC(mem);
        return result;
    }

    private static HBITMAP CreateDib(HDC dc, int w, int h, out uint* bits)
    {
        var bmi = new BITMAPINFO();
        bmi.bmiHeader.biSize = (uint)sizeof(BITMAPINFOHEADER);
        bmi.bmiHeader.biWidth = w;
        bmi.bmiHeader.biHeight = -h; // từ trên xuống
        bmi.bmiHeader.biPlanes = 1;
        bmi.bmiHeader.biBitCount = 32;
        void* b;
        var dib = PInvoke.CreateDIBSection(dc, &bmi, DIB_USAGE.DIB_RGB_COLORS, &b, HANDLE.Null, 0);
        bits = (uint*)b;
        return dib;
    }

    /// <summary>
    /// Con trỏ trong suốt (mặt nạ AND toàn 1, XOR toàn 0) cho từng hình hệ thống. Vẫn "đang hiện" theo Windows
    /// (CURSOR_SHOWING) nên Parsec giữ chế độ chuột tuyệt đối - khác hẳn ShowCursor(false) hay con trỏ phần mềm.
    /// </summary>
    private static void BlankSystemCursors()
    {
        const int w = 32, h = 32, bytes = w * h / 8;
        byte* and = stackalloc byte[bytes];
        byte* xor = stackalloc byte[bytes];
        new Span<byte>(and, bytes).Fill(0xFF);
        new Span<byte>(xor, bytes).Clear();
        foreach (uint id in SystemCursors)
        {
            var cur = PInvoke.CreateCursor(HINSTANCE.Null, 0, 0, w, h, and, xor);
            // SetSystemCursor nhận quyền sở hữu và tự huỷ con trỏ - chỉ huỷ khi thất bại.
            if (!cur.IsNull && !PInvoke.SetSystemCursor(cur, (SYSTEM_CURSOR_ID)id)) PInvoke.DestroyCursor(cur);
        }
    }

    /// <summary>Nạp lại bộ con trỏ người dùng đang chọn (từ registry).</summary>
    private static void RestoreSystemCursors() =>
        PInvoke.SystemParametersInfo(SYSTEM_PARAMETERS_INFO_ACTION.SPI_SETCURSORS, 0, null, 0);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static LRESULT WndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam) =>
        msg == 0x0084 /* WM_NCHITTEST */ ? (LRESULT)(-1) /* HTTRANSPARENT */ : PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
}
