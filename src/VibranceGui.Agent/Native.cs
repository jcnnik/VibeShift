using System.Runtime.InteropServices;

namespace VibranceGui.Agent;

/// <summary>The part of the Windows API that the message loop, the tray icon and the hotkey need.</summary>
internal static unsafe partial class Native
{
    public const uint Infinite = 0xFFFFFFFF;
    public const uint WaitFailed = 0xFFFFFFFF;
    public const uint AllInput = 0x1CFF;
    public const uint InputAvailable = 0x0004;
    public const uint Remove = 1;

    public const uint WmClose = 0x0010;
    public const uint WmQuit = 0x0012;
    public const uint WmEndSession = 0x0016;
    public const uint WmContextMenu = 0x007B;
    public const uint WmDisplayChange = 0x007E;
    public const uint WmTimer = 0x0113;
    public const uint WmPowerBroadcast = 0x0218;
    public const uint WmHotkey = 0x0312;
    public const uint NinSelect = 0x0400;
    public const uint NinKeySelect = 0x0401;
    public const nint ResumeAutomatic = 0x0012;

    public const uint ToolWindow = 0x00000080;
    public const uint Popup = 0x80000000;
    public const uint NoRepeat = 0x4000;
    public const uint AnyProcess = 0xFFFFFFFF;
    public const uint WarningIcon = 0x30;
    public const uint InFront = 0x10000;

    public const int SmallIconWidth = 49;
    public const uint ImageIcon = 1;
    public const uint Shared = 0x8000;

    public const uint NimAdd = 0;
    public const uint NimModify = 1;
    public const uint NimDelete = 2;
    public const uint NimSetVersion = 4;
    public const uint NifMessage = 0x01;
    public const uint NifIcon = 0x02;
    public const uint NifTip = 0x04;
    public const uint NifShowTip = 0x80;

    public const uint MfGrayed = 0x0001;
    public const uint MfChecked = 0x0008;
    public const uint MfSeparator = 0x0800;
    public const uint TpmRightButton = 0x0002;
    public const uint TpmBottomAlign = 0x0020;
    public const uint TpmReturnCommand = 0x0100;

    /// <summary>MSG.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Message
    {
        public nint Window;
        public uint Id;
        public nint WParam;
        public nint LParam;
        public uint Time;
        public int X;
        public int Y;
    }

    /// <summary>WNDCLASSEXW.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct WindowClass
    {
        public uint Size;
        public uint Style;
        public delegate* unmanaged<nint, uint, nint, nint, nint> Callback;
        public int ClassExtra;
        public int WindowExtra;
        public nint Instance;
        public nint Icon;
        public nint Cursor;
        public nint Background;
        public char* MenuName;
        public char* ClassName;
        public nint SmallIcon;
    }

    /// <summary>NOTIFYICONDATAW.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct NotifyIconData
    {
        public uint Size;
        public nint Window;
        public uint Id;
        public uint Flags;
        public uint CallbackMessage;
        public nint Icon;
        public fixed char Tip[128];
        public uint State;
        public uint StateMask;
        public fixed char Info[256];
        public uint Version;
        public fixed char InfoTitle[64];
        public uint InfoFlags;
        public Guid Item;
        public nint BalloonIcon;
    }

    /// <summary>STARTUPINFOW. Only the size is ever set.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 104)]
    internal struct StartupInfo
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(8)] private nint _align;
    }

    /// <summary>PROCESS_INFORMATION.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct ProcessInformation
    {
        public nint Process;
        public nint Thread;
        public uint ProcessId;
        public uint ThreadId;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial uint MsgWaitForMultipleObjectsEx(uint count, nint* handles, uint milliseconds, uint wakeMask, uint flags);

    [LibraryImport("user32.dll")]
    public static partial int PeekMessageW(Message* message, nint window, uint min, uint max, uint remove);

    [LibraryImport("user32.dll")]
    public static partial nint DispatchMessageW(Message* message);

    [LibraryImport("user32.dll")]
    public static partial int PostMessageW(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    public static partial nuint SetTimer(nint window, nuint id, uint milliseconds, nint callback);

    [LibraryImport("user32.dll")]
    public static partial int KillTimer(nint window, nuint id);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial ushort RegisterClassExW(WindowClass* windowClass);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial nint CreateWindowExW(uint exStyle, char* className, char* title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint module, nint parameter);

    [LibraryImport("user32.dll")]
    public static partial int DestroyWindow(nint window);

    [LibraryImport("user32.dll")]
    public static partial nint DefWindowProcW(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint RegisterWindowMessageW(string name);

    [LibraryImport("user32.dll")]
    public static partial int RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [LibraryImport("user32.dll")]
    public static partial int UnregisterHotKey(nint window, int id);

    [LibraryImport("user32.dll")]
    public static partial int AllowSetForegroundWindow(uint processId);

    [LibraryImport("user32.dll")]
    public static partial int SetForegroundWindow(nint window);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int MessageBoxW(nint owner, string text, string caption, uint type);

    [LibraryImport("user32.dll")]
    public static partial int GetSystemMetrics(int index);

    [LibraryImport("user32.dll")]
    public static partial nint LoadImageW(nint module, nint name, uint type, int width, int height, uint flags);

    [LibraryImport("user32.dll")]
    public static partial nint CreatePopupMenu();

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int AppendMenuW(nint menu, uint flags, nuint id, string? text);

    [LibraryImport("user32.dll")]
    public static partial int SetMenuDefaultItem(nint menu, uint id, uint byPosition);

    [LibraryImport("user32.dll")]
    public static partial uint TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint window, nint parameters);

    [LibraryImport("user32.dll")]
    public static partial int DestroyMenu(nint menu);

    [LibraryImport("shell32.dll")]
    public static partial int Shell_NotifyIconW(uint message, NotifyIconData* data);

    [LibraryImport("kernel32.dll")]
    public static partial nint GetModuleHandleW(nint name);

    [LibraryImport("kernel32.dll")]
    public static partial int ProcessIdToSessionId(uint processId, uint* sessionId);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int CreateProcessW(string application, char* commandLine, nint processSecurity, nint threadSecurity, int inheritHandles, uint flags, nint environment, string directory, StartupInfo* startup, ProcessInformation* process);

    [LibraryImport("kernel32.dll")]
    public static partial int CloseHandle(nint handle);

    [LibraryImport("kernel32.dll")]
    public static partial uint WaitForSingleObject(nint handle, uint milliseconds);

    [LibraryImport("kernel32.dll")]
    public static partial int GetProcessTimes(nint process, long* created, long* ended, long* kernel, long* user);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint FindWindowW(nint className, string title);
}
