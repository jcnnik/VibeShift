using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using VibranceGui.App;

int failed = 0, passed = 0;
string app = Path.GetFullPath(Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "AppFolder").Value!.Replace('\\', Path.DirectorySeparatorChar));

Test("a factor of one changes nothing", () =>
{
    byte[] pixels = RandomPixels(4096), target = new byte[pixels.Length];
    PictureMath.Saturate(pixels, target, 1);
    for (int i = 0; i < pixels.Length; i++) Check(target[i] == (i % 4 == 3 ? 255 : pixels[i]), $"byte {i}: {pixels[i]} became {target[i]}");
});

Test("grey stays grey at every factor", () =>
{
    foreach (double factor in new[] { 0, 0.5, 1.7, 2.35 })
        for (int grey = 0; grey <= 255; grey++)
        {
            byte[] target = new byte[4];
            PictureMath.Saturate([(byte)grey, (byte)grey, (byte)grey, 0], target, factor);
            Check(target[0] == grey && target[1] == grey && target[2] == grey, $"grey {grey} at {factor}");
        }
});

Test("a factor of zero removes all colour", () =>
{
    byte[] pixels = RandomPixels(1024), target = new byte[pixels.Length];
    PictureMath.Saturate(pixels, target, 0);
    for (int i = 0; i < target.Length; i += 4) Check(target[i] == target[i + 1] && target[i] == target[i + 2], $"pixel {i / 4}");
});

Test("matches the exact formula within one step", () =>
{
    byte[] pixels = RandomPixels(8192), target = new byte[pixels.Length];
    const double factor = 1.945;
    PictureMath.Saturate(pixels, target, factor);
    for (int i = 0; i < pixels.Length; i += 4)
    {
        double grey = 0.0722 * pixels[i] + 0.7152 * pixels[i + 1] + 0.2126 * pixels[i + 2];
        for (int c = 0; c < 3; c++)
        {
            double exact = Math.Clamp(grey + (pixels[i + c] - grey) * factor, 0, 255);
            Check(Math.Abs(exact - target[i + c]) <= 1.01, $"{exact} became {target[i + c]}");
        }
    }
});

Test("all cores give the same picture as one", () =>
{
    const int stride = 50 * 4;
    byte[] pixels = RandomPixels(stride * 201), one = new byte[pixels.Length], many = new byte[pixels.Length];
    PictureMath.Saturate(pixels, one, 1.6);
    PictureMath.Saturate(pixels, many, 1.6, stride);
    Check(one.AsSpan().SequenceEqual(many), "they differ");
});

Test("a target that is too small is refused", () =>
{
    try { PictureMath.Saturate(new byte[8], new byte[4], 1); }
    catch (ArgumentException) { return; }
    Check(false, "no exception");
});

Test("the picture only adds what the display does not show yet", () =>
{
    Check(Math.Abs(PictureMath.Relative(80, 80) - 1) < 1e-9, "same level");
    Check(PictureMath.Relative(90, 60) < PictureMath.Relative(90, 50), "a colourful desktop leaves less to add");
    Check(PictureMath.Relative(50, 70) < 1, "a game below the desktop loses colour");
});

Test("marks go from almost grey to full colour", () =>
{
    int Spread(int level) { var (r, g, b) = PictureMath.MarkColour(level); return Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)); }
    Check(Spread(50) < 16, $"50 % has a spread of {Spread(50)}");
    Check(Spread(100) > 120, $"100 % has a spread of {Spread(100)}");
});

Test("colouring a full window is fast enough to follow the slider", () =>
{
    byte[] pixels = RandomPixels(1440 * 720 * 4), target = new byte[pixels.Length];
    PictureMath.Saturate(pixels, target, 1.5);
    var watch = Stopwatch.StartNew();
    for (int i = 0; i < 10; i++) PictureMath.Saturate(pixels, target, 1.5 + i / 100.0, 1440 * 4);
    Console.WriteLine($"     1440 x 720 pixels in {watch.Elapsed.TotalMilliseconds / 10:F1} ms");
    Check(watch.ElapsedMilliseconds / 10 < 60, "too slow");
});

// A missing resource key only shows up when that part of the window opens, so it is checked here.
XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
string[] KeysOf(string file) => [.. XDocument.Load(Path.Combine(app, file)).Root!.Elements().Select(e => (string)e.Attribute(x + "Key")!).Where(k => k is not null)];

Test("light and dark define the same names", () =>
    Check(KeysOf("Look/Light.xaml").Order().SequenceEqual(KeysOf("Look/Dark.xaml").Order()), "they differ"));

Test("every resource that is used exists", () =>
{
    var known = KeysOf("Look/Light.xaml").Concat(KeysOf("Look/Styles.xaml")).ToHashSet();
    int uses = 0;
    foreach (string file in Directory.EnumerateFiles(app, "*", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && (f.EndsWith(".xaml") || f.EndsWith(".cs"))))
    {
        string text = File.ReadAllText(file);
        var names = Regex.Matches(text, @"\{(?:Static|Dynamic)Resource (\w+)\}").Concat(Regex.Matches(text, "SetResourceReference\\([\\w.]+, \"(\\w+)\"\\)"))
            .Concat(Regex.Matches(text, "TextButton\\([^\\n]*?, \"(\\w+)\", ")).Concat(Regex.Matches(text, "SetResourceReference\\([\\w.]+, \\w+ \\? \"(\\w+)\"")).Concat(Regex.Matches(text, "SetResourceReference\\([\\w.]+, \\w+ \\? \"\\w+\" : \"(\\w+)\""));
        foreach (Match match in names)
        {
            uses++;
            Check(known.Contains(match.Groups[1].Value), $"{Path.GetFileName(file)} uses {match.Groups[1].Value}");
        }
    }
    Check(uses > 60, $"only {uses} uses found, the search is broken");
});

Test("text has enough contrast", () =>
{
    foreach (string look in new[] { "Light", "Dark" })
    {
        var colours = XDocument.Load(Path.Combine(app, $"Look/{look}.xaml")).Root!.Elements().Where(e => e.Attribute("Color") is not null)
            .ToDictionary(e => (string)e.Attribute(x + "Key")!, e => (string)e.Attribute("Color")!);
        foreach (var (text, ground) in new[] { ("Ink", "Panel"), ("Ink2", "Panel"), ("Mute", "Panel"), ("Ink", "Fill"), ("Ink", "FillHover"), ("Ink2", "Fill"), ("Mute", "Fill"), ("Panel", "Ink"), ("OnInkMute", "Ink"), ("OnPicture", "PictureBack") })
        {
            double ratio = Contrast(colours[text], colours[ground]);
            Check(ratio >= 4.5, $"{look}: {text} on {ground} is {ratio:F2}");
        }
    }
});

Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

void Test(string name, Action body)
{
    try
    {
        body();
        passed++;
        Console.WriteLine($"ok   {name}");
    }
    catch (Exception ex)
    {
        failed++;
        Console.WriteLine($"FAIL {name}: {ex.Message}");
    }
}

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static byte[] RandomPixels(int count)
{
    byte[] pixels = new byte[count];
    new Random(7).NextBytes(pixels);
    return pixels;
}

static double Contrast(string a, string b)
{
    double x = Luminance(a), y = Luminance(b);
    return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);

    static double Luminance(string colour)
    {
        double Part(int at)
        {
            double value = int.Parse(colour.AsSpan(at, 2), NumberStyles.HexNumber) / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Part(1) + 0.7152 * Part(3) + 0.0722 * Part(5);
    }
}
