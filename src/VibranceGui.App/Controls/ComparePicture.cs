using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VibranceGui.App;

/// <summary>
/// The test picture, unchanged on the left and with more colour on the right of a line that can be dragged. The value
/// is the position of the line in percent.
/// </summary>
internal sealed class ComparePicture : RangeBase
{
    /// <summary>Which part of the picture stays visible if it is higher than the control. 0 is the top.</summary>
    private const double VerticalAnchor = 0.62;

    private static readonly Brush HandleInk = Frozen(new SolidColorBrush(Color.FromRgb(0x17, 0x21, 0x2b)));
    private static readonly Brush HandleShadow = Frozen(new SolidColorBrush(Color.FromArgb(0x30, 0x0d, 0x16, 0x1f)));
    private static readonly Pen Arrow = Frozen(new Pen(HandleInk, 1.8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round });
    private static readonly Geometry Arrows = Frozen(Geometry.Parse("M-3.5,-4 L-7,0 L-3.5,4 M3.5,-4 L7,0 L3.5,4"));

    public static readonly DependencyProperty PictureProperty = DependencyProperty.Register(
        nameof(Picture), typeof(Uri), typeof(ComparePicture), new FrameworkPropertyMetadata(null, (d, _) => ((ComparePicture)d).Reload()));

    private byte[] _pixels = [], _changed = [];
    private BitmapSource? _original;
    private WriteableBitmap? _colourful;
    private double _factor = 1;
    private bool _comparing;

    public ComparePicture()
    {
        Minimum = 4;
        Maximum = 96;
        Value = 50;
        SmallChange = 2;
        LargeChange = 10;
        ClipToBounds = true;
        IsTabStop = Focusable = false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        SizeChanged += (_, _) => Reload();
        Loaded += (_, _) => Reload();
    }

    public Uri? Picture { get => (Uri?)GetValue(PictureProperty); set => SetValue(PictureProperty, value); }

    /// <param name="comparing">False shows a single picture without the line.</param>
    /// <param name="factor">Colour of the right side, or of the whole picture if there is no line.</param>
    public void Show(bool comparing, double factor)
    {
        bool sameColour = Math.Abs(factor - _factor) < 0.0005;
        if (sameColour && comparing == _comparing) return;
        _comparing = comparing;
        IsTabStop = Focusable = comparing;
        Cursor = comparing ? Cursors.SizeWE : null;
        _factor = factor;
        if (!sameColour) Recolour();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext context)
    {
        if (_original is null || ActualWidth <= 0) return;
        double height = ActualWidth * _original.PixelHeight / _original.PixelWidth;
        var place = new Rect(0, (ActualHeight - height) * VerticalAnchor, ActualWidth, height);
        ImageSource changed = _colourful is null || Math.Abs(_factor - 1) < 0.0005 ? _original : _colourful;
        if (!_comparing)
        {
            context.DrawImage(changed, place);
            return;
        }

        double x = Math.Round(ActualWidth * Value / 100);
        context.DrawImage(_original, place);
        context.PushClip(new RectangleGeometry(new Rect(x, 0, Math.Max(0, ActualWidth - x), ActualHeight)));
        context.DrawImage(changed, place);
        context.Pop();

        var middle = new Point(x, ActualHeight / 2);
        context.DrawRectangle(Brushes.White, null, new Rect(x - 1, 0, 2, ActualHeight));
        context.DrawEllipse(HandleShadow, null, middle + new Vector(0, 2), 19, 19);
        context.DrawEllipse(Brushes.White, null, middle, 18, 18);
        context.PushTransform(new TranslateTransform(middle.X, middle.Y));
        context.DrawGeometry(null, Arrow, Arrows);
        context.Pop();
    }

    protected override void OnValueChanged(double oldValue, double newValue)
    {
        base.OnValueChanged(oldValue, newValue);
        InvalidateVisual();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Reload();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (!_comparing) return;
        Focus();
        CaptureMouse();
        Follow(e);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (IsMouseCaptured) Follow(e);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        ReleaseMouseCapture();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        double change = e.Key switch { Key.Left => -SmallChange, Key.Right => SmallChange, Key.PageDown => -LargeChange, Key.PageUp => LargeChange, _ => 0 };
        if (change == 0 || !_comparing) return;
        Value = Math.Clamp(Value + change, Minimum, Maximum);
        e.Handled = true;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new RangeBaseAutomationPeer(this);

    private void Follow(MouseEventArgs e)
    {
        if (ActualWidth > 0) Value = Math.Clamp(e.GetPosition(this).X / ActualWidth * 100, Minimum, Maximum);
    }

    /// <summary>Decodes the picture at exactly the size it is shown at, so nothing larger stays in memory.</summary>
    private void Reload()
    {
        // The size only settles once the window is there, and decoding twice would double the time it takes to open.
        if (Picture is null || ActualWidth <= 0 || !IsLoaded) return;
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.DecodePixelWidth = (int)Math.Ceiling(ActualWidth * VisualTreeHelper.GetDpi(this).DpiScaleX);
        bitmap.UriSource = Picture;
        bitmap.EndInit();
        var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgr32, null, 0);
        int stride = converted.PixelWidth * 4;
        _pixels = new byte[stride * converted.PixelHeight];
        _changed = new byte[_pixels.Length];
        converted.CopyPixels(_pixels, stride, 0);
        _original = BitmapSource.Create(converted.PixelWidth, converted.PixelHeight, 96, 96, PixelFormats.Bgr32, null, _pixels, stride);
        _original.Freeze();
        _colourful = new WriteableBitmap(_original);
        Recolour();
        InvalidateVisual();
    }

    private void Recolour()
    {
        if (_colourful is null) return;
        int stride = _colourful.PixelWidth * 4;
        PictureMath.Saturate(_pixels, _changed, _factor, stride);
        _colourful.WritePixels(new Int32Rect(0, 0, _colourful.PixelWidth, _colourful.PixelHeight), _changed, stride, 0);
    }

    private static T Frozen<T>(T value) where T : Freezable
    {
        value.Freeze();
        return value;
    }
}
