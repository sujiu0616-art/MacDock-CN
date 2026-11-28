using MacDock.Interop;
using MacDock.Core;
using static MacDock.Interop.NativeMethods;

namespace MacDock.Tests;

public class FullscreenGeometryTests
{
    // 本机实测：2560x1600 显示器
    static readonly RECT Screen = new(0, 0, 2560, 1600);

    [Fact]
    public void A_window_exactly_on_the_screen_covers_it()
    {
        Assert.True(FullscreenGeometry.CoversScreen(new RECT(0, 0, 2560, 1600), Screen));
    }

    [Theory]
    [InlineData(2)]   // 播放器留 2px 边
    [InlineData(4)]
    [InlineData(8)]   // 容差上限
    public void A_window_a_few_pixels_smaller_still_covers(int inset)
    {
        var rect = new RECT(inset, inset, 2560 - inset, 1600 - inset);
        Assert.True(FullscreenGeometry.CoversScreen(rect, Screen));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]   // 容差上限：游戏无边框模式偶尔外扩
    public void A_window_a_few_pixels_larger_still_covers(int outset)
    {
        var rect = new RECT(-outset, -outset, 2560 + outset, 1600 + outset);
        Assert.True(FullscreenGeometry.CoversScreen(rect, Screen));
    }

    // 2026-11-29 的 bug：150% 缩放下最大化的 UWP 窗口是 (-11,-11) 2582x1622，
    // 四边都在屏幕外；旧判据只检查"是否盖满"，于是 Dock 被收起来 6 秒。
    [Fact]
    public void A_maximized_window_with_the_dwm_invisible_border_does_not_cover()
    {
        var maximized = new RECT(-11, -11, -11 + 2582, -11 + 1622);
        Assert.False(FullscreenGeometry.CoversScreen(maximized, Screen));
    }

    [Theory]
    [InlineData(9)]
    [InlineData(11)]
    [InlineData(59)]  // HANDOVER 里记录的另一种最大化矩形 (-11,-59)
    public void Overshooting_the_tolerance_is_not_fullscreen(int outset)
    {
        var rect = new RECT(-outset, -outset, 2560 + outset, 1600 + outset);
        Assert.False(FullscreenGeometry.CoversScreen(rect, Screen));
    }

    [Fact]
    public void A_merely_large_window_does_not_cover()
    {
        Assert.False(FullscreenGeometry.CoversScreen(new RECT(100, 100, 2000, 1200), Screen));
    }

    [Fact]
    public void A_window_that_stops_short_at_the_bottom_does_not_cover()
    {
        // 任务栏没被替换时最大化的普通窗口：顶边让开，底边差一截
        Assert.False(FullscreenGeometry.CoversScreen(new RECT(-11, 0, 2571, 1560), Screen));
    }
}
