using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Win32;

namespace WWKeyMouse.Settings;

/// <summary>Một dòng nhật ký. Di chuột liên tục từ cùng nguồn được gộp vào một dòng (đếm + tổng quãng).</summary>
public sealed partial class InputEntry : ObservableObject
{
    public required DateTime Time { get; init; }
    public required string Kind { get; init; }
    public required string Source { get; init; }
    public required string App { get; init; }
    [ObservableProperty] private string _detail = "";

    internal int Count, Dx, Dy;
    internal DateTime Last;
    internal bool Absolute;
}

/// <summary>
/// Tab "Theo dõi": ai đang tác động vào chuột/bàn phím. Dùng Raw Input (RIDEV_INPUTSINK) - không cài hook nên không
/// làm trễ phím/chuột của máy, và chỉ chạy khi người dùng bấm Bắt đầu.
/// Windows KHÔNG cho biết tiến trình nào bơm input; phân biệt được: thiết bị thật (tên thiết bị, kể cả thiết bị ảo
/// của Parsec), phần mềm bơm vào (SendInput - hDevice = 0) kèm mã dwExtraInfo của nó (WWKeyMouse tự đóng mã riêng),
/// và con trỏ bị dời mà không có sự kiện input nào (app gọi SetCursorPos).
/// </summary>
public sealed partial class InputMonitor : ObservableObject
{
    private const int MaxEntries = 3000;
    private static readonly TimeSpan MergeWindow = TimeSpan.FromMilliseconds(400);

    /// <summary>Công cụ hay chen vào chuột/phím (bộ gõ, điều khiển từ xa, remap). Tên tiến trình, chữ thường.</summary>
    private static readonly (string Process, string Label)[] KnownTools =
    [
        ("evkey64", "EVKey (bộ gõ - gõ lại chữ bằng phím bơm vào)"), ("evkey", "EVKey (bộ gõ)"),
        ("unikeynt", "Unikey (bộ gõ)"), ("unikey", "Unikey (bộ gõ)"), ("openkey", "OpenKey (bộ gõ)"),
        ("parsecd", "Parsec (điều khiển từ xa)"), ("anydesk", "AnyDesk"), ("teamviewer", "TeamViewer"),
        ("rustdesk", "RustDesk"), ("sunshine", "Sunshine"), ("autohotkey", "AutoHotkey"), ("autohotkey64", "AutoHotkey"),
        ("autohotkeyu64", "AutoHotkey"), ("powertoys.keyboardmanagerengine", "PowerToys Keyboard Manager"),
        ("xmousebuttoncontrol", "X-Mouse Button Control"), ("wwkeymouse", "WWKeyMouse (lõi)"),
    ];

    public ObservableCollection<InputEntry> Entries { get; } = [];
    public ObservableCollection<string> Tools { get; } = [];
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private string _summary = "Chưa theo dõi.";

    private readonly Dictionary<string, int> _counts = [];
    private readonly Dictionary<nint, string> _deviceNames = [];
    private readonly Dictionary<uint, string> _appNames = [];
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private HwndSource? _source;
    private InputEntry? _lastMove;
    private DateTime _lastMouseInput;
    private POINT _lastPos;

    public InputMonitor() => _poll.Tick += (_, _) => PollCursor();

    public void Start(HwndSource source)
    {
        if (IsRunning) return;
        _source = source;
        var devs = new RAWINPUTDEVICE[]
        {
            new() { UsagePage = 1, Usage = 2, Flags = RIDEV_INPUTSINK, Target = source.Handle }, // chuột
            new() { UsagePage = 1, Usage = 6, Flags = RIDEV_INPUTSINK, Target = source.Handle }, // bàn phím
        };
        if (!RegisterRawInputDevices(devs, (uint)devs.Length, (uint)Marshal.SizeOf<RAWINPUTDEVICE>()))
        {
            Summary = $"Không đăng ký được Raw Input (lỗi {Marshal.GetLastWin32Error()}).";
            return;
        }
        source.AddHook(WndProc);
        GetCursorPos(out _lastPos);
        _poll.Start();
        IsRunning = true;
        RefreshTools();
        UpdateSummary();
    }

