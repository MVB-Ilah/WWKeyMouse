namespace WWKeyMouse.Tests;

public class PointerArtTests
{
    [Theory]
    [InlineData(32)]
    [InlineData(48)]
    public void Render_TipAtOrigin_WhiteBodyBlackEdge_PremultipliedAlpha(int size)
    {
        var px = PointerArt.Render(size);
        float k = size / 20f;
        uint At(float u, float v) => px[(int)(v * k) * size + (int)(u * k)];

        Assert.NotEqual(0u, At(1, 1) >> 24);                      // đầu nhọn ở góc trên trái
        Assert.Equal(0xFFFFFFFFu, At(3.5f, 9));                   // thân mũi tên: trắng đặc
        Assert.Equal(0xFF000000u, At(1.1f, 9));                   // mép trái: viền đen
        Assert.Equal(0u, px[(size - 1) * size + size - 1]);       // góc dưới phải: trong suốt
        Assert.Equal(0u, At(15, 4));                              // ngoài mũi tên
        Assert.All(px, p => Assert.True((p & 0xFF) <= p >> 24));  // kênh màu không vượt alpha
    }
}
