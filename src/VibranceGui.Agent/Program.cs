using System.Reflection;
using VibranceGui.Core;
using VibranceGui.Windows;

namespace VibranceGui.Agent;

/// <param name="FakeDisplay">For tests on machines without an NVIDIA GPU: a display that only exists in memory.</param>
internal sealed record Options(string DataDirectory, string? PipeName, bool FakeDisplay)
{
    public static Options Parse(string[] args)
    {
        string? Value(string name)
        {
            int index = Array.IndexOf(args, name);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        }
        return new Options(
            Value("--data") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "vibranceGUI"),
            Value("--pipe"),
            args.Contains("--fake-display"));
    }
}

internal static class Program
{
    /// <summary>The name the original uses. Two programs that change the same setting would only disturb each other.</summary>
    private const string MutexName = "vibranceGUI~Mutex";

    [STAThread]
    private static int Main(string[] args)
    {
        var options = Options.Parse(args);
        var log = new FileLog(options.DataDirectory);

        using var mutex = new Mutex(initiallyOwned: true, options.FakeDisplay ? null : MutexName, out bool first);
        if (!first) return 0;

        try
        {
            using var nvidia = options.FakeDisplay ? null : new NvidiaBackend();
            IDisplayBackend backend = nvidia is not null ? nvidia : new FakeDisplay();
            new AgentHost(options, backend, Version(), log.Write).Run();
            return 0;
        }
        catch (Exception ex)
        {
            log.Write("Stopped by an error: " + ex);
            return 1;
        }
    }

    private static string Version()
    {
        string version = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        int build = version.IndexOf('+');
        return build < 0 ? version : version[..build];
    }
}

internal sealed class FakeDisplay : IDisplayBackend
{
    private const string Id = "fake";
    private int _value = 50;

    public IReadOnlyList<DisplayInfo> GetDisplays() =>
        [new(Id, @"\\.\DISPLAY1", "Fake display", new NativeRange(0, 50, 100), _value, Hdr: false, Primary: true)];

    public bool TryRead(string displayId, out int value)
    {
        value = _value;
        return displayId == Id;
    }

    public bool TryWrite(string displayId, int value, out string? error)
    {
        error = null;
        _value = value;
        return displayId == Id;
    }
}
