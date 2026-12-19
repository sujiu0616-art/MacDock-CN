using MacDock.Core;

namespace MacDock.Tests;

public class IslandVisibilityTests
{
    [Fact]
    public void Shows_only_when_every_desktop_surface_is_clear()
    {
        Assert.True(IslandVisibility.CanShow(false, false, false, false, false, false, false, false));
    }

    public static IEnumerable<object[]> Blockers => new[]
    {
        new object[] { 0 }, new object[] { 1 }, new object[] { 2 }, new object[] { 3 },
        new object[] { 4 }, new object[] { 5 }, new object[] { 6 }, new object[] { 7 },
    };

    [Theory]
    [MemberData(nameof(Blockers))]
    public void Any_blocker_hides_the_island(int blocker)
    {
        bool[] b = new bool[8];
        b[blocker] = true;
        Assert.False(IslandVisibility.CanShow(b[0], b[1], b[2], b[3], b[4], b[5], b[6], b[7]));
    }

    [Fact]
    public void Covered_island_is_visible_only_while_the_dock_is_revealed()
    {
        Assert.False(IslandVisibility.IsVisible(true, true, true, 0));
        Assert.False(IslandVisibility.IsVisible(true, true, true, IslandVisibility.CoveredDockReveal));
        Assert.True(IslandVisibility.IsVisible(true, true, true, 0.2));

        // 无最大化覆盖时岛常驻，不依赖 Dock 露不露出来。
        Assert.True(IslandVisibility.IsVisible(true, true, false, 0));
        Assert.False(IslandVisibility.IsVisible(false, true, false, 0));  // gate
        Assert.False(IslandVisibility.IsVisible(true, false, false, 0));  // no media
    }

    [Theory]
    [InlineData(false, 0, true)]
    [InlineData(false, 1, true)]
    [InlineData(false, 0.5, false)]
    [InlineData(true, 0.999, true)]
    [InlineData(true, 0.5, false)]
    [InlineData(true, 0, false)]
    public void Clicks_are_accepted_only_when_the_island_is_stable_at_rest(bool covered, double dockReveal, bool expected)
    {
        Assert.Equal(expected, IslandVisibility.CanClickCapsule(
            shown: true, exiting: false, expanded: false,
            exitSettled: true, shapeSettled: true, screenCovered: covered, dockReveal: dockReveal));
    }

    [Fact]
    public void Minimal_exit_timeline_is_follow_morph_shrink_and_adds_up_to_three_quarters_of_a_second()
    {
        Assert.Equal(0.15, IslandMinimal.FollowSeconds, 6);
        Assert.Equal(0.25, IslandMinimal.MorphSeconds, 6);
        Assert.Equal(0.35, IslandMinimal.ShrinkSeconds, 6);
        Assert.Equal(0.75, IslandMinimal.TotalSeconds, 6);
        Assert.Equal(0, IslandMinimal.PhaseProgress(0, 0.15, 0.25), 6);
        Assert.Equal(1, IslandMinimal.PhaseProgress(0.40, 0.15, 0.25), 6);
        Assert.Equal(0.5, IslandMinimal.PhaseProgress(0.275, 0.15, 0.25), 6);
        // 进度环要完整落在小圆里面，且不压住中间的封面。
        Assert.True(IslandMinimal.RingRadiusDiu + IslandMinimal.RingStrokeDiu / 2 <= IslandMinimal.CircleDiameterDiu / 2);
        Assert.True(IslandMinimal.RingRadiusDiu - IslandMinimal.RingStrokeDiu / 2 >= IslandMinimal.CoverDiameterDiu / 2);
    }

    [Fact]
    public void Minimal_exit_shrink_uses_accelerating_ios_home_exit_curve()
    {
        Assert.Equal(0, IslandMinimal.IosHomeExitCurve(0), 6);
        Assert.Equal(1, IslandMinimal.IosHomeExitCurve(1), 6);
        double prev = 0;
        for (double x = 0; x <= 1.0001; x += 0.05)
        {
            double y = IslandMinimal.IosHomeExitCurve(x);
            Assert.True(y >= prev - 1e-9, $"curve went backwards at {x}");
            prev = y;
        }
        // ease-in：前半段走得比线性慢，末段加速；中点明显小于 0.5。
        Assert.True(IslandMinimal.IosHomeExitCurve(0.5) < 0.4, $"midpoint was {IslandMinimal.IosHomeExitCurve(0.5)}");
        Assert.True(IslandMinimal.IosHomeExitCurve(0.5) > 0.15);
        Assert.True(IslandMinimal.IosHomeExitCurve(0.85) > 0.75);
    }

    [Fact]
    public void Minimal_exit_suction_pulls_the_shrinking_circle_into_the_top_edge()
    {
        Assert.Equal(0, IslandMinimal.SuctionPull(0), 6);
        Assert.Equal(1, IslandMinimal.SuctionPull(1), 6);
        Assert.True(IslandMinimal.SuctionPull(0.5) < 0.5);
        Assert.Equal(0, IslandMinimal.SuctionStretch(0), 6);
        Assert.Equal(0, IslandMinimal.SuctionStretch(1), 6);
        Assert.True(IslandMinimal.SuctionStretch(0.5) > 0.99);
        // 末段 center 被拉到屏幕顶上沿之外，才能靠屏幕边缘裁出“吸进去”的效果。
        double centerEnd = 7 + IslandMinimal.CircleDiameterDiu / 2 - IslandMinimal.SuctionPullDistanceDiu;
        Assert.True(centerEnd < 0, $"circle center ended at {centerEnd}");
    }

    [Fact]
    public void No_clicks_while_hidden_exiting_expanded_or_moving()
    {
        Assert.False(IslandVisibility.CanClickCapsule(false, false, false, true, true, false, 0));
        Assert.False(IslandVisibility.CanClickCapsule(true, true, false, true, true, false, 0));
        Assert.False(IslandVisibility.CanClickCapsule(true, false, true, true, true, false, 0));
        Assert.False(IslandVisibility.CanClickCapsule(true, false, false, false, true, false, 0));  // slide-out/return spring moving
        Assert.False(IslandVisibility.CanClickCapsule(true, false, false, true, false, false, 0));  // shape still moving
    }
}
