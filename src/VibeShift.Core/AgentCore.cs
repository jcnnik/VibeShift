using System.Collections.Immutable;
using System.Text.Json;
using VibeShift.Ipc;

namespace VibeShift.Core;

public interface IAutostart
{
    bool IsEnabled { get; }

    /// <summary>Windows starts another copy in place of this one, usually the original.</summary>
    bool StartsAnother { get; }

    void Set(bool enabled);
}

public interface IHotkey
{
    /// <summary>Replaces the current combination. Null removes it.</summary>
    /// <returns>The combination in its usual spelling, or null after removing it.</returns>
    /// <exception cref="AgentException">It cannot be used. The previous one stays.</exception>
    string? Set(string? combination);
}

/// <summary>
/// Everything the background process does apart from talking to Windows: it owns the settings and the controller and
/// answers the window. Like the controller, it only works when called, and always on the same thread.
/// </summary>
public sealed class AgentCore
{
    private const string SaveProblem = "The settings cannot be saved: ", HotkeyProblem = "The pause hotkey does not work: ";
    private static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(1);

    private readonly SettingsStore _store;
    private readonly IAutostart _autostart;
    private readonly IHotkey _hotkey;
    private readonly TimeProvider _clock;
    private readonly long _started;
    private readonly Action<string> _log;
    private readonly string _version;
    private readonly List<ClientSession> _clients = [];

    private AppSettings _settings = new();
    private TimeSpan? _saveAt;
    private string? _notice;
    private bool _mayWrite = true;
    private bool _saveFailed;
    private bool _paused;

    public AgentCore(
        IDisplayBackend backend,
        IForegroundSource foreground,
        IRecoveryStore recovery,
        SettingsStore store,
        IAutostart autostart,
        IHotkey hotkey,
        string version = "",
        TimeProvider? clock = null,
        Action<string>? log = null)
    {
        _store = store;
        _autostart = autostart;
        _hotkey = hotkey;
        _version = version;
        _clock = clock ?? TimeProvider.System;
        _started = _clock.GetTimestamp();
        _log = log ?? (_ => { });
        Controller = new VibranceController(backend, foreground, recovery, _settings, _clock, _log);
        Controller.StateChanged += Changed;
    }

    public VibranceController Controller { get; }

    /// <summary>A client asked the process to end.</summary>
    public bool QuitRequested { get; private set; }

    /// <summary>Raised when something that the tray icon or a client shows is different.</summary>
    public event Action? StateChanged;

    public bool Paused
    {
        get => _paused;
        set
        {
            if (_paused == value) return;
            _paused = value;
            var before = Controller.State;
            Controller.SetPaused(value);
            // On the desktop, pausing changes nothing for the controller, but the window still has to know.
            if (ReferenceEquals(before, Controller.State)) Changed();
        }
    }

    /// <summary>How long until <see cref="Tick"/> is needed. Null while nothing is pending.</summary>
    public TimeSpan? NextWake
    {
        get
        {
            var controller = Controller.NextWake;
            if (_saveAt is not { } saveAt) return controller;
            var save = saveAt - _clock.GetElapsedTime(_started);
            if (save < TimeSpan.Zero) save = TimeSpan.Zero;
            return controller < save ? controller : save;
        }
    }

    public void Start()
    {
        try
        {
            var result = _store.Load();
            _settings = result.Settings;
            _notice = result.Outcome switch
            {
                LoadOutcome.ImportedLegacy => "The settings of the original vibranceGUI were taken over. The normal picture is 0% now, the original called it 50%.",
                LoadOutcome.RestoredFromBackup => "The settings file was damaged. The previous version is in use.",
                LoadOutcome.Reset => $"The settings file was damaged. It was renamed to {Path.GetFileName(result.CorruptFile)}, and you start with empty settings.",
                _ => null
            };
            if (result.Outcome is LoadOutcome.ImportedLegacy or LoadOutcome.Renamed or LoadOutcome.RestoredFromBackup) ScheduleSave();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The file is there but cannot be read. Work with defaults, and never replace what may be good data.
            _mayWrite = false;
            _notice = "The settings cannot be read, so changes will not be saved: " + ex.Message;
            _log(_notice);
        }

        try
        {
            _hotkey.Set(_settings.PauseHotkey);
        }
        catch (AgentException ex)
        {
            _notice ??= HotkeyProblem + ex.Message;
            _log("Pause hotkey: " + ex.Message);
        }

        Controller.Update(_settings);
        Controller.Start();
    }

