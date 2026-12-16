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
}
