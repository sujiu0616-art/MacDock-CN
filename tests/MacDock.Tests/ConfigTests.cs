using MacDock.Core;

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
        Assert.False(s.ReplaceTaskbar);
        Assert.Equal(DockEdge.Bottom, s.Edge);
        Assert.Equal("", s.Language);
        Assert.Equal("", s.Display);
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
