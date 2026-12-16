namespace MacDock.Core;

/// <summary>
/// A critically/under-damped spring in the style of Apple's fluid-interface model:
/// Response is the undamped period in seconds, DampingRatio 1 = no overshoot.
/// Retargeting keeps the current value and velocity, so hover away mid-expand reverses smoothly.
/// </summary>
internal sealed class Spring
{
    const double StepSeconds = 1.0 / 240;
    readonly double _epsilon;

    public Spring(double value, double epsilon)
    {
        Value = Target = value;
        _epsilon = epsilon;
    }

    public double Value { get; private set; }
    public double Velocity { get; private set; }
    public double Target { get; set; }
    public double DampingRatio { get; set; } = 1;
    public double Response { get; set; } = 0.4;
    public bool IsSettled => Math.Abs(Target - Value) < _epsilon && Math.Abs(Velocity) < _epsilon;

    public void Snap(double value)
    {
        Value = Target = value;
        Velocity = 0;
    }

    public void Step(double seconds)
    {
        if (!(seconds > 0)) return;
        double omega = 2 * Math.PI / Math.Max(0.001, Response);
        double stiffness = omega * omega;
        double damping = 4 * Math.PI * DampingRatio / Math.Max(0.001, Response);
        // Fixed substeps keep the integration stable at any display refresh rate.
        double remaining = seconds;
        while (remaining > 0)
        {
            double dt = Math.Min(StepSeconds, remaining);
            double acceleration = -stiffness * (Value - Target) - damping * Velocity;
            Velocity += acceleration * dt;
            Value += Velocity * dt;
            remaining -= dt;
        }
        if (IsSettled)
        {
            Value = Target;
            Velocity = 0;
        }
    }
}
