using System.Collections.Immutable;
using VibranceGui.App;
using VibranceGui.Ipc;

namespace VibranceGui.App.Snapshots;

/// <summary>Answers like the agent, but only remembers.</summary>
internal sealed class FakeAgent(AgentState state) : IAgentLink
{
    private int _lastId = 100;

    public AgentState State { get; private set; } = state;
    public List<string> Calls { get; } = [];

    public event Action<AgentState>? StateChanged;
    public event Action? ShowRequested { add { } remove { } }
    public event Action<bool>? Disconnected { add { } remove { } }

    public Task<AgentState> SetDesktopLevelAsync(int? level) => Change($"desktop {level}", State with { DesktopLevel = level });

    public Task<AgentState> SetProfileLevelAsync(string profileId, int level) =>
        Change($"level {profileId} {level}", State with { Profiles = [.. State.Profiles.Select(p => p.Id == profileId ? p with { Level = level } : p)] });

    public Task<AgentState> SaveProfilesAsync(IEnumerable<Profile> profiles) =>
        Change("save", State with { Profiles = [.. profiles.Select(p => p.Id.Length > 0 ? p : p with { Id = (++_lastId).ToString() })] });

    public Task<AgentState> SetPausedAsync(bool paused) => Change($"paused {paused}", State with { Paused = paused });
    public Task<AgentState> PreviewAsync(int level, double seconds, string? displayId) => Change($"preview {level}", State);
    public Task<AgentState> SetAutostartAsync(bool enabled) => Change($"autostart {enabled}", State with { Autostart = enabled, AnotherAutostart = false });
    public Task<AgentState> SetPauseHotkeyAsync(string? hotkey) => Change($"hotkey {hotkey}", State with { PauseHotkey = hotkey });
    public Task QuitAsync() => Task.CompletedTask;
    public void Dispose() { }

    private Task<AgentState> Change(string call, AgentState next)
    {
        Calls.Add(call);
        State = next;
        StateChanged?.Invoke(next);
        return Task.FromResult(next);
    }

    public static AgentState Example(int games)
    {
        (string Name, string Exe, int Level)[] all =
        [
            ("VALORANT", "VALORANT-Win64-Shipping.exe", 85), ("Marvel Rivals", "Marvel-Win64-Shipping.exe", 75), ("Counter-Strike 2", "cs2.exe", 90),
            ("GTA V", "GTA5.exe", 65), ("Overwatch", "Overwatch.exe", 80), ("Apex Legends", "r5apex_dx12.exe", 85), ("Rainbow Six Siege", "RainbowSix.exe", 70),
            ("Forza Horizon 5", "ForzaHorizon5.exe", 60), ("Rocket League", "RocketLeague.exe", 75), ("Elden Ring", "eldenring.exe", 55),
        ];
        return new AgentState
        {
            AgentVersion = "3.0.0",
            Autostart = true,
            PauseHotkey = "Ctrl+Alt+V",
            DesktopLevel = 50,
            Profiles = [.. all.Take(games).Select((g, i) => new Profile { Id = (i + 1).ToString(), Name = g.Name, ExeName = g.Exe, Level = g.Level })],
            Displays =
            [
                new() { Id = "b", DeviceName = @"\\.\DISPLAY1", FriendlyName = "EV2760", Hdr = false, SupportsVibrance = true },
                new() { Id = "a", DeviceName = @"\\.\DISPLAY2", FriendlyName = "MAG 272QP X24", Primary = true, Hdr = true, SupportsVibrance = true },
            ],
        };
    }
}
