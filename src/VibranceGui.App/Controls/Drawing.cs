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

    /// <summary>Changes a number smoothly, or at once if nothing should move.</summary>
    public static void Glide(this UIElement element, DependencyProperty property, double to, double milliseconds = 450)
    {
        if (!MayMove || milliseconds <= 0)
        {
            element.BeginAnimation(property, null);
            element.SetValue(property, to);
            return;
        }
        element.BeginAnimation(property, new DoubleAnimation(to, TimeSpan.FromMilliseconds(milliseconds)) { EasingFunction = new QuadraticEase() });
    }

    /// <summary>Goes on like a neon tube.</summary>
    public static void Flicker(this UIElement element)
    {
        if (!MayMove) return;
        var frames = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(550), FillBehavior = FillBehavior.Stop };
        foreach (var (opacity, percent) in new[] { (0.12, 0), (0.12, 18), (1, 22), (0.25, 28), (1, 36), (0.6, 42), (1.0, 50) })
            frames.KeyFrames.Add(new LinearDoubleKeyFrame(opacity, KeyTime.FromPercent(percent / 100.0)));
        element.BeginAnimation(UIElement.OpacityProperty, frames);
    }
}
