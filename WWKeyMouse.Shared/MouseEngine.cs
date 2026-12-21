namespace WWKeyMouse;

public enum MouseButton { Left, Right, Middle }

/// <summary>Đầu ra chuột - lõi cài bằng SendInput, test cài bằng bản ghi.</summary>
public interface IMouseOutput
{
    void Move(int dx, int dy);
    void Button(MouseButton button, bool down);
    void Wheel(int delta);
}

public enum EngineEvent { Enabled, Disabled, LayerMove, LayerClick }

/// <summary>
/// Biến phím thành chuột. Chạy TRONG callback hook bàn phím toàn cục nên mọi đường đi của
/// <see cref="OnKey"/> phải nhanh và không cấp phát: tra bảng theo VK, không string, không LINQ.
///
/// Hai quy tắc giữ cho app khác không bị "kẹt phím/kẹt chuột":
/// 1. Key up bị nuốt ĐÚNG KHI key down của nó bị nuốt - bất kể chế độ đổi giữa chừng.
/// 2. Nút chuột phản chiếu phím (down→down, up→up) và được thả hết mỗi khi engine ngừng hoạt động.
///    Click/giữ/double-click vì vậy giống hệt chuột thật: Windows tự nhận double-click theo thời gian.
/// </summary>
public sealed class MouseEngine
{
    private readonly struct Compiled(MouseAction action, int modifier, Layer layer)
    {
        public readonly MouseAction Action = action;
        public readonly int Modifier = modifier;
        public readonly Layer Layer = layer;
    }

    private readonly IMouseOutput _out;
    private KeymapConfig _cfg = Presets.Default();

    private Compiled[]?[] _byKey = new Compiled[]?[256];
    private bool[] _isModifier = new bool[256];
    private int _toggleVk;
    private bool _numLockMode;
    private const int VkNumLock = 0x90;

    private readonly bool[] _down = new bool[256];
    private readonly bool[] _swallowed = new bool[256];
    private readonly sbyte[] _owned = new sbyte[256];
    private readonly int[] _buttonOwner = new int[3];
    private readonly int[] _dirHeld = new int[4]; // trái, phải, lên, xuống

    private long _moveStartMs, _lastTickMs;
    private double _accX, _accY;

    public bool Enabled { get; private set; }
    /// <summary>Tạm dừng do app loại trừ / game / full-screen - phím đi thẳng vào app.</summary>
    public bool Paused { get; private set; }
    /// <summary>Cửa sổ cài đặt đang chờ gán phím.</summary>
    public bool Suspended { get; private set; }
    public Layer CurrentLayer { get; private set; } = Layer.Move;

    public event Action<EngineEvent>? StateChanged;

    public MouseEngine(IMouseOutput output, KeymapConfig? config = null)
    {
        _out = output;
        Array.Fill(_owned, (sbyte)-1);
        Configure(config ?? Presets.Default());
        Enabled = _cfg.StartEnabled || _cfg.ToggleMode == ToggleMode.AlwaysOn;
    }

    public KeymapConfig Config => _cfg;

    private bool Active => Enabled && !Paused && !Suspended;

    /// <summary>Có phím hướng đang giữ ⇒ lõi cần gọi <see cref="Tick"/> theo nhịp; không thì tắt timer.</summary>
    public bool NeedsTick => Active && (_dirHeld[0] | _dirHeld[1] | _dirHeld[2] | _dirHeld[3]) != 0;

    public void Configure(KeymapConfig config)
    {
        ReleaseAll();
        var byKey = new Compiled[]?[256];
        var isMod = new bool[256];
        foreach (var group in config.Bindings.GroupBy(b => VirtualKeys.Parse(b.Key)))
        {
            if (group.Key == 0) continue;
            byKey[group.Key] = group.Select(b =>
            {
                int mod = b.Modifier is null ? 0 : VirtualKeys.Parse(b.Modifier);
                if (mod != 0) isMod[mod] = true;
                return new Compiled(b.Action, mod, b.Layer);
            }).ToArray();
        }
        _byKey = byKey;
        _isModifier = isMod;
        _toggleVk = config.ToggleMode == ToggleMode.Toggle ? VirtualKeys.Parse(config.ToggleKey) : 0;
        _numLockMode = config.ToggleMode == ToggleMode.NumLock;
        _cfg = config;
        if (config.ToggleMode == ToggleMode.AlwaysOn) Enabled = true;
        CurrentLayer = Layer.Move;
    }

