using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.HiDpi;
using Windows.Win32.UI.WindowsAndMessaging;

namespace WWKeyMouse;

/// <summary>
/// <c>WWKeyMouse.exe --mcp</c>: máy chủ MCP qua stdio (JSON-RPC, mỗi dòng một thông điệp) cho agent đọc toạ độ
/// và điều khiển chuột. Không mở cổng mạng: chỉ tiến trình đã khởi động nó (Claude Code/Desktop...) nói chuyện được.
/// Chạy riêng, không cần lõi; toạ độ là pixel vật lý trên desktop ảo (manifest PerMonitorV2).
/// </summary>
internal static unsafe class McpServer
{
    private static readonly SendInputMouse Mouse = new(CoreMessages.InjectTagMcp);
    private static readonly string[] Versions = ["2025-06-18", "2025-03-26", "2024-11-05"];
    private static readonly List<string> Monitors = [];

    private const string Coords = "Coordinates are physical pixels on the Windows virtual desktop (see get_cursor for monitor bounds; secondary monitors may have negative offsets).";

    private static readonly string ToolsJson = """
    {"tools":[
     {"name":"get_cursor","description":"Get the mouse cursor position, the virtual desktop bounds and each monitor's bounds and DPI scale. @COORDS",
      "inputSchema":{"type":"object","properties":{}}},
     {"name":"move_mouse","description":"Move the cursor to (x,y). With relative=true, x and y are offsets from the current position. @COORDS",
      "inputSchema":{"type":"object","properties":{"x":{"type":"integer"},"y":{"type":"integer"},"relative":{"type":"boolean"}},"required":["x","y"]}},
     {"name":"click","description":"Click a mouse button, optionally moving to (x,y) first. count=2 for double-click. @COORDS",
      "inputSchema":{"type":"object","properties":{"x":{"type":"integer"},"y":{"type":"integer"},"button":{"type":"string","enum":["left","right","middle"]},"count":{"type":"integer","minimum":1,"maximum":3}}}},
     {"name":"mouse_button","description":"Press or release a mouse button without the other half (for custom drags). Always release what you press. @COORDS",
      "inputSchema":{"type":"object","properties":{"action":{"type":"string","enum":["down","up"]},"button":{"type":"string","enum":["left","right","middle"]},"x":{"type":"integer"},"y":{"type":"integer"}},"required":["action"]}},
     {"name":"drag","description":"Hold a button at the current position (or fromX,fromY), move to (x,y) in small steps, release. @COORDS",
      "inputSchema":{"type":"object","properties":{"x":{"type":"integer"},"y":{"type":"integer"},"fromX":{"type":"integer"},"fromY":{"type":"integer"},"button":{"type":"string","enum":["left","right","middle"]}},"required":["x","y"]}},
     {"name":"scroll","description":"Scroll the wheel by notches: positive = up, negative = down. Optionally move to (x,y) first. @COORDS",
      "inputSchema":{"type":"object","properties":{"clicks":{"type":"integer"},"x":{"type":"integer"},"y":{"type":"integer"}},"required":["clicks"]}}
    ]}
    """.Replace("@COORDS", Coords);

    // Ghi lại qua JsonDocument để ra MỘT dòng: xuống dòng trong thông điệp làm vỡ khuôn stdio của MCP.
    private static readonly JsonDocument ToolsDoc = JsonDocument.Parse(ToolsJson);

    public static int Run()
    {
        using var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        using var stdout = Console.OpenStandardOutput();
        while (stdin.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            byte[] reply = Handle(line);
            if (reply.Length == 0) continue;
            stdout.Write(reply);
            stdout.WriteByte((byte)'\n');
            stdout.Flush();
        }
        return 0;
    }

