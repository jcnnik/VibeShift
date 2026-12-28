using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using VibranceGui.Ipc;

namespace VibranceGui.App;

/// <summary>The colours of a game and its icon. Both come from the icon of its .exe file.</summary>
/// <param name="Main">Used wherever something glows.</param>
/// <param name="Second">Where the scale begins.</param>
/// <param name="Icon">Null if there is no file or it has no icon. Letters are shown then.</param>
internal sealed record GameLook(Color Main, Color Second, ImageSource? Icon, string Letters)
{
    private const int IconSize = 64;

    /// <summary>For games without an icon, or with a grey one.</summary>
    private static readonly (uint Main, uint Second)[] Spare =
    [
        (0xff3f62, 0x8f4dff), (0xffcb2e, 0xff5a36), (0xff9a2e, 0xff3d86), (0x46e890, 0x1fa8ff), (0xffa63d, 0x5b7cff), (0xff5338, 0xb03dff),
        (0x3fd0ff, 0x4d5bff), (0xff4fb0, 0x6a4dff), (0x38b6ff, 0x5b4dff), (0xe8c86a, 0xc2632f),
    ];

    private static readonly Dictionary<string, GameLook> Known = new(StringComparer.OrdinalIgnoreCase);

    public static readonly GameLook Desktop = new(Rgb(0x9db8ff), Rgb(0x6a6dff), null, "");

    public static GameLook Of(Profile? profile) => profile is null ? Desktop : Of(profile.DisplayName, profile.ExePath);

    public static GameLook Of(string name, string? exePath)
    {
        string key = $"{exePath}|{name}";
        if (Known.TryGetValue(key, out var known)) return known;

        // string.GetHashCode differs from one start to the next, and the colour should not.
        var (main, second) = Spare[name.Aggregate(0, (sum, c) => (sum * 31 + c) & 0xffffff) % Spare.Length];
        var look = new GameLook(Rgb(main), Rgb(second), null, LettersOf(name));
        if (LoadIcon(exePath) is { } icon)
        {
            byte[] pixels = new byte[icon.PixelWidth * icon.PixelHeight * 4];
            new FormatConvertedBitmap(icon, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, icon.PixelWidth * 4, 0);
            look = look with { Icon = icon };
            if (PictureMath.Accents(pixels) is var ((r, g, b), (r2, g2, b2))) look = look with { Main = Color.FromRgb(r, g, b), Second = Color.FromRgb(r2, g2, b2) };
        }
        return Known[key] = look;
    }

    /// <summary>The icon, or a coloured square with the letters.</summary>
    /// <param name="live">Adds the green dot of a running game.</param>
    public FrameworkElement Badge(double size, bool live = false)
    {
        var badge = new Grid { Width = size, Height = size };
        if (Icon is not null)
        {
            var image = new Image { Source = Icon };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            badge.Children.Add(image);
        }
        else
        {
            badge.Children.Add(new Border { CornerRadius = new CornerRadius(size * 0.29), Background = Drawing.Slanted(Main, Second) });
            badge.Children.Add(Letters.Length == 0
                ? new Rectangle { Width = size * 0.28, Height = size * 0.28, RadiusX = 1.5, RadiusY = 1.5, StrokeThickness = 1.5, Stroke = Drawing.Brush(Rgb(0x0c0a1a)) }
                : new TextBlock { Text = Letters, FontSize = size * 0.41, FontWeight = FontWeights.SemiBold, Foreground = Drawing.Brush(Rgb(0x0c0a1a)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        }
        if (live)
        {
            badge.Children.Add(new Ellipse
            {
                Width = 13, Height = 13, Margin = new Thickness(0, -5, -5, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Fill = Drawing.Brush(Rgb(0x7dffb4)), Stroke = Drawing.Brush(Rgb(0x14112a)), StrokeThickness = 2,
            });
        }
        return badge;
    }

    private static string LettersOf(string name)
    {
        var words = name.Split([' ', '-', '_', '.'], StringSplitOptions.RemoveEmptyEntries).Where(w => char.IsLetterOrDigit(w[0])).ToArray();
        return words.Length == 0 ? "?" : string.Concat(words.Take(2).Select(w => char.ToUpperInvariant(w[0])));
    }

    private static Color Rgb(uint value) => Color.FromRgb((byte)(value >> 16), (byte)(value >> 8), (byte)value);

    /// <summary>Reads the file only. The game itself is not touched.</summary>
    private static BitmapSource? LoadIcon(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.Length >= 260) return null;
        nint icon = 0;
        try
        {
            if (PrivateExtractIcons(path, 0, IconSize, IconSize, ref icon, 0, 1, 0) is 0 or uint.MaxValue || icon == 0) return null;
            var source = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        catch (Exception ex) when (ex is COMException or ArgumentException)
        {
            return null; // A damaged icon. The letters are good enough.
        }
        finally
        {
            if (icon != 0) _ = DestroyIcon(icon);
        }
    }

    [DllImport("user32.dll", EntryPoint = "PrivateExtractIconsW", CharSet = CharSet.Unicode)]
    private static extern uint PrivateExtractIcons(string file, int index, int width, int height, ref nint icon, nint id, uint count, uint flags);

    [DllImport("user32.dll")]
    private static extern int DestroyIcon(nint icon);
}