    /// <summary>Restores all displays, writes pending changes and says goodbye to the clients.</summary>
    public void Stop()
    {
        Controller.StateChanged -= Changed; // Nobody needs to see the display levels go away.
        Controller.Stop();
        if (_saveAt is not null || _saveFailed) Save();
        foreach (var client in _clients.ToArray()) client.Send(new AgentMessage { Event = Protocol.QuitEvent });
    }

    public void Tick()
    {
        Controller.Tick();
        if (_saveAt <= _clock.GetElapsedTime(_started)) Save();
    }

    public void SetAutostart(bool enabled)
    {
        try
        {
            _autostart.Set(enabled);
        }
        finally
        {
            Changed(); // It may be on although the entry in the Start menu failed.
        }
    }

    /// <summary>Asks an open window to come to the front.</summary>
    /// <returns>False if there is none.</returns>
    public bool ShowWindow() => ShowWindow(except: null);

    private bool ShowWindow(ClientSession? except)
    {
        bool any = false;
        foreach (var client in _clients.ToArray())
        {
            if (!client.Subscribed || client == except) continue;
            client.Send(new AgentMessage { Event = Protocol.ShowEvent });
            any = true;
        }
        return any;
    }

    /// <summary>Starts a conversation.</summary>
    /// <param name="send">Gets complete lines and must not block.</param>
    public ClientSession Connect(Action<byte[]> send)
    {
        var client = new ClientSession(this, send);
        _clients.Add(client);
        return client;
    }

    internal void Remove(ClientSession client) => _clients.Remove(client);

    public AgentState State => new()
    {
        AgentVersion = _version,
        Paused = _paused,
        DesktopLevel = _settings.DesktopLevel,
        Profiles = _settings.Profiles,
        ActiveProfileId = Controller.State.Game?.Id,
        Displays = Controller.State.Displays,
        Autostart = ReadAutostart(() => _autostart.IsEnabled),
        AnotherAutostart = ReadAutostart(() => _autostart.StartsAnother),
        PauseHotkey = _settings.PauseHotkey,
        Error = Controller.State.Error,
        Notice = _notice
    };

    internal AgentMessage Handle(AgentRequest request, ClientSession client)
    {
        try
        {
            switch (request.Cmd)
            {
                case Protocol.GetState:
                    break;
                case Protocol.Subscribe:
                    client.Subscribed = true;
                    return new AgentMessage { Id = request.Id, Ok = true, Protocol = Protocol.Version, State = State };
                case Protocol.SetDesktopLevel:
                    Change(_settings with { DesktopLevel = request.Level });
                    break;
                case Protocol.SetProfileLevel:
                    Change(_settings with { Profiles = WithLevel(request.ProfileId ?? throw Missing("profileId"), request.Level ?? throw Missing("level")) });
                    break;
                case Protocol.SaveProfiles:
                    Change(_settings with { Profiles = request.Profiles ?? throw Missing("profiles") });
                    break;
                case Protocol.SetPaused:
                    Paused = request.Enabled ?? throw Missing("enabled");
                    break;
                case Protocol.Preview:
                    double seconds = request.Seconds ?? throw Missing("seconds");
                    int level = request.Level ?? throw Missing("level");
                    if (!double.IsFinite(seconds)) throw new AgentException("\"seconds\" is not a usable number.");
                    // Clamped before the conversion, which would overflow for absurd values.
                    var duration = TimeSpan.FromSeconds(Math.Clamp(seconds, 0, VibranceController.LongestPreview.TotalSeconds));
                    Controller.Preview(level, duration, request.DisplayId);
                    break;
                case Protocol.SetAutostart:
                    SetAutostart(request.Enabled ?? throw Missing("enabled"));
                    break;
                case Protocol.SetPauseHotkey:
                    string? hotkey = _hotkey.Set(request.Hotkey);
                    if (_notice?.StartsWith(HotkeyProblem, StringComparison.Ordinal) == true) _notice = null;
                    Change(_settings with { PauseHotkey = hotkey });
                    break;
                case Protocol.Show:
                    return new AgentMessage { Id = request.Id, Ok = true, Shown = ShowWindow(client) };
                case Protocol.Quit:
                    QuitRequested = true;
                    break;
                default:
                    throw new AgentException($"Unknown command \"{request.Cmd}\".");
            }
            return new AgentMessage { Id = request.Id, Ok = true, State = State };
        }
        catch (Exception ex)
        {
            // Whatever a client sends, the agent has to keep running.
            if (ex is not AgentException) _log($"\"{request.Cmd}\" failed: {ex.Message}");
            return Failure(request.Id, ex.Message);
        }
    }

