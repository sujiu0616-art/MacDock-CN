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
    }

    [Fact]
    public void Defaults_leave_the_native_taskbar_alone()
    {
        var s = new DockSettings();
        // 这是一个单纯的 Dock，不替换任务栏：新配置也不许默认去动别人的任务栏（2026-12-16 用户明确）
        // Fresh installs use the top edge above the native bottom taskbar, auto-hidden like the original macOS-style setup.
        Assert.Equal(DockEdge.Top, s.Edge);
        Assert.True(s.AutoHide);
        Assert.Equal("", s.Language);
        Assert.Equal("", s.Display);
        Assert.True(s.MusicIsland);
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
        Assert.Equal(DockEdge.Top, config.Settings.Edge);
        Assert.True(config.Settings.AutoHide);
        foreach (var removed in new[] { "ReplaceTaskbar", "TaskbarHotkey", "SafeMode", "MenuBar", "MenuBarOnAllDisplays", "TrayOrder" })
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
