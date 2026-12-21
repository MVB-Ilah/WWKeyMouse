using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;

namespace WWKeyMouse.Settings;

public sealed record Option<T>(T Value, string Label);

/// <summary>Một mục của ô "Cấu hình": bộ mẫu (<see cref="Scheme"/>) hoặc cấu hình đã lưu (<see cref="Name"/>).</summary>
public sealed record ProfileItem(string Label, ClickScheme? Scheme, string? Name)
{
    public override string ToString() => Label;
}

public sealed partial class BindingRow : ObservableObject
{
    [ObservableProperty] private MouseAction _action;
    [ObservableProperty] private string _key = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ModifierLabel))]
    private string? _modifier;
    [ObservableProperty] private Layer _layer;

    public string ModifierLabel => Modifier ?? "(không)";

    public static BindingRow From(KeyBinding b) =>
        new() { Action = b.Action, Key = b.Key, Modifier = b.Modifier, Layer = b.Layer };

    public KeyBinding ToBinding() => new() { Action = Action, Key = Key, Modifier = Modifier, Layer = Layer };
}

public sealed partial class MainViewModel : ObservableObject
{
    public static IReadOnlyList<Option<MouseAction>> ActionOptions { get; } =
    [
        new(MouseAction.MoveLeft, "Di chuột sang trái"),
        new(MouseAction.MoveRight, "Di chuột sang phải"),
        new(MouseAction.MoveUp, "Di chuột lên"),
        new(MouseAction.MoveDown, "Di chuột xuống"),
        new(MouseAction.MoveUpLeft, "Di chéo lên trái"),
        new(MouseAction.MoveUpRight, "Di chéo lên phải"),
        new(MouseAction.MoveDownLeft, "Di chéo xuống trái"),
        new(MouseAction.MoveDownRight, "Di chéo xuống phải"),
        new(MouseAction.LeftButton, "Chuột trái"),
        new(MouseAction.RightButton, "Chuột phải"),
        new(MouseAction.MiddleButton, "Chuột giữa"),
        new(MouseAction.ScrollUp, "Cuộn lên"),
        new(MouseAction.ScrollDown, "Cuộn xuống"),
        new(MouseAction.SwitchLayer, "Đổi lớp Di chuyển/Click"),
    ];

    public static IReadOnlyList<Option<Layer>> LayerOptions { get; } =
    [
        new(Layer.Any, "Mọi lớp"),
        new(Layer.Move, "Lớp Di chuyển"),
        new(Layer.Click, "Lớp Click"),
    ];

    public static IReadOnlyList<Option<ClickScheme>> SchemeOptions { get; } =
    [
        new(ClickScheme.SeparateKeys, "Phím click riêng (mũi tên chỉ để di chuột)"),
        new(ClickScheme.ModifierArrow, "Phím bổ trợ + mũi tên (giữ Alt phải + ← để click)"),
        new(ClickScheme.TwoModes, "Hai chế độ luân phiên (Ctrl phải đổi Di chuyển ⇄ Click)"),
        new(ClickScheme.Numpad, "Phím số phụ (NumLock tắt = chuột, bật = gõ số)"),
        new(ClickScheme.Custom, "Tuỳ chỉnh"),
    ];

    public static IReadOnlyList<Option<ToggleMode>> ToggleModeOptions { get; } =
    [
        new(ToggleMode.Toggle, "Bấm phím để bật/tắt"),
        new(ToggleMode.AlwaysOn, "Luôn bật"),
        new(ToggleMode.NumLock, "Theo NumLock (tắt NumLock = chế độ chuột)"),
    ];

    /// <summary>Ô "Cấu hình": bộ mẫu có sẵn (chỉ thay bảng phím + công tắc) và cấu hình đã lưu (thay toàn bộ).</summary>
    public ObservableCollection<ProfileItem> Profiles { get; } = [];
    [ObservableProperty] private ProfileItem? _selectedProfile;
    [ObservableProperty] private string _profileText = "";

