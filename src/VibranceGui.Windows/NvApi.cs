using System.Runtime.InteropServices;

namespace VibranceGui.Windows;

/// <summary>Current level and range, as returned by NvAPI_GetDVCInfo.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct DvcInfo
{
    public uint Version;
    public int Current;
    public int Min;
    public int Max;
}

/// <summary>Same with the neutral level in addition, as used by NvAPI_GetDVCInfoEx and NvAPI_SetDVCLevelEx.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct DvcInfoEx
{
    public uint Version;
    public int Current;
    public int Min;
    public int Max;
    public int Neutral;
}

/// <summary>What the backend needs from the driver. Exists so that the backend can be tested without one.</summary>
internal interface INvApi : IDisposable
{
    bool HasExtended { get; }
    bool HasClassic { get; }

    /// <summary>Every active display on an NVIDIA GPU with its Windows name, such as \\.\DISPLAY1.</summary>
    List<(nint Handle, string GdiName)> ListDisplays();

    bool TryGetHandle(string gdiName, out nint handle);
    int GetExtended(nint display, out DvcInfoEx info);
    int SetExtended(nint display, DvcInfoEx info);
    int GetClassic(nint display, out DvcInfo info);
    int SetClassic(nint display, int level);
    string Describe(int status);
}

/// <summary>
/// The few NVAPI functions this app needs, called directly in the DLL that comes with the driver.
/// <para>
/// NVIDIA documents the display functions, but not the ones for digital vibrance (DVC). They have been in every driver
/// for many years and are what the NVIDIA Control Panel uses, yet they may disappear without notice. Their absence is
/// therefore an expected case with a readable message, not a crash.
/// </para>
/// </summary>
internal sealed unsafe class NvApi : INvApi
{
    public const int Ok = 0;
    private const int NvidiaDeviceNotFound = -6;
    private const int EndEnumeration = -7;
    private const int ExpectedDisplayHandle = -102;

    /// <summary>Space for NvAPI_ShortString.</summary>
    private const int ShortString = 64;

    /// <summary>NVAPI_MAX_DISPLAYS: 64 GPUs with four outputs each. Only a stop for the loop.</summary>
    private const int MaxDisplays = 256;

    private readonly nint _library;
    private readonly delegate* unmanaged[Cdecl]<uint, void*> _query;
    private readonly delegate* unmanaged[Cdecl]<int> _unload;
    private readonly delegate* unmanaged[Cdecl]<int, byte*, int> _getErrorMessage;
    private readonly delegate* unmanaged[Cdecl]<uint, nint*, int> _enumDisplayHandle;
    private readonly delegate* unmanaged[Cdecl]<nint, byte*, int> _getDisplayName;
    private readonly delegate* unmanaged[Cdecl]<byte*, nint*, int> _getDisplayHandle;
    private readonly delegate* unmanaged[Cdecl]<nint, uint, DvcInfo*, int> _getDvc;
    private readonly delegate* unmanaged[Cdecl]<nint, uint, int, int> _setDvc;
    private readonly delegate* unmanaged[Cdecl]<nint, uint, DvcInfoEx*, int> _getDvcEx;
    private readonly delegate* unmanaged[Cdecl]<nint, uint, DvcInfoEx*, int> _setDvcEx;
    private bool _disposed;

    /// <exception cref="NotSupportedException">There is no NVIDIA driver, or it lacks a function.</exception>
    public NvApi()
    {
        // System32 only: a DLL of the same name next to the program must never be picked up.
        if (!NativeLibrary.TryLoad("nvapi64.dll", typeof(NvApi).Assembly, DllImportSearchPath.System32, out _library))
            throw new NotSupportedException("No NVIDIA driver was found (nvapi64.dll is missing).");
        try
        {
            if (!NativeLibrary.TryGetExport(_library, "nvapi_QueryInterface", out nint query))
                throw new NotSupportedException("The NVIDIA driver does not answer as expected (nvapi_QueryInterface is missing).");
            _query = (delegate* unmanaged[Cdecl]<uint, void*>)query;

            var initialize = (delegate* unmanaged[Cdecl]<int>)Require(0x0150E828, "NvAPI_Initialize");
            _unload = (delegate* unmanaged[Cdecl]<int>)Require(0xD22BDD7E, "NvAPI_Unload");
            _getErrorMessage = (delegate* unmanaged[Cdecl]<int, byte*, int>)_query(0x6C2D048C);
            _enumDisplayHandle = (delegate* unmanaged[Cdecl]<uint, nint*, int>)Require(0x9ABDD40D, "NvAPI_EnumNvidiaDisplayHandle");
            _getDisplayName = (delegate* unmanaged[Cdecl]<nint, byte*, int>)Require(0x22A78B05, "NvAPI_GetAssociatedNvidiaDisplayName");
            _getDisplayHandle = (delegate* unmanaged[Cdecl]<byte*, nint*, int>)Require(0x35C29134, "NvAPI_GetAssociatedNvidiaDisplayHandle");
            _getDvc = (delegate* unmanaged[Cdecl]<nint, uint, DvcInfo*, int>)_query(0x4085DE45);
            _setDvc = (delegate* unmanaged[Cdecl]<nint, uint, int, int>)_query(0x172409B4);
            _getDvcEx = (delegate* unmanaged[Cdecl]<nint, uint, DvcInfoEx*, int>)_query(0x0E45002D);
            _setDvcEx = (delegate* unmanaged[Cdecl]<nint, uint, DvcInfoEx*, int>)_query(0x4A82C2B1);
            if (!HasExtended && !HasClassic)
                throw new NotSupportedException("This NVIDIA driver has no digital vibrance functions.");

            int status = initialize();
            if (status != Ok) throw new NotSupportedException($"The NVIDIA driver could not be initialized: {Describe(status)}");
        }
        catch
        {
            NativeLibrary.Free(_library);
            throw;
        }
    }

