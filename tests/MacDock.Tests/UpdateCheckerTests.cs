using MacDock.Core;

namespace MacDock.Tests;

public class UpdateCheckerTests
{
    [Theory]
    [InlineData("1.0.1", "1.0.0", true)]
    [InlineData("1.1.0", "1.0.9", true)]
    [InlineData("2.0.0", "1.9.9", true)]
    [InlineData("v1.2.0", "1.1.9", true)]
    [InlineData("1.0.0", "1.0.0", false)]
    [InlineData("0.9.9", "1.0.0", false)]
    [InlineData("1.0.0", "1.0.1", false)]
    [InlineData("1.0", "1.0.0", false)]
    [InlineData("1.0.1-beta", "1.0.0", true)]
    [InlineData("", "1.0.0", false)]
    [InlineData("garbage", "1.0.0", false)]
    [InlineData("1.0.1", "garbage", false)]
    public void Version_comparison_is_semantic(string candidate, string current, bool expected)
    {
        Assert.Equal(expected, UpdateChecker.IsNewer(candidate, current));
    }

    [Fact]
    public void Automatic_update_checks_are_on_by_default()
    {
        Assert.True(new DockSettings().AutoCheckUpdates);
    }

    [Fact]
    public void App_info_exposes_a_readable_version_and_repository()
    {
        Assert.Matches(@"^\d+\.\d+\.\d+", AppInfo.Version);
        Assert.DoesNotContain("+", AppInfo.Version);
        Assert.StartsWith("https://github.com/", AppInfo.RepositoryUrl);
        Assert.EndsWith("/latest.json", AppInfo.LatestManifestUrl);
    }
}
