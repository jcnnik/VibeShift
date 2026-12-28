using System.Globalization;
using System.Windows;
using System.Windows.Media;
using VibranceGui.Ipc;

namespace VibranceGui.App;

/// <summary>The level as a neon sign: white tubes with a little light in the colour of the game.</summary>
internal sealed class NeonNumber : FrameworkElement
{
    private static readonly Typeface Tubes = new(new FontFamily(new Uri("pack://application:,,,/vibranceGUI;component/Assets/Fonts/"), "./#Tilt Neon, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Brush Dead = Drawing.Brush(Color.FromRgb(0x77, 0x72, 0x9a));

    // From back to front.
    private readonly DrawingVisual _wide = new() { Opacity = 0.45 }, _tight = new() { Opacity = 0.7 }, _tubes = new();
    private readonly VisualCollection _visuals;
    private (string, Color, double, bool) _shown;

    public NeonNumber()
    {
        _visuals = new VisualCollection(this) { _wide, _tight, _tubes };
        IsHitTestVisible = false; // Asks for the children, so it comes after them.
    }

    public double FontSize { get; set; } = 100;

    protected override int VisualChildrenCount => _visuals.Count;
    protected override Visual GetVisualChild(int index) => _visuals[index];

    /// <summary>Digits are 0.68 times as high as the font. The lower edge of the control is where they stand.</summary>
    protected override Size MeasureOverride(Size availableSize) => new(FontSize * 2.1, FontSize * 0.7);

    /// <param name="strength">0 to 1.</param>
    /// <param name="lit">False looks like a sign without power.</param>
    public void Show(int level, Color colour, double strength, bool lit)
    {
        string text = Level.Shown(level).ToString(CultureInfo.InvariantCulture);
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
        Draw(_tight, lit ? light : null, shape, (5 + 3 * strength) * scale);
        Draw(_wide, lit ? light : null, shape, (16 + 12 * strength) * scale);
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
