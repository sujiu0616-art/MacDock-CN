using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using MacDock.Core;

namespace MacDock.Tests;

public class LaunchpadPinsTests
{
    static string TempExe(string dir, string name)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, "");
        return path;
    }

    [Fact]
    public void Merge_skips_a_custom_item_when_the_launchpad_already_has_the_same_target()
    {
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "macdock-lp-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var exe = TempExe(dir, "Notepad.exe");
            var entries = new List<LaunchpadEntry> { new("Notepad", exe, exe) };
            var pinned = new List<DockItemConfig> { new() { Name = "记事本", Target = exe.ToLowerInvariant() } };

            var merged = LaunchpadPins.Merge(entries, pinned);

            Assert.Single(merged);
            Assert.Equal("Notepad", merged[0].Name);
            Assert.False(merged[0].IsCustom);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Merge_dedupes_by_app_identity_even_when_the_paths_are_spelled_differently()
    {
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "macdock-lp-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var exe = TempExe(dir, "Alpha.exe");
            var entries = new List<LaunchpadEntry> { new("Alpha", exe, exe) };
            var pinned = new List<DockItemConfig> { new() { Name = "Alpha copy", Target = dir + @"\.\Alpha.exe" } };

            var merged = LaunchpadPins.Merge(entries, pinned);

            Assert.Single(merged);
            Assert.Equal("Alpha", merged[0].Name);
            Assert.False(merged[0].IsCustom);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Merge_adds_new_custom_items_sorted_and_skips_missing_targets()
    {
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "macdock-lp-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var beta = TempExe(dir, "Beta.exe");
            var alpha = TempExe(dir, "Alpha.exe");
            var missing = Path.Combine(dir, "Gone.exe");
            var pinned = new List<DockItemConfig>
            {
                new() { Name = "Beta", Target = beta },
                new() { Name = "Ghost", Target = missing },
                new() { Name = "Alpha", Target = alpha },
            };

            var merged = LaunchpadPins.Merge([], pinned);

            Assert.Equal(["Alpha", "Beta"], merged.Select(e => e.Name).ToArray());
            Assert.All(merged, e => Assert.True(e.IsCustom));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Merge_hides_a_custom_packaged_app_after_it_is_uninstalled()
    {
        // shell:AppsFolder 前缀本身永远合法；不向 shell 确认存在性的话，卸载后的打包应用会留下幽灵图标。
        var ghost = new DockItemConfig
        {
            Name = "Ghost App",
            Target = @"shell:AppsFolder\MacDock.Tests.NoSuchPackage_000000000000!App",
        };

        var merged = LaunchpadPins.Merge([], [ghost]);

        Assert.Empty(merged);
    }

    [Fact]
    public void Merge_adds_web_apps_and_skips_duplicate_urls()
    {
        var pinned = new List<DockItemConfig>
        {
            new() { Name = "Example", Target = "https://example.com", Url = "https://example.com" },
            new() { Name = "Example again", Target = "https://EXAMPLE.com/", Url = "https://EXAMPLE.com/" },
        };

        var merged = LaunchpadPins.Merge([], pinned);

        var entry = Assert.Single(merged);
        Assert.True(entry.IsWebApp);
        Assert.Equal("Example", entry.Name);
        Assert.Equal("https://example.com/", entry.WebUrl);
        Assert.True(entry.IsCustom);
        Assert.True(LaunchpadPins.SameEntry(entry, "https://EXAMPLE.com"));
    }

    [Fact]
    public void AdjustIcon_uses_the_cached_website_icon_for_a_web_app()
    {
        var file = Path.Combine(Path.GetTempPath(), "macdock-web-icon-" + Guid.NewGuid().ToString("N") + ".png");
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "macdock-web-" + Guid.NewGuid().ToString("N"))).FullName;
        var helper = typeof(LaunchpadIconTests).GetMethod("SaveTinyPng", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(helper);
        helper!.Invoke(null, [file]);
        try
        {
            var entry = new LaunchpadEntry("Example", "https://example.com/", "https://example.com/", true,
                webUrl: "https://example.com/", iconPath: file);
            var config = new DockConfig();
            var icon = LaunchpadModel.AdjustIcon(entry, config);
            Assert.NotNull(icon);
            Assert.Equal(128, ((System.Windows.Media.Imaging.BitmapSource)icon!).PixelWidth);
        }
        finally
        {
            File.Delete(file);
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Pin_rejects_a_target_that_does_not_exist()
    {
        var missing = Path.Combine(Path.GetTempPath(), "macdock-missing-" + Guid.NewGuid().ToString("N") + ".exe");

        int result = LaunchpadPins.Pin([missing], out int existing);

        Assert.Equal(-2, result);
        Assert.Equal(0, existing);
    }

    [Fact]
    public void Launchpad_items_round_trip_through_the_config_json()
    {
        var options = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } };
        var config = new DockConfig();
        config.LaunchpadItems.Add(new DockItemConfig { Name = "My App", Target = @"C:\Apps\MyApp.exe" });

        var json = JsonSerializer.Serialize(config, options);
        var back = JsonSerializer.Deserialize<DockConfig>(json, options);

        Assert.NotNull(back);
        var item = Assert.Single(back!.LaunchpadItems);
        Assert.Equal("My App", item.Name);
        Assert.Equal(@"C:\Apps\MyApp.exe", item.Target);
    }
}
