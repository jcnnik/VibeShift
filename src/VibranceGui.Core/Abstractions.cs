namespace VibranceGui.Core;

/// <summary>A connected display.</summary>
/// <param name="Id">
/// Belongs to the monitor and stays the same across restarts. Empty if it could not be found out this time, in which case
/// nothing is known about the display.
/// </param>
/// <param name="GdiName">Current Windows name such as \\.\DISPLAY1. Can change with every topology change.</param>
/// <param name="Range">Unusable if the vibrance of this display cannot be controlled.</param>
/// <param name="Current">Driver value at the time of the enumeration.</param>
/// <param name="Hdr">Null if Windows did not say.</param>
public sealed record DisplayInfo(string Id, string GdiName, string Name, NativeRange Range, int Current, bool? Hdr = null, bool Primary = false);

/// <summary>Access to the display driver. Values are driver values, not percent.</summary>
public interface IDisplayBackend
{
    /// <summary>Asks the driver again on every call. Throws if the driver is unavailable.</summary>
    IReadOnlyList<DisplayInfo> GetDisplays();

    bool TryRead(string displayId, out int value);

    bool TryWrite(string displayId, int value, out string? error);
}

/// <param name="ExeName">File name of the program in front, or empty if it could not be found out.</param>
/// <param name="GdiDisplayName">The display most of the window is on.</param>
/// <param name="Certain">False if the program could not be found out yet and it is worth looking again in a moment.</param>
/// <param name="InPlace">False while the window is still coming back from being minimized. Its display may be wrong then.</param>
public sealed record ForegroundWindow(string ExeName, string GdiDisplayName, bool Certain = true, bool InPlace = true);

public interface IForegroundSource
{
    /// <summary>Null while Windows reports no foreground window, which happens for moments during a switch.</summary>
    ForegroundWindow? Read();
}
