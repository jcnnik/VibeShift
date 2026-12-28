using System.Collections.Immutable;
using VibranceGui.Ipc;

namespace VibranceGui.Core;

/// <param name="Game">Profile of the game that has focus. Null on the desktop and while paused.</param>
/// <param name="Error">A problem that affects everything, such as a missing driver.</param>
public sealed record ControllerState(Profile? Game, ImmutableArray<DisplayState> Displays, string? Error)
{
    public static ControllerState Stopped { get; } = new(null, [], null);

    public bool Equals(ControllerState? other) =>
        other is not null && Game == other.Game && Error == other.Error && Displays.AsSpan().SequenceEqual(other.Displays.AsSpan());

    public override int GetHashCode() => HashCode.Combine(Game, Error, Displays.Length);
}

/// <summary>
/// Decides which level every display should have and writes it when, and only when, that level changes.
/// <para>
/// The controller does nothing on its own: no thread, no timer, no polling. Its owner reports events and calls
/// <see cref="Tick"/> once <see cref="NextWake"/> has come. If nothing is pending, NextWake is null and the process can
/// sleep until Windows has something to say. All calls must come from one thread.
/// </para>
/// </summary>
public sealed class VibranceController
{
    /// <summary>
    /// Alt+Tab puts the task switcher in front for a moment. This is long enough to skip over it. Only leaving a game
    /// has to wait, a game that comes to the front gets its level at once.
    /// </summary>
    public static readonly TimeSpan ForegroundDelay = TimeSpan.FromMilliseconds(150);

    /// <summary>Limits driver writes while a slider is being dragged.</summary>
    public static readonly TimeSpan SettingsDelay = TimeSpan.FromMilliseconds(40);

    /// <summary>Windows sends several notifications per change, and the driver needs a moment to settle.</summary>
    public static readonly TimeSpan DisplayDelay = TimeSpan.FromMilliseconds(750);

    /// <summary>Some games open on one display and then move to another, which raises no event.</summary>
    public static readonly TimeSpan ThirdLook = TimeSpan.FromSeconds(3);

    public static readonly TimeSpan LongestPreview = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan LongestRetry = TimeSpan.FromMinutes(1);

    /// <summary>After this many failures in a row, wait for the next event instead of trying forever.</summary>
    private const int MostRetries = 8;

    private readonly IDisplayBackend _backend;
    private readonly IForegroundSource _foreground;
    private readonly IRecoveryStore _recovery;
    private readonly TimeProvider _clock;
    private readonly long _started;
    private readonly Action<string> _log;
    private readonly Dictionary<string, Display> _displays = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Displays on another GPU. They are only shown.</summary>
    private readonly List<DisplayInfo> _uncontrolled = [];

    private AppSettings _settings;
    private Dictionary<string, Profile> _games = [];
    private ImmutableArray<RecoveryEntry> _savedRecovery = [];
    private ImmutableArray<RecoveryEntry> _leftovers = [];
    private ForegroundWindow? _window;
    private (int Level, string? DisplayId)? _preview;
    private string? _backendError;
    private int _enumerateFailures;
    private int _missingWindow;
    private bool _paused;

    /// <summary>The last look at the displays did not go as it should.</summary>
    private bool _incomplete;
    private TimeSpan _enumeratedAt;

    // Points in time, all null while nothing is pending.
    private TimeSpan? _evaluateAt;
    private TimeSpan? _enumerateAt;
    private TimeSpan? _previewEnd;
    private TimeSpan? _secondLookAt, _thirdLookAt;

    public VibranceController(
        IDisplayBackend backend,
        IForegroundSource foreground,
        IRecoveryStore recovery,
        AppSettings settings,
        TimeProvider? clock = null,
        Action<string>? log = null)
    {
        _backend = backend;
        _foreground = foreground;
        _recovery = recovery;
        _clock = clock ?? TimeProvider.System;
        _started = _clock.GetTimestamp();
        _log = log ?? (_ => { });
        _settings = settings;
        Use(settings);
    }

