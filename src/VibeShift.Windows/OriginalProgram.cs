using System.Diagnostics;
using System.Runtime.InteropServices;

namespace VibeShift.Windows;

/// <summary>
/// The original vibranceGUI, or version 3 of it, which is what this program was called at first. It cannot run at the same time, because both would change the same setting. It is only
/// asked to close, the same way as with its own menu, so it still puts the displays back before it ends.
/// </summary>
public static partial class OriginalProgram
{
    /// <summary>Held by the original for as long as it runs. The agent uses the same one, so they keep each other from starting.</summary>
    public const string MutexName = "vibranceGUI~Mutex";

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    public static bool IsRunning => Windows().Count > 0;

    /// <returns>False if it is still there, for example because it runs as administrator.</returns>
    public static async Task<bool> CloseAsync()
    {
        foreach (nint window in Windows())
        {
            if (PostMessageW(window, Close, 0, 0) == 0) return false;
        }
        return await WaitForEndAsync();
    }

    /// <summary>Waits until neither the original nor an agent is running.</summary>
    /// <returns>False if that takes too long.</returns>
    public static async Task<bool> WaitForEndAsync()
    {
        for (var watch = Stopwatch.StartNew(); watch.Elapsed < Patience; await Task.Delay(50))
        {
            // The mutex goes last, and the agent cannot start before.
            if (!IsRunning && !IsMutexHeld()) return true;
        }
        return false;
    }

    /// <summary>The title of the original looks like "vibranceGUI (NVIDIA, 2.5.0.0)". The window exists even while only its tray icon is visible.</summary>
    internal static bool IsMainWindow(string className, string title) =>
        className == "vibranceGUI.Agent" || className.StartsWith("WindowsForms10.", StringComparison.Ordinal) && title.StartsWith("vibranceGUI (", StringComparison.Ordinal);

    private static unsafe List<nint> Windows()
    {
        var windows = RunningPrograms.AllWindows();
        char* text = stackalloc char[256];
        windows.RemoveAll(window =>
        {
            string className = new(text, 0, GetClassNameW(window, text, 256));
            return !IsMainWindow(className, new string(text, 0, GetWindowTextW(window, text, 256)));
        });
        return windows;
    }

    private static bool IsMutexHeld()
    {
        try
        {
            if (!Mutex.TryOpenExisting(MutexName, out var mutex)) return false;
            mutex.Dispose();
        }
        catch (UnauthorizedAccessException)
        {
            // Held by a program that runs as administrator.
        }
        return true;
    }

    private const uint Close = 0x0010;

    [LibraryImport("user32.dll")]
    private static partial int PostMessageW(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    private static unsafe partial int GetClassNameW(nint window, char* text, int capacity);

    [LibraryImport("user32.dll")]
    private static unsafe partial int GetWindowTextW(nint window, char* text, int capacity);
}
