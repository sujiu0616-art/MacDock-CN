using MacDock.Core;

namespace MacDock.Tests;

public class OverlayAppsTests
{
    [Theory]
    [InlineData("Xaml_WindowedPopupClass")]   // Win11 桌面/任务栏右键菜单（标题"主机弹出窗口"）
    [InlineData("#32768")]                    // 经典 Win32 菜单
    [InlineData("NotifyIconOverflowWindow")]
    [InlineData("tooltips_class32")]
    [InlineData("MSCTFIME UI")]
    public void Shell_surfaces_do_not_count_as_app_windows(string cls)
    {
        Assert.True(OverlayApps.IsShellHostClass(cls));
    }

    [Theory]
    [InlineData("Chrome_WidgetWin_1")]
    [InlineData("MozillaWindowClass")]
    [InlineData("ApplicationFrameWindow")]    // UWP 框架窗交给调用方判断
    public void Real_app_classes_still_count_as_app_windows(string cls)
    {
        Assert.False(OverlayApps.IsShellHostClass(cls));
    }

    [Theory]
    [InlineData("XamlExplorerHostIslandWindow")]
    [InlineData("XamlExplorerHostIslandWindow_WASDK")]   // 桌面右键时前台就是它
    public void Shell_menu_hosts_are_recognized(string cls)
    {
        Assert.True(OverlayApps.IsShellMenuClass(cls));
    }

    [Fact]
    public void Shell_menus_hold_the_dock_open()
    {
        // 用户口径：任务栏托盘、桌面/任务栏右键菜单在屏时 Dock 不许收起
        Assert.True(OverlayApps.ShouldHoldDockOpen("Xaml_WindowedPopupClass"));
        Assert.True(OverlayApps.ShouldHoldDockOpen("NotifyIconOverflowWindow"));
        Assert.True(OverlayApps.ShouldHoldDockOpen("TopLevelWindowForOverflowXamlIsland"));
        // 常驻可见的宿主窗/真实应用不能按住 Dock
        Assert.False(OverlayApps.ShouldHoldDockOpen("XamlExplorerHostIslandWindow"));
        Assert.False(OverlayApps.ShouldHoldDockOpen("Chrome_WidgetWin_1"));
        Assert.False(OverlayApps.ShouldHoldDockOpen(null));
    }
}
