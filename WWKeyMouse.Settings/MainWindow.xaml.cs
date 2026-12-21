using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using Microsoft.Win32;
using Wpf.Ui.Controls;

namespace WWKeyMouse.Settings;

public partial class MainWindow : FluentWindow
{
    public static readonly RoutedUICommand SaveCommand = new("Lưu", "Save", typeof(MainWindow));
    public static readonly RoutedUICommand ImportCommand = new("Nhập", "Import", typeof(MainWindow));
    public static readonly RoutedUICommand ExportCommand = new("Xuất", "Export", typeof(MainWindow));

    public static readonly IValueConverter NotEmpty = new Fn(v => !string.IsNullOrEmpty(v as string));
    public static readonly IValueConverter ErrorSeverity = new Fn(v => v is true ? InfoBarSeverity.Error : InfoBarSeverity.Informational);
    public static readonly IValueConverter NotVisible = new Fn(v => v is true ? Visibility.Collapsed : Visibility.Visible);
    public static readonly IValueConverter Visible = new Fn(v => v is true ? Visibility.Visible : Visibility.Collapsed);
    public static readonly IValueConverter CoreStatus = new Fn(v => v is true
        ? "Lõi đang chạy."
        : "Lõi CHƯA chạy - phím chưa điều khiển được chuột.");

    private static readonly System.Reflection.PropertyInfo? IsExtendedKey = typeof(KeyEventArgs).GetProperty(
        "IsExtendedKey", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

    private readonly MainViewModel _vm = new();
    private Action<string>? _capture;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;
        _vm.Load(ConfigStore.LoadOrDefault());
        _vm.LoadProfiles();
        _vm.SelectActive(_vm.ToConfig());
        _vm.AutoStart = CoreLink.AutoStartEnabled;
        _vm.AdminStart = CoreLink.AdminTaskExists;
        _vm.CoreRunning = CoreLink.IsCoreRunning;
        Activated += (_, _) => _vm.CoreRunning = CoreLink.IsCoreRunning;
    }

    // ───────────── Gán phím ─────────────

    private void BeginCapture(string what, Action<string> apply)
    {
        _capture = apply;
        // Lõi đang bật sẽ nuốt mũi tên trước khi cửa sổ này thấy - tạm ngừng lõi trong lúc gán.
        CoreLink.Post(CoreMessages.Suspend, 1);
        _vm.Info($"{what}: nhấn phím muốn gán… (Esc để huỷ)");
    }

