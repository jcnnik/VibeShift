using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace VibranceGui.App;

/// <summary>Two layers of falling drops. Costs nothing unless <see cref="Falling"/> is set.</summary>
internal sealed class Rain : FrameworkElement
{
    private const int Tile = 260;
    private static readonly Geometry Drops = Geometry.Parse(
        "M30,10l-3,26M96,60l-2,19M150,22l-3,30M214,88l-3,24M58,132l-3,28M122,168l-2,18M188,190l-3,30M240,14l-2,17M16,214l-2,20M88,226l-3,24M168,116l-2,17").Frozen();
    private static readonly ImageSource Picture = DrawTile();

    private readonly DrawingVisual _near = new() { Transform = new TranslateTransform() }, _far = new() { Transform = new TranslateTransform(), Opacity = 0.5 };
    private readonly VisualCollection _visuals;
    private bool _falling;

    public Rain()
    {
        ClipToBounds = true;
        _visuals = new VisualCollection(this) { _far, _near };
        IsHitTestVisible = false; // Asks for the children, so it comes after them.
        SizeChanged += (_, _) => Draw();
    }

    /// <summary>Whether to draw the nearer, larger drops as well.</summary>
    public bool Near { get; set; } = true;

    public int FramesPerSecond { get; set; } = 60;

    public bool Falling
    {
        get => _falling;
        set
        {
            value &= Drawing.MayMove;
            if (_falling == value) return;
            _falling = value;
            Fall(_near, Tile, 620);
            Fall(_far, 150, 800);
        }
    }

    protected override int VisualChildrenCount => _visuals.Count;
    protected override Visual GetVisualChild(int index) => _visuals[index];

    private void Draw()
    {
        if (Near) Fill(_near, Tile);
        Fill(_far, 150);
    }

    private void Fill(DrawingVisual layer, double tile)
    {
        using var context = layer.RenderOpen();
        var brush = new ImageBrush(Picture) { TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, tile, tile) }.Frozen();
        context.DrawRectangle(brush, null, new Rect(0, -tile, ActualWidth + tile, ActualHeight + tile));
    }

    private void Fall(DrawingVisual layer, double tile, double milliseconds)
    {
        var transform = (TranslateTransform)layer.Transform;
        transform.BeginAnimation(TranslateTransform.XProperty, _falling ? Loop(-tile / 10) : null);
        transform.BeginAnimation(TranslateTransform.YProperty, _falling ? Loop(tile) : null);

        DoubleAnimation Loop(double distance)
        {
            var loop = new DoubleAnimation(0, distance, TimeSpan.FromMilliseconds(milliseconds)) { RepeatBehavior = RepeatBehavior.Forever };
            Timeline.SetDesiredFrameRate(loop, FramesPerSecond); // Otherwise as often as the display can, which nobody would see.
            return loop;
        }
    }

    private static ImageSource DrawTile()
    {
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
            context.DrawGeometry(null, new Pen(Drawing.Brush(Color.FromRgb(0xdb, 0xe4, 0xff), 0.75), 1.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, Drops);
        var bitmap = new RenderTargetBitmap(Tile * 2, Tile * 2, 192, 192, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return bitmap.Frozen();
    }
}
