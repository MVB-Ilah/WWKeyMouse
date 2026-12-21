namespace WWKeyMouse;

/// <summary>Thông điệp cửa sổ giữa cửa sổ cài đặt và lõi (lõi có một cửa sổ ẩn mang tên lớp này).</summary>
public static class CoreMessages
{
    public const string WindowClass = "WWKeyMouseCore";
    public const string MutexName = "Local\\WWKeyMouse.Core";
    public const string CoreExe = "WWKeyMouse.exe";
    public const string SettingsExe = "WWKeyMouse.Settings.exe";

    private const uint WM_APP = 0x8000;
    public const uint Tray = WM_APP + 1;
    /// <summary>Đọc lại file cấu hình.</summary>
    public const uint Reload = WM_APP + 2;
    /// <summary>wParam 1 = tạm ngừng (đang gán phím), 0 = chạy lại.</summary>
    public const uint Suspend = WM_APP + 3;
    public const uint OpenSettings = WM_APP + 4;
    public const uint State = WM_APP + 5;

    /// <summary>dwExtraInfo đóng trên input WWKeyMouse tự gửi ("WKM1"/"WKM2") - tab Theo dõi đọc lại qua Raw Input.</summary>
    public const uint InjectTagCore = 0x574B4D31, InjectTagMcp = 0x574B4D32;
}
