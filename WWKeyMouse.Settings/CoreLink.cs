using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace WWKeyMouse.Settings;

/// <summary>Nói chuyện với lõi (cửa sổ ẩn WWKeyMouseCore) và với Windows (tự khởi động).</summary>
internal static partial class CoreLink
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string TaskName = "WWKeyMouse";

    /// <summary>Lõi truyền <c>--core &lt;exe&gt;</c> khi mở cài đặt; mở tay (shortcut "Cài đặt") thì lấy lõi cạnh mình.</summary>
    public static string CoreExePath { get; } = CorePathArg() ?? Path.Combine(AppContext.BaseDirectory, CoreMessages.CoreExe);

    private static string? CorePathArg()
    {
        string[] a = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(a, "--core");
        return i > 0 && i + 1 < a.Length && File.Exists(a[i + 1]) ? a[i + 1] : null;
    }

    [LibraryImport("user32.dll", EntryPoint = "FindWindowExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindowEx(nint parent, nint after, string lpClassName, string? lpWindowName);

    [LibraryImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static partial nint SendMessageTimeout(nint hWnd, uint msg, nuint wParam, nint lParam, uint flags, uint timeout, out nuint result);

    [LibraryImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessage(nint hWnd, uint msg, nuint wParam, nint lParam);

    /// <summary>
    /// Cửa sổ lõi còn trả lời. Lõi từng treo để lại cửa sổ zombie cùng lớp tới lần khởi động lại máy,
    /// nên không lấy cửa sổ đầu tiên FindWindow thấy.
    /// </summary>
    private static nint LiveCore()
    {
        nint h = 0;
        while ((h = FindWindowEx(0, h, CoreMessages.WindowClass, null)) != 0)
            if (SendMessageTimeout(h, 0 /* WM_NULL */, 0, 0, 0x0002 /* SMTO_ABORTIFHUNG */, 500, out _) != 0) return h;
        return 0;
    }

    public static bool IsCoreRunning => LiveCore() != 0;

    public static void Post(uint msg, nuint wParam = 0)
    {
        nint h = LiveCore();
        if (h != 0) PostMessage(h, msg, wParam, 0);
    }

    public static bool StartCore()
    {
        if (IsCoreRunning) return true;
        if (!File.Exists(CoreExePath)) return false;
        Process.Start(new ProcessStartInfo(CoreExePath) { UseShellExecute = true })?.Dispose();
        return true;
    }

    // ── Khởi động cùng Windows: khoá Run (thường) hoặc Task Scheduler mức cao nhất (quyền admin) ──

    /// <summary>
    /// Công tắc "Ứng dụng khởi động" của Windows (Task Manager / Settings). Byte đầu chẵn = bật, lẻ = tắt.
    /// Windows 11 bản mới bỏ qua mục Run chưa có giá trị ở đây, nên bật tự khởi động phải ghi cả nó.
    /// </summary>
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    public static bool AutoStartEnabled
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            // Mục trỏ tới exe ở chỗ khác (bản cũ, đã chuyển thư mục) coi như tắt - bật lại là ghi đường dẫn mới.
            if (k?.GetValue(TaskName) is not string cmd || !cmd.Contains(CoreExePath, StringComparison.OrdinalIgnoreCase)) return false;
            using var a = Registry.CurrentUser.OpenSubKey(ApprovedKey);
            return a?.GetValue(TaskName) is not byte[] { Length: > 0 } flag || (flag[0] & 1) == 0;
        }
    }

    public static void SetAutoStart(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        using var a = Registry.CurrentUser.CreateSubKey(ApprovedKey);
        if (on)
        {
            k.SetValue(TaskName, $"\"{CoreExePath}\"");
            a.SetValue(TaskName, new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
        }
        else
        {
            k.DeleteValue(TaskName, throwOnMissingValue: false);
            a.DeleteValue(TaskName, throwOnMissingValue: false);
        }
    }

    public static bool AdminTaskExists => RunSchtasks($"/Query /TN \"{TaskName}\"", elevated: false) == 0;

    /// <summary>
    /// Tác vụ chạy lúc đăng nhập với quyền cao nhất: điều khiển được cả cửa sổ chạy admin mà không hiện
    /// hộp thoại UAC mỗi lần. Tạo/xoá tác vụ này cần UAC MỘT lần.
    /// </summary>
    public static bool SetAdminTask(bool on)
    {
        string args = on
            ? $"/Create /TN \"{TaskName}\" /TR \"\\\"{CoreExePath}\\\"\" /SC ONLOGON /RL HIGHEST /F"
            : $"/Delete /TN \"{TaskName}\" /F";
        return RunSchtasks(args, elevated: true) == 0;
    }

    private static int RunSchtasks(string args, bool elevated)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("schtasks.exe", args)
            {
                UseShellExecute = elevated,
                Verb = elevated ? "runas" : "",
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            if (p is null) return -1;
            p.WaitForExit(15_000);
            return p.HasExited ? p.ExitCode : -1;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return -1; // người dùng bấm "No" ở hộp thoại UAC
        }
    }
}
