using MacDock.Core;
using MacDock.Interop;

namespace MacDock.Tests;

public class IslandScreenStateTests
{
    static readonly RECT Work = new(0, 0, 2560, 1512);
    static readonly RECT IslandHome = new(1158, 10, 1394, 64);

    [Fact]
    public void Any_maximized_window_on_the_display_counts()
    {
        Assert.True(IslandScreenState.CoversIsland(true, false, new RECT(0, 0, 1000, 800), Work, IslandHome));
    }

    [Fact]
    public void Snapped_windows_touching_the_top_and_over_the_island_count()
    {
        // left/right halves and the two top quadrants all touch the top edge and reach the island's centre band
        Assert.True(IslandScreenState.CoversIsland(false, true, new RECT(0, 0, 1280, 1512), Work, IslandHome));
        Assert.True(IslandScreenState.CoversIsland(false, true, new RECT(1280, 0, 2560, 1512), Work, IslandHome));
        Assert.True(IslandScreenState.CoversIsland(false, true, new RECT(0, 0, 1280, 756), Work, IslandHome));
        Assert.True(IslandScreenState.CoversIsland(false, true, new RECT(1280, 0, 2560, 756), Work, IslandHome));
    }

    [Fact]
    public void Snapped_windows_away_from_the_top_or_not_over_the_island_do_not_count()
    {
        Assert.False(IslandScreenState.CoversIsland(false, true, new RECT(0, 756, 2560, 1512), Work, IslandHome));   // bottom half
        Assert.False(IslandScreenState.CoversIsland(false, true, new RECT(0, 0, 853, 1512), Work, IslandHome));     // left third, misses island
        Assert.False(IslandScreenState.CoversIsland(false, true, new RECT(1707, 0, 2560, 1512), Work, IslandHome)); // right third
        Assert.False(IslandScreenState.CoversIsland(false, true, new RECT(0, 100, 1280, 1512), Work, IslandHome));  // not at the top edge
        Assert.False(IslandScreenState.CoversIsland(false, false, new RECT(0, 0, 1280, 1512), Work, IslandHome));   // ordinary window
    }

    [Fact]
    public void Coverage_latch_hides_immediately_and_waits_for_the_restore_to_settle()
    {
        var latch = new IslandScreenState.CoverageLatch(100);
        Assert.False(latch.Covered);

        Assert.True(latch.Observe(detected: true, nowMs: 0));      // cover -> immediate
        Assert.False(latch.Observe(detected: true, nowMs: 50));
        Assert.False(latch.Observe(detected: false, nowMs: 100));  // clear starts
        Assert.False(latch.Observe(detected: false, nowMs: 150));  // 50 ms < 100 ms
        Assert.True(latch.Observe(detected: false, nowMs: 200));   // 100 ms stable -> clear
        Assert.False(latch.Observe(detected: false, nowMs: 300));
    }

    [Fact]
    public void Coverage_reappearing_cancels_the_pending_clear()
    {
        var latch = new IslandScreenState.CoverageLatch(100);
        latch.Observe(true, 0);
        latch.Observe(false, 120);                                 // clear pending since 120
        Assert.False(latch.Observe(true, 180));                    // still covered
        Assert.False(latch.Observe(false, 200));                   // new clear starts at 200
        Assert.False(latch.Observe(false, 280));
        Assert.True(latch.Observe(false, 300));
    }

    [Fact]
    public void Coverage_latch_clears_immediately_without_animation_settle_or_after_reset()
    {
        var fast = new IslandScreenState.CoverageLatch(0);
        Assert.True(fast.Observe(true, 0));
        Assert.True(fast.Observe(false, 10));

        var latch = new IslandScreenState.CoverageLatch(100);
        latch.Observe(true, 0);
        latch.Reset();
        Assert.False(latch.Covered);
        Assert.True(latch.Observe(true, 20));
    }
}
