using VibranceGui.Ipc;

namespace VibranceGui.App;

/// <summary>What the window needs from the agent. The pipe is one implementation, the snapshot tool has another.</summary>
internal interface IAgentLink : IDisposable
{
    event Action<AgentState>? StateChanged;
    event Action? ShowRequested;
    event Action<bool>? Disconnected;

    Task<AgentState> SetDesktopLevelAsync(int? level);
    Task<AgentState> SetProfileLevelAsync(string profileId, int level);
    Task<AgentState> SaveProfilesAsync(IEnumerable<Profile> profiles);
    Task<AgentState> SetPausedAsync(bool paused);
    Task<AgentState> PreviewAsync(int level, double seconds, string? displayId);
    Task<AgentState> SetAutostartAsync(bool enabled);
    Task<AgentState> SetPauseHotkeyAsync(string? hotkey);
    Task QuitAsync();
}
