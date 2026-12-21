namespace WWKeyMouse.Tests;

public class UpdateCheckTests
{
    private const string Dl = "https://github.com/MVB-Ilah/WWKeyMouse/releases/download/v1.2.0/";

    private static string Json(string tag, string assets) => $$"""
        { "tag_name": "{{tag}}", "html_url": "https://github.com/MVB-Ilah/WWKeyMouse/releases/tag/{{tag}}",
          "body": " Sửa lỗi \n", "assets": [{{assets}}] }
        """;

    [Fact]
    public void Parse_PicksSetupAssetAndDigest()
    {
        var r = UpdateCheck.Parse(Json("v1.2.0", $$"""
            { "name": "zip", "browser_download_url": "{{Dl}}WWKeyMouse-1.2.0-win-x64-portable.zip", "digest": "sha256:AA" },
            { "name": "setup", "browser_download_url": "{{Dl}}WWKeyMouse-1.2.0-setup.exe", "digest": "sha256:ABCDEF" }
            """))!;
        Assert.Equal(new Version(1, 2, 0), r.Version);
        Assert.Equal(Dl + "WWKeyMouse-1.2.0-setup.exe", r.SetupUrl);
        Assert.Equal("abcdef", r.SetupSha256);
        Assert.Equal("Sửa lỗi", r.Notes);
        Assert.EndsWith("/releases/tag/v1.2.0", r.PageUrl);
    }

    [Fact]
    public void Parse_RejectsAssetsFromOtherHosts()
    {
        var r = UpdateCheck.Parse(Json("v1.2.0", """
            { "browser_download_url": "https://evil.example/WWKeyMouse-1.2.0-setup.exe", "digest": "sha256:aa" },
            { "browser_download_url": "https://github.com/someone/WWKeyMouse/releases/download/v1.2.0/WWKeyMouse-1.2.0-setup.exe" }
            """))!;
        Assert.Null(r.SetupUrl);
        Assert.Null(r.SetupSha256);
    }

    [Fact]
    public void Parse_BadTag_ReturnsNull() => Assert.Null(UpdateCheck.Parse(Json("latest", "")));

    [Theory]
    [InlineData("1.1.0+3c2aaa4a", false)]
    [InlineData("1.1", false)]
    [InlineData("1.0.9", true)]
    [InlineData("1.2.0", false)]
    [InlineData("?", true)]
    public void IsNewer_ComparesAgainstExeVersion(string current, bool expected)
    {
        var latest = new ReleaseInfo(new Version(1, 1, 0), "", "", null, null);
        Assert.Equal(expected, UpdateCheck.IsNewer(latest, current));
    }
}
