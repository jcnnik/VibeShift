using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;

namespace VibranceGui.App;

/// <summary>Text of a menu entry that can be switched on, with a tick at its end.</summary>
internal sealed class MenuText : DockPanel
{
    private readonly TextBlock _text = new() { VerticalAlignment = VerticalAlignment.Center };

    public MenuText()
    {
        var tick = new Path
        {
            Data = Geometry.Parse("M2,7.5 L5.5,11 L12,3.5"), Stroke = Brushes.White, StrokeThickness = 2, Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Center,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
        };
        tick.SetBinding(VisibilityProperty, new Binding(nameof(ToggleButton.IsChecked)) { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(ToggleButton), 1), Converter = new BooleanToVisibilityConverter() });
        SetDock(tick, Dock.Right);
        Children.Add(tick);
        Children.Add(_text);
    }

    public string Text { get => _text.Text; set => _text.Text = value; }
}
