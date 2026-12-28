using System.Runtime.InteropServices;

namespace VibranceGui.Windows;

/// <summary>
/// Finds the process that a window really belongs to. Windows of store apps (UWP) belong to ApplicationFrameHost.exe,
/// which only draws the frame. The app itself has a window inside of it.
/// </summary>
internal static unsafe partial class WindowOwner
{
    private const string FrameHost = "ApplicationFrameHost.exe";
    private const string AppWindowClass = "Windows.UI.Core.CoreWindow";

    /// <summary>True if a window with this owner is only a frame.</summary>
    public static bool IsFrame(string? exeName) => FrameHost.Equals(exeName, StringComparison.OrdinalIgnoreCase);

    /// <returns>Process ID, or 0 if the window does not exist any more.</returns>
    public static uint Process(nint window)
    {
        uint process = 0;
        return GetWindowThreadProcessId(window, &process) == 0 ? 0 : process;
    }

    /// <returns>Process ID of the app in a frame, or 0 if there is none at the moment. It moves in a little later.</returns>
    public static uint AppInFrame(nint frame)
    {
        nint app = FindWindowExW(frame, 0, AppWindowClass, 0);
        return app == 0 ? 0 : Process(app);
    }

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, uint* processId);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindowExW(nint parent, nint after, string className, nint title);
}