    /// <summary>Raised at the end of the call that changed <see cref="State"/>.</summary>
    public event Action? StateChanged;

    public ControllerState State { get; private set; } = ControllerState.Stopped;

    public bool Running { get; private set; }

    /// <summary>How long until <see cref="Tick"/> has something to do. Null means: not before the next event.</summary>
    public TimeSpan? NextWake
    {
        get
        {
            TimeSpan? next = Earlier(Earlier(_evaluateAt, Earlier(_secondLookAt, _thirdLookAt)), Earlier(_enumerateAt, _previewEnd));
            foreach (var display in _displays.Values) next = Earlier(next, display.Attached ? display.RetryAt : null);
            if (next is not { } at) return null;
            var wait = at - Now;
            return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        }
    }

    private TimeSpan Now => _clock.GetElapsedTime(_started);

    /// <summary>Repairs what a crash left behind, takes stock of the displays and applies the right level.</summary>
    public void Start()
    {
        if (Running) return;
        Running = true;
        _leftovers = Guard(_recovery.Load, [], "Reading the restore file failed");
        _savedRecovery = _leftovers;
        _enumerateFailures = 0;
        EnumerateDisplays();
        ReadWindow();
        Apply();
    }

    /// <summary>Returns every display to its desktop level. Call this before the process ends.</summary>
    public void Stop()
    {
        if (!Running) return;
        _window = null;
        _preview = null;
        _evaluateAt = _enumerateAt = _previewEnd = _secondLookAt = _thirdLookAt = null;
        foreach (var display in _displays.Values) display.FailedTarget = null; // One last attempt without waiting.
        Apply();
        Running = false;
        _displays.Clear();
        _uncontrolled.Clear();
        SetState(ControllerState.Stopped);
    }

    public void Update(AppSettings settings)
    {
        Use(settings);
        if (Running) Schedule(SettingsDelay);
    }

    /// <summary>While paused, all displays stay at the desktop level.</summary>
    public void SetPaused(bool paused)
    {
        if (_paused == paused) return;
        _paused = paused;
        if (!Running) return;
        ReadWindow();
        Apply();
    }

    /// <summary>Another window may be in front, or the one in front may have moved to another display.</summary>
    public void NotifyForegroundChanged()
    {
        if (!Running) return;
        _missingWindow = 0;
        Schedule(ForegroundDelay);
        if (Guard(_foreground.Read, null, "Reading the foreground window failed") is { InPlace: true } window && _games.ContainsKey(window.ExeName))
        {
            // At once, and again when the window has certainly found its place.
            _secondLookAt = Now + ForegroundDelay;
            _evaluateAt = Now;
        }
        // Someone is using the PC, which is a good moment to look for displays that did not answer before. Not more often
        // than once a minute after giving up, because it may be that there is nothing to find.
        if (_incomplete && (_enumerateAt is not null || Now - _enumeratedAt >= LongestRetry))
            _enumerateAt = Earlier(_enumerateAt, Now + ForegroundDelay);
    }

    /// <summary>Displays were added, removed or reconfigured, or the PC woke up.</summary>
    public void NotifyDisplaysChanged()
    {
        if (!Running) return;
        _enumerateFailures = 0;
        _enumerateAt = Now + DisplayDelay;
    }

    /// <summary>
    /// Shows a level for a moment, no matter which window is in front. A new preview replaces the current one, and one
    /// without a duration ends it.
    /// </summary>
    /// <param name="displayId">Null for all displays.</param>
    public void Preview(int level, TimeSpan duration, string? displayId = null)
    {
        if (!Running) return;
        if (duration <= TimeSpan.Zero)
        {
            _preview = null;
            _previewEnd = null;
        }
        else
        {
            _preview = (Level.Clamp(level), displayId);
            _previewEnd = Now + (duration < LongestPreview ? duration : LongestPreview);
        }
        Schedule(SettingsDelay);
    }

