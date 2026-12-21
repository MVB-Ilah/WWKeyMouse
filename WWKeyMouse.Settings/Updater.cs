using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;

namespace WWKeyMouse.Settings;

/// <summary>
/// Kiểm tra và cài bản mới từ GitHub Releases. Chỉ chạy khi người dùng bấm nút - lõi chạy nền không kết nối mạng.
/// Cập nhật = chạy bộ cài Inno của bản mới ở chế độ im lặng: nó tự dừng lõi, ghi đè, rồi bật lại lõi.
/// </summary>
public static class Updater
{
    private static readonly HttpClient Http = CreateClient();

    /// <summary>Bản cài bằng bộ cài (có trình gỡ cạnh exe) mới tự cập nhật được; bản portable/dev thì mở trang tải.</summary>
    public static bool IsInstalled { get; } = File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));

    public static async Task<ReleaseInfo> GetLatestAsync(CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, UpdateCheck.LatestApi);
        req.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var resp = await Http.SendAsync(req, ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
            throw new InvalidOperationException("Chưa có bản phát hành nào trên GitHub.");
        resp.EnsureSuccessStatusCode();
        return UpdateCheck.Parse(await resp.Content.ReadAsStringAsync(ct))
               ?? throw new InvalidOperationException("Bản phát hành trên GitHub không có số phiên bản hợp lệ.");
    }

    /// <summary>Tải bộ cài, kiểm SHA-256 với digest GitHub công bố rồi chạy. Trả về khi bộ cài đã khởi động.</summary>
    public static async Task DownloadAndRunAsync(ReleaseInfo r, IProgress<int> percent, CancellationToken ct)
    {
        if (r.SetupUrl is null) throw new InvalidOperationException("Bản phát hành này không kèm bộ cài.");
        // Không có digest thì không có gì để đối chiếu - không chạy tệp tải từ mạng mà chưa kiểm.
        if (r.SetupSha256 is null) throw new InvalidOperationException("GitHub không công bố mã băm cho bộ cài - không cài tự động.");

        string dir = Path.Combine(Path.GetTempPath(), "WWKeyMouse-update");
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, Path.GetFileName(new Uri(r.SetupUrl).LocalPath));

        using (var resp = await Http.GetAsync(r.SetupUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? 0;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None);
            var buf = new byte[81920];
            long done = 0;
            int n;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                done += n;
                if (total > 0) percent.Report((int)(done * 100 / total));
            }
        }

        string actual;
        await using (var fs = File.OpenRead(file))
            actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(fs, ct));
        if (actual != r.SetupSha256)
        {
            File.Delete(file);
            throw new InvalidOperationException("Bộ cài tải về không khớp mã băm GitHub công bố - đã xoá, không cài.");
        }

        // /SILENT: chỉ hiện thanh tiến trình. Bộ cài cài đè đúng thư mục cũ (cùng AppId) và tự bật lại lõi.
        Process.Start(new ProcessStartInfo(file, "/SILENT /SUPPRESSMSGBOXES /NORESTART") { UseShellExecute = true })?.Dispose();
    }

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        // API GitHub từ chối yêu cầu không có User-Agent.
        c.DefaultRequestHeaders.UserAgent.ParseAdd("WWKeyMouse-Settings");
        return c;
    }
}
