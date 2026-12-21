using MacDock.Core;
using MacDock.Interop;
using MacDock.UI;
using Xunit;

namespace MacDock.Tests;

public class TaskbarYieldTests
{
    static RECT Rect(int l, int t, int r, int b) => new() { Left = l, Top = t, Right = r, Bottom = b };

    [Theory]
    [InlineData(0, 0, 2560, 48, 0, 0, 2560, 1600, 2)]
    [InlineData(0, 1552, 2560, 1600, 0, 0, 2560, 1600, 4)]
    [InlineData(0, 0, 48, 1600, 0, 0, 2560, 1600, 1)]
    [InlineData(2512, 0, 2560, 1600, 0, 0, 2560, 1600, 3)]
    public void Taskbar_edge_is_detected_from_its_rectangle(int l, int t, int r, int b, int bl, int bt, int br, int bb, int expected)
    {
        Assert.Equal(expected, (int)TaskbarState.EdgeOf(Rect(l, t, r, b), Rect(bl, bt, br, bb)));
    }

    [Fact]
    public void Same_edge_top_and_bottom_yield_by_taskbar_thickness()
    {
        var bottom = new TaskbarLayout(true, TaskbarEdge.Bottom, 48, default);
        var top = new TaskbarLayout(true, TaskbarEdge.Top, 48, default);
        Assert.Equal(48, TaskbarState.SameEdgeYieldPx(true, top));
        Assert.Equal(0, TaskbarState.SameEdgeYieldPx(true, bottom));
        Assert.Equal(48, TaskbarState.SameEdgeYieldPx(false, bottom));
        Assert.Equal(0, TaskbarState.SameEdgeYieldPx(false, top));
    }

    [Fact]
    public void Left_right_or_missing_taskbar_never_yields_vertically()
    {
        var left = new TaskbarLayout(true, TaskbarEdge.Left, 60, default);
        var none = default(TaskbarLayout);
        foreach (bool dockTop in new[] { true, false })
        {
            Assert.Equal(0, TaskbarState.SameEdgeYieldPx(dockTop, left));
            Assert.Equal(0, TaskbarState.SameEdgeYieldPx(dockTop, none));
        }
    }

    [Fact]
    public void Dock_position_and_resident_defaults_are_stable()
    {
        var s = new DockSettings();
        Assert.Equal("top", s.Position);
        Assert.Equal("top", DockSettings.NormalizePosition("TOP"));
        Assert.Equal("bottom", DockSettings.NormalizePosition(" bottom "));
        Assert.Equal("top", DockSettings.NormalizePosition("left"));
        Assert.True(s.ResidentOnMaximized);
        Assert.True(s.DesktopEdgeReveal);
        Assert.Null(s.DesktopEdgeGap);

        s.Position = "left";
        s.DesktopEdgeGap = 99;
        s.Clamp();
        Assert.Equal("top", s.Position);
        Assert.Equal(40, s.DesktopEdgeGap);
    }

    [Fact]
    public void Island_position_normalizes_and_bottom_home_sits_above_work_bottom()
    {
        var s = new DockSettings();
        Assert.Equal("auto", s.IslandPosition);
        Assert.Equal("top", DockSettings.NormalizeIslandPosition("TOP"));
        Assert.Equal("bottom", DockSettings.NormalizeIslandPosition(" bottom "));
        Assert.Equal("auto", DockSettings.NormalizeIslandPosition("left"));
        Assert.Equal("slide", s.DesktopExitStyle);
        Assert.Equal("instant", DockSettings.NormalizeDesktopExitStyle("INSTANT"));
        Assert.Equal("slide", DockSettings.NormalizeDesktopExitStyle("fade"));
        s.IslandPosition = "left";
        s.Clamp();
        Assert.Equal("auto", s.IslandPosition);

        var display = new Display(IntPtr.Zero, "DISPLAY1", Rect(0, 0, 2560, 1600), Rect(0, 48, 2560, 1600), true, 1.0);
        var top = MusicIslandWindow.CompactScreenRect(display);
        var bottom = MusicIslandWindow.CompactScreenRect(display, atBottom: true);
        Assert.True(top.Top >= 48);
        Assert.True(bottom.Top > 800);
        Assert.True(bottom.Bottom <= 1600);
    }

    [Fact]
    public void Custom_edge_gap_is_used_only_when_supplied()
    {
        var auto = new DockMetrics(40, 50);
        var custom = new DockMetrics(40, 50, 14);
        Assert.Equal(4, auto.EdgeGap);
        Assert.Equal(14, custom.EdgeGap);
        Assert.Equal(14, DockLayout.FitMetrics(custom, [new DockSlot(true, 1)], 1000).EdgeGap);
    }
}