    /// <summary>Xử lý một phím (đã lọc phím do app khác bơm vào). Trả true = nuốt phím.</summary>
    public bool OnKey(int vk, bool down, long nowMs)
    {
        if (vk is <= 0 or > 255) return false;

        if (!down)
        {
            _down[vk] = false;
            ReleaseOwned(vk);
            if (!_swallowed[vk]) return false;
            _swallowed[vk] = false;
            return true;
        }

        if (_down[vk])
        {
            // Auto-repeat: không bắt đầu hành động mới; riêng cuộn thì cuộn tiếp khi giữ.
            if (_swallowed[vk] && Active && _owned[vk] is (sbyte)MouseAction.ScrollUp or (sbyte)MouseAction.ScrollDown)
                _out.Wheel(_owned[vk] == (sbyte)MouseAction.ScrollUp ? 120 : -120);
            return _swallowed[vk];
        }
        _down[vk] = true;

        // Chế độ NumLock: phím vẫn tới Windows (đèn và trạng thái NumLock đổi như thường), engine chỉ đi theo -
        // kể cả lúc tạm dừng, để không lệch với trạng thái thật.
        if (_numLockMode && vk == VkNumLock)
        {
            SetEnabled(!Enabled);
            return false;
        }

        if (Paused || Suspended) return false;

        if (vk == _toggleVk)
        {
            SetEnabled(!Enabled);
            return _swallowed[vk] = true;
        }

        if (!Enabled) return false;

        if (!TryResolve(vk, out var action))
        {
            // Phím bổ trợ của binding: nuốt luôn, không thì app thấy "Alt bấm một mình" và mở thanh menu.
            return _swallowed[vk] = _isModifier[vk];
        }

        _swallowed[vk] = true;
        Execute(vk, action, nowMs);
        return true;
    }

    /// <summary>
    /// Mã dùng để tra phím từ hook: phím số phụ lúc NumLock tắt thành NumPad0-9 (xem <see cref="VirtualKeys.FromHook"/>)
    /// nếu mã đó có gán; không thì giữ mã gốc - phần mềm bơm mũi tên thiếu cờ extended vẫn điều khiển được.
    /// </summary>
    public int KeyFor(int vk, bool extended)
    {
        int n = VirtualKeys.FromHook(vk, extended);
        return n != vk && _byKey[n] is not null ? n : vk;
    }

    /// <summary>Hướng của hành động di chuyển: bit 0 trái, 1 phải, 2 lên, 3 xuống. Không phải di chuyển ⇒ 0.</summary>
    private static int DirMask(MouseAction a) => a switch
    {
        MouseAction.MoveLeft => 1,
        MouseAction.MoveRight => 2,
        MouseAction.MoveUp => 4,
        MouseAction.MoveDown => 8,
        MouseAction.MoveUpLeft => 4 | 1,
        MouseAction.MoveUpRight => 4 | 2,
        MouseAction.MoveDownLeft => 8 | 1,
        MouseAction.MoveDownRight => 8 | 2,
        _ => 0,
    };

    private bool TryResolve(int vk, out MouseAction action)
    {
        action = default;
        var list = _byKey[vk];
        if (list is null) return false;

        // Đang giữ nút chuột ⇒ phím nào có gán di chuyển thì là di chuyển (kéo vùng chọn),
        // bỏ qua lớp/phím bổ trợ - kể cả mũi tên đang trùng với phím click khác.
        if ((_buttonOwner[0] | _buttonOwner[1] | _buttonOwner[2]) != 0)
            foreach (var b in list)
                if (DirMask(b.Action) != 0) { action = b.Action; return true; }

        foreach (var b in list)
            if (b.Modifier != 0 && _down[b.Modifier] && LayerOk(b.Layer)) { action = b.Action; return true; }
        foreach (var b in list)
            if (b.Modifier == 0 && LayerOk(b.Layer)) { action = b.Action; return true; }
        return false;
    }

    private bool LayerOk(Layer l) => l == Layer.Any || l == CurrentLayer;

