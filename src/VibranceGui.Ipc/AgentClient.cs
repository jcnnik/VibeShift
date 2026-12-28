using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;

namespace VibranceGui.Ipc;

/// <summary>The agent refused a request. The message says why and can be shown to the user.</summary>
public sealed class AgentException(string message) : Exception(message);

/// <summary>
/// The window's connection to the agent. All events are raised on the synchronization context that
/// <see cref="ConnectAsync"/> was called on, which is the UI thread in a WPF or WinForms app.
/// <para>
/// Every method can throw an <see cref="AgentException"/> if the agent refuses, and an <see cref="IOException"/> if it is
/// gone or does not answer.
/// </para>
/// </summary>
public sealed class AgentClient : IAsyncDisposable, IDisposable
{
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(5);

    private readonly NamedPipeClientStream _pipe;
    private readonly SynchronizationContext? _context;
    private readonly SemaphoreSlim _writing = new(1, 1);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<AgentMessage>> _waiting = new();
    private readonly CancellationTokenSource _stop = new();
    private Task _reading = Task.CompletedTask;
    private int _lastId;
    private volatile bool _closed;

    private AgentClient(NamedPipeClientStream pipe, SynchronizationContext? context)
    {
        _pipe = pipe;
        _context = context;
    }

    /// <summary>Raised after <see cref="SubscribeAsync"/>, whenever something changed, also through this client.</summary>
    public event Action<AgentState>? StateChanged;

    /// <summary>The user wants to see the window, for example after a click on the tray icon.</summary>
    public event Action? ShowRequested;

    /// <summary>
    /// The connection is over. True if the agent ended as planned, in which case the window should close too, and
    /// false if it disappeared. Not raised after Dispose.
    /// </summary>
    public event Action<bool>? Disconnected;

    /// <summary>Connects to the agent of this logon session and starts it if necessary.</summary>
    /// <param name="startAgent">Called once if no agent answers right away. Should start the process and return.</param>
    /// <param name="timeout">How long to wait in total. Default: ten seconds.</param>
    /// <exception cref="TimeoutException">No agent answered.</exception>
    /// <exception cref="UnauthorizedAccessException">The agent runs as another user or as administrator.</exception>
    public static async Task<AgentClient> ConnectAsync(
        Action? startAgent = null, TimeSpan? timeout = null, string? pipeName = null, CancellationToken cancel = default)
    {
        var context = SynchronizationContext.Current;
        var watch = Stopwatch.StartNew();
        var limit = timeout ?? TimeSpan.FromSeconds(10);
        if (pipeName is null)
        {
            using var self = Process.GetCurrentProcess();
            pipeName = Protocol.PipeName(self.SessionId);
        }

        if (startAgent is not null)
        {
            if (await TryConnectAsync(pipeName, TimeSpan.FromMilliseconds(200), context, cancel).ConfigureAwait(false) is { } running)
                return running;
            startAgent();
        }
        while (true)
        {
            var left = limit - watch.Elapsed;
            if (left <= TimeSpan.Zero) throw new TimeoutException("The vibranceGUI agent does not answer.");
            if (await TryConnectAsync(pipeName, left, context, cancel).ConfigureAwait(false) is { } client) return client;
            await Task.Delay(50, cancel).ConfigureAwait(false);
        }
    }

