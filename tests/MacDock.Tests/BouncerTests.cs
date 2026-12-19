using MacDock.Core;

namespace MacDock.Tests;

public class BouncerTests
{
    [Fact]
    public void Attention_remembers_its_source_window_and_stop_clears_it()
    {
        var bounce = new Bouncer();
        var hwnd = new IntPtr(0x1234);

        bounce.Start(BounceKind.Attention, 1.0, hwnd, 4242);

        Assert.Equal(BounceKind.Attention, bounce.Kind);
        Assert.Equal(hwnd, bounce.AttentionWindow);
        Assert.Equal(4242u, bounce.AttentionPid);

        bounce.Stop(2.0);

        Assert.False(bounce.IsActive);
        Assert.Equal(IntPtr.Zero, bounce.AttentionWindow);
        Assert.Equal(0u, bounce.AttentionPid);
    }

    [Fact]
    public void Launch_has_no_attention_source_and_attention_refreshes_it()
    {
        var bounce = new Bouncer();
        bounce.Start(BounceKind.Launch, 0.0);
        Assert.Equal(IntPtr.Zero, bounce.AttentionWindow);

        var first = new IntPtr(0x2000);
        bounce.Start(BounceKind.Attention, 1.0, first, 10);
        Assert.Equal(first, bounce.AttentionWindow);
        Assert.Equal(10u, bounce.AttentionPid);

        var second = new IntPtr(0x3000);
        bounce.Start(BounceKind.Attention, 2.0, second, 20);
        Assert.Equal(second, bounce.AttentionWindow);
        Assert.Equal(20u, bounce.AttentionPid);
    }
}
