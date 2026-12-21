namespace WWKeyMouse;

/// <summary>
/// Tên phím ⇄ mã VK. Tên đọc được để file cấu hình sửa tay được; hook LL trả VK phân biệt trái/phải
/// (LShift/RShift, LControl/RControl, LAlt/RAlt) nên bảng dùng đúng các mã đó.
/// </summary>
public static class VirtualKeys
{
    private static readonly string?[] Names = new string?[256];
    private static readonly Dictionary<string, int> Codes = new(StringComparer.OrdinalIgnoreCase);

    static VirtualKeys()
    {
        (string, int)[] named =
        [
            ("Back", 0x08), ("Tab", 0x09), ("Clear", 0x0C), ("Enter", 0x0D), ("Pause", 0x13),
            ("CapsLock", 0x14), ("Escape", 0x1B), ("Space", 0x20), ("PageUp", 0x21), ("PageDown", 0x22),
            ("End", 0x23), ("Home", 0x24), ("Left", 0x25), ("Up", 0x26), ("Right", 0x27), ("Down", 0x28),
            ("PrintScreen", 0x2C), ("Insert", 0x2D), ("Delete", 0x2E),
            ("LWin", 0x5B), ("RWin", 0x5C), ("Apps", 0x5D),
            ("Multiply", 0x6A), ("Add", 0x6B), ("Separator", 0x6C), ("Subtract", 0x6D), ("Decimal", 0x6E), ("Divide", 0x6F),
            ("NumLock", 0x90), ("Scroll", 0x91),
            ("LShift", 0xA0), ("RShift", 0xA1), ("LControl", 0xA2), ("RControl", 0xA3), ("LAlt", 0xA4), ("RAlt", 0xA5),
            ("Semicolon", 0xBA), ("Plus", 0xBB), ("Comma", 0xBC), ("Minus", 0xBD), ("Period", 0xBE),
            ("Slash", 0xBF), ("Tilde", 0xC0), ("OpenBracket", 0xDB), ("Backslash", 0xDC), ("CloseBracket", 0xDD), ("Quote", 0xDE),
        ];
        foreach (var (n, c) in named) Add(n, c);
        for (int i = 0; i < 26; i++) Add(((char)('A' + i)).ToString(), 0x41 + i);
        for (int i = 0; i < 10; i++) { Add("D" + i, 0x30 + i); Add("NumPad" + i, 0x60 + i); }
        for (int i = 0; i < 24; i++) Add("F" + (i + 1), 0x70 + i);
    }

    private static void Add(string name, int code)
    {
        Names[code] = name;
        Codes[name] = code;
    }

    /// <summary>Mã VK của tên phím; nhận cả dạng "VK_7B". Không hợp lệ ⇒ 0.</summary>
    public static int Parse(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return 0;
        if (Codes.TryGetValue(name.Trim(), out int code)) return code;
        if (name.StartsWith("VK_", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(name.AsSpan(3), System.Globalization.NumberStyles.HexNumber, null, out code)
            && code is > 0 and < 256)
            return code;
        return 0;
    }

    /// <summary>
    /// NumLock tắt, phím số phụ gửi mã của phím điều hướng (Left, Home, Clear...) nhưng KHÔNG mang cờ extended - khác
    /// cụm mũi tên riêng. Đổi về NumPad0-9/Decimal để gán được phím số phụ mà không đụng cụm mũi tên.
    /// </summary>
    public static int FromHook(int vk, bool extended) => extended ? vk : vk switch
    {
        0x2D => 0x60, // Insert → NumPad0
        0x23 => 0x61, // End
        0x28 => 0x62, // Down
        0x22 => 0x63, // PageDown
        0x25 => 0x64, // Left
        0x0C => 0x65, // Clear (5)
        0x27 => 0x66, // Right
        0x24 => 0x67, // Home
        0x26 => 0x68, // Up
        0x21 => 0x69, // PageUp
        0x2E => 0x6E, // Delete → Decimal
        _ => vk,
    };

    public static string NameOf(int vk) => vk is > 0 and < 256 ? Names[vk] ?? $"VK_{vk:X2}" : "";

    /// <summary>
    /// Các phím mà hook LL thấy theo bản trái/phải còn WPF/WinForms có thể trả mã chung
    /// (VK_SHIFT/CONTROL/MENU) - đổi về bản trái để luôn khớp được.
    /// </summary>
    public static int Normalize(int vk) => vk switch
    {
        0x10 => 0xA0,
        0x11 => 0xA2,
        0x12 => 0xA4,
        _ => vk,
    };
}
