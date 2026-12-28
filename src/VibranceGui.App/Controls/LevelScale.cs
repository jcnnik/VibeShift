using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace VibranceGui.App;

/// <summary>A slider made of 51 tubes, one per percent. They light up to the level and are mirrored by the wet street.</summary>
internal sealed class LevelScale : RangeBase
{
    private static readonly Brush Dark = Drawing.Brush(Colors.White, 0.15);

    private readonly DrawingVisual _glow = new(), _tipGlow = new(), _mirror = new(), _tubes = new();
    private readonly VisualCollection _visuals;
    private Color _main = Colors.White, _second = Colors.White;
    private bool _lit;
    private int _wheel;

    public LevelScale()
    {
        _visuals = new VisualCollection(this) { _glow, _mirror, _tipGlow, _tubes };
        Minimum = 50;
        Maximum = 100;
        Value = 50;
        SmallChange = 1;
        LargeChange = 5;
        Focusable = true;
        IsTabStop = true;
        Cursor = Cursors.SizeWE;
        SizeChanged += (_, _) => Draw();
    }

    public double TubeWidth { get; set; } = 7;

    /// <summary>Height of the first tube. The last one is as high as the control.</summary>
    public double Low { get; set; } = 14;

    /// <summary>Height of the reflection below the control.</summary>
    public double Reflection { get; set; } = 30;

    /// <summary>The user moved it. Not raised when the value is set from code.</summary>
    public event Action<int>? Moved;

    public bool IsDragging => IsMouseCaptured;

    protected override int VisualChildrenCount => _visuals.Count;
    protected override Visual GetVisualChild(int index) => _visuals[index];

    // A Control expects its child to be a UIElement and would measure it.
    protected override Size MeasureOverride(Size constraint) => default;
    protected override Size ArrangeOverride(Size arrangeBounds) => arrangeBounds;

    /// <summary>Moves it like the user would. For the snapshot tool.</summary>
    internal void RaiseMovedForTest(int level) => MoveTo(level);

    /// <param name="main">Colour on the right.</param>
    /// <param name="second">Colour on the left.</param>
    /// <param name="lit">False looks like a sign without power, but it can still be moved.</param>
    public void Show(Color main, Color second, bool lit)
    {
        if ((_main, _second, _lit) == (main, second, lit)) return;
        (_main, _second, _lit) = (main, second, lit);
        Draw();
    }

    /// <summary>Without a background the gaps between the tubes would not react to the mouse.</summary>
    protected override void OnRender(DrawingContext context) =>
        context.DrawRectangle(Brushes.Transparent, null, new Rect(-4, -8, ActualWidth + 8, ActualHeight + 16));

    private double HeightOf(int level) => Low + (ActualHeight - Low) * PictureMath.Rise(level);

    private void Draw()
    {
        if (ActualWidth <= 0) return;
        int current = (int)Math.Round(Value);
        double strength = (current - 50) / 50.0, tip = HeightOf(current) + ActualHeight * 0.12, tipX = (current - 50) * Step;
        using (var context = _tubes.RenderOpen()) DrawTubes(context, current);

        using (var context = _tipGlow.RenderOpen())
        {
            if (_lit) context.DrawRoundedRectangle(Drawing.Brush(_main), null, new Rect(tipX - 2, ActualHeight - tip - 2, TubeWidth + 4, tip + 4), 4, 4);
        }
        _tipGlow.Effect = Drawing.Blur(ActualHeight * 0.24);

        using (var context = _glow.RenderOpen())
        {
            if (_lit && current > 50)
            {
                // The outline of the lit tubes, from the second colour to where the main one has got to.
                var figure = new PathFigure { StartPoint = new Point(0, ActualHeight), IsClosed = true };
                for (int level = 50; level <= current; level++)
                    figure.Segments.Add(new LineSegment(new Point((level - 50) * Step + TubeWidth / 2, ActualHeight - HeightOf(level)), false));
                figure.Segments.Add(new LineSegment(new Point(tipX + TubeWidth / 2, ActualHeight), false));
                context.DrawGeometry(new LinearGradientBrush(_second, Between(strength), 0).Frozen(), null, new PathGeometry([figure]).Frozen());
            }
        }
        _glow.Effect = Drawing.Blur(ActualHeight * 0.55);
        _glow.Opacity = 0.35 + 0.55 * strength;

        using (var context = _mirror.RenderOpen())
        {
            double top = ActualHeight + 4;
            var box = new Rect(0, top, ActualWidth, Reflection);
            context.PushClip(new RectangleGeometry(box));
            context.DrawRectangle(Brushes.Transparent, null, box); // The mask covers the box of what is drawn.
            context.PushTransform(new MatrixTransform(1, 0, 0, -1, 0, ActualHeight + top));
            DrawTubes(context, current);
            context.Pop();
            context.Pop();
        }
        _mirror.Effect = Drawing.Blur(3);
        _mirror.Opacity = 0.34;
        _mirror.OpacityMask = Masks.FadeDown;
    }

