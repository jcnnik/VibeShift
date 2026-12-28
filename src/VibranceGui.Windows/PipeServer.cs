using System.Runtime.InteropServices;
using VibranceGui.Core;

namespace VibranceGui.Windows;

/// <summary>
/// A named pipe server without a thread of its own. .NET's server would bring the thread pool to life, which is a lot
/// for a process that almost never has a client. Here, the message loop waits for a few more handles instead and calls
/// <see cref="OnSignaled"/> for the one that is ready.
/// <para>
/// Only the current user can connect, only from this PC. All members must be used from one thread.
/// </para>
/// </summary>
public sealed unsafe partial class PipeServer : IDisposable
{
    /// <summary>One window, one more that is about to find out that it is not the first, and some reserve.</summary>
    private const int MostConnections = 4;

    /// <summary>A client that does not read for this long has other problems. Drop it before the memory fills up.</summary>
    private const int LargestBacklog = 1024 * 1024;

    private const int BufferSize = 4096;

    private readonly string _path;
    private readonly Func<Action<byte[]>, ClientSession> _connect;
    private readonly Action<string> _log;
    private readonly List<Connection> _connections = [];
    private nint _security;
    private bool _disposed;

    /// <param name="connect">Called for every new client with a function that sends to it.</param>
    /// <exception cref="InvalidOperationException">The pipe cannot be created, for example because it exists already.</exception>
    public PipeServer(string name, Func<Action<byte[]>, ClientSession> connect, Action<string> log)
    {
        _path = @"\\.\pipe\" + name;
        _connect = connect;
        _log = log;
        _security = CreateSecurityDescriptor();
        if (!Listen(first: true, out int error))
        {
            Dispose();
            throw new InvalidOperationException($"The pipe {name} cannot be created (error {error}).");
        }
    }

    /// <summary>Raised after the last client left.</summary>
    public event Action? Idle;

    /// <summary>Writes the handles to wait for and returns their number.</summary>
    public int GetWaitHandles(Span<nint> handles)
    {
        int count = 0;
        foreach (var connection in _connections)
        {
            handles[count++] = connection.ReadEvent;
            if (connection.Writing) handles[count++] = connection.WriteEvent;
        }
        return count;
    }

    public const int MostWaitHandles = MostConnections * 2;

    public void OnSignaled(nint handle)
    {
        foreach (var connection in _connections)
        {
            if (handle == connection.ReadEvent)
            {
                if (connection.Session is null) OnConnected(connection);
                else OnRead(connection);
                return;
            }
            if (connection.Writing && handle == connection.WriteEvent)
            {
                OnWritten(connection);
                return;
            }
        }
    }

