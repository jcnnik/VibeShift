using System.Collections.Immutable;
using VibranceGui.Core;
using VibranceGui.Ipc;

namespace VibranceGui.Tests;

/// <summary>A clock that only moves when told to.</summary>
internal sealed class ManualClock : TimeProvider
{
    private TimeSpan _elapsed;

    public override DateTimeOffset GetUtcNow() => new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero) + _elapsed;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => _elapsed.Ticks;

    /// <summary>Lets time pass the way the message loop of the agent does: it sleeps exactly until the next wake-up.</summary>
    /// <returns>How often it had to wake up.</returns>
    public int Advance(double milliseconds, Func<TimeSpan?> nextWake, Action tick)
    {
        var end = _elapsed + TimeSpan.FromMilliseconds(milliseconds);
        int wakes = 0;
        while (nextWake() is { } wait && _elapsed + wait <= end)
        {
            _elapsed += wait;
            tick();
            if (++wakes > 100_000) throw new CheckFailed("the loop does not come to rest");
        }
        _elapsed = end;
        return wakes;
    }
}

/// <summary>A driver with a memory: values stay when a display is unplugged, as they do in the real one.</summary>
internal sealed class FakeBackend : IDisplayBackend
{
    public static readonly NativeRange Range = new(0, 50, 100);

    public sealed class Screen
    {
        public required string Id;
        public required string GdiName;
        public int Value;
        public NativeRange Range = FakeBackend.Range;
        public bool Attached = true;
        public bool RejectWrites;
        public bool? Hdr;
    }

    public readonly List<Screen> Screens = [];
    public readonly List<string> Writes = [];
    public int Reads;
    public int Enumerations;
    public Exception? EnumerationError;
    public Exception? WriteException;
    public Action? BeforeWrite;

    public Screen Add(string id, string gdiName, int value = 50)
    {
        var screen = new Screen { Id = id, GdiName = gdiName, Value = value };
        Screens.Add(screen);
        return screen;
    }

    public IReadOnlyList<DisplayInfo> GetDisplays()
    {
        Enumerations++;
        if (EnumerationError is not null) throw EnumerationError;
        return [.. Screens.Where(s => s.Attached).Select(s => new DisplayInfo(s.Id, s.GdiName, s.Id, s.Range, s.Value, s.Hdr))];
    }

    public bool TryRead(string displayId, out int value)
    {
        Reads++;
        var screen = Screens.FirstOrDefault(s => s.Id == displayId && s.Attached);
        value = screen?.Value ?? 0;
        return screen is not null;
    }

    public bool TryWrite(string displayId, int value, out string? error)
    {
        BeforeWrite?.Invoke();
        if (WriteException is not null) throw WriteException;
        var screen = Screens.FirstOrDefault(s => s.Id == displayId && s.Attached);
        Writes.Add($"{displayId}={value}{(screen is null || screen.RejectWrites ? "!" : "")}");
        error = screen is null ? "gone" : screen.RejectWrites ? "rejected" : null;
        if (error is not null) return false;
        screen!.Value = value;
        return true;
    }
}

internal sealed class FakeForeground : IForegroundSource
{
    public ForegroundWindow? Window = new("explorer.exe", @"\\.\DISPLAY1");
    public Exception? Error;
    public int Reads;

    public ForegroundWindow? Read()
    {
        Reads++;
        return Error is null ? Window : throw Error;
    }
}

internal sealed class FakeRecovery : IRecoveryStore
{
    public ImmutableArray<RecoveryEntry> Entries = [];
    public int Saves;
    public Exception? SaveError;
    public Exception? LoadError;

    public ImmutableArray<RecoveryEntry> Load() => LoadError is null ? Entries : throw LoadError;

    public void Save(ImmutableArray<RecoveryEntry> entries)
    {
        if (SaveError is not null) throw SaveError;
        Saves++;
        Entries = entries;
    }
}

internal sealed class FakeAutostart : IAutostart
{
    public bool IsEnabled { get; private set; }
    public bool StartsAnother { get; set; }
    public Exception? Error;

    public void Set(bool enabled)
    {
        if (Error is not null) throw Error;
        IsEnabled = enabled;
        StartsAnother = false;
    }
}

internal sealed class FakeHotkey : IHotkey
{
    public string? Current;
    public string? Taken;

    public string? Set(string? combination)
    {
        if (combination is null) return Current = null;
        if (!KeyCombination.TryParse(combination, out var parsed, out string? problem)) throw new AgentException(problem);
        if (parsed.Text == Taken) throw new AgentException($"{parsed.Text} is already used by another program.");
        return Current = parsed.Text;
    }
}
