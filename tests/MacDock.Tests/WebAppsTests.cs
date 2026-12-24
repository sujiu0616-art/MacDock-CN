using MacDock.Core;

namespace MacDock.Tests;

public class WebAppsTests
{
    [Theory]
    [InlineData("example.com", "https://example.com/")]
    [InlineData("https://example.com", "https://example.com/")]
    [InlineData("  http://Example.com/a  ", "http://example.com/a")]
    public void Urls_are_normalized(string input, string expected)
    {
        Assert.True(WebApps.TryNormalizeUrl(input, out string url));
        Assert.Equal(expected, url);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ftp://example.com")]
    [InlineData("javascript:alert(1)")]
    public void Non_http_urls_are_rejected(string input)
    {
        Assert.False(WebApps.TryNormalizeUrl(input, out _));
    }

    [Fact]
    public void Same_url_ignores_host_case_and_trailing_slash()
    {
        Assert.True(WebApps.SameUrl("https://Example.com/", "https://example.com"));
        Assert.False(WebApps.SameUrl("https://example.com/a", "https://example.com/b"));
        Assert.False(WebApps.SameUrl("https://example.com/?a=1", "https://example.com/?a=2"));
    }

    [Fact]
    public void Legacy_dock_web_arguments_expose_their_url()
    {
        var item = new DockItemConfig
        {
            Target = @"C:\Program Files\Google\Chrome\Application\chrome.exe",
            Arguments = "--app=https://example.com/some?x=1 --window-size=1280,880",
        };
        Assert.Equal("https://example.com/some?x=1", WebApps.UrlOf(item));

        var modern = new DockItemConfig { Target = "https://example.com/", Url = "https://example.com" };
        Assert.Equal("https://example.com/", WebApps.UrlOf(modern));
    }

    [Fact]
    public void Icon_cache_path_is_stable_and_fallback_png_is_rendered()
    {
        string a = WebApps.IconPathFor("https://example.com");
        string b = WebApps.IconPathFor("https://EXAMPLE.com/");
        Assert.Equal(a, b);
        Assert.StartsWith(System.IO.Path.Combine(AppPaths.Home, "web-icons"), a);

        byte[] png = WebApps.RenderLetterIcon("Example", "https://example.com");
        Assert.True(png.Length > 50);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png[..4]);
    }

    [Fact]
    public void Add_web_app_cli_arguments_are_parsed()
    {
        Assert.True(CommandLine.TryParseAddWebAppArgs(
            ["https://example.com", "--name", "Example", "--icon", @"C:\icons\a.png", "--browser", "edge"],
            out string url, out string name, out string icon, out string browser, out string error));
        Assert.Equal("https://example.com", url);
        Assert.Equal("Example", name);
        Assert.Equal(@"C:\icons\a.png", icon);
        Assert.Equal("edge", browser);
        Assert.Equal("", error);

        Assert.False(CommandLine.TryParseAddWebAppArgs(["--name", "MissingUrl"], out _, out _, out _, out _, out string err1));
        Assert.Contains("missing url", err1);
        Assert.False(CommandLine.TryParseAddWebAppArgs(["https://example.com", "--name"], out _, out _, out _, out _, out string err2));
        Assert.Contains("missing value", err2);
        Assert.False(CommandLine.TryParseAddWebAppArgs(["https://example.com", "--bogus", "x"], out _, out _, out _, out _, out string err3));
        Assert.Contains("unknown option", err3);
    }
}
