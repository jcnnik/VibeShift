using System.Runtime.InteropServices;

namespace VibranceGui.Windows;

/// <param name="Id">Device path of the monitor. Stays the same as long as it is on the same port.</param>
/// <param name="Name">Name from the monitor itself, empty for most built-in panels.</param>
/// <param name="Hdr">Null if Windows did not say.</param>
public sealed record MonitorDescription(string Id, string Name, bool? Hdr, bool Primary);

/// <summary>What Windows knows about the connected monitors. Read only.</summary>
public static unsafe partial class DisplayNames
{
    /// <summary>Active monitors by Windows display name. Empty if Windows refuses, for example without a desktop.</summary>
    public static Dictionary<string, MonitorDescription> Query()
    {
        var result = new Dictionary<string, MonitorDescription>(StringComparer.OrdinalIgnoreCase);
        var (paths, modes) = ActivePaths();
        foreach (var path in paths)
        {
            SourceName source = default;
            source.Header = Header(GetSourceName, sizeof(SourceName), path.SourceAdapter, path.SourceId);
            if (DisplayConfigGetDeviceInfo(&source.Header) != 0) continue;

            TargetName target = default;
            target.Header = Header(GetTargetName, sizeof(TargetName), path.TargetAdapter, path.TargetId);
            bool named = DisplayConfigGetDeviceInfo(&target.Header) == 0;

            string gdiName = Text(source.GdiName, 32);
            // Mirrored monitors share one display name. The first one stands for all of them.
            result.TryAdd(gdiName, new MonitorDescription(
                named ? Text(target.DevicePath, 128) : "",
                named ? Text(target.FriendlyName, 64) : "",
                ReadHdr(path),
                IsPrimary(path, modes)));
        }
        return result;
    }

    /// <summary>The primary display is by definition the one at the origin.</summary>
    private static bool IsPrimary(PathInfo path, ModeInfo[] modes) =>
        path.SourceModeIndex < modes.Length
        && modes[path.SourceModeIndex] is { Type: SourceMode, SourceX: 0, SourceY: 0 };

    private static (PathInfo[] Paths, ModeInfo[] Modes) ActivePaths()
    {
        // The topology can change between the two calls, in which case the buffer is too small.
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (GetDisplayConfigBufferSizes(OnlyActivePaths, out uint pathCount, out uint modeCount) != 0) break;
            var paths = new PathInfo[pathCount];
            var modes = new ModeInfo[modeCount];
            int status;
            fixed (PathInfo* p = paths)
            fixed (ModeInfo* m = modes)
                status = QueryDisplayConfig(OnlyActivePaths, ref pathCount, p, ref modeCount, m, 0);
            if (status == 0) return (paths[..(int)pathCount], modes[..(int)modeCount]);
            if (status != InsufficientBuffer) break;
        }
        return ([], []);
    }

    private static bool? ReadHdr(PathInfo path)
    {
        // Windows 11 24H2 and later tell HDR and wide colour apart.
        ColorInfo2 info2 = default;
        info2.Header = Header(GetAdvancedColorInfo2, sizeof(ColorInfo2), path.TargetAdapter, path.TargetId);
        if (DisplayConfigGetDeviceInfo(&info2.Header) == 0) return info2.ActiveMode == ColorModeHdr;

        ColorInfo info = default;
        info.Header = Header(GetAdvancedColorInfo, sizeof(ColorInfo), path.TargetAdapter, path.TargetId);
        if (DisplayConfigGetDeviceInfo(&info.Header) != 0) return null;
        bool enabled = (info.Flags & 0b0010) != 0;
        bool wideColorOnly = (info.Flags & 0b0100) != 0;
        return enabled && !wideColorOnly;
    }

    private static DeviceInfoHeader Header(int type, int size, long adapter, uint id) =>
        new() { Type = type, Size = (uint)size, Adapter = adapter, Id = id };

    private static string Text(char* text, int capacity)
    {
        var span = new ReadOnlySpan<char>(text, capacity);
        int end = span.IndexOf('\0');
        return (end < 0 ? span : span[..end]).ToString();
    }

    private const uint OnlyActivePaths = 2;
    private const int InsufficientBuffer = 122;
    private const int GetSourceName = 1;
    private const int GetTargetName = 2;
    private const int GetAdvancedColorInfo = 9;
    private const int GetAdvancedColorInfo2 = 15;
    private const int ColorModeHdr = 2;
    private const int SourceMode = 1;

    /// <summary>DISPLAYCONFIG_DEVICE_INFO_HEADER. A LUID needs only four byte alignment, hence the packing.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct DeviceInfoHeader
    {
        public int Type;
        public uint Size;
        public long Adapter;
        public uint Id;
    }

    /// <summary>DISPLAYCONFIG_PATH_INFO.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct PathInfo
    {
        public long SourceAdapter;
        public uint SourceId;
        public uint SourceModeIndex;
        public uint SourceStatus;
        public long TargetAdapter;
        public uint TargetId;
        public uint TargetModeIndex;
        public uint OutputTechnology;
        public uint Rotation;
        public uint Scaling;
        public uint RefreshNumerator;
        public uint RefreshDenominator;
        public uint ScanLineOrdering;
        public int TargetAvailable;
        public uint TargetStatus;
        public uint Flags;
    }

    /// <summary>DISPLAYCONFIG_MODE_INFO, reduced to the position of a source.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 64)]
    internal struct ModeInfo
    {
        [FieldOffset(0)] public int Type;
        [FieldOffset(28)] public int SourceX;
        [FieldOffset(32)] public int SourceY;
    }

    /// <summary>DISPLAYCONFIG_SOURCE_DEVICE_NAME.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct SourceName
    {
        public DeviceInfoHeader Header;
        public fixed char GdiName[32];
    }

    /// <summary>DISPLAYCONFIG_TARGET_DEVICE_NAME.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct TargetName
    {
        public DeviceInfoHeader Header;
        public uint Flags;
        public uint OutputTechnology;
        public ushort EdidManufacturer;
        public ushort EdidProduct;
        public uint ConnectorInstance;
        public fixed char FriendlyName[64];
        public fixed char DevicePath[128];
    }

    /// <summary>DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct ColorInfo
    {
        public DeviceInfoHeader Header;
        public uint Flags;
        public uint Encoding;
        public uint BitsPerChannel;
    }

    /// <summary>DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct ColorInfo2
    {
        public DeviceInfoHeader Header;
        public uint Flags;
        public uint Encoding;
        public uint BitsPerChannel;
        public uint ActiveMode;
    }

    [LibraryImport("user32.dll")]
    private static partial int GetDisplayConfigBufferSizes(uint flags, out uint pathCount, out uint modeCount);

    [LibraryImport("user32.dll")]
    private static partial int QueryDisplayConfig(uint flags, ref uint pathCount, PathInfo* paths, ref uint modeCount, ModeInfo* modes, nint topology);

    [LibraryImport("user32.dll")]
    private static partial int DisplayConfigGetDeviceInfo(DeviceInfoHeader* packet);
}