    private void Execute(int vk, MouseAction action, long now)
    {
        int mask = DirMask(action);
        if (mask != 0)
        {
            if ((_dirHeld[0] | _dirHeld[1] | _dirHeld[2] | _dirHeld[3]) == 0)
            {
                _moveStartMs = _lastTickMs = now;
                _accX = _accY = 0;
            }
            for (int d = 0; d < 4; d++)
                if ((mask & 1 << d) != 0) _dirHeld[d]++;
            _owned[vk] = (sbyte)action;
            int step = _cfg.TapStepPx;
            _out.Move(((mask >> 1 & 1) - (mask & 1)) * step, ((mask >> 3 & 1) - (mask >> 2 & 1)) * step);
            return;
        }

        switch (action)
        {

            case MouseAction.LeftButton or MouseAction.RightButton or MouseAction.MiddleButton:
                int bi = action - MouseAction.LeftButton;
                if (_buttonOwner[bi] != 0) return; // nút đã được phím khác giữ
                _buttonOwner[bi] = vk;
                _owned[vk] = (sbyte)action;
                _out.Button((MouseButton)bi, true);
                break;

            case MouseAction.ScrollUp or MouseAction.ScrollDown:
                _owned[vk] = (sbyte)action;
                _out.Wheel(action == MouseAction.ScrollUp ? 120 : -120);
                break;

            case MouseAction.SwitchLayer:
                CurrentLayer = CurrentLayer == Layer.Move ? Layer.Click : Layer.Move;
                StateChanged?.Invoke(CurrentLayer == Layer.Move ? EngineEvent.LayerMove : EngineEvent.LayerClick);
                break;
        }
    }

    private void ReleaseOwned(int vk)
    {
        sbyte owned = _owned[vk];
        if (owned < 0) return;
        _owned[vk] = -1;
        var action = (MouseAction)owned;
        int mask = DirMask(action);
        if (mask != 0)
        {
            for (int d = 0; d < 4; d++)
                if ((mask & 1 << d) != 0 && _dirHeld[d] > 0) _dirHeld[d]--;
        }
        else if (action is >= MouseAction.LeftButton and <= MouseAction.MiddleButton)
        {
            int bi = action - MouseAction.LeftButton;
            if (_buttonOwner[bi] != vk) return;
            _buttonOwner[bi] = 0;
            _out.Button((MouseButton)bi, false);
        }
    }

    /// <summary>Gọi theo nhịp (~60Hz) khi <see cref="NeedsTick"/>. Bước tính theo thời gian thực để không giật khi timer trễ.</summary>
    public void Tick(long now)
    {
        if (!NeedsTick) return;
        long held = now - _moveStartMs;
        long dt = Math.Min(now - _lastTickMs, 100);
        _lastTickMs = now;

        long run = held - _cfg.HoldDelayMs;
        if (run <= 0) return;
        dt = Math.Min(dt, run);

        double ramp = _cfg.AccelMs <= 0 ? 1 : Math.Min(1.0, run / (double)_cfg.AccelMs);
        double dist = (_cfg.StartSpeed + (_cfg.MaxSpeed - _cfg.StartSpeed) * ramp) * dt / 1000.0;

        int dirX = (_dirHeld[1] > 0 ? 1 : 0) - (_dirHeld[0] > 0 ? 1 : 0);
        int dirY = (_dirHeld[3] > 0 ? 1 : 0) - (_dirHeld[2] > 0 ? 1 : 0);
        if (dirX != 0 && dirY != 0) dist *= 0.7071; // đi chéo không nhanh hơn đi thẳng

        _accX += dirX * dist;
        _accY += dirY * dist;
        int ix = (int)_accX, iy = (int)_accY;
        _accX -= ix;
        _accY -= iy;
        if (ix != 0 || iy != 0) _out.Move(ix, iy);
    }

    public void SetEnabled(bool enabled)
    {
        if (_cfg.ToggleMode == ToggleMode.AlwaysOn) enabled = true;
        if (Enabled == enabled) return;
        Enabled = enabled;
        if (!enabled) ReleaseAll();
        CurrentLayer = Layer.Move;
        StateChanged?.Invoke(enabled ? EngineEvent.Enabled : EngineEvent.Disabled);
    }

    public void SetPaused(bool paused)
    {
        if (Paused == paused) return;
        Paused = paused;
        if (paused) ReleaseAll();
    }

    public void SetSuspended(bool suspended)
    {
        if (Suspended == suspended) return;
        Suspended = suspended;
        if (suspended) ReleaseAll();
    }

    /// <summary>Thả mọi nút chuột đang giữ và dừng di chuyển. Phím đã nuốt vẫn được nuốt nốt key up.</summary>
    public void ReleaseAll()
    {
        for (int bi = 0; bi < 3; bi++)
        {
            if (_buttonOwner[bi] == 0) continue;
            _buttonOwner[bi] = 0;
            _out.Button((MouseButton)bi, false);
        }
        Array.Fill(_owned, (sbyte)-1);
        Array.Clear(_dirHeld);
    }

    /// <summary>
    /// Hook vừa được cài lại sau một quãng gỡ: key up trong quãng đó đã lọt mất, nên trạng thái "đang giữ"
    /// cũ là sai - quên hết để lần bấm tới không bị coi là auto-repeat.
    /// </summary>
    public void ResetKeyState()
    {
        ReleaseAll();
        Array.Clear(_down);
        Array.Clear(_swallowed);
    }
}
