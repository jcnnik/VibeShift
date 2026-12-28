using System.Runtime.InteropServices;

namespace VibeShift.Windows;

/// <summary>Writes .lnk files with the shell, the only documented way to do it.</summary>
public static unsafe partial class Shortcut
{
    private const uint OneThread = 2, InThisProcess = 1;
    private const int SaveFile = 6, SetPath = 20; // Places in the tables of IPersistFile and IShellLinkW.

    private static readonly Guid s_shellLink = new("00021401-0000-0000-C000-000000000046");
    private static readonly Guid s_shellLinkW = new("000214F9-0000-0000-C000-000000000046");
    private static readonly Guid s_persistFile = new("0000010B-0000-0000-C000-000000000046");

    /// <summary>Replaces the file if there is one.</summary>
    public static void Create(string file, string target)
    {
        nint link = 0, storage = 0;
        int started = CoInitializeEx(0, OneThread);
        try
        {
            Marshal.ThrowExceptionForHR(CoCreateInstance(s_shellLink, 0, InThisProcess, s_shellLinkW, out link));
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(link, s_persistFile, out storage));
            fixed (char* path = target, name = file)
            {
                Marshal.ThrowExceptionForHR(((delegate* unmanaged<nint, char*, int>)Method(link, SetPath))(link, path));
                Marshal.ThrowExceptionForHR(((delegate* unmanaged<nint, char*, int, int>)Method(storage, SaveFile))(storage, name, 1));
            }
        }
        finally
        {
            if (storage != 0) Marshal.Release(storage);
            if (link != 0) Marshal.Release(link);
            if (started >= 0) CoUninitialize();
        }
    }

    private static void* Method(nint instance, int place) => (*(void***)instance)[place];

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint reserved, uint kind);

    [LibraryImport("ole32.dll")]
    private static partial void CoUninitialize();

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid classId, nint outer, uint context, in Guid interfaceId, out nint instance);
}