    private static async Task<AgentClient?> TryConnectAsync(string pipeName, TimeSpan timeout, SynchronizationContext? context, CancellationToken cancel)
    {
        // CurrentUserOnly also makes this side check who owns the other end.
        var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(timeout, cancel).ConfigureAwait(false);
            var client = new AgentClient(pipe, context);
            client._reading = Task.Run(client.ReadAsync, CancellationToken.None);
            return client;
        }
        catch (Exception ex)
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            if (ex is TimeoutException or IOException) return null;
            throw;
        }
    }

    public Task<AgentState> GetStateAsync() => ChangeAsync(new() { Cmd = Protocol.GetState });

    /// <summary>Returns the current state and raises <see cref="StateChanged"/> from now on.</summary>
    /// <exception cref="AgentException">The agent has another version. Quit it and start the matching one.</exception>
    public async Task<AgentState> SubscribeAsync()
    {
        var answer = await SendAsync(new() { Cmd = Protocol.Subscribe }).ConfigureAwait(false);
        if (answer.Protocol != Protocol.Version)
            throw new AgentException($"The running agent speaks protocol {answer.Protocol?.ToString() ?? "unknown"}, this window needs {Protocol.Version}.");
        return answer.State ?? throw NoState();
    }

    /// <summary>Takes effect at once, so it can follow a slider. The agent saves on its own.</summary>
    /// <param name="level">50 to 100, or null to leave the desktop alone.</param>
    public Task<AgentState> SetDesktopLevelAsync(int? level) => ChangeAsync(new() { Cmd = Protocol.SetDesktopLevel, Level = level });

    /// <summary>Takes effect at once if the game has focus, so it can follow a slider. The agent saves on its own.</summary>
    public Task<AgentState> SetProfileLevelAsync(string profileId, int level) =>
        ChangeAsync(new() { Cmd = Protocol.SetProfileLevel, ProfileId = profileId, Level = level });

    /// <summary>
    /// Replaces the whole list. New profiles can have an empty id; the returned state contains the ones they got. Of
    /// several profiles for the same file name, only the first is kept.
    /// </summary>
    public Task<AgentState> SaveProfilesAsync(IEnumerable<Profile> profiles) =>
        ChangeAsync(new() { Cmd = Protocol.SaveProfiles, Profiles = [.. profiles] });

    public Task<AgentState> SetPausedAsync(bool paused) => ChangeAsync(new() { Cmd = Protocol.SetPaused, Enabled = paused });

    /// <summary>
    /// Shows a level for a moment, no matter what has focus. Calling it again replaces the running preview and starts
    /// its time anew, so it can follow a slider as well.
    /// </summary>
    /// <param name="seconds">At most 30. Zero ends the running preview.</param>
    /// <param name="displayId">Null for all displays.</param>
    public Task<AgentState> PreviewAsync(int level, double seconds, string? displayId = null) =>
        ChangeAsync(new() { Cmd = Protocol.Preview, Level = level, Seconds = seconds, DisplayId = displayId });

    public Task<AgentState> SetAutostartAsync(bool enabled) => ChangeAsync(new() { Cmd = Protocol.SetAutostart, Enabled = enabled });

    /// <param name="hotkey">For example "Ctrl+Alt+V", or null for none.</param>
    /// <exception cref="AgentException">Not a usable combination, or another program has it. The old one stays.</exception>
    public Task<AgentState> SetPauseHotkeyAsync(string? hotkey) => ChangeAsync(new() { Cmd = Protocol.SetPauseHotkey, Hotkey = hotkey });

    /// <summary>For a second window: asks the first one to come to the front.</summary>
    /// <returns>False if there is no other window, so this one should stay.</returns>
    public async Task<bool> ShowOtherWindowAsync() => (await SendAsync(new() { Cmd = Protocol.Show }).ConfigureAwait(false)).Shown == true;

    /// <summary>Restores all displays and ends the agent. <see cref="Disconnected"/> follows.</summary>
    public Task QuitAsync() => SendAsync(new() { Cmd = Protocol.Quit });

    public void Dispose()
    {
        _closed = true;
        _stop.Cancel();
        _pipe.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        Dispose();
        await _reading.ConfigureAwait(false);
    }

    private async Task<AgentState> ChangeAsync(AgentRequest request) =>
        (await SendAsync(request).ConfigureAwait(false)).State ?? throw NoState();

    private static AgentException NoState() => new("The answer of the agent is incomplete.");

    private async Task<AgentMessage> SendAsync(AgentRequest request)
    {
        int id = Interlocked.Increment(ref _lastId);
        var answer = new TaskCompletionSource<AgentMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting[id] = answer;
        try
        {
            // Checked after the entry was made: whoever closes the connection goes through the entries afterwards.
            if (_closed) throw new IOException("There is no connection to the agent.");
            byte[] line = Protocol.Encode(request with { Id = id });
            await _writing.WaitAsync(_stop.Token).ConfigureAwait(false);
            try
            {
                await _pipe.WriteAsync(line, _stop.Token).ConfigureAwait(false);
            }
            finally
            {
                _writing.Release();
            }
            var message = await answer.Task.WaitAsync(AnswerTimeout, _stop.Token).ConfigureAwait(false);
            return message.Ok == true ? message : throw new AgentException(message.Error ?? "The agent refused the request.");
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or ObjectDisposedException)
        {
            throw new IOException("The agent does not answer.", ex);
        }
        finally
        {
            _waiting.TryRemove(id, out _);
        }
    }

    private async Task ReadAsync()
    {
        bool goodbye = false;
        var reader = new LineReader();
        byte[] buffer = new byte[4096];
        try
        {
            while (true)
            {
                int count = await _pipe.ReadAsync(buffer, _stop.Token).ConfigureAwait(false);
                if (count == 0 || !reader.Append(buffer.AsSpan(0, count), OnLine)) break;
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or JsonException)
        {
            // Every one of these means the same: this connection is over.
        }

        bool disposed = _closed;
        _closed = true;
        foreach (var waiting in _waiting.Values) waiting.TrySetException(new IOException("The agent closed the connection."));
        if (!disposed) Raise(() => Disconnected?.Invoke(goodbye));

        void OnLine(ReadOnlySpan<byte> line)
        {
            var message = Protocol.DecodeMessage(line);
            if (message.Id is int id && _waiting.TryRemove(id, out var answer)) answer.TrySetResult(message);
            switch (message.Event)
            {
                case Protocol.StateEvent when message.State is { } state:
                    Raise(() => StateChanged?.Invoke(state));
                    break;
                case Protocol.ShowEvent:
                    Raise(() => ShowRequested?.Invoke());
                    break;
                case Protocol.QuitEvent:
                    goodbye = true;
                    break;
            }
        }
    }

    private void Raise(Action action)
    {
        if (_context is null) action();
        else _context.Post(static a => ((Action)a!)(), action);
    }
}
