using System.IO;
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

    [Fact]
    public void Old_update_installers_and_stale_parts_are_pruned_but_current_target_is_kept()
    {
        string dir = Path.Combine(Path.GetTempPath(), "macdock-updates-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string keep = Path.Combine(dir, "MacDock-Setup-1.1.0.exe");
            string old1 = Path.Combine(dir, "MacDock-Setup-1.0.0.exe");
            string old2 = Path.Combine(dir, "MacDock-Setup-1.0.1.exe");
            string stalePart = Path.Combine(dir, "MacDock-Setup-1.2.0.exe.part");
            string freshPart = Path.Combine(dir, "MacDock-Setup-1.3.0.exe.part");
            string unrelated = Path.Combine(dir, "notes.txt");
            foreach (string f in new[] { keep, old1, old2, stalePart, freshPart, unrelated })
                File.WriteAllText(f, "x");
            File.SetLastWriteTimeUtc(stalePart, DateTime.UtcNow.AddHours(-3));

            int removed = UpdateChecker.PruneOldUpdateFiles(dir, keep, TimeSpan.FromHours(1));

            Assert.Equal(3, removed); // old1 + old2 + stalePart
            Assert.True(File.Exists(keep));
            Assert.True(File.Exists(freshPart));
            Assert.True(File.Exists(unrelated));
            Assert.False(File.Exists(old1));
            Assert.False(File.Exists(old2));
            Assert.False(File.Exists(stalePart));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
