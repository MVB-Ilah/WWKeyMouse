using System.Text.Json;

namespace WWKeyMouse;

/// <summary>Bản phát hành mới nhất trên GitHub Releases của repo này.</summary>
/// <param name="SetupUrl">Bộ cài <c>WWKeyMouse-x.y.z-setup.exe</c>; null nếu bản phát hành không kèm bộ cài.</param>
/// <param name="SetupSha256">Hex chữ thường, từ trường <c>digest</c> GitHub tự tính khi tải tệp lên.</param>
public sealed record ReleaseInfo(Version Version, string Notes, string PageUrl, string? SetupUrl, string? SetupSha256);

/// <summary>Đọc phản hồi <c>releases/latest</c> - logic thuần để test được, phần mạng nằm ở cửa sổ cài đặt.</summary>
public static class UpdateCheck
{
    public const string Repo = "MVB-Ilah/WWKeyMouse";
    public const string LatestApi = "https://api.github.com/repos/" + Repo + "/releases/latest";
    public const string ReleasesPage = "https://github.com/" + Repo + "/releases";
    // Chỉ nhận tệp tải về từ chính repo này - phản hồi API có bị giả cũng không trỏ được sang chỗ khác.
    private const string DownloadPrefix = "https://github.com/" + Repo + "/releases/download/";

    public static ReleaseInfo? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!TryVersion(Str(root, "tag_name"), out var version)) return null;

        string? setupUrl = null, sha = null;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            foreach (var a in assets.EnumerateArray())
            {
                string? url = Str(a, "browser_download_url");
                if (url is null || !url.StartsWith(DownloadPrefix, StringComparison.Ordinal)
                    || !url.EndsWith("-setup.exe", StringComparison.OrdinalIgnoreCase)) continue;
                setupUrl = url;
                string? digest = Str(a, "digest");
                sha = digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
                    ? digest[7..].ToLowerInvariant() : null;
                break;
            }

        string page = Str(root, "html_url") is { } p && p.StartsWith("https://github.com/" + Repo + "/", StringComparison.Ordinal)
            ? p : ReleasesPage;
        return new ReleaseInfo(version, Str(root, "body")?.Trim() ?? "", page, setupUrl, sha);
    }

    /// <summary>"v1.2.0", "1.2.0", "1.2.0+abc123" (ProductVersion của exe) ⇒ 1.2.0.</summary>
    public static bool TryVersion(string? s, out Version version)
    {
        version = new Version(0, 0);
        if (string.IsNullOrWhiteSpace(s)) return false;
        s = s.Trim().TrimStart('v', 'V');
        int cut = s.IndexOfAny(['+', '-', ' ']);
        if (cut >= 0) s = s[..cut];
        if (!Version.TryParse(s, out var v)) return false;
        // 1.2 và 1.2.0 phải bằng nhau: Version coi Build = -1 nhỏ hơn 0.
        version = new Version(v.Major, v.Minor, Math.Max(v.Build, 0));
        return true;
    }

    public static bool IsNewer(ReleaseInfo latest, string? currentVersion) =>
        !TryVersion(currentVersion, out var cur) || latest.Version > cur;

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
