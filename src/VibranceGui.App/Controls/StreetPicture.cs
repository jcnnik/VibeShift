using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VibranceGui.App;

/// <summary>The street, with one strength of colour on the left of the split and another one on the right.</summary>
internal sealed class StreetPicture : FrameworkElement
{
    private static readonly Uri Source = new("pack://application:,,,/vibranceGUI;component/Assets/street.jpg");

    public static readonly DependencyProperty LeftFactorProperty = DependencyProperty.Register(
        nameof(LeftFactor), typeof(double), typeof(StreetPicture), new PropertyMetadata(1.0, (d, _) => ((StreetPicture)d).Recolour(left: true)));

    public static readonly DependencyProperty RightFactorProperty = DependencyProperty.Register(
        nameof(RightFactor), typeof(double), typeof(StreetPicture), new PropertyMetadata(1.0, (d, _) => ((StreetPicture)d).Recolour(left: false)));

    private byte[] _pixels = [], _changed = [];
    private BitmapSource? _original;
    private WriteableBitmap? _left, _right;
    private double? _split;
    private Vector _shift;

    public StreetPicture()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        Loaded += (_, _) => Reload();
    }

    /// <summary>Where the whole picture lies. Usually larger than the control.</summary>
    public Rect Area { get; set; }

    public double LeftFactor { get => (double)GetValue(LeftFactorProperty); set => SetValue(LeftFactorProperty, value); }
    public double RightFactor { get => (double)GetValue(RightFactorProperty); set => SetValue(RightFactorProperty, value); }

    /// <summary>Position of the line from the left, or null to show the right side everywhere.</summary>
    public double? Split
    {
        get => _split;
        set
        {
            if (_split == value) return;
            _split = value;
            InvalidateVisual();
        }
    }

    /// <summary>Moves the picture a little, against the mouse.</summary>
    public Vector Shift
    {
        get => _shift;
        set
        {
            _shift = value;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext context)
    {
        if (_original is null) return;
        var place = Rect.Offset(Area, _shift);
        context.DrawImage(Coloured(RightFactor, _right), place);
        if (Split is not { } split) return;
        context.PushClip(new RectangleGeometry(new Rect(0, 0, Math.Max(0, split), ActualHeight)));
        context.DrawImage(Coloured(LeftFactor, _left), place);
        context.Pop();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (IsLoaded) Reload();
    }

    private ImageSource Coloured(double factor, WriteableBitmap? changed) => IsPlain(factor) || changed is null ? _original! : changed;

    private static bool IsPlain(double factor) => Math.Abs(factor - 1) < 0.0005;

    /// <summary>Decodes the picture at the size it is shown at, so nothing larger stays in memory.</summary>
    private void Reload()
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.DecodePixelWidth = Math.Min(1920, (int)Math.Ceiling(Area.Width * VisualTreeHelper.GetDpi(this).DpiScaleX));
        bitmap.UriSource = Source;
        bitmap.EndInit();
        var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgr32, null, 0);
        int stride = converted.PixelWidth * 4;
        _pixels = new byte[stride * converted.PixelHeight];
        _changed = new byte[_pixels.Length];
        converted.CopyPixels(_pixels, stride, 0);
        _original = BitmapSource.Create(converted.PixelWidth, converted.PixelHeight, 96, 96, PixelFormats.Bgr32, null, _pixels, stride).Frozen();
        _left = _right = null;
        Recolour(left: true);
        Recolour(left: false);
        InvalidateVisual();
    }

    private void Recolour(bool left)
    {
        if (_original is null) return;
        double factor = left ? LeftFactor : RightFactor;
        if (!IsPlain(factor))
        {
            ref var target = ref left ? ref _left : ref _right;
            target ??= new WriteableBitmap(_original);
            int stride = target.PixelWidth * 4;
            PictureMath.Saturate(_pixels, _changed, factor, stride);
            target.WritePixels(new Int32Rect(0, 0, target.PixelWidth, target.PixelHeight), _changed, stride, 0);
        }
        InvalidateVisual();
    }
}