    public bool HasExtended => _getDvcEx != null && _setDvcEx != null;
    public bool HasClassic => _getDvc != null && _setDvc != null;

    public List<(nint Handle, string GdiName)> ListDisplays()
    {
        var displays = new List<(nint, string)>();
        byte* name = stackalloc byte[ShortString];
        for (uint i = 0; i < MaxDisplays; i++)
        {
            nint handle = 0;
            int status = _enumDisplayHandle(i, &handle);
            if (status == EndEnumeration) break;
            if (status != Ok)
            {
                // Without an active NVIDIA display the first call may fail. That is an empty list and not an error, and
                // so is a failure after at least one display was found.
                if (i > 0 || status is NvidiaDeviceNotFound or ExpectedDisplayHandle) break;
                throw new InvalidOperationException($"The NVIDIA driver could not list the displays: {Describe(status)}");
            }
            if (_getDisplayName(handle, name) == Ok) displays.Add((handle, ReadString(name)));
        }
        return displays;
    }

    public bool TryGetHandle(string gdiName, out nint handle)
    {
        byte* name = stackalloc byte[ShortString];
        WriteString(gdiName, name);
        nint found = 0;
        int status = _getDisplayHandle(name, &found);
        handle = found;
        return status == Ok;
    }

    public int GetExtended(nint display, out DvcInfoEx info)
    {
        var value = NewExtended();
        int status = _getDvcEx(display, 0, &value);
        info = value;
        return status;
    }

    public int SetExtended(nint display, DvcInfoEx info) => _setDvcEx(display, 0, &info);

    public int GetClassic(nint display, out DvcInfo info)
    {
        var value = new DvcInfo { Version = MakeVersion(sizeof(DvcInfo)) };
        int status = _getDvc(display, 0, &value);
        info = value;
        return status;
    }

    public int SetClassic(nint display, int level) => _setDvc(display, 0, level);

    public string Describe(int status)
    {
        byte* text = stackalloc byte[ShortString];
        text[0] = 0;
        string message = _getErrorMessage != null && _getErrorMessage(status, text) == Ok ? ReadString(text) : "";
        return message.Length > 0 ? $"{message} ({status})" : $"NVAPI error {status}";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _unload();
        NativeLibrary.Free(_library);
    }

    private static DvcInfoEx NewExtended() => new() { Version = MakeVersion(sizeof(DvcInfoEx)) };

    /// <summary>NVAPI structures start with their own size and a version number in the upper half.</summary>
    internal static uint MakeVersion(int size, int version = 1) => (uint)size | (uint)version << 16;

    private void* Require(uint id, string name)
    {
        void* function = _query(id);
        return function != null ? function : throw new NotSupportedException($"This NVIDIA driver lacks {name}.");
    }

    private static string ReadString(byte* text)
    {
        var bytes = new ReadOnlySpan<byte>(text, ShortString);
        int end = bytes.IndexOf((byte)0);
        return System.Text.Encoding.ASCII.GetString(end < 0 ? bytes : bytes[..end]);
    }

    private static void WriteString(string text, byte* target)
    {
        var bytes = new Span<byte>(target, ShortString);
        bytes.Clear();
        for (int i = 0; i < Math.Min(text.Length, ShortString - 1); i++) bytes[i] = (byte)text[i];
    }
}
