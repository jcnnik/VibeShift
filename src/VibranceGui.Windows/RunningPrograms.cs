using System.Runtime.InteropServices;

namespace VibranceGui.Windows;

/// <param name="ExePath">Null if Windows does not reveal it.</param>
public sealed record RunningProgram(string ExeName, string? ExePath, string WindowTitle);

/// <summary>Programs with a normal window, for the "add a game" list.</summary>
public static unsafe partial class RunningPrograms
{
    public static IReadOnlyList<RunningProgram> List()
    {
        var names = ProcessNames.List();
        var result = new Dictionary<string, RunningProgram>(StringComparer.OrdinalIgnoreCase);
        foreach (nint window in AllWindows())
        {
            if (!IsNormalWindow(window, out string title)) continue;
            uint processId = WindowOwner.Process(window);
            if (WindowOwner.IsFrame(names.GetValueOrDefault(processId))) processId = WindowOwner.AppInFrame(window);
            if (processId == Environment.ProcessId || !names.TryGetValue(processId, out string? exe) || result.ContainsKey(exe)) continue;
            result.Add(exe, new RunningProgram(exe, ProcessNames.FullPath(processId), title));
        }
        return [.. result.Values.OrderBy(p => p.WindowTitle, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Every top-level window, also the hidden ones.</summary>
    internal static List<nint> AllWindows()
    {
        var windows = new List<nint>();
        var handle = GCHandle.Alloc(windows);
        try
        {
            EnumWindows(&Collect, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }
        return windows;
    }

    private static bool IsNormalWindow(nint window, out string title)
    {
        title = "";
        if (IsWindowVisible(window) == 0 || GetWindow(window, Owner) != 0) return false;
        if ((GetWindowLongW(window, ExtendedStyle) & ToolWindow) != 0) return false;
        int cloaked = 0; // Suspended store apps have visible windows that nobody can see.
        if (DwmGetWindowAttribute(window, Cloaked, &cloaked, sizeof(int)) == 0 && cloaked != 0) return false;

        char* text = stackalloc char[256];
        int length = GetWindowTextW(window, text, 256);
        title = new string(text, 0, length);
        return length > 0;
    }

    [UnmanagedCallersOnly]
    private static int Collect(nint window, nint list)
    {
        ((List<nint>)GCHandle.FromIntPtr(list).Target!).Add(window);
        return 1;
    }

    private const uint Owner = 4;
    private const int ExtendedStyle = -20;
    private const int ToolWindow = 0x80;
    private const uint Cloaked = 14;

    [LibraryImport("user32.dll")]
    private static partial int EnumWindows(delegate* unmanaged<nint, nint, int> callback, nint parameter);

    [LibraryImport("user32.dll")]
    private static partial int IsWindowVisible(nint window);

    [LibraryImport("user32.dll")]
    private static partial nint GetWindow(nint window, uint relation);

    [LibraryImport("user32.dll")]
    private static partial int GetWindowLongW(nint window, int index);

    [LibraryImport("user32.dll")]
    private static partial int GetWindowTextW(nint window, char* text, int capacity);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(nint window, uint attribute, void* value, uint size);
}
