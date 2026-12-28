using System.Diagnostics.CodeAnalysis;
using VibranceGui.Core;

namespace VibranceGui.Windows;

/// <summary>
/// Digital vibrance of the displays on NVIDIA GPUs. Not thread-safe; the controller makes one call at a time.
/// <para>
/// Displays are identified by their monitor and never by their Windows name. Names such as \\.\DISPLAY1 are handed out
/// anew whenever a cable is pulled, and the level of one monitor must not end up on another.
/// </para>
/// </summary>
public sealed class NvidiaBackend : IDisplayBackend, IDisposable
{
    /// <summary>Displays that can be controlled, by monitor.</summary>
    private readonly Dictionary<string, Output> _outputs = new(StringComparer.OrdinalIgnoreCase);

    private readonly Func<INvApi> _load;
    private readonly Func<Dictionary<string, MonitorDescription>> _queryMonitors;
    private INvApi? _api;

    /// <summary>
    /// Whether the driver is used through its extended functions. They count from 0 to 100 and the classic ones from 0
    /// to 63, so a change in the middle would make every remembered value wrong. Null until one of them has worked.
    /// </summary>
    private bool? _extended;

    public NvidiaBackend() : this(() => new NvApi(), DisplayNames.Query) { }

    internal NvidiaBackend(Func<INvApi> load, Func<Dictionary<string, MonitorDescription>> queryMonitors)
    {
        _load = load;
        _queryMonitors = queryMonitors;
    }

    public IReadOnlyList<DisplayInfo> GetDisplays()
    {
        // Loaded here and not in the constructor, so that a driver that comes up late is found on the next attempt.
        _api ??= _load();
        _outputs.Clear();
        List<(nint Handle, string GdiName)> handles;
        try
        {
            handles = _api.ListDisplays();
        }
        catch
        {
            Dispose();
            throw;
        }
        // A driver that was restarted or updated does not know this session any more. The next attempt begins a new one.
        if (handles.Count == 0) Dispose();

        var monitors = _queryMonitors();
        // Windows refuses while the sign-in screen is shown. Without the monitors, nobody could tell which display is
        // which, and the caller has to keep what it knows until they are back.
        if (handles.Count > 0 && monitors.Count == 0)
            throw new InvalidOperationException("Windows does not say which displays are connected at the moment.");

        var result = new List<DisplayInfo>();
        foreach (var (handle, gdiName) in handles)
        {
            if (!monitors.Remove(gdiName, out var monitor) || monitor.Id.Length == 0 || _outputs.ContainsKey(monitor.Id))
            {
                result.Add(new DisplayInfo("", gdiName, NameOf(monitor, gdiName), default, 0, monitor?.Hdr, monitor?.Primary ?? false));
                continue;
            }
            var output = new Output { GdiName = gdiName, Handle = handle };
            if (TryReadLevel(handle, out int current, out var range, out _)) _outputs.Add(monitor.Id, output);
            result.Add(new DisplayInfo(monitor.Id, gdiName, NameOf(monitor, gdiName), range, current, monitor.Hdr, monitor.Primary));
        }
        // What is left hangs on another GPU. Shown, so that nobody wonders where it is.
        foreach (var (gdiName, monitor) in monitors)
            result.Add(new DisplayInfo(monitor.Id, gdiName, NameOf(monitor, gdiName), default, 0, monitor.Hdr, monitor.Primary));
        return result;

        static string NameOf(MonitorDescription? monitor, string gdiName) =>
            monitor?.Name is { Length: > 0 } name ? name : gdiName.TrimStart('\\', '.');
    }

    public bool TryRead(string displayId, out int value)
    {
        int current = 0;
        bool ok = TryCall(displayId, handle => TryReadLevel(handle, out current, out _, out int status) ? NvApi.Ok : status, out _);
        value = current;
        return ok;
    }

    public bool TryWrite(string displayId, int value, out string? error) => TryCall(displayId, handle =>
    {
        if (_extended == false) return _api!.SetClassic(handle, value);
        // Pass back what the driver reported and change only the level.
        int status = _api!.GetExtended(handle, out var info);
        if (status != NvApi.Ok) return status;
        info.Current = value;
        return _api.SetExtended(handle, info);
    }, out error);

    public void Dispose()
    {
        _outputs.Clear();
        _api?.Dispose();
        _api = null;
        _extended = null;
    }

    /// <summary>Runs a call for a monitor, wherever it is now, and once more with a new handle if the first try fails.</summary>
    private bool TryCall(string displayId, Func<nint, int> call, [NotNullWhen(false)] out string? error)
    {
        if (!_outputs.TryGetValue(displayId, out var output) || !TryLocate(displayId, output))
        {
            error = "The display is not connected.";
            return false;
        }
        int status = call(output.Handle);
        if (status != NvApi.Ok && _api!.TryGetHandle(output.GdiName, out nint handle))
        {
            output.Handle = handle;
            status = call(handle);
        }
        error = status == NvApi.Ok ? null : $"The NVIDIA driver refused the level: {_api!.Describe(status)}.";
        return error is null;
    }

    /// <summary>
    /// Makes sure that name and handle still belong to the monitor. Windows changes them a moment before it says so, and a
    /// change of focus often comes in just then. This is only called when a level really changes, so it may take a
    /// millisecond.
    /// </summary>
    private bool TryLocate(string displayId, Output output)
    {
        var monitors = _queryMonitors();
        if (monitors.Count == 0)
        {
            // Windows says nothing, for example while the PC is locked. An unchanged handle is then the best proof there is.
            foreach (var (handle, gdiName) in _api!.ListDisplays())
            {
                if (handle == output.Handle && gdiName == output.GdiName) return true;
            }
            return false;
        }
        foreach (var (gdiName, monitor) in monitors)
        {
            if (!string.Equals(monitor.Id, displayId, StringComparison.OrdinalIgnoreCase)) continue;
            if (!_api!.TryGetHandle(gdiName, out nint handle)) return false;
            output.GdiName = gdiName;
            output.Handle = handle;
            return true;
        }
        return false;
    }

    private bool TryReadLevel(nint handle, out int current, out NativeRange range, out int status)
    {
        status = -1;
        if (_extended != false && _api!.HasExtended)
        {
            status = _api.GetExtended(handle, out var info);
            range = new NativeRange(info.Min, info.Neutral, info.Max);
            if (status == NvApi.Ok && range.IsUsable)
            {
                _extended = true;
                current = info.Current;
                return true;
            }
        }
        if (_extended != true && _api!.HasClassic)
        {
            status = _api.GetClassic(handle, out var info);
            range = new NativeRange(info.Min, info.Min, info.Max); // The old scale starts at neutral.
            if (status == NvApi.Ok && range.IsUsable)
            {
                _extended = false;
                current = info.Current;
                return true;
            }
        }
        current = 0;
        range = default;
        return false;
    }

    private sealed class Output
    {
        public required string GdiName;
        public nint Handle;
    }
}
