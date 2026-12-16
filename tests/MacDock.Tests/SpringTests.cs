using MacDock.Core;

namespace MacDock.Tests;

public class SpringTests
{
    static void Run(Spring spring, double seconds)
    {
        double dt = 1.0 / 120;
        for (double t = 0; t < seconds; t += dt) spring.Step(dt);
    }

    [Fact]
    public void Critically_damped_spring_reaches_target_without_visible_overshoot()
    {
        var spring = new Spring(0, 0.001) { Target = 1, Response = 0.35, DampingRatio = 1 };
        double peak = 0;
        for (int i = 0; i < 180; i++)
        {
            spring.Step(1.0 / 120);
            peak = Math.Max(peak, spring.Value);
        }
        Assert.True(spring.IsSettled);
        Assert.InRange(peak, 0.99, 1.02);
        Assert.Equal(1, spring.Value, 3);
        Assert.Equal(0, spring.Velocity, 4);
    }

    [Fact]
    public void Underdamped_spring_overshoots_then_settles()
    {
        var spring = new Spring(0, 0.001) { Target = 1, Response = 0.4, DampingRatio = 0.55 };
        double peak = 0;
        for (int i = 0; i < 300; i++) { spring.Step(1.0 / 120); peak = Math.Max(peak, spring.Value); }
        Assert.True(peak > 1.03, $"peak was {peak}");
        Assert.True(spring.IsSettled);
        Assert.Equal(1, spring.Value, 3);
    }

    [Fact]
    public void Retargeting_keeps_value_and_velocity_for_interruptible_motion()
    {
        var spring = new Spring(0, 0.001) { Target = 1, Response = 0.42, DampingRatio = 0.82 };
        Run(spring, 0.12);
        double value = spring.Value, velocity = spring.Velocity;
        Assert.True(value > 0 && value < 1);
        Assert.True(velocity > 0);
        spring.Target = 0;
        Assert.Equal(value, spring.Value);
        Assert.Equal(velocity, spring.Velocity);
        Run(spring, 2.5);
        Assert.True(spring.IsSettled);
        Assert.Equal(0, spring.Value, 3);
    }

    [Fact]
    public void Frame_sized_step_and_many_small_steps_agree()
    {
        var a = new Spring(0, 0.001) { Target = 1, Response = 0.4, DampingRatio = 0.85 };
        var b = new Spring(0, 0.001) { Target = 1, Response = 0.4, DampingRatio = 0.85 };
        a.Step(1.0 / 60);
        b.Step(1.0 / 240);
        b.Step(1.0 / 240);
        b.Step(1.0 / 240);
        b.Step(1.0 / 240);
        Assert.Equal(a.Value, b.Value, 6);
        Assert.Equal(a.Velocity, b.Velocity, 6);
    }

    [Fact]
    public void Dock_reveal_is_edge_responsive_yet_eases_from_rest()
    {
        const double dt = 1.0 / 120;
        var s = new Spring(1, 0.0015) { Target = 0, Response = 0.22, DampingRatio = 1.0 };
        s.Step(dt);
        double firstFrameMove = 1 - s.Value;
        Assert.True(firstFrameMove < 0.05, $"first frame moved {firstFrameMove:P1}");
        double t = dt;
        while (s.Value > 0.01 && t < 2) { s.Step(dt); t += dt; }
        Assert.InRange(t, 0.18, 0.32);
    }

    [Fact]
    public void Dock_retract_is_gentler_and_matches_island_close_tempo()
    {
        const double dt = 1.0 / 120;
        var reveal = new Spring(1, 0.0015) { Target = 0, Response = 0.22, DampingRatio = 1.0 };
        var hide = new Spring(0, 0.0015) { Target = 1, Response = 0.45, DampingRatio = 1.0 };
        hide.Step(dt);
        Assert.True(hide.Value < 0.05, $"first frame retracted {hide.Value:P1}");
        double tr = 0, th = 0;
        while (reveal.Value > 0.01 && tr < 2) { reveal.Step(dt); tr += dt; }
        while (hide.Value < 0.99 && th < 2) { hide.Step(dt); th += dt; }
        Assert.InRange(th, 0.40, 0.60);
        Assert.True(th > tr * 1.7, $"retract {th:0.000}s should be clearly gentler than reveal {tr:0.000}s");
        Assert.True(hide.Value <= 1.0001);
    }
}