    private void EndCapture()
    {
        if (_capture is null) return;
        _capture = null;
        CoreLink.Post(CoreMessages.Suspend, 0);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_capture is null) return;
        e.Handled = true;
        var key = e.Key switch
        {
            Key.System => e.SystemKey,
            Key.ImeProcessed => e.ImeProcessedKey,
            _ => e.Key,
        };
        if (key == Key.Escape)
        {
            EndCapture();
            _vm.Info("Đã huỷ gán phím.");
            return;
        }
        int vk = VirtualKeys.Normalize(KeyInterop.VirtualKeyFromKey(key));
        if (vk == 0) return;
        // Phím số phụ lúc NumLock tắt: WPF báo như mũi tên/Home..., chỉ cờ extended (internal) phân biệt được.
        bool extended = IsExtendedKey?.GetValue(e) as bool? ?? true;
        vk = VirtualKeys.FromHook(vk, extended);
        var apply = _capture;
        EndCapture();
        string name = VirtualKeys.NameOf(vk);
        apply(name);
        _vm.Scheme = ClickScheme.Custom;
        _vm.Info($"Đã gán '{name}'. Bấm Lưu (Ctrl+S) để áp dụng.");
    }

    private void OnCaptureKey(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is BindingRow row)
            BeginCapture("Phím", k => row.Key = k);
    }

    private void OnCaptureModifier(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is BindingRow row)
            BeginCapture("Phím bổ trợ", k => row.Modifier = k);
    }

    private void OnClearModifier(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is BindingRow row) row.Modifier = null;
    }

    private void OnCaptureToggleKey(object sender, RoutedEventArgs e) =>
        BeginCapture("Phím bật/tắt", k => _vm.ToggleKey = k);

    private void OnRemoveRow(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is BindingRow row) _vm.Rows.Remove(row);
    }

    private void OnAddRow(object sender, RoutedEventArgs e) =>
        _vm.Rows.Add(new BindingRow { Action = MouseAction.LeftButton, Key = "F12" });

    // ───────────── Cấu hình mẫu / đã lưu ─────────────

    /// <summary>Mục đang chọn, hoặc mục có đúng tên đang gõ trong ô.</summary>
    private ProfileItem? PickedProfile() =>
        _vm.SelectedProfile ?? _vm.Profiles.FirstOrDefault(p => p.Label.Equals(_vm.ProfileText.Trim(), StringComparison.CurrentCultureIgnoreCase));

    private void OnLoadProfile(object sender, RoutedEventArgs e)
    {
        var p = PickedProfile();
        if (p is null) { _vm.Error("Chọn một cấu hình trong danh sách trước."); return; }
        if (p.Scheme is { } scheme)
        {
            // Mẫu chỉ thay bảng phím + cách bật/tắt: giữ tốc độ, danh sách app... đang có.
            _vm.Load(Presets.Apply(_vm.ToConfig(), scheme));
            _vm.Info($"Đã nạp {p.Label}. Bấm Lưu (Ctrl+S) để áp dụng.");
            return;
        }
        try
        {
            _vm.Load(ConfigStore.LoadValidated(ConfigStore.ProfilePath(p.Name!)));
            _vm.Info($"Đã nạp cấu hình '{p.Name}'. Bấm Lưu (Ctrl+S) để áp dụng.");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _vm.Error($"Không đọc được cấu hình '{p.Name}'. " + ex.Message.Replace(Environment.NewLine, "  •  "));
        }
    }

    private void OnSaveProfile(object sender, RoutedEventArgs e)
    {
        string name = (_vm.SelectedProfile?.Name ?? _vm.ProfileText).Trim();
        if (_vm.Profiles.Any(p => p.Scheme is not null && p.Label.Equals(name, StringComparison.CurrentCultureIgnoreCase)))
        {
            _vm.Error("Đó là tên của một mẫu - gõ tên mới vào ô Cấu hình.");
            return;
        }
        if (!TryGetValid(out var config)) return;
        try
        {
            string path = ConfigStore.ProfilePath(name);
            bool existed = File.Exists(path);
            ConfigStore.Save(config, path);
            _vm.LoadProfiles(select: name);
            _vm.Info(existed ? $"Đã ghi đè cấu hình '{name}'." : $"Đã lưu cấu hình '{name}'.");
        }
        catch (ArgumentException ex) { _vm.Error(ex.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _vm.Error("Không ghi được: " + ex.Message); }
    }

    private void OnDeleteProfile(object sender, RoutedEventArgs e)
    {
        var p = PickedProfile();
        if (p?.Name is null) { _vm.Error("Chọn một cấu hình đã lưu (mẫu không xoá được)."); return; }
        try
        {
            File.Delete(ConfigStore.ProfilePath(p.Name));
            _vm.LoadProfiles();
            _vm.ProfileText = "";
            _vm.Info($"Đã xoá cấu hình '{p.Name}'.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _vm.Error("Không xoá được: " + ex.Message); }
    }

    // ───────────── Lưu / nhập / xuất ─────────────

    private bool TryGetValid(out KeymapConfig config)
    {
        config = _vm.ToConfig();
        var errors = ConfigStore.Validate(config);
        if (errors.Count == 0) return true;
        _vm.Error(string.Join("  •  ", errors));
        return false;
    }

    private void OnSave(object sender, ExecutedRoutedEventArgs e)
    {
        if (!TryGetValid(out var config)) return;
        try
        {
            ConfigStore.Save(config);
            CoreLink.Post(CoreMessages.Reload);
            _vm.SelectActive(config);
            _vm.Info(CoreLink.IsCoreRunning ? "Đã lưu và áp dụng." : "Đã lưu. Lõi chưa chạy - bấm 'Khởi động lõi'.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _vm.Error("Không ghi được file cấu hình: " + ex.Message);
        }
    }

    private void OnImport(object sender, ExecutedRoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "Cấu hình WWKeyMouse (*.json)|*.json|Mọi file|*.*", Title = "Nhập file cấu hình" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            _vm.Load(ConfigStore.LoadValidated(dlg.FileName));
            OnSave(sender, e);
            if (!_vm.MessageIsError) _vm.Info($"Đã nhập và áp dụng '{Path.GetFileName(dlg.FileName)}'.");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _vm.Error("File không hợp lệ, giữ nguyên cấu hình cũ. " + ex.Message.Replace(Environment.NewLine, "  •  "));
        }
    }

    private void OnExport(object sender, ExecutedRoutedEventArgs e)
    {
        if (!TryGetValid(out var config)) return;
        var dlg = new SaveFileDialog { Filter = "Cấu hình WWKeyMouse (*.json)|*.json", FileName = "wwkeymouse-keymap.json", Title = "Xuất file cấu hình" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            ConfigStore.Save(config, dlg.FileName);
            _vm.Info($"Đã xuất ra '{dlg.FileName}'.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _vm.Error("Không ghi được file: " + ex.Message);
        }
    }

    private void OnResetDefaults(object sender, RoutedEventArgs e)
    {
        _vm.Load(Presets.Default());
        _vm.Info("Đã đưa về mặc định. Bấm Lưu (Ctrl+S) để áp dụng.");
    }

    // ───────────── App & game ─────────────

    private void OnRefreshApps(object? sender, EventArgs e)
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            try { if (p.MainWindowHandle != 0) names.Add(p.ProcessName.ToLowerInvariant()); }
            catch (InvalidOperationException) { }
            finally { p.Dispose(); }
        }
        RunningApps.ItemsSource = names.ToList();
    }

    private string? PickedApp()
    {
        string name = ConflictGuard.NormalizeName(RunningApps.Text);
        if (name.Length > 0) return name;
        _vm.Error("Chọn hoặc gõ tên app trước.");
        return null;
    }

    private static string Append(string list, string name) =>
        list.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Contains(name, StringComparer.OrdinalIgnoreCase)
            ? list
            : (list.TrimEnd() + Environment.NewLine + name).Trim();

    private void OnAddExcluded(object sender, RoutedEventArgs e) { if (PickedApp() is { } n) _vm.ExcludedApps = Append(_vm.ExcludedApps, n); }
    private void OnAddOnly(object sender, RoutedEventArgs e) { if (PickedApp() is { } n) _vm.OnlyApps = Append(_vm.OnlyApps, n); }
    private void OnAddRelative(object sender, RoutedEventArgs e) { if (PickedApp() is { } n) _vm.RelativeApps = Append(_vm.RelativeApps, n); }

    // ───────────── Khởi động ─────────────

    private void OnStartCore(object sender, RoutedEventArgs e)
    {
        if (!CoreLink.StartCore()) _vm.Error($"Không tìm thấy {CoreMessages.CoreExe} cạnh cửa sổ cài đặt.");
        _vm.CoreRunning = CoreLink.IsCoreRunning;
    }

    /// <summary>Hai kiểu tự khởi động loại trừ nhau: khoá Run chạy trước sẽ chiếm mutex và bản admin tự thoát.</summary>
    private void OnAutoStartClick(object sender, RoutedEventArgs e)
    {
        if (_vm.AutoStart && _vm.AdminStart)
        {
            if (!CoreLink.SetAdminTask(false)) { _vm.AutoStart = false; _vm.Error("Chưa gỡ được tác vụ quyền admin (UAC bị từ chối)."); return; }
            _vm.AdminStart = false;
        }
        CoreLink.SetAutoStart(_vm.AutoStart);
        _vm.Info(_vm.AutoStart ? "Lõi sẽ tự chạy khi đăng nhập Windows." : "Đã tắt tự khởi động.");
    }

    private void OnAdminStartClick(object sender, RoutedEventArgs e)
    {
        bool want = _vm.AdminStart;
        if (!CoreLink.SetAdminTask(want))
        {
            _vm.AdminStart = !want;
            _vm.Error("Không đổi được tác vụ quyền admin (UAC bị từ chối hoặc lỗi schtasks).");
            return;
        }
        if (want && _vm.AutoStart) { CoreLink.SetAutoStart(false); _vm.AutoStart = false; }
        _vm.Info(want ? "Lõi sẽ tự chạy với quyền admin khi đăng nhập (áp dụng từ lần đăng nhập sau)." : "Đã gỡ tác vụ quyền admin.");
    }

    // ───────────── Theo dõi ─────────────

    private void OnMonitorStart(object sender, RoutedEventArgs e)
    {
        if (System.Windows.Interop.HwndSource.FromHwnd(new System.Windows.Interop.WindowInteropHelper(this).Handle) is { } src)
            _vm.Monitor.Start(src);
    }

    private void OnMonitorStop(object sender, RoutedEventArgs e) => _vm.Monitor.Stop();
    private void OnMonitorClear(object sender, RoutedEventArgs e) => _vm.Monitor.Clear();
    private void OnMonitorTools(object sender, RoutedEventArgs e) => _vm.Monitor.RefreshTools();

    private void OnMonitorExport(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { Filter = "Nhật ký (*.tsv)|*.tsv|Văn bản (*.txt)|*.txt", FileName = $"wwkeymouse-theo-doi-{DateTime.Now:yyyyMMdd-HHmmss}.tsv", Title = "Xuất nhật ký theo dõi" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            _vm.Monitor.Export(dlg.FileName);
            _vm.Info($"Đã xuất nhật ký ra '{dlg.FileName}'.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _vm.Error("Không ghi được file: " + ex.Message); }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    // ───────────── Thông tin ─────────────

    private void OnOpenConfigDir(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(MainViewModel.ConfigDir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{MainViewModel.ConfigDir}\"") { UseShellExecute = true });
    }

    private void OnOpenAppDir(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{MainViewModel.CorePath}\"") { UseShellExecute = true });

    private async void OnCheckUpdate(object sender, RoutedEventArgs e)
    {
        _vm.UpdateBusy = true;
        _vm.NewRelease = null;
        _vm.UpdateStatus = "Đang kiểm tra trên GitHub…";
        try
        {
            var latest = await Updater.GetLatestAsync(CancellationToken.None);
            if (UpdateCheck.IsNewer(latest, MainViewModel.AppVersion))
            {
                _vm.NewRelease = latest;
                _vm.UpdateStatus = $"Có bản mới {latest.Version} (đang dùng {MainViewModel.AppVersion})."
                    + (Updater.IsInstalled ? "" : " Bản này không cài bằng bộ cài nên không tự cập nhật - tải gói từ trang phát hành.");
            }
            else _vm.UpdateStatus = $"Đang dùng bản mới nhất ({latest.Version}).";
        }
        catch (Exception ex) { _vm.UpdateStatus = "Không kiểm tra được: " + ex.Message; }
        finally { _vm.UpdateBusy = false; }
    }

    private async void OnInstallUpdate(object sender, RoutedEventArgs e)
    {
        if (_vm.NewRelease is not { } r) return;
        if (!Updater.IsInstalled || r.SetupUrl is null)
        {
            Process.Start(new ProcessStartInfo(r.PageUrl) { UseShellExecute = true })?.Dispose();
            return;
        }
        _vm.UpdateBusy = true;
        try
        {
            await Updater.DownloadAndRunAsync(r, new Progress<int>(p => _vm.UpdateStatus = $"Đang tải bản {r.Version}… {p}%"),
                CancellationToken.None);
            // Bộ cài ghi đè cả exe này - thoát ngay để không khoá tệp. Thay đổi chưa lưu sẽ mất như khi đóng cửa sổ.
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            _vm.UpdateStatus = "Cập nhật thất bại: " + ex.Message;
            _vm.UpdateBusy = false;
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        EndCapture();
        _vm.Monitor.Stop();
    }

    private sealed class Fn(Func<object?, object> convert) : IValueConverter
    {
        public object Convert(object? value, Type t, object? p, CultureInfo c) => convert(value);
        public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => Binding.DoNothing;
    }
}
