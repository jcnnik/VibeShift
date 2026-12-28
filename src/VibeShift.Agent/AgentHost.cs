using System.Runtime.InteropServices;
using VibeShift.Core;
using VibeShift.Ipc;
using VibeShift.Windows;

namespace VibeShift.Agent;

/// <summary>
/// Connects the core with Windows: one thread, one hidden window, one message loop.
/// <para>
/// The loop sleeps until there is a message or something in the pipe. There is a timer only while the core has something
/// planned, so between two events the process does not run at all.
/// </para>
/// </summary>
internal sealed unsafe class AgentHost : IHotkey
{
    private const string WindowExe = "VibeShift.exe";
    private const string CardTitle = "VibeShift card";
    private const nuint TimerId = 1;
    private const nuint IconTimerId = 2;
    private const nuint CardTimerId = 3;
    private const uint CardClickMessage = 0x8000 + 2;

    private static AgentHost? s_current;

    private readonly Options _options;
    private readonly string _version;
    private readonly Action<string> _log;
    private readonly IDisplayBackend _backend;
    private AgentCore _core = null!;
    private TrayIcon? _tray;
    private nint _window;
    private uint _taskbarCreated;
    private KeyCombination? _hotkey;
    private int _hotkeyId;
    private bool _timerSet;
    private bool _stopped;
    private bool _quit;
    private int _warning;
    private nint _card;
    private (int X, int Y, long Until, bool StartedAgain)? _click;

    public AgentHost(Options options, IDisplayBackend backend, string version, Action<string> log)
    {
        _options = options;
        _backend = backend;
        _version = version;
        _log = log;
    }

    public void Run()
    {
        s_current = this;
        _window = CreateHiddenWindow();
        _taskbarCreated = Native.RegisterWindowMessageW("TaskbarCreated");

        using var watcher = new ForegroundWatcher(OnWindowEvent);
        if (!watcher.HookActive) _log("Windows refused the hook for focus changes. Games will not be recognized.");

        string exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "VibeShift.Agent.exe");
        _core = new AgentCore(
            _backend, watcher, new RecoveryStore(_options.DataDirectory), new SettingsStore(_options.DataDirectory, oldDirectory: _options.OldDataDirectory),
            new Autostart(exe), hotkey: this, _version, log: _log);

        uint sessionId;
        if (Native.ProcessIdToSessionId((uint)Environment.ProcessId, &sessionId) == 0) sessionId = 0;
        using var pipe = new PipeServer(_options.PipeName ?? Protocol.PipeName((int)sessionId), _core.Connect, _log);
        pipe.Idle += ReturnMemory;

