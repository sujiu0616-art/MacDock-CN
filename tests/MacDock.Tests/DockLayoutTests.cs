using MacDock.Core;

namespace MacDock.Tests;

public class DockLayoutTests
{
    static readonly DockMetrics Metrics = new(48, 80);

    static List<DockSlot> Icons(int n) => Enumerable.Repeat(new DockSlot(true, 1), n).ToList();

    [Fact]
    public void At_rest_the_dock_is_centred_and_every_icon_has_its_resting_size()
    {
        var layout = new DockLayout();
        layout.Compute(Metrics, Icons(8), 1920, pointer: null, amount: 0);

        Assert.All(layout.Sizes, s => Assert.Equal(48, s, 3));
        double left = layout.PlateStart, right = 1920 - layout.PlateEnd;
        Assert.Equal(left, right, 3);
    }

    [Fact]
    public void At_rest_every_gap_between_icons_is_the_configured_gap()
    {
        // 回归：槽位宽度含"自己右侧那份间隙"，图标中心若用它的一半来算，整排会右移半个 Gap
        //（IconSize 48 时 4.08 DIU，左右边距差 8.16）。
        var layout = new DockLayout();
        layout.Compute(Metrics, Icons(8), 1920, pointer: null, amount: 0);

        for (int i = 0; i < layout.Starts.Length - 1; i++)
        {
            double gap = layout.Starts[i + 1] - (layout.Starts[i] + layout.Sizes[i]);
            Assert.Equal(Metrics.Gap, gap, 3);
        }
        // 首尾图标到玻璃板内缘的距离一致 = 整排居中
        double firstInset = layout.Starts[0] - layout.PlateStart;
        double lastInset = layout.PlateEnd - (layout.Starts[^1] + layout.Sizes[^1]);
        Assert.Equal(firstInset, lastInset, 3);
    }

    [Fact]
    public void The_icon_under_the_pointer_grows_to_the_magnified_size_and_its_neighbours_less()
    {
        var layout = new DockLayout();
        var slots = Icons(9);
        layout.Compute(Metrics, slots, 1920, pointer: null, amount: 0);
        double centre = layout.Starts[4] + layout.Sizes[4] / 2;

        layout.Compute(Metrics, slots, 1920, pointer: centre, amount: 1);

        Assert.Equal(80, layout.Sizes[4], 1);
        Assert.True(layout.Sizes[3] < layout.Sizes[4] && layout.Sizes[3] > 48);
        Assert.True(layout.Sizes[0] < layout.Sizes[3]);
        Assert.Equal(4, layout.ItemAt(centre));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1920)]
    public void Magnified_near_a_screen_edge_the_plate_never_leaves_the_screen(double pointer)
    {
        var layout = new DockLayout();
        layout.Compute(Metrics, Icons(30), 1920, pointer, amount: 1);

        Assert.True(layout.PlateStart >= 0);
        Assert.True(layout.PlateEnd <= 1920 + 0.001);
    }

    [Fact]
    public void An_entry_fading_out_takes_no_room_once_gone()
    {
        var layout = new DockLayout();
        var slots = Icons(5);
        layout.Compute(Metrics, slots, 1920, null, 0);
        double full = layout.PlateEnd - layout.PlateStart;

        slots[2] = new DockSlot(true, 0);
        layout.Compute(Metrics, slots, 1920, null, 0);

        Assert.Equal(full - 48 - Metrics.Gap, layout.PlateEnd - layout.PlateStart, 3);
        Assert.Equal(0, layout.Sizes[2], 3);
    }

    [Fact]
    public void Separators_keep_their_width_when_magnified()
    {
        var layout = new DockLayout();
        var slots = new List<DockSlot> { new(true, 1), new(false, 1), new(true, 1) };
        layout.Compute(Metrics, slots, 1920, null, 0);
        double pointer = layout.Starts[1] + layout.Sizes[1] / 2;

        layout.Compute(Metrics, slots, 1920, pointer, 1);

        Assert.Equal(Metrics.SeparatorWidth, layout.Sizes[1], 3);
    }

    [Fact]
    public void Metrics_that_already_fit_are_not_changed()
    {
        var fit = DockLayout.FitMetrics(Metrics, Icons(8), 1920);

        Assert.Equal(Metrics.IconSize, fit.IconSize);
        Assert.Equal(Metrics.MaxSize, fit.MaxSize);
    }

    [Fact]
    public void A_retracted_dock_slides_fully_out_so_the_island_returns_to_its_home_position()
    {
        // 高倍率旧配置（38 → 96）收起后仍按 MaxSize 算会让岛永久下偏；收起时放大必须按当前 0 算。
        var high = new DockMetrics(38, 96);
        Assert.True(IslandDockYield.VisualBottom(high, magnify: 0, hide: 1) <= 0,
            "hidden dock body must be fully off-screen");

        // 静止但可见时岛屿在玻璃板下方；完全放大时在放大图标下方。
        var rest = IslandDockYield.VisualBottom(high, magnify: 0, hide: 0);
        var full = IslandDockYield.VisualBottom(high, magnify: 1, hide: 0);
        Assert.Equal(high.EdgeGap + high.PlateThickness, rest, 3);
        Assert.Equal(high.EdgeGap + high.Pad + high.MaxSize, full, 3);
        Assert.Equal(rest + 5.4, IslandDockYield.YieldTopDiu(high, 0, 0, 5.4), 3);
    }

    [Fact]
    public void Many_large_icons_shrink_to_stay_on_screen_and_keep_the_ratio()
    {
        var configured = new DockMetrics(96, 192);
        var slots = Icons(40);
        var fit = DockLayout.FitMetrics(configured, slots, 1706, safeMargin: 8);

        Assert.True(fit.IconSize < configured.IconSize, "40 个 96px 图标在 1706 DIU 宽里必须收缩");
        Assert.Equal(2.0, fit.MaxSize / fit.IconSize, 3);

        var layout = new DockLayout();
        layout.Compute(fit, slots, 1706, null, 0);
        Assert.True(layout.PlateStart >= 7.5);
        Assert.True(layout.PlateEnd <= 1706 - 7.5);
        Assert.True(layout.Starts[0] >= 0);
        Assert.True(layout.Starts[^1] + layout.Sizes[^1] <= 1706);

        // 指针移到每一个图标中心放大后，整块板仍然在安全边距内，点击的索引也对得上。
        for (int i = 0; i < slots.Count; i++)
        {
            var rest = new DockLayout();
            rest.Compute(fit, slots, 1706, null, 0);
            double centre = rest.Starts[i] + rest.Sizes[i] / 2;
            layout.Compute(fit, slots, 1706, centre, 1);
            Assert.True(layout.PlateStart >= 7.5, $"hover {i}: plate start {layout.PlateStart}");
            Assert.True(layout.PlateEnd <= 1706 - 7.5, $"hover {i}: plate end {layout.PlateEnd}");
            Assert.Equal(i, layout.ItemAt(centre));
        }
    }
}
