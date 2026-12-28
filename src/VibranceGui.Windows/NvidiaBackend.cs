using VibranceGui.Core;

namespace VibranceGui.Windows;

/// <summary>
/// Digital vibrance of the displays on NVIDIA GPUs. Not thread-safe; the controller makes one call at a time.
/// </summary>
public sealed class NvidiaBackend : IDisplayBackend, IDisposable
{
    private readonly Dictionary<string, Output> _outputs = new(StringComparer.OrdinalIgnoreCase);
    private NvApi? _api;

    public IReadOnlyList<DisplayInfo> GetDisplays()
    {
        // Loaded here and not in the constructor, so that a driver that comes up late is found on the next attempt.
        _api ??= new NvApi();
        _outputs.Clear();
        List<(nint Handle, string GdiName)> handles;
        try
        {
            handles = _api.ListDisplays();
        }
        catch
        {
            Dispose(); // For example after a driver update while the app was running. The next attempt starts over.
            throw;
        }

        var names = DisplayNames.Query();
        var result = new List<DisplayInfo>();
        foreach (var (handle, gdiName) in handles)
        {
            names.TryGetValue(gdiName, out var monitor);
            var output = new Output { GdiName = gdiName, Handle = handle };
            if (!TryReadLevel(output, out int current, out var range, out _)) continue; // Listed below as not supported.
            string id = monitor?.Id is { Length: > 0 } stable && !_outputs.ContainsKey(stable) ? stable : gdiName;
            _outputs[id] = output;
            names.Remove(gdiName);
            result.Add(new DisplayInfo(id, gdiName, NameOf(monitor, gdiName), range, current, monitor?.Hdr, monitor?.Primary ?? false));
        }
        // What is left hangs on another GPU, or its driver refuses. Shown, so that nobody wonders where it is.
        foreach (var (gdiName, monitor) in names)
        {
            string id = monitor.Id.Length > 0 ? monitor.Id : gdiName;
            result.Add(new DisplayInfo(id, gdiName, NameOf(monitor, gdiName), default, 0, monitor.Hdr, monitor.Primary));
        }
        return result;

        static string NameOf(MonitorDescription? monitor, string gdiName) =>
            monitor?.Name is { Length: > 0 } name ? name : gdiName.TrimStart('\\', '.');
    }

    public bool TryRead(string displayId, out int value)
    {
        value = 0;
        return _outputs.TryGetValue(displayId, out var output) && WithFreshHandle(output, out _, Read, out value);

        int Read(Output o, out int current) => TryReadLevel(o, out current, out _, out int status) ? NvApi.Ok : status;
    }

    public bool TryWrite(string displayId, int value, out string? error)
    {
        if (!_outputs.TryGetValue(displayId, out var output))
        {
            error = "The display is not connected.";
            return false;
        }
        if (WithFreshHandle(output, out int status, Write, out _))
        {
            error = null;
            return true;
        }
        error = _api!.Describe(status);
        return false;

        int Write(Output o, out int unused)
        {
            unused = 0;
            if (!o.Extended) return _api!.SetClassic(o.Handle, value);
            // Pass back what the driver reported and change only the level.
            int read = _api!.GetExtended(o.Handle, out var info);
            if (read != NvApi.Ok) return read;
            info.Current = value;
            return _api.SetExtended(o.Handle, info);
        }
    }

    public void Dispose()
    {
        _outputs.Clear();
        _api?.Dispose();
        _api = null;
    }

    private delegate int Call(Output output, out int value);

    /// <summary>Handles become invalid when the display mode changes. In that case ask for a new one and try once more.</summary>
    private bool WithFreshHandle(Output output, out int status, Call call, out int value)
    {
        status = call(output, out value);
        if (status == NvApi.Ok) return true;
        if (!_api!.TryGetHandle(output.GdiName, out nint handle)) return false;
        output.Handle = handle;
        status = call(output, out value);
        return status == NvApi.Ok;
    }

    private bool TryReadLevel(Output output, out int current, out NativeRange range, out int status)
    {
        status = -1;
        if (_api!.HasExtended)
        {
            status = _api.GetExtended(output.Handle, out var info);
            range = new NativeRange(info.Min, info.Neutral, info.Max);
            if (status == NvApi.Ok && range.IsUsable)
            {
                output.Extended = true;
                current = info.Current;
                return true;
            }
        }
        if (_api.HasClassic)
        {
            status = _api.GetClassic(output.Handle, out var info);
            range = new NativeRange(info.Min, info.Min, info.Max); // The old scale starts at neutral.
            if (status == NvApi.Ok && range.IsUsable)
            {
                output.Extended = false;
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
        public bool Extended;
    }
}
