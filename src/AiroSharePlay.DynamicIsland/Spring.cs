// Adapted from Fuwni/dynamic-island-windows (MIT License, Copyright (c) 2026 mykolaichechelnytskyi)

namespace AiroSharePlay.DynamicIsland;

/// <summary>
/// Critically/underdamped spring solver for smooth notch width, height, and squish morphs.
/// </summary>
public sealed class Spring
{
    public double Value;
    public double Velocity;
    public double Target;
    public double Stiffness = 320;
    public double Damping = 26;

    public Spring(double value)
    {
        Value = Target = value;
    }

    public bool IsSettled => Math.Abs(Target - Value) < 0.15 && Math.Abs(Velocity) < 0.5;

    public void Step(double dt)
    {
        int n = Math.Max(1, (int)Math.Ceiling(dt / 0.004));
        double h = dt / n;
        for (int i = 0; i < n; i++)
        {
            double force = Stiffness * (Target - Value) - Damping * Velocity;
            Velocity += force * h;
            Value += Velocity * h;
        }
        if (IsSettled)
        {
            Value = Target;
            Velocity = 0;
        }
    }

    public void Snap(double value)
    {
        Value = Target = value;
        Velocity = 0;
    }
}
