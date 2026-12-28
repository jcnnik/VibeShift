using System.Runtime.InteropServices;

namespace VibranceGui.Windows;

/// <summary>
/// Names of running programs without opening a single one of them. Anti-cheat drivers watch who opens a handle to a
/// protected game, so this app never does. Both sources used here are lists that Windows itself hands out.
/// </summary>
internal static unsafe partial class ProcessNames
{
    /// <summary>File name of the executable, for example "cs2.exe", or null if there is no such process.</summary>
    public static string? FileName(uint processId)
    {
        // Asks for one process. The documented way lists all of them, so it is only the fallback.
        if (DevicePath(processId) is { } path) return path[(path.LastIndexOf('\\') + 1)..];
        return List().GetValueOrDefault(processId);
    }

    /// <summary>File names of all processes by process ID.</summary>
    public static Dictionary<uint, string> List()
    {
        var result = new Dictionary<uint, string>();
        nint snapshot = CreateToolhelp32Snapshot(SnapProcess, 0);
        if (snapshot is 0 or -1) return result;
        try
        {
            ProcessEntry entry = default;
            entry.Size = (uint)sizeof(ProcessEntry);
            for (int more = Process32FirstW(snapshot, &entry); more != 0; more = Process32NextW(snapshot, &entry))
            {
                var name = new ReadOnlySpan<char>(entry.ExeFile, 260);
                int end = name.IndexOf('\0');
                result[entry.ProcessId] = (end < 0 ? name : name[..end]).ToString();
            }
        }
        finally
        {
            CloseHandle(snapshot);
        }
        return result;
    }

    /// <summary>Full path of the executable or null. Only needed to show an icon.</summary>
    public static string? FullPath(uint processId) => DevicePath(processId) is { } path ? ToDosPath(path) : null;

    /// <summary>
    /// The kernel answers this from its own process list, which is why no handle is required. The call is not
    /// documented, so a failure is nothing special.
    /// </summary>
    private static string? DevicePath(uint processId)
    {
        const int capacity = 1024;
        char* buffer = stackalloc char[capacity];
        var request = new ProcessIdInformation { ProcessId = (nint)processId, MaximumLength = capacity * sizeof(char), Buffer = buffer };
        if (NtQuerySystemInformation(SystemProcessIdInformation, &request, (uint)sizeof(ProcessIdInformation), null) != 0) return null;
        return request.Length > 0 ? new string(buffer, 0, request.Length / sizeof(char)) : null;
    }

    /// <summary>Turns \Device\HarddiskVolume3\Games\a.exe into C:\Games\a.exe.</summary>
    private static string? ToDosPath(string devicePath)
    {
        char* target = stackalloc char[260];
        foreach (string root in Environment.GetLogicalDrives())
        {
            string drive = root[..2];
            uint length = QueryDosDeviceW(drive, target, 260);
            if (length == 0) continue;
            string device = new(target);
            if (devicePath.Length > device.Length && devicePath[device.Length] == '\\'
                && devicePath.StartsWith(device, StringComparison.OrdinalIgnoreCase))
                return drive + devicePath[device.Length..];
        }
        return null;
    }

    private const uint SnapProcess = 2;
    private const int SystemProcessIdInformation = 88;

    /// <summary>PROCESSENTRY32W.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct ProcessEntry
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public nuint DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int BasePriority;
        public uint Flags;
        public fixed char ExeFile[260];
    }

    /// <summary>SYSTEM_PROCESS_ID_INFORMATION with the UNICODE_STRING written out.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct ProcessIdInformation
    {
        public nint ProcessId;
        public ushort Length;
        public ushort MaximumLength;
        public char* Buffer;
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint CreateToolhelp32Snapshot(uint flags, uint processId);

    [LibraryImport("kernel32.dll")]
    private static partial int Process32FirstW(nint snapshot, ProcessEntry* entry);

    [LibraryImport("kernel32.dll")]
    private static partial int Process32NextW(nint snapshot, ProcessEntry* entry);

    [LibraryImport("kernel32.dll")]
    private static partial int CloseHandle(nint handle);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint QueryDosDeviceW(string device, char* target, uint capacity);

    [LibraryImport("ntdll.dll")]
    private static partial int NtQuerySystemInformation(int infoClass, void* info, uint length, uint* returned);
}
