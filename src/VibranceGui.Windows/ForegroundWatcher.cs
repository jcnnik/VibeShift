using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using VibranceGui.Core;

namespace VibranceGui.Windows;

public enum WindowEvent
{
    /// <summary>Another window came to the front.</summary>
    Foreground,

    /// <summary>The user finished dragging or resizing a window.</summary>
    Moved
}

/// <summary>
/// Tells when another window comes to the front, and which program it belongs to.
/// <para>
/// The hooks run out of context: Windows posts the events to the message queue of the thread that created this object,
/// and nothing is loaded into any other process. Each hook covers exactly one event. A range from "foreground" to
/// something later would also deliver mouse capture events, which means one call per click.
/// </para>
/// </summary>
public sealed unsafe partial class ForegroundWatcher : IForegroundSource, IDisposable
{
    private static ForegroundWatcher? s_current;

    private readonly Action<WindowEvent> _onEvent;
    private readonly nint _foregroundHook;
    private readonly nint _moveHook;
    private nint _cachedWindow;
    private uint _cachedProcess;
    private string _cachedName = "";
    private bool _disposed;

    /// <summary>The calling thread must run a message loop. Only one watcher can exist at a time.</summary>
    /// <param name="onEvent">Must not throw.</param>
    public ForegroundWatcher(Action<WindowEvent> onEvent)
    {
        if (s_current is not null) throw new InvalidOperationException("There already is a watcher.");
        _onEvent = onEvent;
        s_current = this;
        _foregroundHook = Hook(ForegroundEvent);
        _moveHook = Hook(MoveEndEvent);
    }

    /// <summary>False if Windows refused the hook, in which case no game can be recognized.</summary>
    public bool HookActive => _foregroundHook != 0;

    public ForegroundWindow? Read()
    {
        nint window = GetForegroundWindow();
        if (window == 0) return null;
        uint process = WindowOwner.Process(window);
        if (process == 0) return null;

        MonitorInfo monitor;
        Unsafe.SkipInit(out monitor);
        monitor.Size = (uint)sizeof(MonitorInfo);
        string display = GetMonitorInfoW(MonitorFromWindow(window, NearestMonitor), &monitor) != 0 ? new string(monitor.Device) : "";

        // Windows parks minimized windows far outside of all displays, and reports the focus before they are back.
        Rect place;
        bool inPlace = GetWindowRect(window, &place) != 0 && !(place.Left <= Parked && place.Top <= Parked);

        if (window == _cachedWindow && process == _cachedProcess) return new ForegroundWindow(_cachedName, display, InPlace: inPlace);

        string name = ProcessNames.FileName(process) ?? "";
        if (WindowOwner.IsFrame(name)) name = ProcessNames.FileName(WindowOwner.AppInFrame(window)) ?? "";
        // Only a success is worth remembering. A store app can move into its frame after the frame came to the front.
        if (name.Length == 0) return new ForegroundWindow("", display, Certain: false);
        _cachedName = name;
        _cachedWindow = window;
        _cachedProcess = process;
        return new ForegroundWindow(name, display, InPlace: inPlace);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_foregroundHook != 0) UnhookWinEvent(_foregroundHook);
        if (_moveHook != 0) UnhookWinEvent(_moveHook);
        s_current = null;
    }

    private static nint Hook(uint eventId) => SetWinEventHook(eventId, eventId, 0, &OnWinEvent, 0, 0, OutOfContext);

    [UnmanagedCallersOnly]
    private static void OnWinEvent(nint hook, uint eventId, nint window, int objectId, int childId, uint thread, uint time)
    {
        if (window == 0 || objectId != 0 || childId != 0) return;
        if (eventId == ForegroundEvent) s_current?._onEvent(WindowEvent.Foreground);
        else if (eventId == MoveEndEvent) s_current?._onEvent(WindowEvent.Moved);
    }

    private const uint ForegroundEvent = 0x0003;
    private const uint MoveEndEvent = 0x000B;
    private const uint OutOfContext = 0;
    private const uint NearestMonitor = 2;
    private const int Parked = -32000;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [LibraryImport("user32.dll")]
    private static partial int GetWindowRect(nint window, Rect* place);

    /// <summary>MONITORINFOEXW.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct MonitorInfo
    {
        public uint Size;
        public fixed int Monitor[4];
        public fixed int WorkArea[4];
        public uint Flags;
        public fixed char Device[32];
    }

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint window, uint flags);

    [LibraryImport("user32.dll")]
    private static partial int GetMonitorInfoW(nint monitor, MonitorInfo* info);

    [LibraryImport("user32.dll")]
    private static partial nint SetWinEventHook(uint first, uint last, nint module, delegate* unmanaged<nint, uint, nint, int, int, uint, uint, void> callback, uint process, uint thread, uint flags);

    [LibraryImport("user32.dll")]
    private static partial int UnhookWinEvent(nint hook);
}
