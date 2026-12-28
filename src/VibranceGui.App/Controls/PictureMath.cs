using System.Runtime.InteropServices;

namespace VibranceGui.App;

/// <summary>
/// The colour math of the window. No WPF types, so the tests can run it anywhere.
/// </summary>
internal static class PictureMath
{
    /// <summary>
    /// How much more colourful a level looks than an unchanged picture. An estimate by eye: NVIDIA does not document
    /// what the driver does with the level.
    /// </summary>
    public static double Factor(int level) => 1 + (Math.Clamp(level, 50, 100) - 50) / 50.0 * 1.35;

    /// <summary>
    /// The factor for a picture that should look like <paramref name="level"/> on a display that already shows
    /// everything at <paramref name="shownAt"/>.
    /// </summary>
    public static double Relative(int level, int shownAt) => Factor(level) / Factor(shownAt);

    /// <summary>Scales the distance of every pixel from its own grey. Both buffers are 32 bits per pixel, blue first.</summary>
    public static void Saturate(ReadOnlySpan<byte> source, Span<byte> target, double factor)
    {
        if (target.Length < source.Length) throw new ArgumentException("The target is too small.", nameof(target));
        // Fixed point: channels and grey in 1/16, the factor in 1/256. This runs for every step of the slider.
        int amount = (int)Math.Round(factor * 256);
        var from = MemoryMarshal.Cast<byte, uint>(source);
        var to = MemoryMarshal.Cast<byte, uint>(target)[..from.Length];
        for (int i = 0; i < from.Length; i++)
        {
            uint pixel = from[i];
            int b = (int)(pixel & 255), g = (int)(pixel >> 8 & 255), r = (int)(pixel >> 16 & 255);
            int grey = (872 * r + 2929 * g + 295 * b + 128) >> 8; // Rec. 709, the weights add up to 4096
            int rest = grey * (256 - amount) + 2048;
            to[i] = 0xff000000 | Limit((rest + b * 16 * amount) >> 12) | Limit((rest + g * 16 * amount) >> 12) << 8 | Limit((rest + r * 16 * amount) >> 12) << 16;
        }

        static uint Limit(int value) => (uint)value <= 255 ? (uint)value : value < 0 ? 0u : 255u;
    }

    /// <summary>The same, spread over the processor cores.</summary>
    public static void Saturate(byte[] source, byte[] target, double factor, int stride)
    {
        int rows = source.Length / stride;
        Parallel.For(0, (rows + 63) / 64, block =>
        {
            int start = block * 64 * stride, length = Math.Min(64 * stride, source.Length - start);
            Saturate(source.AsSpan(start, length), target.AsSpan(start, length), factor);
        });
    }

    /// <summary>Colour of the mark for one level: almost grey at 50, full colour at 100.</summary>
    public static (byte R, byte G, byte B) MarkColour(int level)
    {
        ReadOnlySpan<double> hues = [250, 215, 165, 100, 65, 35, 8];
        double t = (Math.Clamp(level, 50, 100) - 50) / 50.0;
        double position = Math.Min(t * (hues.Length - 1), hues.Length - 1 - 1e-6);
        int index = (int)position;
        double hue = hues[index] + (hues[index + 1] - hues[index]) * (position - index);
        return FromOklch(0.68 + 0.08 * Math.Sin(t * 3.4), 0.012 + 0.168 * t, hue);
    }

    internal static (byte R, byte G, byte B) FromOklch(double lightness, double chroma, double hue)
    {
        double angle = hue * Math.PI / 180, a = chroma * Math.Cos(angle), b = chroma * Math.Sin(angle);
        double l = Cube(lightness + 0.3963377774 * a + 0.2158037573 * b);
        double m = Cube(lightness - 0.1055613458 * a - 0.0638541728 * b);
        double s = Cube(lightness - 0.0894841775 * a - 1.2914855480 * b);
        return (Encode(4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s),
                Encode(-1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s),
                Encode(-0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s));

        static double Cube(double x) => x * x * x;
        static byte Encode(double x)
        {
            x = Math.Clamp(x, 0, 1);
            x = x <= 0.0031308 ? 12.92 * x : 1.055 * Math.Pow(x, 1 / 2.4) - 0.055;
            return (byte)Math.Round(x * 255);
        }
    }
}