    public void LoadProfiles(string? select = null)
    {
        Profiles.Clear();
        foreach (var s in SchemeOptions)
            if (s.Value != ClickScheme.Custom) Profiles.Add(new ProfileItem("Mẫu: " + s.Label, s.Value, null));
        foreach (string name in ConfigStore.ListProfiles()) Profiles.Add(new ProfileItem(name, null, name));
        SelectedProfile = Profiles.FirstOrDefault(p => p.Name is not null && p.Name.Equals(select, StringComparison.CurrentCultureIgnoreCase));
    }

    /// <summary>
    /// Hiện trong ô "Cấu hình" tên cấu hình đang dùng: cấu hình đã lưu trùng toàn bộ, hoặc mẫu trùng bảng phím + cách
    /// bật/tắt. Đã sửa khác mọi mục thì để trống - không nhận vơ.
    /// </summary>
    public void SelectActive(KeymapConfig current)
    {
        string? name = ConfigStore.MatchProfile(current);
        var scheme = name is null ? Presets.MatchTemplate(current) : null;
        var hit = Profiles.FirstOrDefault(p => name is not null
            ? p.Name is not null && p.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)
            : scheme is not null && p.Scheme == scheme);
        SelectedProfile = hit;
        // Ô cho gõ: Text (ProfileText) rỗng sẽ đè lên mục vừa chọn lúc cửa sổ gắn binding ⇒ đặt cả chữ.
        ProfileText = hit?.Label ?? "";
    }

    public static IReadOnlyList<Option<MoveMode>> MoveModeOptions { get; } =
    [
        new(MoveMode.Absolute, "Tuyệt đối (chính xác, dùng cho app thường)"),
        new(MoveMode.Relative, "Tương đối (cho game đọc Raw Input)"),
    ];

    [ObservableProperty] private ClickScheme _scheme;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsToggleMode))]
    private ToggleMode _toggleMode;
    [ObservableProperty] private string _toggleKey = "";
    [ObservableProperty] private bool _startEnabled;
    [ObservableProperty] private bool _beep;

    [ObservableProperty] private int _tapStepPx;
    [ObservableProperty] private int _holdDelayMs;
    [ObservableProperty] private int _startSpeed;
    [ObservableProperty] private int _maxSpeed;
    [ObservableProperty] private int _accelMs;
    [ObservableProperty] private int _cameraSpeedPercent;

    [ObservableProperty] private MoveMode _moveMode;
    [ObservableProperty] private string _excludedApps = "";
    [ObservableProperty] private string _onlyApps = "";
    [ObservableProperty] private string _relativeApps = "";
    [ObservableProperty] private bool _pauseOnAntiCheat;
    [ObservableProperty] private bool _pauseOnFullscreen;
    [ObservableProperty] private bool _acceptInjectedKeys;
    [ObservableProperty] private bool _showPointer;

    [ObservableProperty] private bool _autoStart;
    [ObservableProperty] private bool _adminStart;
    [ObservableProperty] private bool _coreRunning;

    /// <summary>Dòng thông báo (lỗi, đã lưu, đang chờ gán phím...).</summary>
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private bool _messageIsError;

    public bool IsToggleMode => ToggleMode == ToggleMode.Toggle;

    public ObservableCollection<BindingRow> Rows { get; } = [];

    public InputMonitor Monitor { get; } = new();

    // ───── Tab Thông tin: đọc từ chính file lõi (sản phẩm phát hành), không phải từ cửa sổ cài đặt ─────
    public static string CorePath => CoreLink.CoreExePath;
    public static string ConfigDir { get; } = Path.GetDirectoryName(ConfigStore.DefaultPath)!;
    public static string BuildDate { get; } = File.Exists(CorePath) ? File.GetLastWriteTime(CorePath).ToString("dd/MM/yyyy HH:mm") : "-";
    public static string AppVersion { get; } = ReadVersion();

    // ───── Cập nhật qua GitHub Releases ─────
    public static string UpdateButtonText => Updater.IsInstalled ? "Cập nhật ngay" : "Mở trang tải";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateIdle))]
    private bool _updateBusy;
    public bool UpdateIdle => !UpdateBusy;
    [ObservableProperty] private string _updateStatus = "";
    /// <summary>Bản mới hơn bản đang chạy; null khi chưa kiểm tra hoặc đã mới nhất.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate))]
    private ReleaseInfo? _newRelease;
    public bool HasUpdate => NewRelease is not null;

    private static string ReadVersion()
    {
        string? v = File.Exists(CorePath) ? FileVersionInfo.GetVersionInfo(CorePath).ProductVersion : null;
        v ??= typeof(MainViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?";
        // "1.0.0+<mã commit>" ⇒ "1.0.0 (ecbd9c0f)": đủ để biết bản nào khi báo lỗi.
        int plus = v.IndexOf('+');
        return plus < 0 ? v : $"{v[..plus]} ({v[(plus + 1)..Math.Min(v.Length, plus + 9)]})";
    }

    public void Load(KeymapConfig c)
    {
        Scheme = c.Scheme;
        ToggleMode = c.ToggleMode;
        ToggleKey = c.ToggleKey;
        StartEnabled = c.StartEnabled;
        Beep = c.Beep;
        TapStepPx = c.TapStepPx;
        HoldDelayMs = c.HoldDelayMs;
        StartSpeed = c.StartSpeed;
        MaxSpeed = c.MaxSpeed;
        AccelMs = c.AccelMs;
        CameraSpeedPercent = c.CameraSpeedPercent;
        MoveMode = c.MoveMode;
        ExcludedApps = string.Join(Environment.NewLine, c.ExcludedApps);
        OnlyApps = string.Join(Environment.NewLine, c.OnlyApps);
        RelativeApps = string.Join(Environment.NewLine, c.RelativeMoveApps);
        PauseOnAntiCheat = c.PauseOnAntiCheat;
        PauseOnFullscreen = c.PauseOnFullscreen;
        AcceptInjectedKeys = c.AcceptInjectedKeys;
        ShowPointer = c.ShowPointer;
        LoadRows(c.Bindings);
    }

    public void LoadRows(IEnumerable<KeyBinding> bindings)
    {
        Rows.Clear();
        foreach (var b in bindings) Rows.Add(BindingRow.From(b));
    }

    public KeymapConfig ToConfig() => new()
    {
        Scheme = Scheme,
        ToggleMode = ToggleMode,
        ToggleKey = ToggleKey,
        StartEnabled = StartEnabled,
        Beep = Beep,
        Bindings = Rows.Select(r => r.ToBinding()).ToList(),
        TapStepPx = TapStepPx,
        HoldDelayMs = HoldDelayMs,
        StartSpeed = StartSpeed,
        MaxSpeed = MaxSpeed,
        AccelMs = AccelMs,
        CameraSpeedPercent = CameraSpeedPercent,
        MoveMode = MoveMode,
        ExcludedApps = Lines(ExcludedApps),
        OnlyApps = Lines(OnlyApps),
        RelativeMoveApps = Lines(RelativeApps),
        PauseOnAntiCheat = PauseOnAntiCheat,
        PauseOnFullscreen = PauseOnFullscreen,
            AcceptInjectedKeys = AcceptInjectedKeys,
            ShowPointer = ShowPointer,
    };

    private static List<string> Lines(string text) =>
        text.Split(['\r', '\n', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(ConflictGuard.NormalizeName).Where(s => s.Length > 0).Distinct().ToList();

    public void Info(string text) { MessageIsError = false; Message = text; }
    public void Error(string text) { MessageIsError = true; Message = text; }
}
