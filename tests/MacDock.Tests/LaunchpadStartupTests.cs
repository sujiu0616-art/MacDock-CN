using System.IO;
using MacDock.Core;

namespace MacDock.Tests;

public class LaunchpadStartupTests
{
    [Fact]
    public void Pinyin_initials_cover_common_app_names()
    {
        Assert.Equal("wx", PinyinIndex.Initials("微信"));
        Assert.Equal("yy", PinyinIndex.Initials("音乐"));
        Assert.Equal("vsc", PinyinIndex.Initials("Visual Studio Code"));
    }

    [Fact]
    public void Fast_merge_dedupes_a_pinned_exe_against_a_shell_entry_without_shell_com()
    {
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "macdock-lp-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var exe = Path.Combine(dir, "FilmCraft.exe");
            File.WriteAllText(exe, "");
            var entries = new List<LaunchpadEntry>
            {
                new("FilmCraft", @"shell:AppsFolder\FakeFilmCraft_000000000000!App", @"shell:AppsFolder\FakeFilmCraft_000000000000!App"),
            };
            var pinned = new List<DockItemConfig> { new() { Name = "filmcraft", Target = exe } };

            var merged = LaunchpadPins.Merge(entries, pinned, fast: true);

            var only = Assert.Single(merged);
            Assert.False(only.IsCustom);
            Assert.Equal("FilmCraft", only.Name);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