    public void Stop()
    {
        if (!IsRunning) return;
        var devs = new RAWINPUTDEVICE[]
        {
            new() { UsagePage = 1, Usage = 2, Flags = RIDEV_REMOVE },
            new() { UsagePage = 1, Usage = 6, Flags = RIDEV_REMOVE },
        };
        RegisterRawInputDevices(devs, (uint)devs.Length, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
        _source?.RemoveHook(WndProc);
        _poll.Stop();
        IsRunning = false;
        _lastMove = null;
        UpdateSummary();
    }

    public void Clear()
    {
        Entries.Clear();
        _counts.Clear();
        _lastMove = null;
        UpdateSummary();
    }

    public void RefreshTools()
    {
        Tools.Clear();
        var seen = new HashSet<string>();
        foreach (var p in Process.GetProcesses())
        {
            string name = p.ProcessName.ToLowerInvariant();
            p.Dispose();
            if (name.StartsWith("wwkeymouse", StringComparison.Ordinal) && name != "wwkeymouse.settings") name = "wwkeymouse";
            foreach (var (proc, label) in KnownTools)
                if (name == proc && seen.Add(label)) Tools.Add(label);
        }
        if (Tools.Count == 0) Tools.Add("(không thấy công cụ quen thuộc nào)");
    }

    public void Export(string path)
    {
        var sb = new StringBuilder("Giờ\tLoại\tNguồn\tChi tiết\tApp trên cùng\r\n");
        foreach (var e in Entries.Reverse())
            sb.Append($"{e.Time:HH:mm:ss.fff}\t{e.Kind}\t{e.Source}\t{e.Detail}\t{e.App}\r\n");
        sb.Append("\r\nCông cụ đang chạy: ").Append(string.Join("; ", Tools)).Append("\r\n").Append(Summary).Append("\r\n");
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
    }

    // ── Raw Input ──

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WM_INPUT) { try { OnRawInput(lParam); } catch { } }
        return 0; // để DefWindowProc dọn bộ đệm WM_INPUT
    }

    private unsafe void OnRawInput(nint hRaw)
    {
        const int Header = 24; // RAWINPUTHEADER trên x64
        byte* buf = stackalloc byte[64];
        uint size = 64;
        if (GetRawInputData(hRaw, RID_INPUT, buf, ref size, Header) == unchecked((uint)-1)) return;
        uint type = *(uint*)buf;
        nint device = *(nint*)(buf + 8);
        byte* data = buf + Header;
        var now = DateTime.Now;

        if (type == RIM_TYPEMOUSE)
        {
            ushort flags = *(ushort*)data, buttons = *(ushort*)(data + 4);
            short wheel = *(short*)(data + 6);
            int x = *(int*)(data + 12), y = *(int*)(data + 16);
            uint extra = *(uint*)(data + 20);
            string src = SourceOf(device, extra);
            _lastMouseInput = now;
            if (x != 0 || y != 0) Move(now, src, x, y, (flags & 1) != 0);
            if (buttons != 0) Add(now, "Nút chuột", src, ButtonText(buttons, wheel));
        }
        else if (type == RIM_TYPEKEYBOARD)
        {
            ushort make = *(ushort*)data, kf = *(ushort*)(data + 2), vkey = *(ushort*)(data + 6);
            uint extra = *(uint*)(data + 12);
            if ((kf & 1) != 0) return; // chỉ ghi lần nhấn, không ghi lần nhả
            int vk = VirtualKeys.FromHook(VirtualKeys.Normalize(vkey), (kf & 2) != 0);
            Add(now, "Phím", SourceOf(device, extra), $"{VirtualKeys.NameOf(vk)} (scan 0x{make:X2})");
        }
    }

    private void Move(DateTime now, string src, int x, int y, bool absolute)
    {
        string app = ForegroundApp();
        var m = _lastMove;
        if (m is not null && m.Source == src && m.App == app && m.Absolute == absolute && now - m.Last < MergeWindow
            && Entries.Count > 0 && Entries[0] == m)
        {
            m.Count++;
            m.Last = now;
            if (!absolute) { m.Dx += x; m.Dy += y; }
            m.Detail = MoveText(m);
            Count(src);
            UpdateSummary();
            return;
        }
        _lastMove = new InputEntry { Time = now, Kind = "Di chuột", Source = src, App = app, Last = now, Count = 1, Absolute = absolute, Dx = absolute ? 0 : x, Dy = absolute ? 0 : y };
        _lastMove.Detail = MoveText(_lastMove);
        Insert(_lastMove, src);
    }

    private static string MoveText(InputEntry m) =>
        m.Absolute ? $"{m.Count} lần đặt vị trí tuyệt đối" : $"{m.Count} lần, tổng ({m.Dx:+0;-0;0}, {m.Dy:+0;-0;0}) px";

    private void Add(DateTime now, string kind, string src, string detail) =>
        Insert(new InputEntry { Time = now, Kind = kind, Source = src, App = ForegroundApp(), Detail = detail }, src);

    private void Insert(InputEntry e, string src)
    {
        Entries.Insert(0, e);
        if (Entries.Count > MaxEntries) Entries.RemoveAt(Entries.Count - 1);
        Count(src);
        UpdateSummary();
    }

    private void Count(string src) => _counts[src] = _counts.GetValueOrDefault(src) + 1;

    private void UpdateSummary() =>
        Summary = (IsRunning ? "Đang theo dõi. " : "Đã dừng. ") + (_counts.Count == 0
            ? "Chưa có sự kiện nào."
            : "Theo nguồn: " + string.Join("  ·  ", _counts.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key}: {kv.Value}")));

    /// <summary>Con trỏ đổi chỗ mà không có sự kiện chuột nào ⇒ một app tự đặt vị trí (SetCursorPos).</summary>
    private void PollCursor()
    {
        if (!GetCursorPos(out var p)) return;
        // Chừa 200ms: WM_INPUT của cú di có thể còn trong hàng đợi lúc con trỏ đã tới chỗ mới.
        var now = DateTime.Now;
        if ((p.X != _lastPos.X || p.Y != _lastPos.Y) && now - _lastMouseInput > TimeSpan.FromMilliseconds(200))
            Add(now, "Dời con trỏ", "App tự đặt vị trí (không qua input)", $"({_lastPos.X},{_lastPos.Y}) → ({p.X},{p.Y})");
        _lastPos = p;
    }

    private static string ButtonText(ushort f, short wheel)
    {
        var parts = new List<string>();
        if ((f & 0x0001) != 0) parts.Add("trái nhấn");
        if ((f & 0x0002) != 0) parts.Add("trái nhả");
        if ((f & 0x0004) != 0) parts.Add("phải nhấn");
        if ((f & 0x0008) != 0) parts.Add("phải nhả");
        if ((f & 0x0010) != 0) parts.Add("giữa nhấn");
        if ((f & 0x0020) != 0) parts.Add("giữa nhả");
        if ((f & 0x0400) != 0) parts.Add($"cuộn {(wheel > 0 ? "lên" : "xuống")} {Math.Abs(wheel / 120.0):0.#} nấc");
        if ((f & 0x0800) != 0) parts.Add($"cuộn ngang {wheel}");
        return parts.Count > 0 ? string.Join(", ", parts) : $"cờ 0x{f:X}";
    }

    private string SourceOf(nint device, uint extra)
    {
        if (device == 0)
            return extra switch
            {
                CoreMessages.InjectTagCore => "WWKeyMouse (phím → chuột)",
                CoreMessages.InjectTagMcp => "WWKeyMouse MCP (agent)",
                0 => "Phần mềm bơm vào (không mã)",
                _ => $"Phần mềm bơm vào (mã 0x{extra:X})",
            };
        if (_deviceNames.TryGetValue(device, out var n)) return n;
        return _deviceNames[device] = DeviceLabel(device);
    }

    /// <summary>Tên thiết bị từ registry (DeviceDesc) + VID/PID; thiết bị ảo (Parsec...) thường hiện rõ ở đây.</summary>
    private static unsafe string DeviceLabel(nint device)
    {
        uint len = 0;
        GetRawInputDeviceInfo(device, RIDI_DEVICENAME, null, ref len);
        if (len is 0 or > 1024) return "Thiết bị thật";
        char* buf = stackalloc char[(int)len];
        if (GetRawInputDeviceInfo(device, RIDI_DEVICENAME, buf, ref len) == unchecked((uint)-1)) return "Thiết bị thật";
        string path = new string(buf).TrimEnd('\0'); // \\?\HID#VID_046D&PID_C52B&MI_01#7&...#{guid}
        string[] parts = path.TrimStart('\\', '?').Split('#');
        if (parts.Length < 3) return "Thiết bị: " + path;
        string id = parts[1];
        string? desc = null;
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{parts[0]}\{parts[1]}\{parts[2]}");
            desc = (k?.GetValue("FriendlyName") ?? k?.GetValue("DeviceDesc")) as string;
        }
        catch { }
        if (desc is not null && desc.Contains(';')) desc = desc[(desc.LastIndexOf(';') + 1)..];
        return $"Thiết bị: {desc ?? parts[0]} [{id}]";
    }

    private string ForegroundApp()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
        if (pid == 0) return "";
        if (_appNames.TryGetValue(pid, out var n)) return n;
        try { using var p = Process.GetProcessById((int)pid); n = p.ProcessName; }
        catch { n = $"pid {pid}"; }
        return _appNames[pid] = n;
    }

    // ── Win32 ──

    private const int WM_INPUT = 0x00FF;
    private const uint RID_INPUT = 0x10000003, RIDI_DEVICENAME = 0x20000007;
    private const uint RIM_TYPEMOUSE = 0, RIM_TYPEKEYBOARD = 1;
    private const uint RIDEV_INPUTSINK = 0x100, RIDEV_REMOVE = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICE { public ushort UsagePage, Usage; public uint Flags; public nint Target; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterRawInputDevices([In] RAWINPUTDEVICE[] devices, uint count, uint size);

    [LibraryImport("user32.dll")]
    private static unsafe partial uint GetRawInputData(nint hRaw, uint command, void* data, ref uint size, uint headerSize);

    [LibraryImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW")]
    private static unsafe partial uint GetRawInputDeviceInfo(nint device, uint command, void* data, ref uint size);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out POINT p);

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint hwnd, out uint pid);
}
