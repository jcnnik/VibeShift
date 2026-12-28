using System.Runtime.InteropServices;

namespace VibeShift.Windows;

/// <summary>The entry in the current user's Start menu, which also makes the Windows search find the program.</summary>
/// <param name="folder">Where the Start menu keeps its entries.</param>
/// <param name="program">What the entry opens.</param>
public sealed unsafe partial class StartMenu(string folder, string program)
{
    private const uint OneThread = 2, InThisProcess = 1;
    private const int SaveFile = 6, SetPath = 20; // Places in the tables of IPersistFile and IShellLinkW.

    private static readonly Guid s_shellLink = new("00021401-0000-0000-C000-000000000046");
    private static readonly Guid s_shellLinkW = new("000214F9-0000-0000-C000-000000000046");
    private static readonly Guid s_persistFile = new("0000010B-0000-0000-C000-000000000046");

    private readonly string _entry = Path.Combine(folder, "VibeShift.lnk");

    /// <summary>For the program that is running, in the Start menu of the user.</summary>
    public StartMenu() : this(Environment.GetFolderPath(Environment.SpecialFolder.Programs, Environment.SpecialFolderOption.Create), Environment.ProcessPath!) { }

    // shortcut: an entry of a copy that was moved or deleted counts as well, read its target if that confuses anybody.
    public bool HasEntry => File.Exists(_entry);

    /// <exception cref="IOException">Windows refused it.</exception>
    /// <exception cref="UnauthorizedAccessException">The folder is protected.</exception>
    public void Set(bool listed)
    {
        if (!listed)
        {
            File.Delete(_entry);
            return;
        }
        try
        {
            Create();
        }
        catch (COMException ex)
        {
            throw new IOException(ex.Message, ex);
        }
    }

    /// <summary>With the shell, the only documented way to write a .lnk file. Replaces an older one.</summary>
    private void Create()
    {
        nint link = 0, storage = 0;
        int started = CoInitializeEx(0, OneThread);
        try
        {
            Marshal.ThrowExceptionForHR(CoCreateInstance(s_shellLink, 0, InThisProcess, s_shellLinkW, out link));
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(link, s_persistFile, out storage));
            fixed (char* target = program, file = _entry)
            {
                Marshal.ThrowExceptionForHR(((delegate* unmanaged<nint, char*, int>)Method(link, SetPath))(link, target));
                Marshal.ThrowExceptionForHR(((delegate* unmanaged<nint, char*, int, int>)Method(storage, SaveFile))(storage, file, 1));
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