    /// <summary>Gives clients a moment to receive what was already sent, then closes everything.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        long end = Environment.TickCount64 + 500;
        foreach (var connection in _connections.ToArray())
        {
            while (connection.Writing)
            {
                long left = end - Environment.TickCount64;
                if (left <= 0 || WaitForSingleObject(connection.WriteEvent, (uint)left) != 0) break;
                OnWritten(connection);
            }
            Close(connection);
        }
        if (_security != 0) LocalFree(_security);
        _security = 0;
    }

    private bool Listen(bool first, out int error)
    {
        var attributes = new SecurityAttributes { Length = (uint)sizeof(SecurityAttributes), Descriptor = _security };
        nint pipe = CreateNamedPipeW(
            _path,
            Duplex | Overlapped | (first ? FirstInstance : 0u),
            ByteStream | RejectRemoteClients,
            UnlimitedInstances, BufferSize, BufferSize, 0, &attributes);
        if (pipe == InvalidHandle)
        {
            error = Marshal.GetLastPInvokeError();
            return false;
        }

        var connection = new Connection(pipe);
        _connections.Add(connection);
        int done = ConnectNamedPipe(pipe, connection.Read);
        error = done != 0 ? ErrorPipeConnected : Marshal.GetLastPInvokeError();
        switch (error)
        {
            case ErrorIoPending:
                connection.Reading = true;
                return true;
            case ErrorPipeConnected: // A client was faster than us, so there is nothing to wait for.
                SetEvent(connection.ReadEvent);
                return true;
            default:
                Close(connection);
                return false;
        }
    }

    private void ListenAgain()
    {
        if (_disposed || _connections.Count >= MostConnections || _connections.Exists(c => c.Session is null)) return;
        int error = 0;
        // A client that connects and disappears at once makes the call fail. That must not leave the agent deaf.
        for (int attempt = 0; attempt < 10; attempt++)
        {
            if (Listen(first: false, out error)) return;
        }
        _log($"The pipe cannot accept further clients (error {error}).");
    }

    private void OnConnected(Connection connection)
    {
        if (connection.Reading)
        {
            uint unused;
            connection.Reading = false;
            if (GetOverlappedResult(connection.Pipe, connection.Read, &unused, 0) == 0)
            {
                Close(connection);
                ListenAgain();
                return;
            }
        }
        connection.Session = _connect(line => Send(connection, line));
        ListenAgain();
        BeginRead(connection);
    }

    private void BeginRead(Connection connection)
    {
        // Success and "pending" are the same here: the event is signaled as soon as there is data.
        if (ReadFile(connection.Pipe, connection.ReadBuffer, BufferSize, null, connection.Read) != 0
            || Marshal.GetLastPInvokeError() == ErrorIoPending)
            connection.Reading = true;
        else
            Drop(connection);
    }

    private void OnRead(Connection connection)
    {
        uint count;
        connection.Reading = false;
        if (GetOverlappedResult(connection.Pipe, connection.Read, &count, 0) == 0)
        {
            Drop(connection);
            return;
        }
        // A copy, because the answer to a line can fail and free the buffer while the next line is still in it.
        Span<byte> bytes = stackalloc byte[(int)count];
        new ReadOnlySpan<byte>(connection.ReadBuffer, (int)count).CopyTo(bytes);
        bool keep = connection.Session!.Receive(bytes);
        if (connection.Closed) return;
        if (keep) BeginRead(connection);
        else Drop(connection);
    }

    private void Send(Connection connection, byte[] line)
    {
        if (connection.Closed) return;
        connection.Backlog += line.Length;
        connection.Queue.Enqueue(line);
        if (connection.Backlog > LargestBacklog) Drop(connection);
        else if (!connection.Writing) BeginWrite(connection);
    }

    private void BeginWrite(Connection connection)
    {
        if (!connection.Queue.TryDequeue(out byte[]? line)) return;
        connection.Backlog -= line.Length;
        connection.WriteBuffer = (byte*)NativeMemory.Realloc(connection.WriteBuffer, (nuint)line.Length);
        line.CopyTo(new Span<byte>(connection.WriteBuffer, line.Length));
        connection.WriteLength = (uint)line.Length;
        connection.Writing = true;
        if (WriteFile(connection.Pipe, connection.WriteBuffer, connection.WriteLength, null, connection.Write) != 0) return;
        if (Marshal.GetLastPInvokeError() == ErrorIoPending) return;
        connection.Writing = false;
        Drop(connection);
    }

    private void OnWritten(Connection connection)
    {
        uint count;
        bool ok = GetOverlappedResult(connection.Pipe, connection.Write, &count, 0) != 0 && count == connection.WriteLength;
        connection.Writing = false;
        if (ok) BeginWrite(connection);
        else Drop(connection);
    }

    private void Drop(Connection connection)
    {
        if (connection.Closed) return;
        Close(connection);
        ListenAgain();
        if (!_disposed && _connections.TrueForAll(c => c.Session is null)) Idle?.Invoke();
    }

    private void Close(Connection connection)
    {
        if (connection.Closed) return;
        connection.Closed = true;
        _connections.Remove(connection);
        connection.Session?.Close();
        connection.Free();
    }

    /// <summary>
    /// The default for pipes lets everybody read. This one grants access to the owner that new objects of this process
    /// get, which is what .NET does for PipeOptions.CurrentUserOnly and what its client checks.
    /// </summary>
    private static nint CreateSecurityDescriptor()
    {
        nint token;
        if (OpenProcessToken(GetCurrentProcess(), TokenQuery, &token) == 0) throw Failed("OpenProcessToken");
        try
        {
            byte* buffer = stackalloc byte[256]; // A pointer and a SID of at most 68 bytes.
            uint length;
            if (GetTokenInformation(token, TokenOwner, buffer, 256, &length) == 0) throw Failed("GetTokenInformation");
            char* sid;
            if (ConvertSidToStringSidW(*(nint*)buffer, &sid) == 0) throw Failed("ConvertSidToStringSid");
            string description = $"D:P(A;;GA;;;{new string(sid)})";
            LocalFree((nint)sid);
            nint descriptor;
            if (ConvertStringSecurityDescriptorToSecurityDescriptorW(description, 1, &descriptor, null) == 0) throw Failed("ConvertStringSecurityDescriptor");
            return descriptor;
        }
        finally
        {
            CloseHandle(token);
        }

        static InvalidOperationException Failed(string function) => new($"{function} failed (error {Marshal.GetLastPInvokeError()}).");
    }

    /// <summary>One end of the pipe. Windows writes into this memory while a call is pending, so it is not managed.</summary>
    private sealed class Connection
    {
        public readonly nint Pipe;
        public readonly nint ReadEvent = NewEvent();
        public readonly nint WriteEvent = NewEvent();
        public readonly NativeOverlapped* Read;
        public readonly NativeOverlapped* Write;
        public readonly byte* ReadBuffer;
        public readonly Queue<byte[]> Queue = new();
        public byte* WriteBuffer;
        public uint WriteLength;
        public int Backlog;

        /// <summary>A connect or read call is pending.</summary>
        public bool Reading;
        public bool Writing;
        public bool Closed;

        /// <summary>Null while no client is connected.</summary>
        public ClientSession? Session;

        public Connection(nint pipe)
        {
            Pipe = pipe;
            Read = (NativeOverlapped*)NativeMemory.AllocZeroed((nuint)sizeof(NativeOverlapped));
            Write = (NativeOverlapped*)NativeMemory.AllocZeroed((nuint)sizeof(NativeOverlapped));
            Read->EventHandle = ReadEvent;
            Write->EventHandle = WriteEvent;
            ReadBuffer = (byte*)NativeMemory.Alloc(BufferSize);
        }

        public void Free()
        {
            if (Reading || Writing)
            {
                // The memory may only go away once Windows has let go of it.
                uint unused;
                CancelIoEx(Pipe, null);
                if (Reading) GetOverlappedResult(Pipe, Read, &unused, 1);
                if (Writing) GetOverlappedResult(Pipe, Write, &unused, 1);
            }
            CloseHandle(Pipe);
            CloseHandle(ReadEvent);
            CloseHandle(WriteEvent);
            NativeMemory.Free(Read);
            NativeMemory.Free(Write);
            NativeMemory.Free(ReadBuffer);
            NativeMemory.Free(WriteBuffer);
        }

        private static nint NewEvent()
        {
            nint handle = CreateEventW(null, 1, 0, null); // Manual reset, as overlapped calls require.
            return handle != 0 ? handle : throw new InvalidOperationException($"CreateEvent failed (error {Marshal.GetLastPInvokeError()}).");
        }
    }

    private const uint Duplex = 0x00000003;
    private const uint Overlapped = 0x40000000;
    private const uint FirstInstance = 0x00080000;
    private const uint ByteStream = 0;
    private const uint RejectRemoteClients = 0x00000008;

    /// <summary>The own limit is stricter, but does not count connections that a client still holds after they were closed here.</summary>
    private const uint UnlimitedInstances = 255;
    private const uint TokenQuery = 0x0008;
    private const int TokenOwner = 4;
    private const int ErrorPipeConnected = 535;
    private const int ErrorIoPending = 997;
    private const nint InvalidHandle = -1;

    /// <summary>SECURITY_ATTRIBUTES.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SecurityAttributes
    {
        public uint Length;
        public nint Descriptor;
        public int Inherit;
    }

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateNamedPipeW(string name, uint openMode, uint pipeMode, uint maxInstances, uint outBuffer, uint inBuffer, uint timeout, SecurityAttributes* security);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int ConnectNamedPipe(nint pipe, NativeOverlapped* overlapped);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int ReadFile(nint file, void* buffer, uint length, uint* read, NativeOverlapped* overlapped);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int WriteFile(nint file, void* buffer, uint length, uint* written, NativeOverlapped* overlapped);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int GetOverlappedResult(nint file, NativeOverlapped* overlapped, uint* transferred, int wait);

    [LibraryImport("kernel32.dll")]
    private static partial int CancelIoEx(nint file, NativeOverlapped* overlapped);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint CreateEventW(void* security, int manualReset, int initialState, void* name);

    [LibraryImport("kernel32.dll")]
    private static partial int SetEvent(nint handle);

    [LibraryImport("kernel32.dll")]
    private static partial uint WaitForSingleObject(nint handle, uint milliseconds);

    [LibraryImport("kernel32.dll")]
    private static partial int CloseHandle(nint handle);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint memory);

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [LibraryImport("advapi32.dll", SetLastError = true)]
    private static partial int OpenProcessToken(nint process, uint access, nint* token);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    private static partial int GetTokenInformation(nint token, int infoClass, void* info, uint length, uint* returned);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    private static partial int ConvertSidToStringSidW(nint sid, char** text);

    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial int ConvertStringSecurityDescriptorToSecurityDescriptorW(string text, uint revision, nint* descriptor, uint* size);
}
