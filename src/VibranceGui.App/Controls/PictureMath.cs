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
    public static double Factor(int level) => 1 + (Math.Clamp(level, 50, 100) - 50) / 50.0 * 1.25;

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

    /// <summary>How far a tube of the scale rises, from 0 at 50 percent to 1 at 100 percent.</summary>
    public static double Rise(int level) => Math.Pow((Math.Clamp(level, 50, 100) - 50) / 50.0, 1.25);

    public static (byte R, byte G, byte B) Mix((byte R, byte G, byte B) from, (byte R, byte G, byte B) to, double share)
    {
        return (Part(from.R, to.R), Part(from.G, to.G), Part(from.B, to.B));
        byte Part(byte a, byte b) => (byte)Math.Round(a + (b - a) * share);
    }

    /// <summary>
    /// The two colours that stand out most in an icon, turned into neon: bright and saturated. Null if the icon is
    /// more or less grey.
    /// </summary>
    /// <param name="pixels">32 bits per pixel, blue first, alpha last and not premultiplied.</param>
    public static ((byte R, byte G, byte B) Main, (byte R, byte G, byte B) Second)? Accents(ReadOnlySpan<byte> pixels)
    {
        const int bins = 24;
        Span<double> weights = stackalloc double[bins];
        double visible = 0, total = 0;
        for (int i = 0; i + 3 < pixels.Length; i += 4)
        {
            double b = pixels[i] / 255.0, g = pixels[i + 1] / 255.0, r = pixels[i + 2] / 255.0, alpha = pixels[i + 3] / 255.0;
            double high = Math.Max(r, Math.Max(g, b)), chroma = high - Math.Min(r, Math.Min(g, b));
            visible += alpha;
            if (chroma < 0.15) continue;
            double hue = high == r ? (g - b) / chroma : high == g ? 2 + (b - r) / chroma : 4 + (r - g) / chroma;
            weights[(int)((hue + 6) % 6 / 6 * bins) % bins] += chroma * alpha;
            total += chroma * alpha;
        }
        if (total == 0 || total < visible * 0.04) return null;

        int main = 0, second = -1;
        for (int i = 1; i < bins; i++)
        {
            if (weights[i] > weights[main]) main = i;
        }
        for (int i = 0; i < bins; i++)
        {
            int apart = Math.Min((i - main + bins) % bins, (main - i + bins) % bins);
            if (apart >= 3 && weights[i] > total * 0.08 && (second < 0 || weights[i] > weights[second])) second = i;
        }
        // An icon with one colour gets a neighbour of it as the second one.
        return (Neon(main), Neon(second < 0 ? (main + bins - 4) % bins : second));

        static (byte, byte, byte) Neon(int bin)
        {
            return (Channel(0), Channel(8), Channel(4));
            byte Channel(int offset) // From HSL with 100 percent saturation and 64 percent lightness.
            {
                double k = (offset + (bin + 0.5) / bins * 12) % 12;
                return (byte)Math.Round(255 * (0.64 - 0.36 * Math.Max(-1, Math.Min(Math.Min(k - 3, 9 - k), 1))));
            }
        }
    }
}
