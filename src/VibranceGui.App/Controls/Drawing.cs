using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace VibranceGui.App;

/// <summary>Small helpers for everything that is drawn in code.</summary>
internal static class Drawing
{
    /// <summary>False if the user has switched off animations in Windows.</summary>
    public static bool MayMove => SystemParameters.ClientAreaAnimation;

    public static T Frozen<T>(this T value) where T : Freezable
    {
        value.Freeze();
        return value;
    }

    public static SolidColorBrush Brush(Color colour, double opacity = 1) => new SolidColorBrush(colour) { Opacity = opacity }.Frozen();

    public static BlurEffect Blur(double radius) => new BlurEffect { Radius = radius, RenderingBias = RenderingBias.Performance }.Frozen();

    public static LinearGradientBrush Slanted(Color from, Color to) => new LinearGradientBrush(from, to, new Point(0.2, 0), new Point(0.8, 1)).Frozen();

    private static readonly ConditionalWeakTable<UIElement, Dictionary<DependencyProperty, double>> Targets = [];

    /// <summary>Changes a number smoothly, or at once if nothing should move.</summary>
    public static void Glide(this UIElement element, DependencyProperty property, double to, double milliseconds = 200)
    {
        // Called with every step of the slider, mostly with the same value as before.
        var targets = Targets.GetOrCreateValue(element);
        if (targets.TryGetValue(property, out double before) && before == to) return;
        targets[property] = to;
        if (!MayMove || milliseconds <= 0)
        {
            element.BeginAnimation(property, null);
            element.SetValue(property, to);
            return;
        }
        element.BeginAnimation(property, new DoubleAnimation(to, TimeSpan.FromMilliseconds(milliseconds)) { EasingFunction = new QuadraticEase() });
    }

    /// <summary>Shows that something else is on display now.</summary>
    public static void FadeIn(this UIElement element)
    {
        if (MayMove) element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(120)) { FillBehavior = FillBehavior.Stop });
    }
}