    internal static byte[] Handle(string line)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(line); }
        catch (JsonException) { return Reply(default, w => Error(w, -32700, "Parse error")); }
        using (doc)
        {
            var root = doc.RootElement;
            // Không có id = notification (notifications/initialized...) ⇒ không trả lời.
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("id", out var id)) return [];
            string method = Str(root, "method") ?? "";
            var p = root.TryGetProperty("params", out var pv) ? pv : default;
            try
            {
                return method switch
                {
                    "initialize" => Reply(id, w => Initialize(w, p)),
                    "ping" => Reply(id, w => { w.WriteStartObject("result"); w.WriteEndObject(); }),
                    "tools/list" => Reply(id, w => { w.WritePropertyName("result"); ToolsDoc.RootElement.WriteTo(w); }),
                    "tools/call" => Reply(id, w => CallTool(w, p)),
                    _ => Reply(id, w => Error(w, -32601, "Method not found: " + method)),
                };
            }
            catch (Exception e) { return Reply(id, w => Error(w, -32603, e.Message)); }
        }
    }

    private static byte[] Reply(JsonElement id, Action<Utf8JsonWriter> body)
    {
        var buf = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buf))
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            w.WritePropertyName("id");
            if (id.ValueKind is JsonValueKind.Number or JsonValueKind.String) id.WriteTo(w);
            else w.WriteNullValue();
            body(w);
            w.WriteEndObject();
        }
        return buf.WrittenSpan.ToArray();
    }

    private static void Error(Utf8JsonWriter w, int code, string message)
    {
        w.WriteStartObject("error");
        w.WriteNumber("code", code);
        w.WriteString("message", message);
        w.WriteEndObject();
    }

    private static void Initialize(Utf8JsonWriter w, JsonElement p)
    {
        string? asked = Str(p, "protocolVersion");
        w.WriteStartObject("result");
        w.WriteString("protocolVersion", asked is not null && Array.IndexOf(Versions, asked) >= 0 ? asked : Versions[0]);
        w.WriteStartObject("capabilities");
        w.WriteStartObject("tools");
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteStartObject("serverInfo");
        w.WriteString("name", "wwkeymouse");
        w.WriteString("version", typeof(McpServer).Assembly.GetName().Version?.ToString(3) ?? "1.0.0");
        w.WriteEndObject();
        w.WriteString("instructions", "Real mouse control on the user's Windows PC (the user cannot use a physical mouse). " +
            "Call get_cursor first to learn the coordinate space. " + Coords);
        w.WriteEndObject();
    }

    private static void CallTool(Utf8JsonWriter w, JsonElement p)
    {
        var a = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("arguments", out var av) ? av : default;
        string name = Str(p, "name") ?? "";
        string text;
        bool isError = false;
        try
        {
            text = name switch
            {
                "get_cursor" => GetCursor(),
                "move_mouse" => MoveMouse(a),
                "click" => Click(a),
                "mouse_button" => MouseButtonTool(a),
                "drag" => Drag(a),
                "scroll" => Scroll(a),
                _ => throw new ArgumentException("Unknown tool: " + name),
            };
        }
        catch (ArgumentException e) { text = e.Message; isError = true; }

        w.WriteStartObject("result");
        w.WriteStartArray("content");
        w.WriteStartObject();
        w.WriteString("type", "text");
        w.WriteString("text", text);
        w.WriteEndObject();
        w.WriteEndArray();
        w.WriteBoolean("isError", isError);
        w.WriteEndObject();
    }

    // ── Công cụ ──

    private static string GetCursor()
    {
        PInvoke.GetCursorPos(out var c);
        Monitors.Clear();
        PInvoke.EnumDisplayMonitors(default(HDC), (RECT*)null, &OnMonitor, 0);
        return $"{{\"x\":{c.X},\"y\":{c.Y}," +
            $"\"virtualScreen\":{{\"left\":{Metric(SYSTEM_METRICS_INDEX.SM_XVIRTUALSCREEN)},\"top\":{Metric(SYSTEM_METRICS_INDEX.SM_YVIRTUALSCREEN)}," +
            $"\"width\":{Metric(SYSTEM_METRICS_INDEX.SM_CXVIRTUALSCREEN)},\"height\":{Metric(SYSTEM_METRICS_INDEX.SM_CYVIRTUALSCREEN)}}}," +
            $"\"monitors\":[{string.Join(",", Monitors)}]}}" + Warning();
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static BOOL OnMonitor(HMONITOR h, HDC dc, RECT* clip, LPARAM data)
    {
        var mi = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
        if (!PInvoke.GetMonitorInfo(h, &mi)) return true;
        uint dpi = PInvoke.GetDpiForMonitor(h, MONITOR_DPI_TYPE.MDT_EFFECTIVE_DPI, out uint dx, out _).Succeeded ? dx : 96;
        var r = mi.rcMonitor;
        Monitors.Add($"{{\"left\":{r.left},\"top\":{r.top},\"width\":{r.right - r.left},\"height\":{r.bottom - r.top}," +
            $"\"primary\":{((mi.dwFlags & 1) != 0 ? "true" : "false")},\"scale\":{dpi / 96.0:0.##}}}");
        return true;
    }

    private static string MoveMouse(JsonElement a)
    {
        int x = Int(a, "x") ?? throw new ArgumentException("'x' is required");
        int y = Int(a, "y") ?? throw new ArgumentException("'y' is required");
        if (Bool(a, "relative"))
        {
            PInvoke.GetCursorPos(out var c);
            x += c.X;
            y += c.Y;
        }
        MoveTo(x, y);
        return Done();
    }

    private static string Click(JsonElement a)
    {
        var b = Button(a);
        int count = Int(a, "count") ?? 1;
        if (count is < 1 or > 3) throw new ArgumentException("'count' must be 1-3");
        MoveIfGiven(a, "x", "y");
        for (int i = 0; i < count; i++)
        {
            Mouse.Button(b, true);
            Mouse.Button(b, false);
        }
        Mouse.Flush();
        return Done();
    }

    private static string MouseButtonTool(JsonElement a)
    {
        bool down = Str(a, "action") switch
        {
            "down" => true,
            "up" => false,
            _ => throw new ArgumentException("'action' must be \"down\" or \"up\""),
        };
        var b = Button(a);
        MoveIfGiven(a, "x", "y");
        Mouse.Button(b, down);
        Mouse.Flush();
        return Done();
    }

    private static string Drag(JsonElement a)
    {
        int x = Int(a, "x") ?? throw new ArgumentException("'x' is required");
        int y = Int(a, "y") ?? throw new ArgumentException("'y' is required");
        var b = Button(a);
        MoveIfGiven(a, "fromX", "fromY");
        PInvoke.GetCursorPos(out var from);
        Mouse.Button(b, true);
        Mouse.Flush();
        try
        {
            // Đi từng bước: nhiều app chỉ bắt đầu kéo sau vài sự kiện di chuyển khi đang giữ nút.
            const int Steps = 10;
            for (int i = 1; i <= Steps; i++)
            {
                Thread.Sleep(15);
                MoveTo(from.X + (x - from.X) * i / Steps, from.Y + (y - from.Y) * i / Steps);
            }
            Thread.Sleep(30);
        }
        finally
        {
            Mouse.Button(b, false); // không bao giờ để nút kẹt
            Mouse.Flush();
        }
        return Done();
    }

    private static string Scroll(JsonElement a)
    {
        int clicks = Int(a, "clicks") ?? throw new ArgumentException("'clicks' is required");
        if (clicks is 0 or < -50 or > 50) throw new ArgumentException("'clicks' must be -50..50 and not 0");
        MoveIfGiven(a, "x", "y");
        for (int i = 0; i < Math.Abs(clicks); i++) Mouse.Wheel(Math.Sign(clicks) * 120);
        Mouse.Flush();
        return Done();
    }

    // ── Hỗ trợ ──

    private static void MoveTo(int x, int y)
    {
        PInvoke.GetCursorPos(out var c);
        Mouse.Move(x - c.X, y - c.Y);
        Mouse.Flush();
    }

    private static void MoveIfGiven(JsonElement a, string xName, string yName)
    {
        int? x = Int(a, xName), y = Int(a, yName);
        if (x is null && y is null) return;
        if (x is null || y is null) throw new ArgumentException($"Give both '{xName}' and '{yName}' or neither");
        MoveTo(x.Value, y.Value);
        Thread.Sleep(30); // cho app kịp nhận hover trước khi bấm
    }

    private static string Done()
    {
        PInvoke.GetCursorPos(out var c);
        return $"ok, cursor at ({c.X},{c.Y})" + Warning();
    }

    /// <summary>UIPI chặn SendInput vào cửa sổ admin mà không báo lỗi - nói cho agent biết thay vì để nó tưởng đã bấm.</summary>
    private static string Warning() =>
        !Program.SelfElevated && Program.IsElevated(Program.WindowPid(PInvoke.GetForegroundWindow()))
            ? "\nWARNING: the foreground window runs as administrator; Windows blocks this input unless the MCP server also runs as administrator."
            : "";

    private static int Metric(SYSTEM_METRICS_INDEX i) => PInvoke.GetSystemMetrics(i);

    private static MouseButton Button(JsonElement a) => (Str(a, "button") ?? "left") switch
    {
        "left" => MouseButton.Left,
        "right" => MouseButton.Right,
        "middle" => MouseButton.Middle,
        var b => throw new ArgumentException($"Unknown button '{b}' (left|right|middle)"),
    };

    private static string? Str(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Bool(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static int? Int(JsonElement o, string name)
    {
        if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        if (v.ValueKind != JsonValueKind.Number) throw new ArgumentException($"'{name}' must be a number");
        double d = v.GetDouble();
        if (!double.IsFinite(d) || Math.Abs(d) > 1_000_000) throw new ArgumentException($"'{name}' is out of range");
        return (int)Math.Round(d);
    }
}
