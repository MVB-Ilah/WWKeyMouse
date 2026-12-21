using Windows.Win32;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace WWKeyMouse;

/// <summary>
/// Bơm chuột bằng SendInput (struct INPUT do CsWin32 sinh - đúng 40 byte có union; khai tay thiếu
/// union là SendInput trả 0 và im lặng không làm gì).
/// <para>
/// Engine chỉ XẾP HÀNG thao tác; <see cref="Flush"/> mới gọi SendInput, và chỉ từ vòng thông điệp.
/// Lý do: trong lúc thread này chờ SendInput, Windows gọi hook bàn phím LL ngay trên thread này; nếu
/// hook lại gọi SendInput thì hai lời gọi chờ nhau mãi - lõi treo vĩnh viễn, giết cũng không chết hẳn.
/// </para>
/// </summary>
internal sealed unsafe class SendInputMouse(nuint tag = CoreMessages.InjectTagCore) : IMouseOutput
{
    private const int Capacity = 256;
    /// <summary>Chừa chỗ cho nút chuột: hàng đầy thì bỏ bước di/cuộn, không bao giờ bỏ nút nhả.</summary>
    private const int MoveCapacity = Capacity - 32;

    private enum Kind : byte { Move, Flags }
    private struct Op { public Kind Kind; public int A, B; }

    private readonly Op[] _ops = new Op[Capacity];
    private int _head, _count;
    private bool _flushing;

    /// <summary>
    /// Tương đối: gửi delta - cho game đọc Raw Input. Tuyệt đối: đặt toạ độ trên desktop ảo - không bị
    /// "Enhance pointer precision" làm méo bước.
    /// </summary>
    public bool Relative { get; set; }

    /// <summary>Tỷ lệ bước khi game đang khoá con trỏ để xoay camera (xem <see cref="CameraLocked"/>).</summary>
    public double CameraScale { get; set; } = 0.5;
    private double _camX, _camY;

    public bool Pending => _count > _head;

    public void Move(int dx, int dy)
    {
        // Gộp với bước di liền trước còn chưa gửi: toạ độ tuyệt đối tính lúc gửi nên không mất bước nào.
        if (_count > _head && _ops[_count - 1].Kind == Kind.Move)
        {
            _ops[_count - 1].A += dx;
            _ops[_count - 1].B += dy;
            return;
        }
        if (_count < MoveCapacity) _ops[_count++] = new Op { Kind = Kind.Move, A = dx, B = dy };
    }

    public void Button(MouseButton button, bool down) => Enqueue(button switch
    {
        MouseButton.Left => down ? MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTDOWN : MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTUP,
        MouseButton.Right => down ? MOUSE_EVENT_FLAGS.MOUSEEVENTF_RIGHTDOWN : MOUSE_EVENT_FLAGS.MOUSEEVENTF_RIGHTUP,
        _ => down ? MOUSE_EVENT_FLAGS.MOUSEEVENTF_MIDDLEDOWN : MOUSE_EVENT_FLAGS.MOUSEEVENTF_MIDDLEUP,
    }, 0, Capacity);

    public void Wheel(int delta) => Enqueue(MOUSE_EVENT_FLAGS.MOUSEEVENTF_WHEEL, delta, MoveCapacity);

    private void Enqueue(MOUSE_EVENT_FLAGS flags, int data, int limit)
    {
        if (_count < limit) _ops[_count++] = new Op { Kind = Kind.Flags, A = (int)flags, B = data };
    }

    /// <summary>
    /// Gửi hết hàng đợi. KHÔNG gọi từ hook bàn phím. Hook có thể chen vào giữa (trong SendInput) và xếp
    /// thêm thao tác - vòng lặp gửi luôn cả phần đó.
    /// </summary>
    public void Flush()
    {
        if (_flushing) return;
        _flushing = true;
        try
        {
            while (_head < _count)
            {
                var op = _ops[_head++];
                if (op.Kind == Kind.Move) SendMove(op.A, op.B);
                else Send((MOUSE_EVENT_FLAGS)op.A, 0, 0, op.B);
            }
        }
        finally
        {
            _head = _count = 0;
            _flushing = false;
        }
    }

    private void SendMove(int dx, int dy)
    {
        if (dx == 0 && dy == 0) return;
        if (CameraLocked())
        {
            // Con trỏ bị kẹp: bước tuyệt đối không đi đâu cả, camera chỉ đọc delta tương đối.
            _camX += dx * CameraScale;
            _camY += dy * CameraScale;
            int cx = (int)_camX, cy = (int)_camY;
            _camX -= cx;
            _camY -= cy;
            if (cx != 0 || cy != 0) Send(MOUSE_EVENT_FLAGS.MOUSEEVENTF_MOVE, cx, cy, 0);
            return;
        }
        if (Relative)
        {
            Send(MOUSE_EVENT_FLAGS.MOUSEEVENTF_MOVE, dx, dy, 0);
            return;
        }

        if (!PInvoke.GetCursorPos(out var p)) return;
        int vx = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_XVIRTUALSCREEN);
        int vy = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_YVIRTUALSCREEN);
        int vw = Math.Max(2, PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXVIRTUALSCREEN));
        int vh = Math.Max(2, PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CYVIRTUALSCREEN));

        int x = Math.Clamp(p.X + dx, vx, vx + vw - 1);
        int y = Math.Clamp(p.Y + dy, vy, vy + vh - 1);
        int nx = (int)(((long)(x - vx) * 65535 + (vw - 1) / 2) / (vw - 1));
        int ny = (int)(((long)(y - vy) * 65535 + (vh - 1) / 2) / (vh - 1));
        Send(MOUSE_EVENT_FLAGS.MOUSEEVENTF_MOVE | MOUSE_EVENT_FLAGS.MOUSEEVENTF_ABSOLUTE | MOUSE_EVENT_FLAGS.MOUSEEVENTF_VIRTUALDESK,
            nx, ny, 0);
    }

    /// <summary>
    /// Game đang dùng chuột để xoay camera: con trỏ bị ẩn VÀ bị kẹp vào vùng nhỏ hơn màn hình (Zenless Zone Zero kẹp
    /// vào đúng một điểm giữa màn hình). App thường ẩn con trỏ (video) thì không kẹp nên không lọt vào đây.
    /// </summary>
    private static bool CameraLocked()
    {
        var ci = new CURSORINFO { cbSize = (uint)sizeof(CURSORINFO) };
        if (!PInvoke.GetCursorInfo(ref ci) || (ci.flags & CURSORINFO_FLAGS.CURSOR_SHOWING) != 0) return false;
        if (!PInvoke.GetClipCursor(out var r)) return false;
        return r.right - r.left < PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXVIRTUALSCREEN)
            || r.bottom - r.top < PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CYVIRTUALSCREEN);
    }

    /// <summary>dwExtraInfo của mọi sự kiện gửi đi - tab Theo dõi nhờ nó nhận ra thao tác của chính WWKeyMouse.</summary>
    private void Send(MOUSE_EVENT_FLAGS flags, int dx, int dy, int data)
    {
        INPUT input = default;
        input.type = INPUT_TYPE.INPUT_MOUSE;
        input.Anonymous.mi.dx = dx;
        input.Anonymous.mi.dy = dy;
        input.Anonymous.mi.mouseData = unchecked((uint)data);
        input.Anonymous.mi.dwFlags = flags;
        input.Anonymous.mi.dwExtraInfo = tag;
        PInvoke.SendInput(1, &input, sizeof(INPUT));
    }
}