        try
        {
            _core.Start();
            _tray = new TrayIcon(_window);
            ShowIcon();
            _core.StateChanged += () => ShowIcon();
            ReturnMemory();
            Loop(pipe);
        }
        finally
        {
            Stop();
            _tray?.Dispose();
            if (_card != 0 && Native.FindWindowW(0, CardTitle) is var card and not 0) Native.PostMessageW(card, Native.WmClose, 0, 0);
            Native.DestroyWindow(_window);
            s_current = null;
        }
    }

    private void Loop(PipeServer pipe)
    {
        nint* handles = stackalloc nint[PipeServer.MostWaitHandles];
        while (!_quit)
        {
            // Timer messages come last. Do not let a stream of others, such as the mouse over the icon, hold them up.
            if (_core.NextWake == TimeSpan.Zero) _core.Tick();
            SetTimer();
            int count = pipe.GetWaitHandles(new Span<nint>(handles, PipeServer.MostWaitHandles));
            uint result = Native.MsgWaitForMultipleObjectsEx((uint)count, handles, Native.Infinite, Native.AllInput, Native.InputAvailable);
            if (result == Native.WaitFailed)
                throw new InvalidOperationException($"Waiting failed (error {Marshal.GetLastPInvokeError()}).");
            if (result < count) pipe.OnSignaled(handles[result]);

            Native.Message message;
            while (Native.PeekMessageW(&message, 0, 0, 0, Native.Remove) != 0)
            {
                if (message.Id == Native.WmQuit) _quit = true;
                Native.DispatchMessageW(&message);
            }
            if (_core.QuitRequested) _quit = true;
        }
    }

    /// <summary>
    /// A window timer and not the timeout of the wait function, because it also works while the tray menu is open and
    /// has a message loop of its own.
    /// </summary>
    private void SetTimer()
    {
        if (_core.NextWake is { } wait && !_stopped)
        {
            Native.SetTimer(_window, TimerId, (uint)Math.Clamp(Math.Ceiling(wait.TotalMilliseconds), 1, int.MaxValue), 0);
            _timerSet = true;
        }
        else if (_timerSet)
        {
            Native.KillTimer(_window, TimerId);
            _timerSet = false;
        }
    }

    private void Stop()
    {
        if (_stopped) return;
        _stopped = true;
        _core.Stop();
    }

    /// <summary>
    /// After the start and after a window was closed, there is garbage that no further allocation would ever clean up,
    /// because an idle process does not allocate.
    /// </summary>
    private static void ReturnMemory() => GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);

    private void OnWindowEvent(WindowEvent windowEvent)
    {
        // Moving a window matters only if it is the game.
        if (windowEvent == WindowEvent.Moved && _core.Controller.State.Game is null) return;
        _core.Controller.NotifyForegroundChanged();
        SetTimer();
    }

    private nint OnMessage(uint message, nint wParam, nint lParam)
    {
        switch (message)
        {
            case Native.WmTimer when (nuint)wParam == TimerId:
                _core.Tick();
                SetTimer();
                return 0;

            case Native.WmTimer when (nuint)wParam == IconTimerId:
                Native.KillTimer(_window, IconTimerId); // Window timers repeat by themselves. This one is meant to fire once.
                _tray?.Keeper.Retry();
                PlanIconRetry();
                return 0;

            case Native.WmTimer when (nuint)wParam == CardTimerId:
                PassClickOn();
                return 0;

            case Native.WmDisplayChange:
            case Native.WmPowerBroadcast when wParam == Native.ResumeAutomatic:
                _core.Controller.NotifyDisplaysChanged();
                SetTimer();
                return 1;

            case Native.WmHotkey when wParam == _hotkeyId:
                _core.Paused = !_core.Paused;
                return 0;

            case TrayIcon.CallbackMessage:
                OnTray((uint)lParam & 0xFFFF, (short)(wParam & 0xFFFF), (short)(wParam >> 16 & 0xFFFF));
                return 0;

            case Native.WmEndSession when wParam != 0:
                Stop(); // Windows may end the process as soon as this returns.
                _quit = true; // And if it does not, an agent that does nothing must not stay.
                return 0;

            case Native.WmClose:
                _quit = true;
                return 0;
        }
        // The Explorer was restarted and has forgotten all icons, or it is ready only now after the logon.
        if (message == _taskbarCreated && message != 0) ShowIcon(newTaskbar: true);
        return Native.DefWindowProcW(_window, message, wParam, lParam);
    }

    private void OnTray(uint input, int x, int y)
    {
        switch (input)
        {
            case Native.NinSelect:
            case Native.NinKeySelect:
                ToggleCard(x, y);
                break;
            case Native.WmMouseMove:
                PrepareCard(quiet: true);
                break;
            case Native.WmContextMenu:
                ShowMenu(x, y);
                break;
        }
    }

    private void ShowMenu(int x, int y)
    {
        const uint open = 1, pause = 2, autostart = 3, quit = 4;
        var state = _core.State;
        uint chosen = _tray!.ChooseFromMenu(x, y,
        [
            new(0, Describe(), Enabled: false),
            new(0, null),
            new(open, "Open VibeShift", Default: true),
            new(pause, WithHotkey(state.Paused ? "Resume" : "Pause", state.PauseHotkey)),
            new(autostart, "Start with Windows", Checked: state.Autostart),
            new(0, null),
            new(quit, "Quit")
        ]);
        switch (chosen)
        {
            case open: OpenWindow(); break;
            case pause: _core.Paused = !state.Paused; break;
            case autostart: _core.SetAutostart(!state.Autostart); break;
            case quit: _quit = true; break;
        }

        static string WithHotkey(string text, string? hotkey) => hotkey is null ? text : $"{text}\t{hotkey}";
    }

    private void ShowIcon(bool newTaskbar = false)
    {
        if (_tray is null) return;
        _tray.Keeper.Show(Describe(), newTaskbar);
        PlanIconRetry();
    }

    private void PlanIconRetry()
    {
        if (_tray!.Keeper.NeedsRetry) Native.SetTimer(_window, IconTimerId, (uint)IconKeeper.Pause.TotalMilliseconds, 0);
    }

    /// <summary>What happens right now, for the tray icon.</summary>
    private string Describe()
    {
        var state = _core.Controller.State;
        if (state.Error is not null) return state.Error;
        if (_core.Paused) return "Paused";
        return state.Game is { } game ? $"{game.DisplayName} at {Level.Shown(game.Level)}%" : "Waiting for a game";
    }

    private void OpenWindow()
    {
        // Windows lets only the program with the last click put a window in front, and that is this one.
        Native.AllowSetForegroundWindow(Native.AnyProcess);
        if (_core.ShowWindow()) return;

        if (StartWindowExe("") is var process and not 0) Native.CloseHandle(process);
    }

    /// <summary>
    /// The card belongs to the program of the window, so this process needs no memory for it. That program takes a while
    /// to start. So it is started as soon as the mouse gets to the icon, waits hidden and ends when it is not needed.
    /// </summary>
    /// <returns>False if it could not be started.</returns>
    private bool PrepareCard(bool quiet)
    {
        if (_card != 0)
        {
            if (Native.WaitForSingleObject(_card, 0) != 0) return true;
            Native.CloseHandle(_card);
        }
        _card = StartWindowExe(" --card", quiet);
        return _card != 0;
    }

    private void ToggleCard(int x, int y)
    {
        // Windows lets only the program with the last click put a window in front, and that is this one.
        Native.AllowSetForegroundWindow(Native.AnyProcess);
        if (!PrepareCard(quiet: false)) return;
        _click = (x, y, Environment.TickCount64 + 5000, false);
        PassClickOn();
    }

    /// <summary>The card decides itself whether a click opens or closes it. While it starts, the click has to wait.</summary>
    private void PassClickOn()
    {
        Native.KillTimer(_window, CardTimerId);
        if (_click is not { } click) return;
        if (Native.FindWindowW(0, CardTitle) is var card and not 0) Native.PostMessageW(card, CardClickMessage, click.X, click.Y);
        else if (Environment.TickCount64 < click.Until)
        {
            // It may have just ended when the click came. But one that ends every time must not be started in a loop.
            bool running = _card != 0 && Native.WaitForSingleObject(_card, 0) != 0;
            if (running || (!click.StartedAgain && PrepareCard(quiet: true)))
            {
                if (!running) _click = click with { StartedAgain = true };
                Native.SetTimer(_window, CardTimerId, 15, 0);
                return;
            }
        }
        _click = null;
    }

    /// <returns>A handle to the new process, or 0 if it could not be started.</returns>
    private nint StartWindowExe(string arguments, bool quiet = false)
    {
        string path = Path.Combine(AppContext.BaseDirectory, WindowExe);
        Native.StartupInfo startup = default;
        startup.Size = (uint)sizeof(Native.StartupInfo);
        Native.ProcessInformation process;
        fixed (char* commandLine = $"\"{path}\"{arguments}")
        {
            if (File.Exists(path) && Native.CreateProcessW(path, commandLine, 0, 0, 0, 0, 0, AppContext.BaseDirectory, &startup, &process) != 0)
            {
                Native.CloseHandle(process.Thread);
                return process.Process;
            }
        }
        if (quiet) return 0;
        _log($"The window could not be started: {path}");
        Warn($"The window of VibeShift could not be started:\n{path}");
        return 0;
    }

    /// <summary>On a thread of its own, because games must be recognized no matter how long the message stays open.</summary>
    private void Warn(string text)
    {
        if (Interlocked.Exchange(ref _warning, 1) != 0) return; // One at a time is enough, however often the user clicks.
        new Thread(() =>
        {
            Native.MessageBoxW(0, text, "VibeShift", Native.WarningIcon | Native.InFront);
            Volatile.Write(ref _warning, 0);
        }) { IsBackground = true, Name = "Message" }.Start();
    }

    string? IHotkey.Set(string? combination)
    {
        if (combination is null)
        {
            if (_hotkey is not null) Native.UnregisterHotKey(_window, _hotkeyId);
            _hotkey = null;
            return null;
        }
        if (!KeyCombination.TryParse(combination, out var parsed, out string? problem)) throw new AgentException(problem);
        if (parsed == _hotkey) return parsed.Text;

        // First the new one, then the old one goes. If the new one is taken, nothing has changed.
        int id = _hotkeyId == 1 ? 2 : 1;
        if (Native.RegisterHotKey(_window, id, parsed.Modifiers | Native.NoRepeat, parsed.VirtualKey) == 0)
            throw new AgentException($"{parsed.Text} is already used by another program.");
        if (_hotkey is not null) Native.UnregisterHotKey(_window, _hotkeyId);
        _hotkeyId = id;
        _hotkey = parsed;
        return parsed.Text;
    }

    private static nint CreateHiddenWindow()
    {
        nint module = Native.GetModuleHandleW(0);
        fixed (char* className = "VibeShift.Agent")
        {
            var windowClass = new Native.WindowClass
            {
                Size = (uint)sizeof(Native.WindowClass),
                Callback = &WindowProcedure,
                Instance = module,
                ClassName = className
            };
            // A normal window that is never shown. Message-only windows do not get to know about displays, power or the
            // end of the session.
            if (Native.RegisterClassExW(&windowClass) != 0
                && Native.CreateWindowExW(Native.ToolWindow, className, className, Native.Popup, 0, 0, 0, 0, 0, 0, module, 0) is var window and not 0)
                return window;
        }
        throw new InvalidOperationException($"The window for messages could not be created (error {Marshal.GetLastPInvokeError()}).");
    }

    [UnmanagedCallersOnly]
    private static nint WindowProcedure(nint window, uint message, nint wParam, nint lParam)
    {
        // Messages arrive while the window is being created, before there is anything to handle them.
        if (s_current is not { _core: not null } host || host._window != window) return Native.DefWindowProcW(window, message, wParam, lParam);
        try
        {
            return host.OnMessage(message, wParam, lParam);
        }
        catch (Exception ex)
        {
            // An exception must not leave this method. It would end the process without restoring the displays.
            host._log($"Handling message 0x{message:X} failed: {ex}");
            return 0;
        }
    }
}
