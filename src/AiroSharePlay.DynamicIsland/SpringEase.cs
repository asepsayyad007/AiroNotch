// Adapted from Fuwni/dynamic-island-windows (MIT License, Copyright (c) 2026 mykolaichechelnytskyi)
using System.Windows;
using System.Windows.Media.Animation;

namespace AiroSharePlay.DynamicIsland;

/// <summary>
/// Spring-curved WPF easing function: responsive start, gentle overshoot, soft settle.
/// </summary>
public sealed class SpringEase : EasingFunctionBase
{
    public double DampingRatio { get; set; } = 0.72;

    public SpringEase()
    {
        EasingMode = EasingMode.EaseIn;
    }

    protected override double EaseInCore(double t)
    {
        const double w = 11;
        double z = Math.Clamp(DampingRatio, 0.05, 0.99);
        double wd = w * Math.Sqrt(1 - z * z);
        double v = 1 - Math.Exp(-z * w * t) * (Math.Cos(wd * t) + z * w / wd * Math.Sin(wd * t));
        return t >= 1 ? 1 : v;
    }

    protected override Freezable CreateInstanceCore() => new SpringEase();
}
