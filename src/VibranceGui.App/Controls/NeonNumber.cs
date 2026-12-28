using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace VibranceGui.App;

/// <summary>The level as a neon sign: white tubes, light in the colour of the game, a faint reflection below.</summary>
internal sealed class NeonNumber : FrameworkElement
{
    private static readonly Typeface Tubes = new(new FontFamily(new Uri("pack://application:,,,/vibranceGUI;component/Assets/Fonts/"), "./#Tilt Neon, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Brush Dead = Drawing.Brush(Color.FromRgb(0x77, 0x72, 0x9a));

    // From back to front. Each one is as bright as the shadow it stands for.
    private readonly DrawingVisual _mirror = new(), _wide = new(), _middle = new(), _tight = new(), _tubes = new();
    private readonly VisualCollection _visuals;
    private (string, Color, double, bool) _shown;

    public NeonNumber()
    {
        _visuals = new VisualCollection(this) { _mirror, _wide, _middle, _tight, _tubes };
        IsHitTestVisible = false; // Asks for the children, so it comes after them.
    }

    public double FontSize { get; set; } = 100;

    /// <summary>Height of the reflection, 0 for none.</summary>
    public double Reflection { get; set; }

    protected override int VisualChildrenCount => _visuals.Count;
    protected override Visual GetVisualChild(int index) => _visuals[index];

    /// <summary>Digits are 0.68 times as high as the font. The lower edge of the control is where they stand.</summary>
    protected override Size MeasureOverride(Size availableSize) => new(FontSize * 2.1, FontSize * 0.7);

    /// <param name="strength">0 to 1.</param>
    /// <param name="lit">False looks like a sign without power.</param>
    public void Show(int level, Color colour, double strength, bool lit)
    {
        string text = level.ToString(CultureInfo.InvariantCulture);
        if (_shown == (text, colour, strength, lit)) return;
        _shown = (text, colour, strength, lit);

        double scale = FontSize / 100, floor = FontSize * 0.7;
        var shape = new GeometryGroup();
        var digits = Format(text, FontSize);
        shape.Children.Add(digits.BuildGeometry(new Point(0, floor - digits.Baseline)));
        var percent = Format("%", FontSize * 0.44);
        shape.Children.Add(percent.BuildGeometry(new Point(digits.WidthIncludingTrailingWhitespace + 4 * scale, floor - percent.Baseline)));
        shape.Freeze();

        var light = Drawing.Brush(colour);
        Draw(_tubes, lit ? Brushes.White : Dead, shape, 0);
        Draw(_tight, lit ? light : null, shape, (6 + 6 * strength) * scale);
        Draw(_middle, lit ? light : null, shape, (20 + 20 * strength) * scale);
        Draw(_wide, lit ? light : null, shape, (46 + 60 * strength) * scale);

        if (Reflection <= 0) return;
        double axis = floor + 10 * scale;
        using (var context = _mirror.RenderOpen())
        {
            // The mask covers the box of what is drawn, so the box is fixed with a transparent rectangle.
            context.PushClip(new RectangleGeometry(new Rect(-10, axis, FontSize * 2.2, Reflection)));
            context.PushTransform(new MatrixTransform(1, 0, 0, -1, 0, 2 * axis));
            context.DrawGeometry(lit ? light : Dead, null, shape);
            context.Pop();
            context.DrawRectangle(Brushes.Transparent, null, new Rect(-10, axis, FontSize * 2.2, Reflection));
            context.Pop();
        }
        _mirror.Effect = Drawing.Blur(4 * scale);
        _mirror.Opacity = 0.3;
        _mirror.OpacityMask = Masks.FadeDown;
    }

    private static void Draw(DrawingVisual visual, Brush? brush, Geometry shape, double blur)
    {
        using var context = visual.RenderOpen();
        if (brush is null) return;
        context.DrawGeometry(brush, null, shape);
        visual.Effect = blur > 0 ? Drawing.Blur(blur) : null;
    }

    private FormattedText Format(string text, double size) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Tubes, size, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
}

internal static class Masks
{
    public static readonly Brush FadeDown = new LinearGradientBrush(Colors.Black, Colors.Transparent, 90).Frozen();
}
