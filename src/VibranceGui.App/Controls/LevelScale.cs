using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace VibranceGui.App;

/// <summary>A slider drawn as one mark per percent. The marks get more colourful to the right.</summary>
internal sealed class LevelScale : RangeBase
{
    private const double MarkWidth = 5, LowMark = 34, HighMark = 60;
    private static readonly Brush[] Colours = [.. Enumerable.Range(50, 51).Select(Colour)];

    public static readonly DependencyProperty CurrentBrushProperty = DependencyProperty.Register(
        nameof(CurrentBrush), typeof(Brush), typeof(LevelScale), new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty RestBrushProperty = DependencyProperty.Register(
        nameof(RestBrush), typeof(Brush), typeof(LevelScale), new FrameworkPropertyMetadata(Brushes.LightGray, FrameworkPropertyMetadataOptions.AffectsRender));

    private int _wheel;

    public LevelScale()
    {
        Minimum = 50;
        Maximum = 100;
        Value = 50;
        SmallChange = 1;
        LargeChange = 5;
        Height = HighMark;
        Focusable = true;
        IsTabStop = true;
        Cursor = Cursors.SizeWE;
        IsEnabledChanged += (_, _) => InvalidateVisual();
    }

    /// <summary>The user moved it. Not raised when the value is set from code.</summary>
    public event Action<int>? Moved;

    public Brush CurrentBrush { get => (Brush)GetValue(CurrentBrushProperty); set => SetValue(CurrentBrushProperty, value); }
    public Brush RestBrush { get => (Brush)GetValue(RestBrushProperty); set => SetValue(RestBrushProperty, value); }

    public bool IsDragging => IsMouseCaptured;

    /// <summary>Moves it like the user would. For the snapshot tool.</summary>
    internal void RaiseMovedForTest(int level) => MoveTo(level);

    protected override void OnRender(DrawingContext context)
    {
        // Without a background the gaps between the marks would not react to the mouse.
        context.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        int current = (int)Math.Round(Value);
        double step = Step, middle = ActualHeight / 2;
        for (int i = 0; i <= 50; i++)
        {
            int level = 50 + i;
            bool here = level == current && IsEnabled;
            double height = here ? HighMark : LowMark;
            var brush = here ? CurrentBrush : level < current && IsEnabled ? Colours[i] : RestBrush;
            context.DrawRoundedRectangle(brush, null, new Rect(i * step, middle - height / 2, MarkWidth, height), MarkWidth / 2, MarkWidth / 2);
        }
    }

    protected override void OnValueChanged(double oldValue, double newValue)
    {
        base.OnValueChanged(oldValue, newValue);
        InvalidateVisual();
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

    private double Step => Math.Max(0, ActualWidth - MarkWidth) / 50;

    private double LevelAt(double x) => Step <= 0 ? Value : 50 + (x - MarkWidth / 2) / Step;

    private void MoveTo(double value)
    {
        int level = (int)Math.Round(Math.Clamp(value, Minimum, Maximum));
        if (level == (int)Math.Round(Value)) return;
        Value = level;
        Moved?.Invoke(level);
    }

    private static Brush Colour(int level)
    {
        var (r, g, b) = PictureMath.MarkColour(level);
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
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
