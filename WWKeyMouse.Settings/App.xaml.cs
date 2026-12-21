using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;

namespace WWKeyMouse.Settings;

public partial class App : Application
{
    /// <summary>Giữ suốt đời process: còn giữ là còn một cửa sổ cài đặt đang mở.</summary>
    private static Mutex? _single;

    protected override void OnStartup(StartupEventArgs e)
    {
        // Chỉ một cửa sổ cài đặt: bản mở sau đưa cửa sổ đang có lên trước rồi thoát (trước khi WPF dựng cửa sổ).
        _single = new Mutex(true, "WWKeyMouse.Settings.Single", out bool first);
        if (!first)
        {
            ActivateExisting();
            Environment.Exit(0);
        }
        base.OnStartup(e);
        Wpf.Ui.Appearance.ApplicationThemeManager.ApplySystemTheme();
    }

    private static void ActivateExisting()
    {
        int me = Environment.ProcessId;
        foreach (var p in Process.GetProcessesByName(System.IO.Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? "WWKeyMouse.Settings")))
            using (p)
            {
                nint h = p.Id == me ? 0 : p.MainWindowHandle;
                if (h == 0) continue;
                if (IsIconic(h)) ShowWindow(h, 9 /* SW_RESTORE */);
                SetForegroundWindow(h); // được phép: process này vừa được mở bởi thao tác của người dùng
                return;
            }
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint hWnd, int nCmdShow);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(nint hWnd);
}
