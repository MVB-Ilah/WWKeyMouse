using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.Security;
using Windows.Win32.System.Services;
using Windows.Win32.System.Threading;
using Windows.Win32.UI.Accessibility;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace WWKeyMouse;

/// <summary>
/// Lõi chạy nền: một cửa sổ ẩn + vòng thông điệp trên thread chính, hook bàn phím LL, icon khay.
/// Mọi thứ chạy trên MỘT thread (thread của vòng thông điệp) nên không cần khoá.
/// </summary>
internal static unsafe class Program
{
    private const nuint TimerWatchdog = 2, TimerRecheck = 3;
    private const uint TrayId = 1;
    private const int MenuToggle = 1, MenuSettings = 2, MenuExit = 3, MenuElevate = 4, MenuPointer = 5;
    /// <summary>NIN_SELECT | NINF_KEY - metadata của CsWin32 không có hằng này.</summary>
    private const uint NIN_KEYSELECT = 0x401;
    private static long _lastTrayToggle = -1000;
    /// <summary>Hook xếp thao tác chuột vào hàng rồi đánh thức vòng thông điệp bằng thông điệp này để gửi.</summary>
    private const uint FlushMsg = 0x8000 + 0x20;
    private static bool _flushPosted;

    private static readonly SendInputMouse Output = new();
    private static MouseEngine _engine = null!;
    private static HWND _hwnd;
    private static HHOOK _hook;
    private static HWINEVENTHOOK _fgHook, _deskHook;
    private static uint _taskbarCreated;
    private static bool _moveTimerOn;
    private static long _lastHookTick;
    private static PauseReason _pause;
    private static string _foreground = "";
    private static HWND _lastForegroundHwnd;
    /// <summary>Chỉ để kiểm thử tự động: nhận cả phím do công cụ bơm vào (bình thường bỏ qua để tránh vòng lặp).</summary>
    private static readonly bool AcceptInjected = Environment.GetCommandLineArgs().Contains("--accept-injected");

    private static HICON _iconOn, _iconOff, _iconPaused;

    private static HashSet<string> _antiCheatProcesses = [];
    private static List<string> _antiCheatServices = [];
    private static long _antiCheatCheckedAt = -100_000;
    private static bool _antiCheatCached;

    [STAThread]
    private static int Main()
    {
        // Agent (Claude...) khởi động exe này làm máy chủ MCP qua stdio - không đụng mutex/khay/hook của lõi.
        if (Environment.GetCommandLineArgs().Contains("--mcp")) return McpServer.Run();

        using var mutex = new Mutex(true, CoreMessages.MutexName, out bool first);
        if (!first)
        {
            // Đã có lõi chạy: mở cửa sổ cài đặt của nó rồi thoát. Trừ khi bản đó treo (không trả lời
            // trong 1 giây) - khi ấy chạy thay nó, kẻo người dùng mất luôn công cụ tới lần khởi động lại máy.
            var live = FindLiveCore(out bool anyWindow);
            // Bản admin (menu "Chạy với quyền admin", tác vụ lúc đăng nhập) thay lõi quyền thường đang chạy.
            if (!live.IsNull && SelfElevated && !IsElevated(WindowPid(live)))
            {
                PInvoke.PostMessage(live, PInvoke.WM_CLOSE, 0, 0);
                try { first = mutex.WaitOne(5000); } catch (AbandonedMutexException) { first = true; }
                if (!first) return 0;
            }
            else if (!live.IsNull || !anyWindow)
            {
                if (!live.IsNull)
                {
                    // Bản này do người dùng mở nên được quyền đưa cửa sổ lên trước - nhường cho lõi (và cửa sổ cài
                    // đặt nó mở), không thì cửa sổ cài đặt chỉ nháy trên thanh tác vụ.
                    PInvoke.AllowSetForegroundWindow(unchecked((uint)-1) /* ASFW_ANY */);
                    PInvoke.PostMessage(live, CoreMessages.OpenSettings, 0, 0);
                }
                return 0;
            }
        }

        LoadAntiCheatSignatures();
        _engine = new MouseEngine(Output, ConfigStore.LoadOrDefault());
        SyncNumLock();
        _engine.StateChanged += e => PInvoke.PostMessage(_hwnd, CoreMessages.State, (nuint)(int)e, 0);

        CreateIcons();
        if (!CreateWindow()) return 1;
        _moveTimer = CreateMoveTimer();
        PointerOverlay.Create(_hwnd, (HINSTANCE)PInvoke.GetModuleHandle((PCWSTR)null).Value);
        AddTrayIcon();
        // Lõi chạy quyền admin (tác vụ lúc đăng nhập) thì UIPI chặn thông điệp từ cửa sổ cài đặt quyền thường - và cả
        // "TaskbarCreated" của Explorer: thiếu nó thì icon khay mất hẳn sau khi Explorer (khởi) động lại.
        foreach (uint m in (ReadOnlySpan<uint>)[CoreMessages.Reload, CoreMessages.Suspend, CoreMessages.OpenSettings, _taskbarCreated])
            PInvoke.ChangeWindowMessageFilterEx(_hwnd, m, WINDOW_MESSAGE_FILTER_ACTION.MSGFLT_ALLOW, null);
        InstallHook();
        _fgHook = PInvoke.SetWinEventHook(PInvoke.EVENT_SYSTEM_FOREGROUND, PInvoke.EVENT_SYSTEM_FOREGROUND,
            HINSTANCE.Null, &OnForegroundChanged, 0, 0, PInvoke.WINEVENT_OUTOFCONTEXT);
        // Hộp thoại UAC (secure desktop) không gửi WTS_SESSION_LOCK - bắt đổi desktop riêng.
        _deskHook = PInvoke.SetWinEventHook(PInvoke.EVENT_SYSTEM_DESKTOPSWITCH, PInvoke.EVENT_SYSTEM_DESKTOPSWITCH,
            HINSTANCE.Null, &OnDesktopSwitch, 0, 0, PInvoke.WINEVENT_OUTOFCONTEXT);
        PInvoke.WTSRegisterSessionNotification(_hwnd, PInvoke.NOTIFY_FOR_THIS_SESSION);
        PInvoke.SetTimer(_hwnd, TimerWatchdog, 3000, null);
        EvaluateForeground(PInvoke.GetForegroundWindow());
        SyncPointer();

        new Thread(MoveTickLoop) { IsBackground = true, Name = "move-tick" }.Start();

        MSG msg;
        while (PInvoke.GetMessage(&msg, HWND.Null, 0, 0) > 0)
        {
            PInvoke.TranslateMessage(&msg);
            PInvoke.DispatchMessage(&msg);
            bool acted = Output.Pending;
            Output.Flush();
            _flushPosted = false;
            if (acted) PointerOverlay.Follow();
        }

        Shutdown();
        return 0;
    }

