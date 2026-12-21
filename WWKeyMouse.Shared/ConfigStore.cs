using System.Text.Json;

namespace WWKeyMouse;

public static class ConfigStore
{
    public static string DefaultPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WWKeyMouse", "keymap.json");

    /// <summary>Kiểm cấu hình; trả danh sách lỗi (rỗng = hợp lệ).</summary>
    public static List<string> Validate(KeymapConfig c)
    {
        var errors = new List<string>();
        if (c.ToggleMode == ToggleMode.Toggle && VirtualKeys.Parse(c.ToggleKey) == 0)
            errors.Add($"Phím bật/tắt không hợp lệ: '{c.ToggleKey}'.");
        if (c.TapStepPx is < 1 or > 500) errors.Add("Bước mỗi lần bấm phải từ 1 đến 500 px.");
        if (c.StartSpeed < 1 || c.MaxSpeed < c.StartSpeed) errors.Add("Tốc độ phải > 0 và tốc độ tối đa ≥ tốc độ bắt đầu.");
        if (c.HoldDelayMs is < 0 or > 5000 || c.AccelMs is < 0 or > 10000) errors.Add("Thời gian giữ/tăng tốc không hợp lệ.");
        if (c.CameraSpeedPercent is < 1 or > 400) errors.Add("Tốc độ camera trong game phải từ 1 đến 400%.");

        var seen = new HashSet<(int, int, Layer)>();
        foreach (var b in c.Bindings)
        {
            int key = VirtualKeys.Parse(b.Key);
            int mod = b.Modifier is null ? 0 : VirtualKeys.Parse(b.Modifier);
            if (key == 0) { errors.Add($"{b.Action}: phím '{b.Key}' không hợp lệ."); continue; }
            if (b.Modifier is not null && mod == 0) { errors.Add($"{b.Action}: phím bổ trợ '{b.Modifier}' không hợp lệ."); continue; }
            if (c.ToggleMode == ToggleMode.Toggle && key == VirtualKeys.Parse(c.ToggleKey))
                errors.Add($"{b.Action}: trùng phím bật/tắt '{c.ToggleKey}'.");
            if (!seen.Add((key, mod, b.Layer)))
                errors.Add($"{b.Action}: trùng phím '{b.Key}'{(b.Modifier is null ? "" : $" + {b.Modifier}")} trong cùng lớp.");
        }
        return errors;
    }

    public static KeymapConfig Parse(string json) =>
        JsonSerializer.Deserialize(json, ConfigJsonContext.Default.KeymapConfig)
        ?? throw new InvalidDataException("File cấu hình rỗng.");

    public static string Serialize(KeymapConfig c) => JsonSerializer.Serialize(c, ConfigJsonContext.Default.KeymapConfig);

    /// <summary>Đọc và kiểm; lỗi thì ném <see cref="InvalidDataException"/> kèm danh sách lỗi.</summary>
    public static KeymapConfig LoadValidated(string path)
    {
        KeymapConfig c;
        try { c = Parse(File.ReadAllText(path)); }
        catch (JsonException ex) { throw new InvalidDataException($"File không đúng định dạng JSON: {ex.Message}", ex); }
        var errors = Validate(c);
        if (errors.Count > 0) throw new InvalidDataException(string.Join(Environment.NewLine, errors));
        return c;
    }

    /// <summary>Đọc cấu hình đang dùng; chưa có file thì tạo bản mặc định. File hỏng ⇒ dùng mặc định, KHÔNG ghi đè.</summary>
    public static KeymapConfig LoadOrDefault(string? path = null)
    {
        path ??= DefaultPath;
        if (!File.Exists(path))
        {
            var d = Presets.Default();
            try { Save(d, path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            return d;
        }
        try { return LoadValidated(path); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return Presets.Default(); }
    }

    /// <summary>Cấu hình người dùng tự đặt tên, cạnh keymap.json.</summary>
    public static string ProfilesDir => Path.Combine(Path.GetDirectoryName(DefaultPath)!, "profiles");

    public static List<string> ListProfiles(string? dir = null)
    {
        dir ??= ProfilesDir;
        return Directory.Exists(dir)
            ? Directory.GetFiles(dir, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)!)
                .Order(StringComparer.CurrentCultureIgnoreCase).ToList()
            : [];
    }

    /// <summary>Đường dẫn file của cấu hình tên <paramref name="name"/>; tên không làm tên file được ⇒ ArgumentException.</summary>
    public static string ProfilePath(string name, string? dir = null)
    {
        name = name.Trim();
        if (name.Length is 0 or > 60 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Trim('.').Length == 0)
            throw new ArgumentException("Tên cấu hình phải 1-60 ký tự và không chứa \\ / : * ? \" < > |");
        return Path.Combine(dir ?? ProfilesDir, name + ".json");
    }

    /// <summary>Tên cấu hình đã lưu trùng toàn bộ với <paramref name="current"/>, không có thì null.</summary>
    public static string? MatchProfile(KeymapConfig current, string? dir = null)
    {
        string now = Serialize(current);
        foreach (string name in ListProfiles(dir))
        {
            try { if (Serialize(LoadValidated(ProfilePath(name, dir))) == now) return name; }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException) { }
        }
        return null;
    }

    /// <summary>Ghi qua file tạm rồi đổi tên: tắt máy giữa chừng không làm hỏng file đang có.</summary>
    public static void Save(KeymapConfig c, string? path = null)
    {
        path ??= DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, Serialize(c));
        File.Move(tmp, path, overwrite: true);
    }
}
