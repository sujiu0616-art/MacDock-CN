using MacDock.Core;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MacDock.Tests;

public class ConfigTests
{
    [Theory]
    [InlineData(4, 16)]
    [InlineData(500, 128)]
    [InlineData(48, 48)]
    public void Icon_sizes_are_kept_in_a_usable_range(double given, double expected)
    {
        var s = new DockSettings { IconSize = given, MagnifiedSize = 10 };
        s.Clamp();
        Assert.Equal(expected, s.IconSize);
        Assert.True(s.MagnifiedSize >= s.IconSize, "the magnified size is never smaller than the resting one");
        Assert.InRange(s.MagnificationRatio, DockSettings.MinMagnificationRatio, DockSettings.MaxMagnificationRatio);
    }

    [Fact]
    public void Changing_the_icon_size_keeps_the_same_magnification_ratio()
    {
        var s = new DockSettings { IconSize = 40, MagnifiedSize = 60 };
        s.Clamp();
        Assert.Equal(1.5, s.MagnificationRatio, 3);

        double ratio = s.MagnificationRatio;
        s.IconSize = 64;
        s.SetMagnificationRatio(ratio);
        Assert.Equal(96, s.MagnifiedSize);
        Assert.Equal(1.5, s.MagnificationRatio, 3);
    }

    [Fact]
    public void A_broken_legacy_ratio_falls_back_to_the_default()
    {
        // 旧配置里出现过 38/96（比值 2.5×）：超出 100%–200% 的旧值按默认比例迁移。
        var s = new DockSettings { IconSize = 38, MagnifiedSize = 96 };
        s.Clamp();
        Assert.Equal(38, s.IconSize);
        Assert.Equal(Math.Round(38 * DockSettings.DefaultMagnificationRatio), s.MagnifiedSize);
        // 默认比例 125% 乘到 38 会四舍五入到整数，允许取整误差。
        Assert.InRange(s.MagnificationRatio, DockSettings.DefaultMagnificationRatio - 0.02, DockSettings.DefaultMagnificationRatio + 0.02);
    }

    [Fact]
    public void Legacy_pinned_icon_settings_migrate_to_app_overrides_once()
    {
        var config = new DockConfig();
        config.Items.Add(new DockItemConfig { Target = @"C:\apps\a.exe", IconStyle = "fill", IconPath = @"C:\icons\a.png" });
        config.Items.Add(new DockItemConfig { Target = @"C:\apps\b.exe", IconStyle = "raw" });
        // 启动台已经设过显式样式：它是最后一次修改，迁移时不能被固定项旧值盖住。
        config.AppOverrides.Add(new AppOverride { Target = @"C:\apps\a.exe", IconStyle = "white", OpenAtStart = true });

        Assert.True(config.Migrate());

        var a = config.AppOverrideFor(@"C:\apps\a.exe");
        Assert.Equal("white", a!.IconStyle);
        Assert.Equal(@"C:\icons\a.png", a.IconPath);
        Assert.True(a.OpenAtStart);
        var b = config.AppOverrideFor(@"C:\apps\b.exe");
        Assert.Equal("raw", b!.IconStyle);
        Assert.All(config.Items, i => Assert.True(string.IsNullOrEmpty(i.IconStyle) && string.IsNullOrEmpty(i.IconPath)));
        Assert.False(config.Migrate());   // 第二次没有改动
    }

    [Fact]
    public void Defaults_leave_the_native_taskbar_alone()
    {
        var s = new DockSettings();
        // 这是一个单纯的 Dock，不替换任务栏：新配置也不许默认去动别人的任务栏（2026-12-16 用户明确）
        // Dock 固定在顶部，不提供位置设置。
        Assert.Null(typeof(DockSettings).GetProperty("Edge"));
        // 2026-12-20 用户要求把当时的实际配置作为默认：图标 40/50（125%）、Dock 常驻。
        Assert.False(s.AutoHide);
        Assert.Equal(40, s.IconSize);
        Assert.Equal(50, s.MagnifiedSize);
        Assert.Equal(1.25, s.MagnificationRatio, 3);
        Assert.Equal("", s.Language);
        Assert.Equal("", s.Display);
        Assert.True(s.MusicIsland);
        Assert.True(s.StartWithWindows);
        Assert.Equal("system", s.Theme);
        Assert.Equal(DockSettings.DefaultMagnificationRatio, s.MagnificationRatio, 3);
    }

    [Theory]
    [InlineData("dark", "dark")]
    [InlineData("LIGHT", "light")]
    [InlineData("", "system")]
    [InlineData("bogus", "system")]
    [InlineData(null, "system")]
    public void Theme_mode_is_normalized(string? given, string expected)
    {
        var s = new DockSettings { Theme = given! };
        s.Clamp();
        Assert.Equal(expected, s.Theme);
    }

    [Fact]
    public void Legacy_taskbar_and_menu_bar_settings_are_ignored()
    {
        // 已删除的 ReplaceTaskbar / TaskbarHotkey / SafeMode / MenuBar / MenuBarOnAllDisplays / TrayOrder
        // 仍可能留在旧配置里：反序列化不能因此失败，其余设置照常生效。
        const string json = """
            {
              "Settings": {
                "ReplaceTaskbar": true,
                "TaskbarHotkey": "Ctrl+Alt+Shift+B",
                "SafeMode": true,
                "MenuBar": true,
                "MenuBarOnAllDisplays": true,
                "TrayOrder": ["guid:leftover"],
                "Edge": "Top",
                "AutoHide": true
              }
            }
            """;
        var options = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } };
        var config = JsonSerializer.Deserialize<DockConfig>(json, options);
        Assert.NotNull(config);
        Assert.True(config.Settings.AutoHide);
        foreach (var removed in new[] { "ReplaceTaskbar", "TaskbarHotkey", "SafeMode", "MenuBar", "MenuBarOnAllDisplays", "TrayOrder", "Edge", "Genie" })
            Assert.Null(typeof(DockSettings).GetProperty(removed));
    }

    [Theory]
    [InlineData("gravitone:start", true)]
    [InlineData("windock:start", true)] // configurations from before the rename
    [InlineData("GRAVITONE:START", true)]
    [InlineData(@"C:\Windows\explorer.exe", false)]
    public void The_start_item_is_recognised_under_its_old_and_new_name(string target, bool expected)
    {
        Assert.Equal(expected, StartMenu.IsTarget(target));
    }
}
