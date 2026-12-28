using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace VibranceGui.App;

/// <summary>The line between both sides of the picture. The value is its position in percent.</summary>
internal sealed class CompareLine : RangeBase
{
    private const double HandleY = 188, Top = 50, Reach = 24;

    private static readonly Pen White = new Pen(Brushes.White, 1.5).Frozen();
    private static readonly Pen Arrow = new Pen(Brushes.White, 1.8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }.Frozen();
    private static readonly Geometry Arrows = Geometry.Parse("M-4,-4 L-8,0 L-4,4 M4,-4 L8,0 L4,4").Frozen();
    private static readonly Brush Dark = Drawing.Brush(Color.FromArgb(0xC8, 12, 10, 26));
    private static readonly Brush LineFill = Fade(Colors.White);

    private Color _colour;
    private string _left = "", _right = "";

    public CompareLine()
    {
        Minimum = 16;
        Maximum = 84;
        Value = 52;
        SmallChange = 2;
        LargeChange = 10;
        Cursor = Cursors.SizeWE;
        Focusable = IsTabStop = true;
        IsKeyboardFocusedChanged += (_, _) => InvalidateVisual();
    }

    public double Position => ActualWidth * Value / 100;

    /// <param name="left">What the left side shows. Visible only while the mouse is on the line.</param>
    public void Show(Color colour, string left, string right)
    {
        (_colour, _left, _right) = (colour, left, right);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext context)
    {
        double x = Math.Round(Position);
        for (int i = 1; i <= 4; i++) context.DrawRectangle(Fade(Color.FromArgb(34, _colour.R, _colour.G, _colour.B)), null, new Rect(x - 1 - i * 2, 0, 2 + i * 4, ActualHeight));
        context.DrawRectangle(LineFill, null, new Rect(x - 1, 0, 2, ActualHeight));

        var middle = new Point(x, HandleY);
        var halo = new RadialGradientBrush(Color.FromArgb(0xB0, _colour.R, _colour.G, _colour.B), Color.FromArgb(0, _colour.R, _colour.G, _colour.B)) { GradientOrigin = new Point(0.5, 0.5) };
        halo.GradientStops[0].Offset = 0.5;
        context.DrawEllipse(halo.Frozen(), null, middle, 38, 38);
        context.DrawEllipse(Dark, White, middle, 19.25, 19.25);
        context.PushTransform(new TranslateTransform(middle.X, middle.Y));
        context.DrawGeometry(null, Arrow, Arrows);
        context.Pop();

        if (!IsMouseOver && !IsMouseCaptured && !IsKeyboardFocused) return;
        Caption(context, _left, x, toTheLeft: true);
        Caption(context, _right, x, toTheLeft: false);
    }

    private void Caption(DrawingContext context, string text, double x, bool toTheLeft)
    {
        var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(FontFamily, FontStyles.Normal, FontWeights.Medium, FontStretches.Normal), 14, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip)
        {
            MaxTextWidth = 240, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis,
        };
        double width = formatted.WidthIncludingTrailingWhitespace + 24, left = toTheLeft ? x - 16 - width : x + 16;
        context.DrawRoundedRectangle(Dark, null, new Rect(left, 62, width, 30), 15, 15);
        context.DrawText(formatted, new Point(left + 12, 62 + (30 - formatted.Height) / 2));
    }

    /// <summary>Only the line itself reacts to the mouse, not the whole picture.</summary>
    protected override HitTestResult? HitTestCore(PointHitTestParameters parameters)
    {
        var point = parameters.HitPoint;
        return Math.Abs(point.X - Position) <= Reach && point.Y >= Top && point.Y <= ActualHeight ? new PointHitTestResult(this, point) : null;
    }

    protected override void OnValueChanged(double oldValue, double newValue)
    {
        base.OnValueChanged(oldValue, newValue);
        InvalidateVisual();
    }

    protected override void OnMouseEnter(MouseEventArgs e) { base.OnMouseEnter(e); InvalidateVisual(); }
    protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); InvalidateVisual(); }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (IsMouseCaptured && ActualWidth > 0) Value = Math.Clamp(e.GetPosition(this).X / ActualWidth * 100, Minimum, Maximum);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        ReleaseMouseCapture();
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        double change = e.Key switch { Key.Left => -SmallChange, Key.Right => SmallChange, Key.PageDown => -LargeChange, Key.PageUp => LargeChange, _ => 0 };
        if (change == 0) return;
        Value = Math.Clamp(Value + change, Minimum, Maximum);
        e.Handled = true;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new RangeBaseAutomationPeer(this);

    private static LinearGradientBrush Fade(Color colour)
    {
        var none = Color.FromArgb(0, colour.R, colour.G, colour.B);
        return new LinearGradientBrush([new(none, 0), new(colour, 0.19), new(colour, 0.78), new(none, 1)], new Point(0, 0), new Point(0, 1)).Frozen();
    }
}
