using System.Text.Json.Serialization;

namespace WWKeyMouse;

public enum MouseAction
{
    MoveUp, MoveDown, MoveLeft, MoveRight,
    LeftButton, RightButton, MiddleButton,
    ScrollUp, ScrollDown,
    /// <summary>Đổi lớp Di chuyển ⇄ Click (kiểu "Hai chế độ luân phiên").</summary>
    SwitchLayer,
    /// <summary>Đi chéo (phím số phụ 7/9/1/3) - thêm cuối để file cấu hình cũ giữ nguyên nghĩa.</summary>
    MoveUpLeft, MoveUpRight, MoveDownLeft, MoveDownRight,
}

/// <summary>Lớp mà một binding có hiệu lực. <see cref="Any"/> = mọi lớp.</summary>
public enum Layer { Any, Move, Click }

public enum ToggleMode
{
    /// <summary>Bấm <see cref="KeymapConfig.ToggleKey"/> để bật/tắt chế độ chuột.</summary>
    Toggle,
    /// <summary>Chạy app là chế độ chuột luôn bật.</summary>
    AlwaysOn,
    /// <summary>Như Mouse Keys của Windows: NumLock tắt = chế độ chuột, bật = phím số phụ gõ số bình thường.</summary>
    NumLock,
}

/// <summary>Kiểu gỡ trùng phím - chỉ là nhãn của preset đã nạp; binding vẫn sửa tự do.</summary>
public enum ClickScheme { SeparateKeys, ModifierArrow, TwoModes, Custom, Numpad }

public enum MoveMode
{
    /// <summary>Đặt vị trí tuyệt đối - không bị "Enhance pointer precision" làm méo bước.</summary>
    Absolute,
    /// <summary>Gửi delta tương đối - cho game/app đọc Raw Input chỉ nhận delta.</summary>
    Relative,
}

public sealed class KeyBinding
{
    public MouseAction Action { get; set; }

    /// <summary>Tên phím theo <see cref="VirtualKeys"/> (vd "Left", "RControl", "A").</summary>
    public string Key { get; set; } = "";

    /// <summary>Phím bổ trợ phải đang giữ (null = không cần).</summary>
    public string? Modifier { get; set; }

    public Layer Layer { get; set; }

    public KeyBinding Clone() => (KeyBinding)MemberwiseClone();
}

public sealed class KeymapConfig
{
    public int Version { get; set; } = 1;

    public ClickScheme Scheme { get; set; } = ClickScheme.SeparateKeys;
    public ToggleMode ToggleMode { get; set; } = ToggleMode.Toggle;
    public string ToggleKey { get; set; } = "Scroll";

    /// <summary>Chạy app lên là bật chế độ chuột luôn (người không có chuột cần điều này).</summary>
    public bool StartEnabled { get; set; } = true;

    public bool Beep { get; set; } = true;

    public List<KeyBinding> Bindings { get; set; } = [];

    /// <summary>Bấm thả nhanh phím hướng = đi đúng bấy nhiêu pixel.</summary>
    public int TapStepPx { get; set; } = 8;
    // Bộ cũ 160/250/1800/900: 500ms giữ phím mới đi ~190px - "rề rề" qua Parsec (hình chỉ ~32 khung/giây, cộng trễ mạng).
    // Bộ này: ~140px sau 200ms, ~790px sau 500ms; bấm thả nhanh vẫn chỉ một bước.
    /// <summary>Giữ phím hướng quá bấy nhiêu ms mới bắt đầu chạy liên tục.</summary>
    public int HoldDelayMs { get; set; } = 70;
    /// <summary>Tốc độ lúc bắt đầu chạy liên tục (pixel/giây).</summary>
    public int StartSpeed { get; set; } = 700;
    /// <summary>Tốc độ tối đa sau khi tăng tốc (pixel/giây).</summary>
    public int MaxSpeed { get; set; } = 2800;
    /// <summary>Thời gian tăng từ StartSpeed lên MaxSpeed (ms).</summary>
    public int AccelMs { get; set; } = 400;

    /// <summary>
    /// Game đang khoá con trỏ (ẩn + kẹp vào một vùng) = chuột đang xoay camera: lõi tự gửi bước tương đối, nhân với
    /// tỷ lệ này (%) - camera nhạy hơn con trỏ nhiều, giữ nguyên tốc độ px/giây thì xoay vọt.
    /// </summary>
    public int CameraSpeedPercent { get; set; } = 50;

    public MoveMode MoveMode { get; set; } = MoveMode.Absolute;
    /// <summary>Tên exe (không ".exe", chữ thường) luôn dùng chế độ di chuyển tương đối.</summary>
    public List<string> RelativeMoveApps { get; set; } = [];

    /// <summary>Ở các app này lõi tự tắt (phím đi thẳng vào app).</summary>
    public List<string> ExcludedApps { get; set; } = [];
    /// <summary>Không rỗng = CHỈ chạy ở các app này.</summary>
    public List<string> OnlyApps { get; set; } = [];

    /// <summary>Tạm dừng hẳn (gỡ hook) khi phát hiện game có anti-cheat ở tiền cảnh.</summary>
    public bool PauseOnAntiCheat { get; set; } = true;
    /// <summary>Tạm dừng khi cửa sổ tiền cảnh phủ kín màn hình (game, video full-screen).</summary>
    public bool PauseOnFullscreen { get; set; }

    /// <summary>
    /// Nhận cả phím do phần mềm khác bơm vào: điều khiển từ xa (Parsec, AnyDesk), bàn phím ảo. Lõi chỉ phát
    /// chuột nên không thể tự tạo vòng lặp; tắt khi một công cụ remap phím gây đụng độ.
    /// </summary>
    public bool AcceptInjectedKeys { get; set; } = true;

    /// <summary>
    /// Khi chế độ chuột bật: con trỏ hệ thống trong suốt + cửa sổ phủ vẽ mũi tên đúng chỗ con trỏ thật. Parsec/điều
    /// khiển từ xa không đưa con trỏ hệ thống vào video (máy khách tự vẽ theo chuột của nó) nên thiếu mục này người
    /// xem không thấy con trỏ di chuyển, hoặc thấy hai con trỏ.
    /// </summary>
    public bool ShowPointer { get; set; } = true;

    public KeymapConfig Clone()
    {
        var c = (KeymapConfig)MemberwiseClone();
        c.Bindings = Bindings.Select(b => b.Clone()).ToList();
        c.RelativeMoveApps = [.. RelativeMoveApps];
        c.ExcludedApps = [.. ExcludedApps];
        c.OnlyApps = [.. OnlyApps];
        return c;
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(KeymapConfig))]
[JsonSerializable(typeof(AntiCheatSignatureFile))]
public sealed partial class ConfigJsonContext : JsonSerializerContext;
