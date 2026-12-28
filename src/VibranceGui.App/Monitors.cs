using System.Runtime.InteropServices;

namespace VibranceGui.App;

/// <summary>A monitor and the part of it that the taskbar leaves free, in physical pixels.</summary>
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct MonitorInfo
{
    public int Size;
    public int Left, Top, Right, Bottom;
    public int WorkLeft, WorkTop, WorkRight, WorkBottom;
    public uint Flags;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
    public string DeviceName;

    public static MonitorInfo? OfWindow(nint window) => Read(MonitorFromWindow(window, Nearest));

    public static MonitorInfo? At(int x, int y) => Read(MonitorFromPoint(new Point { X = x, Y = y }, Nearest));

    private static MonitorInfo? Read(nint monitor)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>(), DeviceName = "" };
        return GetMonitorInfo(monitor, ref info) ? info : null;
    }

    private const uint Nearest = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X, Y;
    }

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint window, uint flags);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(Point point, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
}
