using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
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

Test("the scale only rises", () =>
{
    Check(PictureMath.Rise(50) == 0 && PictureMath.Rise(100) == 1, "the ends");
    for (int level = 51; level <= 100; level++) Check(PictureMath.Rise(level) > PictureMath.Rise(level - 1), $"at {level}");
});

Test("the colours of a game come from its icon", () =>
{
    byte[] Icon(params (byte R, byte G, byte B, int Count)[] parts) => [.. parts.SelectMany(p => Enumerable.Repeat(new byte[] { p.B, p.G, p.R, 255 }, p.Count).SelectMany(x => x))];
    var (main, second) = PictureMath.Accents(Icon((200, 20, 30, 60), (20, 40, 180, 30), (255, 255, 255, 40)))!.Value;
    Check(main.R > 200 && main.G < 130 && main.B < 130, $"red became {main}");
    Check(second.B > 200 && second.R < 130, $"blue became {second}");
    (main, second) = PictureMath.Accents(Icon((20, 180, 40, 100)))!.Value;
    Check(main != second && main.G > 200, "one colour is enough");
    Check(PictureMath.Accents(Icon((128, 128, 128, 100), (255, 255, 255, 50))) is null, "grey has no colour");
    Check(PictureMath.Accents(new byte[64 * 4]) is null, "an empty icon has no colour");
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

Test("every resource that is used exists", () =>
{
    var known = KeysOf("Look/Colours.xaml").Concat(KeysOf("Look/Styles.xaml")).ToHashSet();
    int uses = 0;
    foreach (string file in Directory.EnumerateFiles(app, "*", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && (f.EndsWith(".xaml") || f.EndsWith(".cs"))))
    {
        string text = File.ReadAllText(file);
        var names = Regex.Matches(text, @"\{(?:Static|Dynamic)Resource (\w+)\}").Select(m => m.Groups[1].Value)
            .Concat(Regex.Matches(text, @"SetResourceReference\([\w.]+, ([^;]*)\);").SelectMany(m => Regex.Matches(m.Groups[1].Value, "\"(\\w+)\"")).Select(m => m.Groups[1].Value));
        foreach (string name in names)
        {
            uses++;
            Check(known.Contains(name), $"{Path.GetFileName(file)} uses {name}");
        }
    }
    Check(uses > 60, $"only {uses} uses found, the search is broken");
});

Test("text has enough contrast", () =>
{
    var colours = XDocument.Load(Path.Combine(app, "Look/Colours.xaml")).Root!.Elements()
        .ToDictionary(e => (string)e.Attribute(x + "Key")!, e => (string)e.Attribute("Color")!);
    foreach (var (text, ground) in new[] { ("Ink", "Panel"), ("Mute", "Panel"), ("Ink", "Night"), ("Mute", "Night"), ("OnInk", "Ink") })
    {
        double ratio = Contrast(colours[text], colours[ground]);
        Check(ratio >= 4.5, $"{text} on {ground} is {ratio:F2}");
    }
});

Test("a newer release with the right package is an update", () =>
{
    const string home = "https://github.com/jcnnik/vibranceGUI/releases/download/v3.1.0/";
    static string Release(string tag, string url, string digest) => $$"""{"tag_name":"{{tag}}","assets":[{"name":"other.zip"},{"name":"app.zip","browser_download_url":"{{url}}","digest":{{digest}}}]}""";
    var current = new Version(3, 0, 9, 0);
    Check(Updates.Read(Release("v3.1.0", home + "app.zip", "\"sha256:ab\""), "app.zip", current) == new Update("3.1.0", home + "app.zip", "ab"), "newer");
    Check(Updates.Read(Release("v3.0.9", home + "app.zip", "\"sha256:ab\""), "app.zip", current) is null, "the same version");
    Check(Updates.Read(Release("v2.5.0", home + "app.zip", "\"sha256:ab\""), "app.zip", current) is null, "older");
    Check(Updates.Read(Release("v3.1.0", home + "app.zip", "\"sha256:ab\""), "missing.zip", current) is null, "without the package");
    Check(Updates.Read(Release("v3.1.0", home + "app.zip", "null"), "app.zip", current) is null, "without a checksum");
    Check(Updates.Read(Release("v3.1.0", "https://example.com/app.zip", "\"sha256:ab\""), "app.zip", current) is null, "from somewhere else");
    Check(Updates.Read("{}", "app.zip", current) is null && Updates.Read("null", "app.zip", current) is null, "an empty answer");
});

Test("an update replaces its files and leaves others alone", () => InFolder(folder =>
{
    byte[] zip = Zip(("vibranceGUI.exe", "new"), ("vibranceGUI.Agent.exe", "new"), ("extra.dll", "new"));
    Updates.Replace(zip, Hash(zip), folder);
    Check(Content(folder) == "extra.dll=new, mine.txt=mine, vibranceGUI.Agent.exe=new, vibranceGUI.exe=new", Content(folder));
}));

Test("a bad download changes nothing", () => InFolder(folder =>
{
    string before = Content(folder);
    byte[] good = Zip(("vibranceGUI.exe", "new"), ("vibranceGUI.Agent.exe", "new"));
    byte[] outside = Zip(("vibranceGUI.exe", "new"), ("vibranceGUI.Agent.exe", "new"), ("../evil.exe", "new"));
    byte[] incomplete = Zip(("vibranceGUI.exe", "new"));
    foreach (var (zip, hash) in new[] { (good, Hash(outside)), (outside, Hash(outside)), (incomplete, Hash(incomplete)) })
    {
        try
        {
            Updates.Replace(zip, hash, folder);
        }
        catch (InvalidDataException)
        {
            Check(Content(folder) == before, Content(folder));
            continue;
        }
        Check(false, "it was accepted");
    }
}));

Test("an interrupted update is repaired", () => InFolder(folder =>
{
    string before = Content(folder), old = Path.Combine(folder, "vibranceGUI.old");
    Directory.CreateDirectory(old);
    Directory.CreateDirectory(Path.Combine(folder, "vibranceGUI.new"));
    File.Move(Path.Combine(folder, "vibranceGUI.Agent.exe"), Path.Combine(old, "vibranceGUI.Agent.exe"));
    Updates.RemoveLeftovers(folder);
    Check(Content(folder) == before && !Directory.Exists(old), Content(folder));
}));

Test("if one file cannot be replaced, all stay as they were", () => InFolder(folder =>
{
    if (!OperatingSystem.IsWindows()) return; // Only there an open file cannot be moved.
    string before = Content(folder);
    byte[] zip = Zip(("vibranceGUI.exe", "new"), ("vibranceGUI.Agent.exe", "new"), ("mine.txt", "new"), ("extra.dll", "new"));
    using (File.Open(Path.Combine(folder, "vibranceGUI.exe"), FileMode.Open, FileAccess.Read, FileShare.Read))
    {
        try
        {
            Updates.Replace(zip, Hash(zip), folder);
            Check(false, "it was replaced");
        }
        catch (IOException)
        {
            // As expected.
        }
    }
    Check(Content(folder) == before, Content(folder));
}));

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

static void InFolder(Action<string> body)
{
    string folder = Directory.CreateTempSubdirectory("vibrancegui-test-").FullName;
    try
    {
        File.WriteAllText(Path.Combine(folder, "vibranceGUI.exe"), "old");
        File.WriteAllText(Path.Combine(folder, "vibranceGUI.Agent.exe"), "old");
        File.WriteAllText(Path.Combine(folder, "mine.txt"), "mine");
        body(folder);
    }
    finally
    {
        Directory.Delete(folder, recursive: true);
    }
}

static string Content(string folder) => string.Join(", ", Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
    .Order(StringComparer.Ordinal).Select(f => $"{Path.GetRelativePath(folder, f)}={File.ReadAllText(f)}"));

static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

static byte[] Zip(params (string Name, string Text)[] files)
{
    var stream = new MemoryStream();
    using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
    {
        foreach (var (name, text) in files)
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open());
            writer.Write(text);
        }
    }
    return stream.ToArray();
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