    /// <summary>Does whatever is due. Calling it early or too often is harmless.</summary>
    public void Tick()
    {
        if (!Running) return;
        var now = Now;
        bool apply = false;
        if (_enumerateAt <= now)
        {
            EnumerateDisplays();
            apply = true;
        }
        if (_previewEnd <= now)
        {
            _preview = null;
            _previewEnd = null;
            apply = true;
        }
        if (_evaluateAt <= now) apply = true;
        if (_secondLookAt <= now)
        {
            _secondLookAt = null;
            apply = true;
        }
        if (_thirdLookAt <= now)
        {
            _thirdLookAt = null;
            apply = true;
        }
        foreach (var display in _displays.Values) apply |= display.Attached && display.RetryAt <= now;
        if (!apply) return;
        // Something else may be due while a focus change is still waiting out its delay. Leave that one alone.
        if (_evaluateAt is not { } at || at <= now)
        {
            _evaluateAt = null;
            ReadWindow();
        }
        Apply();
    }

    /// <summary>
    /// Plans an evaluation after the delay unless one is due earlier. Later events do not push it back, so a steady
    /// stream of them cannot keep it from running.
    /// </summary>
    private void Schedule(TimeSpan delay) => _evaluateAt = Earlier(_evaluateAt, Now + delay);

    private static TimeSpan? Earlier(TimeSpan? a, TimeSpan? b) => a is null || b < a ? b ?? a : a;

    private void Use(AppSettings settings)
    {
        _settings = settings.Normalize();
        var games = new Dictionary<string, Profile>(StringComparer.OrdinalIgnoreCase);
        foreach (var game in _settings.Profiles)
        {
            if (game.Enabled) games[game.ExeName] = game;
        }
        _games = games;
    }

    private void ReadWindow()
    {
        // No foreground window is not the same as "the game lost focus": keep the last known one.
        var window = Guard(_foreground.Read, null, "Reading the foreground window failed");
        if (window is not null) _window = window;
        if (window is { Certain: true })
        {
            _missingWindow = 0;
            return;
        }
        // Look again soon, but only a few times. On the lock screen this can last for hours, and unlocking raises an
        // event anyway.
        if (_missingWindow < 4) Schedule(TimeSpan.FromMilliseconds(250 << _missingWindow++));
    }

    private void EnumerateDisplays()
    {
        IReadOnlyList<DisplayInfo> found;
        try
        {
            found = _backend.GetDisplays();
            _backendError = found.Any(d => d.Range.IsUsable) ? null : "No connected display supports digital vibrance.";
        }
        catch (Exception ex)
        {
            found = [];
            _backendError = ex.Message;
            _log("Listing the displays failed: " + ex.Message);
        }

        bool again = _backendError is not null;
        _uncontrolled.Clear();
        foreach (var display in _displays.Values) display.Attached = false;
        foreach (var info in found)
        {
            if (!info.Range.IsUsable)
            {
                // It worked before, or it may turn out to be one that did.
                again |= info.Id.Length == 0 || _displays.ContainsKey(info.Id);
                _uncontrolled.Add(info);
                continue;
            }
            if (!_displays.TryGetValue(info.Id, out var display))
            {
                _displays.Add(info.Id, display = new Display { Info = info, Baseline = info.Current });
                TakeLeftover(display);
            }
            else if (display.Info.Range != info.Range)
            {
                // The driver now counts differently, so the remembered numbers are worthless.
                display.Baseline = info.Current;
                display.GameValue = null;
            }
            else if (display.GameValue is null && _settings.DesktopLevel is null)
            {
                display.Baseline = info.Current;
            }
            display.Info = info;
            display.Attached = true;
            // A mode change can reset the driver, so only what was just read counts.
            display.Settle(info.Current);
        }

        // At logon or right after waking up, the driver may not be ready yet, and nothing announces it when it is.
        _incomplete = again;
        _enumeratedAt = Now;
        _enumerateAt = again && _enumerateFailures < MostRetries ? Now + Backoff(_enumerateFailures++) : null;
    }

