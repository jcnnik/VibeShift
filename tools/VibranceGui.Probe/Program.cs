using System.Globalization;
using VibranceGui.Core;
using VibranceGui.Ipc;
using VibranceGui.Windows;

namespace VibranceGui.Probe;

internal static class Program
{
    private const string Help = """
        Shows which displays support digital vibrance.

          vibranceGUI.Probe                      only looks, changes nothing
          vibranceGUI.Probe --test               changes the level by one step, reads it back and restores it
          vibranceGUI.Probe --hold 100 10        sets 100 percent for 10 seconds, to judge by eye (Ctrl+C ends it early)

          --display 2                            only display 2 of the list, for --test and --hold

        To find out whether the driver does anything in HDR: switch HDR on, run --hold 100 10 and watch the screen. The
        driver can accept a value without changing the picture, which no program can notice.
        """;

    private static int Main(string[] args)
    {
        try
        {
            if (!Arguments.TryParse(args, out var arguments))
            {
                Console.WriteLine(Help);
                return args.Contains("--help") ? 0 : 2;
            }

            // Two programs that change the same setting would make every result worthless.
            if (arguments.Writes && Mutex.TryOpenExisting(OriginalProgram.MutexName, out var mutex))
            {
                mutex.Dispose();
                Console.Error.WriteLine("vibranceGUI is running. Quit it first (right click on its icon next to the clock).");
                return 2;
            }

            using var backend = new NvidiaBackend();
            using var cancel = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true; // Not yet: the level has to be restored first.
                cancel.Cancel();
            };
            return Actions.Run(backend, arguments, Console.Out, time => cancel.Token.WaitHandle.WaitOne(time)) ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }
}

/// <param name="Hold">Level in percent and duration, for --hold.</param>
/// <param name="Display">Number in the list, starting at 1, or null for all.</param>
internal sealed record Arguments(bool Test, (int Level, TimeSpan Time)? Hold, int? Display)
{
    public bool Writes => Test || Hold is not null;

    public static bool TryParse(string[] args, out Arguments result)
    {
        result = new Arguments(false, null, null);
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--test":
                    result = result with { Test = true };
                    break;
                case "--hold" when Number(i + 1, Level.Min, Level.Max) is int level && Number(i + 2, 1, 600) is int seconds:
                    result = result with { Hold = (level, TimeSpan.FromSeconds(seconds)) };
                    i += 2;
                    break;
                case "--display" when Number(i + 1, 1, 64) is int display:
                    result = result with { Display = display };
                    i++;
                    break;
                default:
                    return false;
            }
        }
        return !(result.Test && result.Hold is not null);

        int? Number(int index, int min, int max) =>
            index < args.Length && int.TryParse(args[index], NumberStyles.None, CultureInfo.InvariantCulture, out int value) && value >= min && value <= max
                ? value
                : null;
    }
}

internal static class Actions
{
    /// <param name="wait">Waits for that long or until the user has had enough.</param>
    /// <returns>False if something did not work.</returns>
    public static bool Run(IDisplayBackend backend, Arguments arguments, TextWriter output, Action<TimeSpan> wait)
    {
        var displays = backend.GetDisplays();
        for (int i = 0; i < displays.Count; i++)
        {
            var d = displays[i];
            output.WriteLine($"{i + 1}  {d.Name}{(d.Primary ? " (primary)" : "")}, {d.GdiName}");
            output.WriteLine($"   HDR: {d.Hdr switch { true => "on", false => "off", null => "unknown" }}");
            output.WriteLine(d.Range.IsUsable
                ? $"   Vibrance: {d.Range.ToLevel(d.Current)}% (driver value {d.Current}, neutral {d.Range.Neutral}, range {d.Range.Min} to {d.Range.Max})"
                : "   Vibrance: not supported (another GPU, or the driver refuses)");
        }
        if (displays.Count == 0) output.WriteLine("Windows reports no active display.");
        if (!arguments.Writes) return true;

        if (arguments.Display > displays.Count)
        {
            output.WriteLine($"There is no display {arguments.Display}.");
            return false;
        }
        var chosen = displays.Where((d, i) => d.Range.IsUsable && (arguments.Display is null || arguments.Display == i + 1)).ToArray();
        output.WriteLine();
        if (chosen.Length == 0)
        {
            output.WriteLine("There is nothing to change.");
            return false;
        }
        return arguments.Hold is { } hold
            ? Hold(backend, chosen, hold.Level, hold.Time, output, wait)
            : chosen.Aggregate(true, (ok, display) => Test(backend, display, output) & ok);
    }

    private static bool Test(IDisplayBackend backend, DisplayInfo display, TextWriter output)
    {
        int other = display.Current < display.Range.Max ? display.Current + 1 : display.Current - 1;
        bool changed = false;
        try
        {
            if (!backend.TryWrite(display.Id, other, out string? error)) output.WriteLine($"{display.Name}: the driver refused: {error}");
            else if (!backend.TryRead(display.Id, out int seen)) output.WriteLine($"{display.Name}: the value cannot be read back");
            else if (seen != other) output.WriteLine($"{display.Name}: wrote {other}, but the driver still says {seen}");
            else changed = true;
        }
        finally
        {
            changed &= Restore(backend, display, output);
        }
        if (changed) output.WriteLine($"{display.Name}: works (wrote {other}, read it back, restored {display.Current})");
        return changed;
    }

    private static bool Hold(IDisplayBackend backend, DisplayInfo[] displays, int level, TimeSpan time, TextWriter output, Action<TimeSpan> wait)
    {
        bool ok = true;
        try
        {
            foreach (var display in displays)
            {
                bool written = backend.TryWrite(display.Id, display.Range.FromLevel(level), out string? error);
                output.WriteLine(written ? $"{display.Name}: {level}% for {time.TotalSeconds:0} seconds" : $"{display.Name}: the driver refused: {error}");
                ok &= written;
            }
            if (ok) wait(time);
        }
        finally
        {
            foreach (var display in displays) ok &= Restore(backend, display, output);
        }
        if (ok) output.WriteLine("Restored.");
        return ok;
    }

    private static bool Restore(IDisplayBackend backend, DisplayInfo display, TextWriter output)
    {
        string? error;
        try
        {
            if (backend.TryWrite(display.Id, display.Current, out error)) return true;
        }
        catch (Exception ex)
        {
            error = ex.Message; // The other displays still have to be restored.
        }
        output.WriteLine($"{display.Name}: could not be restored to {display.Range.ToLevel(display.Current)}%: {error}. Set it in the NVIDIA Control Panel.");
        return false;
    }
}