    /// <summary>Cửa sổ lõi còn trả lời. Một bản treo (zombie) vẫn để lại cửa sổ cùng lớp tới khi khởi động lại máy.</summary>
    private static HWND FindLiveCore(out bool anyWindow)
    {
        anyWindow = false;
        HWND h = HWND.Null;
        fixed (char* cls = CoreMessages.WindowClass)
            while (!(h = PInvoke.FindWindowEx(HWND.Null, h, cls, null)).IsNull)
            {
                anyWindow = true;
                if (Responds(h)) return h;
            }
        return HWND.Null;
    }

    private static bool Responds(HWND hwnd)
    {
        nuint result;
        return PInvoke.SendMessageTimeout(hwnd, PInvoke.WM_NULL, 0, 0,
            SEND_MESSAGE_TIMEOUT_FLAGS.SMTO_ABORTIFHUNG, 1000, &result) != 0;
    }

    // ───────────────────────── Hook bàn phím ─────────────────────────

    private static void InstallHook()
    {
        if (!_hook.IsNull) return;
        _hook = PInvoke.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_KEYBOARD_LL, &KeyboardProc,
            (HINSTANCE)PInvoke.GetModuleHandle((PCWSTR)null).Value, 0);
        _lastHookTick = Environment.TickCount64;
        _engine.ResetKeyState();
    }

    private static void UninstallHook()
    {
        if (_hook.IsNull) return;
        PInvoke.UnhookWindowsHookEx(_hook);
        _hook = HHOOK.Null;
        _engine.ReleaseAll();
    }

    /// <summary>
    /// Chạy cho MỌI phím của hệ thống. Không cấp phát, không I/O: chỉ tra bảng trong engine.
    /// Mọi nhánh phải kết thúc bằng CallNextHookEx trừ khi chủ động nuốt phím.
    /// </summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static LRESULT KeyboardProc(int code, WPARAM wParam, LPARAM lParam)
    {
        if (code >= 0)
        {
            try
            {
                var info = (KBDLLHOOKSTRUCT*)lParam.Value;
                _lastHookTick = Environment.TickCount64;
                // Phím do phần mềm khác bơm vào (Parsec, AnyDesk, bàn phím ảo, AutoHotkey...): mặc định nhận - người dùng
                // điều khiển máy qua Parsec thì MỌI phím đều mang cờ này. Tắt được trong cài đặt.
                if (AcceptInjected || _engine.Config.AcceptInjectedKeys || (info->flags & KBDLLHOOKSTRUCT_FLAGS.LLKHF_INJECTED) == 0)
                {
                    uint msg = (uint)wParam.Value;
                    bool down = msg is PInvoke.WM_KEYDOWN or PInvoke.WM_SYSKEYDOWN;
                    int vk = _engine.KeyFor((int)info->vkCode, (info->flags & KBDLLHOOKSTRUCT_FLAGS.LLKHF_EXTENDED) != 0);
                    bool swallow = _engine.OnKey(vk, down, _lastHookTick);
                    // Không SendInput ở đây: hook có thể đang chạy lồng trong SendInput của chính thread này.
                    if (Output.Pending && !_flushPosted)
                    {
                        _flushPosted = true;
                        PInvoke.PostMessage(_hwnd, FlushMsg, 0, 0);
                    }
                    SyncMoveTimer();
                    if (swallow) return (LRESULT)1;
                }
            }
            catch
            {
                // Ngoại lệ thoát khỏi UnmanagedCallersOnly là giết tiến trình - nuốt và cho phím đi tiếp.
            }
        }
        return PInvoke.CallNextHookEx(HHOOK.Null, code, wParam, lParam);
    }

    private static void SyncMoveTimer()
    {
        bool need = _engine.NeedsTick;
        if (need == _moveTimerOn) return;
        _moveTimerOn = need;
        if (need) Moving.Set();
        else Moving.Reset();
    }

    /// <summary>
    /// Nhịp di chuyển 4 ms (250 lần/giây) bằng waitable timer độ phân giải cao. SetTimer chỉ được ~15,6 ms: game 60
    /// khung/giây khi nhận 0 bước, khi nhận 2 bước ⇒ camera giật cục. Tick tính theo thời gian thực nên nhịp lệch không sao.
    /// Thread riêng chỉ ĐẾM NHỊP rồi PostMessage; engine vẫn chạy trên thread chính. Không chờ timer ngay trên thread chính
    /// bằng MsgWaitForMultipleObjects: nó không phục vụ lời gọi hook bàn phím LL ⇒ phím trễ tới 300 ms (đã đo).
    /// </summary>
    private const long MoveTickHns = -40_000; // âm = tương đối, đơn vị 100 ns
    private const uint TickMsg = 0x8000 + 0x21;
    private static HANDLE _moveTimer;
    private static readonly ManualResetEventSlim Moving = new(false);
    private static volatile bool _tickPosted;

    private static void MoveTickLoop()
    {
        long due = MoveTickHns;
        while (true)
        {
            Moving.Wait();
            if (_moveTimer.IsNull || !PInvoke.SetWaitableTimer(_moveTimer, &due, 0, null, null, false)) Thread.Sleep(4);
            else PInvoke.WaitForSingleObject(_moveTimer, PInvoke.INFINITE);
            // Một nhịp đang chờ trong hàng là đủ - thread chính bận thì không dồn thêm.
            if (Moving.IsSet && !_tickPosted)
            {
                _tickPosted = true;
                PInvoke.PostMessage(_hwnd, TickMsg, 0, 0);
            }
        }
    }

    private static HANDLE CreateMoveTimer()
    {
        const uint TimerAllAccess = 0x1F0003, HighResolution = 0x2; // CREATE_WAITABLE_TIMER_HIGH_RESOLUTION: Win10 1803+
        var t = PInvoke.CreateWaitableTimerEx((Windows.Win32.Security.SECURITY_ATTRIBUTES*)null, default(PCWSTR), HighResolution, TimerAllAccess);
        return t.IsNull ? PInvoke.CreateWaitableTimerEx((Windows.Win32.Security.SECURITY_ATTRIBUTES*)null, default(PCWSTR), 0, TimerAllAccess) : t;
    }

    /// <summary>
    /// Windows gỡ hook LL im lặng nếu callback từng quá hạn. Dấu hiệu: hệ thống có input mới hơn
    /// lần cuối hook được gọi khá lâu ⇒ cài lại. Báo động giả (do chuột thật) chỉ tốn một lần cài lại.
    /// </summary>
    private static void Watchdog()
    {
        SyncNumLock(); // NumLock đổi lúc hook chưa thấy (phím bơm vào bị lọc, app tự đổi đèn)
        if (_hook.IsNull) return;
        var lii = new LASTINPUTINFO { cbSize = (uint)sizeof(LASTINPUTINFO) };
        if (!PInvoke.GetLastInputInfo(ref lii)) return;
        long lastInput = Environment.TickCount64 - (uint)(Environment.TickCount - (int)lii.dwTime);
        if (lastInput - _lastHookTick < 2000) return;
        PInvoke.UnhookWindowsHookEx(_hook);
        _hook = HHOOK.Null;
        InstallHook();
    }

    /// <summary>Chế độ NumLock: engine đi theo trạng thái NumLock thật (tắt = chế độ chuột).</summary>
    private static void SyncNumLock()
    {
        if (_engine.Config.ToggleMode == ToggleMode.NumLock)
            _engine.SetEnabled((PInvoke.GetKeyState(0x90 /* VK_NUMLOCK */) & 1) == 0);
    }

    /// <summary>Bấm icon khay / menu. Chế độ NumLock thì bấm hộ phím NumLock - đèn, số và chuột luôn khớp nhau.</summary>
    private static void ToggleMouseMode()
    {
        if (_engine.Config.ToggleMode != ToggleMode.NumLock) { _engine.SetEnabled(!_engine.Enabled); return; }
        INPUT* k = stackalloc INPUT[2];
        for (int i = 0; i < 2; i++)
        {
            k[i] = default;
            k[i].type = INPUT_TYPE.INPUT_KEYBOARD;
            k[i].Anonymous.ki.wVk = (VIRTUAL_KEY)0x90;
            k[i].Anonymous.ki.dwExtraInfo = CoreMessages.InjectTagCore;
            k[i].Anonymous.ki.dwFlags = KEYBD_EVENT_FLAGS.KEYEVENTF_EXTENDEDKEY | (i == 1 ? KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP : 0);
        }
        PInvoke.SendInput(2, k, sizeof(INPUT)); // hook thấy ngay trong lúc gửi; bị lọc thì Watchdog bắt lại
    }

    // ───────────────────────── Chống xung đột ─────────────────────────

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void OnForegroundChanged(HWINEVENTHOOK hook, uint evt, HWND hwnd, int idObject, int idChild,
        uint thread, uint time)
    {
        try
        {
            EvaluateForeground(hwnd);
            Output.Flush(); // thả nút khi tạm dừng - callback này chạy trong GetMessage, ngoài vòng gửi
            // Game thường kích hoạt cửa sổ trước rồi mới chuyển toàn màn hình ⇒ xét lại sau khi nó ổn định.
            PInvoke.SetTimer(_hwnd, TimerRecheck, 700, null);
        }
        catch { }
    }

    private static void EvaluateForeground(HWND hwnd)
    {
        // Cửa sổ mới (thường là game vừa mở cùng anti-cheat) ⇒ không tin kết quả dò anti-cheat cũ.
        if (hwnd != _lastForegroundHwnd) { _lastForegroundHwnd = hwnd; _antiCheatCheckedAt = -100_000; }
        _foreground = ProcessNameOf(hwnd);
        var fg = new ForegroundInfo(_foreground, IsFullscreen(hwnd));
        var reason = ConflictGuard.Evaluate(_engine.Config, fg, _antiCheatProcesses, AntiCheatRunning);
        // UIPI: lõi quyền thường không nhận phím / không SendInput được vào cửa sổ chạy quyền admin (nhiều game).
        if (reason == PauseReason.None && !SelfElevated && IsElevated(WindowPid(hwnd))) reason = PauseReason.NeedsAdmin;
        Output.Relative = ConflictGuard.UseRelativeMove(_engine.Config, _foreground);
        Output.CameraScale = _engine.Config.CameraSpeedPercent / 100.0;
        bool exclusive = PInvoke.SHQueryUserNotificationState(out var qs).Succeeded
            && qs == QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN;
        if (exclusive != _exclusiveFullscreen) { _exclusiveFullscreen = exclusive; SyncPointer(); }

        if (reason == _pause) return;
        _pause = reason;
        _engine.SetPaused(reason != PauseReason.None);
        // Anti-cheat: gỡ hẳn hook - không còn gì của app này trên đường đi của phím.
        if (reason == PauseReason.AntiCheat) UninstallHook();
        else InstallHook();
        if (_engine.Config.Beep && _engine.Enabled) PInvoke.MessageBeep(reason == PauseReason.None ? MESSAGEBOX_STYLE.MB_ICONASTERISK : MESSAGEBOX_STYLE.MB_ICONHAND);
        SyncMoveTimer();
        UpdateTray();
        SyncPointer();
    }

    internal static readonly bool SelfElevated = IsElevated(PInvoke.GetCurrentProcessId());

    internal static uint WindowPid(HWND hwnd)
    {
        uint pid = 0;
        if (!hwnd.IsNull) PInvoke.GetWindowThreadProcessId(hwnd, &pid);
        return pid;
    }

    /// <summary>Tiến trình chạy quyền admin. Không đọc được (tiến trình hệ thống được bảo vệ) ⇒ coi như không.</summary>
    internal static bool IsElevated(uint pid)
    {
        if (pid == 0) return false;
        var h = PInvoke.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h.IsNull) return false;
        HANDLE token = default;
        try
        {
            if (!PInvoke.OpenProcessToken(h, TOKEN_ACCESS_MASK.TOKEN_QUERY, &token)) return false;
            TOKEN_ELEVATION e;
            uint len;
            return PInvoke.GetTokenInformation(token, TOKEN_INFORMATION_CLASS.TokenElevation, &e, (uint)sizeof(TOKEN_ELEVATION), &len)
                && e.TokenIsElevated != 0;
        }
        finally
        {
            if (!token.IsNull) PInvoke.CloseHandle(token);
            PInvoke.CloseHandle(h);
        }
    }

    private static void RunElevated()
    {
        // Có tác vụ "Khởi động cùng Windows với quyền admin" ⇒ chạy nó, không hiện UAC; không thì hỏi UAC.
        // Bản admin vừa lên tự đóng bản này (xem Main).
        try
        {
            using var task = Process.Start(new ProcessStartInfo("schtasks.exe", "/Run /TN \"WWKeyMouse\"")
                { CreateNoWindow = true, UseShellExecute = false });
            if (task is not null && task.WaitForExit(5000) && task.ExitCode == 0) return;
        }
        catch { }
        try { Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { } // bấm "No" ở hộp thoại UAC
    }

    private static string ProcessNameOf(HWND hwnd)
    {
        if (hwnd.IsNull) return "";
        uint pid;
        PInvoke.GetWindowThreadProcessId(hwnd, &pid);
        if (pid == 0) return "";
        var h = PInvoke.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h.IsNull) return "";
        try
        {
            char* buf = stackalloc char[520];
            uint size = 520;
            if (!PInvoke.QueryFullProcessImageName(h, PROCESS_NAME_FORMAT.PROCESS_NAME_WIN32, buf, &size)) return "";
            return ConflictGuard.NormalizeName(new string(buf, 0, (int)size));
        }
        finally { PInvoke.CloseHandle(h); }
    }

    /// <summary>Cửa sổ phủ kín màn hình của nó (game, video F11) - không tính desktop và thanh tác vụ.</summary>
    private static bool IsFullscreen(HWND hwnd)
    {
        if (PInvoke.SHQueryUserNotificationState(out var state).Succeeded
            && state == QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN)
            return true;
        if (hwnd.IsNull) return false;

        char* cls = stackalloc char[64];
        int n = PInvoke.GetClassName(hwnd, cls, 64);
        var name = new ReadOnlySpan<char>(cls, n);
        if (name is "Progman" or "WorkerW" or "Shell_TrayWnd") return false;

        if (!PInvoke.GetWindowRect(hwnd, out var r)) return false;
        var mon = PInvoke.MonitorFromWindow(hwnd, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        var mi = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
        if (!PInvoke.GetMonitorInfo(mon, &mi)) return false;
        return r.left <= mi.rcMonitor.left && r.top <= mi.rcMonitor.top
            && r.right >= mi.rcMonitor.right && r.bottom >= mi.rcMonitor.bottom;
    }

    private static void LoadAntiCheatSignatures()
    {
        try
        {
            using var s = typeof(Program).Assembly.GetManifestResourceStream("anticheat-signatures.json");
            if (s is null) return;
            var file = JsonSerializer.Deserialize(s, ConfigJsonContext.Default.AntiCheatSignatureFile);
            if (file is null) return;
            _antiCheatProcesses = file.Signatures.SelectMany(s => s.ProcessNames).Select(ConflictGuard.NormalizeName).ToHashSet();
            _antiCheatServices = file.Signatures.SelectMany(s => s.ServiceNames).ToList();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
    }

    /// <summary>Có tiến trình/dịch vụ anti-cheat đang chạy không. Tốn kém nên nhớ kết quả 10 giây.</summary>
    private static bool AntiCheatRunning()
    {
        long now = Environment.TickCount64;
        if (now - _antiCheatCheckedAt < 10_000) return _antiCheatCached;
        _antiCheatCheckedAt = now;
        _antiCheatCached = AnyAntiCheatProcess() || AnyAntiCheatService();
        return _antiCheatCached;
    }

    private static bool AnyAntiCheatProcess()
    {
        if (_antiCheatProcesses.Count == 0) return false;
        bool found = false;
        foreach (var p in Process.GetProcesses())
        {
            if (!found && _antiCheatProcesses.Contains(p.ProcessName.ToLowerInvariant())) found = true;
            p.Dispose();
        }
        return found;
    }

    private static bool AnyAntiCheatService()
    {
        var scm = PInvoke.OpenSCManager((PCWSTR)null, (PCWSTR)null, PInvoke.SC_MANAGER_CONNECT);
        if (scm.IsNull) return false;
        try
        {
            foreach (var name in _antiCheatServices)
            {
                SC_HANDLE svc;
                fixed (char* n = name) svc = PInvoke.OpenService(scm, n, 0x0004 /* SERVICE_QUERY_STATUS */);
                if (svc.IsNull) continue;
                SERVICE_STATUS st;
                bool running = PInvoke.QueryServiceStatus(svc, &st) && st.dwCurrentState == SERVICE_STATUS_CURRENT_STATE.SERVICE_RUNNING;
                PInvoke.CloseServiceHandle(svc);
                if (running) return true;
            }
            return false;
        }
        finally { PInvoke.CloseServiceHandle(scm); }
    }

    // ───────────────────────── Cửa sổ ẩn + khay ─────────────────────────

    private static bool CreateWindow()
    {
        var hInst = (HINSTANCE)PInvoke.GetModuleHandle((PCWSTR)null).Value;
        fixed (char* cls = CoreMessages.WindowClass)
        fixed (char* title = "WWKeyMouse")
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                lpfnWndProc = &WndProc,
                hInstance = hInst,
                lpszClassName = cls,
            };
            if (PInvoke.RegisterClassEx(&wc) == 0) return false;
            // Cửa sổ thường (ẩn) chứ không phải message-only: chỉ cửa sổ top-level mới nhận "TaskbarCreated".
            _hwnd = PInvoke.CreateWindowEx(0, cls, title, WINDOW_STYLE.WS_OVERLAPPED, 0, 0, 0, 0,
                HWND.Null, HMENU.Null, hInst, null);
        }
        fixed (char* tc = "TaskbarCreated") _taskbarCreated = PInvoke.RegisterWindowMessage(tc);
        return !_hwnd.IsNull;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static LRESULT WndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        try
        {
            switch (msg)
            {
                case PInvoke.WM_TIMER when wParam.Value == TimerWatchdog:
                    Watchdog();
                    if (!_trayAdded) AddTrayIcon();
                    EvaluateForeground(PInvoke.GetForegroundWindow()); // bắt cả Alt+Enter / F11 giữa chừng
                    return (LRESULT)0;
                case PInvoke.WM_TIMER when wParam.Value == PointerOverlay.Timer:
                    PointerOverlay.OnTimer();
                    return (LRESULT)0;
                case PInvoke.WM_TIMER when wParam.Value == TimerRecheck:
                    PInvoke.KillTimer(_hwnd, TimerRecheck);
                    EvaluateForeground(PInvoke.GetForegroundWindow());
                    return (LRESULT)0;
                case CoreMessages.Tray:
                    OnTray((uint)(lParam.Value & 0xFFFF));
                    return (LRESULT)0;
                case CoreMessages.State:
                    OnState((EngineEvent)(int)wParam.Value);
                    return (LRESULT)0;
                case CoreMessages.Reload:
                    _engine.Configure(ConfigStore.LoadOrDefault());
                    SyncNumLock();
                    _pause = (PauseReason)(-1); // ép đánh giá lại với danh sách app mới
                    EvaluateForeground(PInvoke.GetForegroundWindow());
                    SyncPointer();
                    UpdateTray();
                    return (LRESULT)0;
                case CoreMessages.Suspend:
                    _engine.SetSuspended(wParam.Value != 0);
                    SyncPointer();
                    SyncMoveTimer();
                    return (LRESULT)0;
                case CoreMessages.OpenSettings:
                    OpenSettings();
                    return (LRESULT)0;
                case PInvoke.WM_COMMAND:
                    OnMenu((int)(wParam.Value & 0xFFFF));
                    return (LRESULT)0;
                case PInvoke.WM_WTSSESSION_CHANGE:
                    // Khoá máy/đổi phiên: key up có thể lọt mất ⇒ thả hết, quên trạng thái phím.
                    _engine.ResetKeyState();
                    SyncMoveTimer();
                    if (wParam.Value is 7 /* WTS_SESSION_LOCK */ or 8 /* WTS_SESSION_UNLOCK */) _locked = wParam.Value == 7;
                    SyncPointer();
                    return (LRESULT)0;
                case TickMsg:
                    _tickPosted = false;
                    _engine.Tick(Environment.TickCount64);
                    SyncMoveTimer();
                    return (LRESULT)0;
                case FlushMsg:
                    return (LRESULT)0; // vòng thông điệp gửi hàng đợi ngay sau khi dispatch
                case PInvoke.WM_DESTROY:
                    PInvoke.PostQuitMessage(0);
                    return (LRESULT)0;
            }
            if (msg == _taskbarCreated && msg != 0) AddTrayIcon(); // Explorer khởi động lại
        }
        catch { }
        return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private static void OnState(EngineEvent e)
    {
        if (_engine.Config.Beep)
            PInvoke.MessageBeep(e switch
            {
                EngineEvent.Enabled => MESSAGEBOX_STYLE.MB_ICONASTERISK,
                EngineEvent.Disabled => MESSAGEBOX_STYLE.MB_ICONHAND,
                _ => MESSAGEBOX_STYLE.MB_OK,
            });
        SyncMoveTimer();
        UpdateTray();
        SyncPointer();
    }

    /// <summary>
    /// Một con trỏ qua Parsec: bật khi chế độ chuột đang chạy thật (không tắt, không tạm dừng, không đang gán phím).
    /// Con trỏ hệ thống trong suốt áp cho cả máy, mà lớp vẽ chỉ hiện trên desktop của người dùng và trên cửa sổ thường
    /// ⇒ khoá máy / UAC / màn hình đăng nhập và game toàn màn hình độc quyền phải dùng con trỏ thật, không thì vô hình.
    /// </summary>
    private static void SyncPointer()
    {
        if (_engine.Config.ShowPointer && _engine.Enabled && !_engine.Paused && !_engine.Suspended
            && !_locked && OnUserDesktop() && !_exclusiveFullscreen) PointerOverlay.Show();
        else PointerOverlay.Hide();
        SetMouseVanishSuppressed(_engine.Config.ShowPointer);
    }

    private static bool _locked, _exclusiveFullscreen;

    /// <summary>Desktop đang nhận phím/chuột là của người dùng. Màn hình khoá/UAC (Winlogon, secure desktop) ⇒ không mở được.</summary>
    private static bool OnUserDesktop()
    {
        var d = PInvoke.OpenInputDesktop(0, false, Windows.Win32.System.StationsAndDesktops.DESKTOP_ACCESS_FLAGS.DESKTOP_READOBJECTS);
        if (d.IsNull) return false;
        PInvoke.CloseDesktop(d);
        return true;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void OnDesktopSwitch(HWINEVENTHOOK hook, uint evt, HWND hwnd, int idObject, int idChild, uint thread, uint time)
    {
        try { SyncPointer(); } catch { }
    }

    private static bool _vanishSuppressed;

    /// <summary>
    /// "Ẩn con trỏ khi gõ" của Windows: gõ phím xong là con trỏ bị ẩn (CURSOR_SHOWING = 0) tới lần di chuột sau. Qua Parsec,
    /// con trỏ máy chủ ẩn ⇒ phía khách chuyển chuột tương đối (khoá chuột trong khung hình, không bấm được nút nổi của
    /// Parsec). Tắt trong phiên khi bật tuỳ chọn Parsec - không ghi registry; lõi thoát thì trả lại.
    /// </summary>
    private static void SetMouseVanishSuppressed(bool suppress)
    {
        if (suppress == _vanishSuppressed) return;
        if (suppress)
        {
            int on = 0;
            if (!PInvoke.SystemParametersInfo(SYSTEM_PARAMETERS_INFO_ACTION.SPI_GETMOUSEVANISH, 0, &on, 0) || on == 0) return;
            if (PInvoke.SystemParametersInfo(SYSTEM_PARAMETERS_INFO_ACTION.SPI_SETMOUSEVANISH, 0, null, SYSTEM_PARAMETERS_INFO_UPDATE_FLAGS.SPIF_SENDCHANGE))
                _vanishSuppressed = true;
        }
        else
        {
            _vanishSuppressed = false;
            PInvoke.SystemParametersInfo(SYSTEM_PARAMETERS_INFO_ACTION.SPI_SETMOUSEVANISH, 0, (void*)1, SYSTEM_PARAMETERS_INFO_UPDATE_FLAGS.SPIF_SENDCHANGE);
        }
    }

    private static void OnTray(uint evt)
    {
        switch (evt)
        {
            case PInvoke.NIN_SELECT or NIN_KEYSELECT:
                // Bấm icon (hoặc Enter/Space trên icon) = bật/tắt nhanh chế độ chuột; cài đặt ở menu chuột phải.
                // Enter trên icon có thể bắn NIN_KEYSELECT hai lần liền ⇒ bỏ lần lặp, kẻo bật rồi tắt ngay.
                long now = Environment.TickCount64;
                if (now - _lastTrayToggle < 400) break;
                _lastTrayToggle = now;
                ToggleMouseMode();
                break;
            case PInvoke.WM_CONTEXTMENU:
                ShowMenu();
                break;
        }
    }

    private static void ShowMenu()
    {
        var menu = PInvoke.CreatePopupMenu();
        fixed (char* t1 = _engine.Enabled ? "&Tắt chế độ chuột" : "&Bật chế độ chuột")
        fixed (char* t2 = "&Cài đặt...")
        fixed (char* t3 = "T&hoát")
        fixed (char* t4 = "Chạy với &quyền admin (điều khiển game/app admin)")
        fixed (char* t5 = "Con trỏ &vẽ cho Parsec")
        {
            PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_STRING, MenuToggle, t1);
            PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_STRING | (_engine.Config.ShowPointer ? MENU_ITEM_FLAGS.MF_CHECKED : 0), MenuPointer, t5);
            PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_STRING, MenuSettings, t2);
            if (!SelfElevated) PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_STRING, MenuElevate, t4);
            PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_SEPARATOR, 0, (char*)null);
            PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_STRING, MenuExit, t3);
        }
        PInvoke.GetCursorPos(out var p);
        // Không SetForegroundWindow thì menu không đóng khi bấm ra ngoài / không nhận phím.
        PInvoke.SetForegroundWindow(_hwnd);
        PInvoke.TrackPopupMenu(menu, TRACK_POPUP_MENU_FLAGS.TPM_RIGHTBUTTON, p.X, p.Y, 0, _hwnd, (RECT*)null);
        PInvoke.DestroyMenu(menu);
    }

    private static void OnMenu(int id)
    {
        switch (id)
        {
            case MenuToggle: ToggleMouseMode(); break;
            case MenuSettings: OpenSettings(); break;
            case MenuExit: PInvoke.DestroyWindow(_hwnd); break;
            case MenuElevate: RunElevated(); break;
            case MenuPointer:
                // Tắt = dùng con trỏ thật của Windows (mượt như chuột thật, nhưng qua Parsec không thấy nó di bằng phím).
                var c = _engine.Config.Clone();
                c.ShowPointer = !c.ShowPointer;
                ConfigStore.Save(c);
                _engine.Configure(c);
                SyncPointer();
                break;
        }
    }

    /// <summary>
    /// Settings nằm cạnh lõi. Lõi KHÔNG nhúng rồi giải nén exe khác: "exe ghi ra exe rồi chạy nó" là dấu hiệu
    /// dropper mà phần mềm diệt virus soi mạnh nhất.
    /// </summary>
    private static void OpenSettings()
    {
        string exe = Path.Combine(AppContext.BaseDirectory, CoreMessages.SettingsExe);
        if (!File.Exists(exe)) return;
        // --core: Settings cần biết exe lõi để ghi tự khởi động.
        try { Process.Start(new ProcessStartInfo(exe, $"--core \"{Environment.ProcessPath}\"") { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { }
    }

    private static NOTIFYICONDATAW TrayData()
    {
        var nid = new NOTIFYICONDATAW
        {
            cbSize = (uint)sizeof(NOTIFYICONDATAW),
            hWnd = _hwnd,
            uID = TrayId,
            uFlags = NOTIFY_ICON_DATA_FLAGS.NIF_MESSAGE | NOTIFY_ICON_DATA_FLAGS.NIF_ICON | NOTIFY_ICON_DATA_FLAGS.NIF_TIP
                     | NOTIFY_ICON_DATA_FLAGS.NIF_SHOWTIP,
            uCallbackMessage = CoreMessages.Tray,
        };
        bool paused = _engine.Paused || _engine.Suspended;
        nid.hIcon = !_engine.Enabled ? _iconOff : paused ? _iconPaused : _iconOn;

        string tip = !_engine.Enabled ? "WWKeyMouse: chế độ chuột TẮT"
            : _engine.Suspended ? "WWKeyMouse: tạm ngừng (đang gán phím)"
            : _engine.Paused ? "WWKeyMouse: tạm dừng - " + ConflictGuard.Describe(_pause)
            : _engine.CurrentLayer == Layer.Click ? "WWKeyMouse: BẬT (lớp Click)" : "WWKeyMouse: BẬT";
        tip += "\nBấm: bật/tắt · Chuột phải: menu";
        tip.AsSpan(0, Math.Min(tip.Length, 127)).CopyTo(nid.szTip.AsSpan());
        return nid;
    }

    /// <summary>
    /// Icon đang nằm trên khay. Lõi chạy lúc đăng nhập (tác vụ admin) hay khởi động TRƯỚC thanh tác vụ: NIM_ADD
    /// thất bại, nên watchdog thử lại tới khi được.
    /// </summary>
    private static bool _trayAdded;

    private static void AddTrayIcon()
    {
        var nid = TrayData();
        // Đã có sẵn (TaskbarCreated tới mà icon chưa mất) thì NIM_ADD báo lỗi nhưng NIM_MODIFY thành công.
        _trayAdded = PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_ADD, &nid)
            || PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_MODIFY, &nid);
        if (!_trayAdded) return;
        nid.Anonymous.uVersion = PInvoke.NOTIFYICON_VERSION_4;
        PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_SETVERSION, &nid);
    }

    private static void UpdateTray()
    {
        var nid = TrayData();
        if (!PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_MODIFY, &nid)) _trayAdded = false;
    }

    /// <summary>Icon khay theo DPI hiện tại, vẽ từ IconArt - không cần tệp tài nguyên đi kèm.</summary>
    private static void CreateIcons()
    {
        int size = Math.Max(16, PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXSMICON));
        _iconOn = MakeIcon(size, IconState.On);
        _iconOff = MakeIcon(size, IconState.Off);
        _iconPaused = MakeIcon(size, IconState.Paused);
    }

    private static HICON MakeIcon(int size, IconState state)
    {
        var color = IconArt.Render(size, state);
        int stride = ((size + 15) / 16) * 2; // mặt nạ AND 1bpp, mỗi dòng căn theo WORD
        var and = new byte[stride * size];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
                if (color[y * size + x] >> 24 == 0) and[y * stride + x / 8] |= (byte)(0x80 >> (x % 8));
        fixed (uint* xor = color)
        fixed (byte* a = and)
            return PInvoke.CreateIcon(HINSTANCE.Null, size, size, 1, 32, a, (byte*)xor);
    }

    private static void Shutdown()
    {
        PointerOverlay.Hide(); // trả con trỏ hệ thống
        SetMouseVanishSuppressed(false);
        UninstallHook();
        Output.Flush();
        if (!_fgHook.IsNull) PInvoke.UnhookWinEvent(_fgHook);
        if (!_deskHook.IsNull) PInvoke.UnhookWinEvent(_deskHook);
        var nid = TrayData();
        PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_DELETE, &nid);
        PInvoke.DestroyIcon(_iconOn);
        PInvoke.DestroyIcon(_iconOff);
        PInvoke.DestroyIcon(_iconPaused);
    }
}