    /// <summary>
    /// An earlier run crashed while this display had a game level. Continue as if that run had never ended: the next
    /// <see cref="Apply"/> then puts the display back, or leaves it alone if the game still has focus.
    /// </summary>
    private void TakeLeftover(Display display)
    {
        var info = display.Info;
        foreach (var entry in _leftovers)
        {
            if (!string.Equals(entry.DisplayId, info.Id, StringComparison.OrdinalIgnoreCase)) continue;
            _leftovers = _leftovers.Remove(entry);
            if (entry.Range != info.Range || (entry.Applied != info.Current && entry.Previous != info.Current)) return; // Changed since then, so not ours any more.
            display.Baseline = entry.Restore;
            display.GameValue = info.Current;
            _log($"{info.Name} still had a game level from an earlier run that did not end cleanly.");
            return;
        }
    }

    private void Apply()
    {
        Profile? game = null;
        if (!_paused && _window is not null) _games.TryGetValue(_window.ExeName, out game);

        foreach (var display in _displays.Values)
        {
            if (!display.Attached) continue;
            display.InPreview = _preview is { } preview
                && (preview.DisplayId is null || string.Equals(preview.DisplayId, display.Info.Id, StringComparison.OrdinalIgnoreCase));
            display.InGame = game is not null
                && (!game.OnlyGameDisplay
                    || string.Equals(display.Info.GdiName, _window!.GdiDisplayName, StringComparison.OrdinalIgnoreCase));
            if (display.InPreview || display.InGame)
            {
                if (display.GameValue is null) RememberDesktopValue(display);
                display.Target = display.Info.Range.FromLevel(display.InPreview ? _preview!.Value.Level : game!.Level);
                if (display.GameValue != display.Target)
                {
                    display.PreviousGameValue = display.GameValue is null ? null : display.Held;
                    display.GameValue = display.Target;
                }
            }
            else
            {
                display.Target = DesktopValue(display);
            }
        }

        // On disk before the driver is touched, so that a crash in between is covered too.
        SaveRecovery();
        foreach (var display in _displays.Values)
        {
            if (!display.Attached) continue;
            WriteTarget(display);
            if (!display.InGame && !display.InPreview && display.Value == display.Target) display.GameValue = null;
        }
        SaveRecovery();

        if (game is null) _secondLookAt = _thirdLookAt = null;
        else if (State.Game?.Id != game.Id) _thirdLookAt = Now + ThirdLook;
        Publish(game);
    }

    /// <summary>
    /// Without a fixed desktop level, the value right before the game counts. The user may have changed it in the
    /// NVIDIA Control Panel in the meantime.
    /// </summary>
    private void RememberDesktopValue(Display display)
    {
        if (_settings.DesktopLevel is not null) return;
        try
        {
            if (!_backend.TryRead(display.Info.Id, out int current)) return;
            display.Baseline = current;
            display.Value = current;
        }
        catch (Exception ex)
        {
            _log("Reading the driver failed: " + ex.Message);
        }
    }

    private int DesktopValue(Display display) =>
        _settings.DesktopLevel is int level ? display.Info.Range.FromLevel(level) : display.Baseline;

    private void WriteTarget(Display display)
    {
        if (display.Value == display.Target)
        {
            display.Settle(display.Target);
            return;
        }
        // The wait only applies to the value that failed. Leaving a game must not be held up by it.
        if (display.FailedTarget != display.Target) display.Failures = 0;
        else if (Now < display.RetryAt) return;

        if (Write(display.Info.Id, display.Target, out string? error))
        {
            display.Settle(display.Target);
            return;
        }

        if (display.Error != error) _log($"Setting {display.Info.Name} failed: {error}");
        display.Value = null; // Unknown. The driver may have changed something before it gave up.
        display.Error = error;
        display.FailedTarget = display.Target;
        display.RetryAt = display.Failures < MostRetries ? Now + Backoff(display.Failures++) : null;
    }

