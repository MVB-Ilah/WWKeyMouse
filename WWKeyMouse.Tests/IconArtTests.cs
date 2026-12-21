using System.Runtime.CompilerServices;

namespace WWKeyMouse.Tests;

public class IconArtTests
{
    private static readonly int[] IcoSizes = [32, 16, 20, 24, 40, 48, 64, 256]; // 32 đầu: WPF lấy khung đầu cho icon tiêu đề

    [Theory]
    [InlineData(16)]
    [InlineData(20)]
    [InlineData(24)]
    [InlineData(32)]
    public void Render_CornersTransparent_PointerWhiteOnBlue(int size)
    {
        var on = IconArt.Render(size, IconState.On);
        Assert.Equal(0u, on[0] >> 24);                                   // lề trong suốt
        Assert.Equal(0xFF2563EBu, on[(size / 2) * size + size - 3]);      // mép phải: nền xanh đặc
        Assert.Equal(0xFFFFFFFFu, on[(size * 45 / 100) * size + size * 40 / 100]); // giữa con trỏ: trắng

        var off = IconArt.Render(size, IconState.Off);
        Assert.Equal(0u, off[(size / 2) * size + size * 3 / 4] >> 24);         // tắt: lòng phím rỗng
    }

    /// <summary>app.ico phải khớp code vẽ. Đổi thiết kế thì chạy với WWKM_WRITE_ICO=1 để ghi lại.</summary>
    [Fact]
    public void AppIco_MatchesIconArt()
    {
        string path = Path.Combine(Path.GetDirectoryName(Here())!, "..", "WWKeyMouse", "app.ico");
        var ico = IconArt.ToIco(IconState.On, IcoSizes);
        if (Environment.GetEnvironmentVariable("WWKM_WRITE_ICO") == "1") File.WriteAllBytes(path, ico);
        Assert.Equal(ico, File.ReadAllBytes(path));
    }

    private static string Here([CallerFilePath] string p = "") => p;
}