    internal static AgentMessage Failure(int? id, string error) => new() { Id = id, Ok = false, Error = error };

    private static AgentException Missing(string name) => new($"\"{name}\" is missing.");

    private ImmutableArray<Profile> WithLevel(string id, int level)
    {
        var profiles = _settings.Profiles;
        for (int i = 0; i < profiles.Length; i++)
        {
            if (profiles[i].Id == id) return profiles.SetItem(i, profiles[i] with { Level = level });
        }
        throw new AgentException("This profile does not exist any more.");
    }

    private void Change(AppSettings settings)
    {
        settings = settings.Normalize();
        if (settings.SameAs(_settings)) return;
        _settings = settings;
        Controller.Update(settings);
        ScheduleSave();
        Changed();
    }

    /// <summary>A while after the first change and not after the last one, so that dragging cannot postpone it forever.</summary>
    private void ScheduleSave()
    {
        if (_mayWrite) _saveAt ??= _clock.GetElapsedTime(_started) + SaveDelay;
    }

    private void Save()
    {
        _saveAt = null;
        string? notice = _notice;
        try
        {
            _store.Save(_settings);
            _saveFailed = false;
            if (notice?.StartsWith(SaveProblem, StringComparison.Ordinal) == true) notice = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            notice = SaveProblem + ex.Message;
            _saveFailed = true;
        }
        if (notice == _notice) return;
        _notice = notice;
        if (notice is not null) _log(notice);
        Changed();
    }

    private bool ReadAutostart(Func<bool> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex)
        {
            _log("Reading the autostart entry failed: " + ex.Message);
            return false;
        }
    }

    private void Changed()
    {
        StateChanged?.Invoke();
        byte[]? line = null;
        foreach (var client in _clients.ToArray())
        {
            if (!client.Subscribed) continue;
            line ??= Protocol.Encode(new AgentMessage { Event = Protocol.StateEvent, State = State });
            client.Send(line);
        }
    }
}

/// <summary>One connected client. The transport feeds it bytes and gets lines to send.</summary>
public sealed class ClientSession
{
    private readonly AgentCore _agent;
    private readonly Action<byte[]> _send;
    private readonly LineReader _reader = new();
    private bool _closed;

    internal ClientSession(AgentCore agent, Action<byte[]> send)
    {
        _agent = agent;
        _send = send;
    }

    internal bool Subscribed { get; set; }

    /// <returns>False if the connection should be closed.</returns>
    public bool Receive(ReadOnlySpan<byte> bytes)
    {
        if (_closed) return false;
        if (_reader.Append(bytes, OnLine)) return !_closed;
        Close();
        return false;
    }

    public void Close()
    {
        if (_closed) return;
        _closed = true;
        _agent.Remove(this);
    }

    internal void Send(AgentMessage message) => Send(Protocol.Encode(message));

    internal void Send(byte[] line)
    {
        if (!_closed) _send(line);
    }

    private void OnLine(ReadOnlySpan<byte> line)
    {
        if (_closed) return;
        AgentRequest request;
        try
        {
            request = Protocol.DecodeRequest(line);
        }
        catch (JsonException)
        {
            Send(AgentCore.Failure(null, "This is not a valid request."));
            return;
        }
        Send(_agent.Handle(request, this));
    }
}