    private static TimeSpan Backoff(int failures)
    {
        var wait = FirstRetry * (1 << Math.Min(failures, 10));
        return wait < LongestRetry ? wait : LongestRetry;
    }

    private bool Write(string id, int value, out string? error)
    {
        try
        {
            if (_backend.TryWrite(id, value, out error)) return true;
            error ??= "The driver rejected the value.";
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Keeps the restore file in line with reality: one entry for each display that has, or is about to get, a level
    /// that must not stay. That includes unplugged displays, because the driver remembers their level.
    /// </summary>
    private void SaveRecovery()
    {
        var entries = _leftovers;
        foreach (var display in _displays.Values)
        {
            int desktop = DesktopValue(display);
            if (display.GameValue is int value && value != desktop)
                entries = entries.Add(new RecoveryEntry(display.Info.Id, desktop, value, display.Info.Range, display.PreviousGameValue));
        }
        if (entries.AsSpan().SequenceEqual(_savedRecovery.AsSpan())) return;
        try
        {
            _recovery.Save(entries);
            _savedRecovery = entries;
        }
        catch (Exception ex)
        {
            _log("Writing the restore file failed: " + ex.Message);
        }
    }

    private void Publish(Profile? game)
    {
        var displays = ImmutableArray.CreateBuilder<DisplayState>();
        foreach (var display in _displays.Values)
        {
            if (!display.Attached) continue;
            displays.Add(Describe(display.Info) with
            {
                Level = display.Info.Range.ToLevel(display.Target),
                InGame = display.InGame,
                InPreview = display.InPreview,
                Error = display.Error
            });
        }
        foreach (var info in _uncontrolled) displays.Add(Describe(info));
        displays.Sort((a, b) => string.Compare(a.DeviceName, b.DeviceName, StringComparison.OrdinalIgnoreCase));
        SetState(new ControllerState(game, displays.ToImmutable(), _backendError));

        static DisplayState Describe(DisplayInfo info) => new()
        {
            Id = info.Id.Length > 0 ? info.Id : info.GdiName,
            DeviceName = info.GdiName,
            FriendlyName = info.Name,
            Primary = info.Primary,
            Hdr = info.Hdr,
            SupportsVibrance = info.Range.IsUsable
        };
    }

    private void SetState(ControllerState state)
    {
        if (State.Equals(state)) return;
        State = state;
        StateChanged?.Invoke();
    }

    private T Guard<T>(Func<T> action, T fallback, string what)
    {
        try
        {
            return action();
        }
        catch (Exception ex)
        {
            _log($"{what}: {ex.Message}");
            return fallback;
        }
    }

    private sealed class Display
    {
        public required DisplayInfo Info;
        public bool Attached;
        public bool InGame;
        public bool InPreview;

        /// <summary>Driver value before the app changed anything. Used if no desktop level is set.</summary>
        public int Baseline;

        /// <summary>The value last seen or written, or null if it is unknown.</summary>
        public int? Value;

        /// <summary>
        /// The game or preview level the driver may still hold. Null once the display is back at its desktop level.
        /// </summary>
        public int? GameValue;

        /// <summary>What the driver had when <see cref="GameValue"/> replaced another game level.</summary>
        public int? PreviousGameValue;

        /// <summary>The last value that was certain. Unlike <see cref="Value"/>, it stays when a write fails.</summary>
        public int Held;

        public int Target;
        public string? Error;
        public int? FailedTarget;
        public TimeSpan? RetryAt;
        public int Failures;

        public void Settle(int value)
        {
            Value = Held = value;
            Error = null;
            FailedTarget = null;
            RetryAt = null;
            Failures = 0;
        }
    }
}