    private void DrawTubes(DrawingContext context, int current)
    {
        for (int level = 50; level <= 100; level++)
        {
            bool tip = _lit && level == current;
            double height = HeightOf(level) + (tip ? ActualHeight * 0.12 : 0);
            var brush = tip ? Brushes.White : _lit && level < current ? Drawing.Brush(Between((level - 50) / 50.0)) : Dark;
            context.DrawRoundedRectangle(brush, null, new Rect((level - 50) * Step, ActualHeight - height, TubeWidth, height), TubeWidth / 2, TubeWidth / 2);
        }
    }

    private Color Between(double share)
    {
        var (r, g, b) = PictureMath.Mix((_second.R, _second.G, _second.B), (_main.R, _main.G, _main.B), share);
        return Color.FromRgb(r, g, b);
    }

    protected override void OnValueChanged(double oldValue, double newValue)
    {
        base.OnValueChanged(oldValue, newValue);
        Draw();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        CaptureMouse();
        MoveTo(LevelAt(e.GetPosition(this).X));
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (IsMouseCaptured) MoveTo(LevelAt(e.GetPosition(this).X));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        ReleaseMouseCapture();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        // A touchpad sends many small steps, a wheel one of 120 per notch.
        _wheel += e.Delta;
        int steps = _wheel / 120;
        _wheel -= steps * 120;
        if (steps != 0) MoveTo(Value + steps);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        double? target = e.Key switch
        {
            Key.Left or Key.Down => Value - SmallChange,
            Key.Right or Key.Up => Value + SmallChange,
            Key.PageDown => Value - LargeChange,
            Key.PageUp => Value + LargeChange,
            Key.Home => Minimum,
            Key.End => Maximum,
            _ => null,
        };
        if (target is not double value) return;
        MoveTo(value);
        e.Handled = true;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private double Step => Math.Max(0, ActualWidth - TubeWidth) / 50;

    private double LevelAt(double x) => Step <= 0 ? Value : 50 + (x - TubeWidth / 2) / Step;

    private void MoveTo(double value)
    {
        int level = (int)Math.Round(Math.Clamp(value, Minimum, Maximum));
        if (level == (int)Math.Round(Value)) return;
        Value = level;
        Moved?.Invoke(level);
    }

    private sealed class Peer(LevelScale owner) : RangeBaseAutomationPeer(owner), System.Windows.Automation.Provider.IRangeValueProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
        protected override string GetClassNameCore() => nameof(LevelScale);
        public override object GetPattern(PatternInterface pattern) => pattern == PatternInterface.RangeValue ? this : base.GetPattern(pattern);

        void System.Windows.Automation.Provider.IRangeValueProvider.SetValue(double value)
        {
            if (!Owner.IsEnabled) throw new System.Windows.Automation.ElementNotEnabledException();
            ((LevelScale)Owner).MoveTo(value);
        }
        double System.Windows.Automation.Provider.IRangeValueProvider.Value => ((LevelScale)Owner).Value;
        bool System.Windows.Automation.Provider.IRangeValueProvider.IsReadOnly => !Owner.IsEnabled;
        double System.Windows.Automation.Provider.IRangeValueProvider.Minimum => ((LevelScale)Owner).Minimum;
        double System.Windows.Automation.Provider.IRangeValueProvider.Maximum => ((LevelScale)Owner).Maximum;
        double System.Windows.Automation.Provider.IRangeValueProvider.LargeChange => ((LevelScale)Owner).LargeChange;
        double System.Windows.Automation.Provider.IRangeValueProvider.SmallChange => ((LevelScale)Owner).SmallChange;
    }
}
