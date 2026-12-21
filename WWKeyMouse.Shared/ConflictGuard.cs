namespace WWKeyMouse;

public enum PauseReason { None, Excluded, NotInOnlyList, AntiCheat, Fullscreen, NeedsAdmin }

/// <summary>Cửa sổ tiền cảnh: tên exe (không ".exe") và có phủ kín màn hình không.</summary>
public readonly record struct ForegroundInfo(string? ProcessName, bool IsFullscreen);

public sealed class AntiCheatSignature
{
    public string DisplayName { get; set; } = "";
    public List<string> ProcessNames { get; set; } = [];
    public List<string> ServiceNames { get; set; } = [];
}

public sealed class AntiCheatSignatureFile
{
    public List<AntiCheatSignature> Signatures { get; set; } = [];
}

/// <summary>
/// Quyết định lõi có được hoạt động ở cửa sổ tiền cảnh không.
///
/// Anti-cheat: dịch vụ như Vanguard (vgc) chạy THƯỜNG TRỰC từ lúc khởi động máy, nên "có anti-cheat
/// đang chạy" một mình không đủ để dừng - nếu không app sẽ chết hẳn trên mọi máy có cài Valorant/LoL.
/// Dừng khi: tiến trình tiền cảnh chính là anti-cheat, HOẶC có anti-cheat đang chạy VÀ cửa sổ tiền cảnh
/// phủ kín màn hình (game). Game anti-cheat chạy dạng cửa sổ nhỏ thì không bắt được - người dùng tự
/// thêm exe của game vào danh sách loại trừ.
/// </summary>
public static class ConflictGuard
{
    /// <summary>Cửa sổ cài đặt của chính app không bao giờ bị tạm dừng (kể cả khi có danh sách "chỉ bật").</summary>
    public const string SettingsProcess = "wwkeymouse.settings";

    public static string NormalizeName(string? exeOrName)
    {
        if (string.IsNullOrWhiteSpace(exeOrName)) return "";
        string name = Path.GetFileName(exeOrName.Trim());
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        return name.ToLowerInvariant();
    }

    public static PauseReason Evaluate(KeymapConfig c, ForegroundInfo fg, ISet<string> antiCheatProcesses,
        Func<bool> antiCheatRunning)
    {
        string name = NormalizeName(fg.ProcessName);
        if (name == SettingsProcess) return PauseReason.None;

        if (c.PauseOnAntiCheat && name.Length > 0 && antiCheatProcesses.Contains(name)) return PauseReason.AntiCheat;
        if (Contains(c.ExcludedApps, name)) return PauseReason.Excluded;
        if (c.OnlyApps.Count > 0 && !Contains(c.OnlyApps, name)) return PauseReason.NotInOnlyList;
        // antiCheatRunning là phép đo tốn kém (liệt kê tiến trình/dịch vụ) - chỉ gọi khi đang full-screen.
        if (fg.IsFullscreen && c.PauseOnAntiCheat && antiCheatRunning()) return PauseReason.AntiCheat;
        if (fg.IsFullscreen && c.PauseOnFullscreen) return PauseReason.Fullscreen;
        return PauseReason.None;
    }

    public static bool UseRelativeMove(KeymapConfig c, string? processName) =>
        c.MoveMode == MoveMode.Relative || Contains(c.RelativeMoveApps, NormalizeName(processName));

    private static bool Contains(List<string> list, string name)
    {
        if (name.Length == 0) return false;
        foreach (var item in list)
            if (NormalizeName(item) == name) return true;
        return false;
    }

    public static string Describe(PauseReason r) => r switch
    {
        PauseReason.Excluded => "app trong danh sách loại trừ",
        PauseReason.NotInOnlyList => "app không nằm trong danh sách chỉ bật",
        PauseReason.AntiCheat => "game có anti-cheat",
        PauseReason.Fullscreen => "cửa sổ toàn màn hình",
        PauseReason.NeedsAdmin => "app/game chạy quyền admin - menu khay ▸ Chạy với quyền admin",
        _ => "",
    };
}
