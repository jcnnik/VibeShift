using System.Diagnostics;
using System.IO;
using VibranceGui.Ipc;

namespace VibranceGui.App;

internal sealed class PipeAgentLink(AgentClient client) : IAgentLink
{
    public event Action<AgentState>? StateChanged
    {
        add => client.StateChanged += value;
        remove => client.StateChanged -= value;
    }

    public event Action? ShowRequested
    {
        add => client.ShowRequested += value;
        remove => client.ShowRequested -= value;
    }

    public event Action<bool>? Disconnected
    {
        add => client.Disconnected += value;
        remove => client.Disconnected -= value;
    }

    public Task<AgentState> SetDesktopLevelAsync(int? level) => client.SetDesktopLevelAsync(level);
    public Task<AgentState> SetProfileLevelAsync(string profileId, int level) => client.SetProfileLevelAsync(profileId, level);
    public Task<AgentState> SaveProfilesAsync(IEnumerable<Profile> profiles) => client.SaveProfilesAsync(profiles);
    public Task<AgentState> SetPausedAsync(bool paused) => client.SetPausedAsync(paused);
    public Task<AgentState> PreviewAsync(int level, double seconds, string? displayId) => client.PreviewAsync(level, seconds, displayId);
    public Task<AgentState> SetAutostartAsync(bool enabled) => client.SetAutostartAsync(enabled);
    public Task<AgentState> SetPauseHotkeyAsync(string? hotkey) => client.SetPauseHotkeyAsync(hotkey);
    public Task QuitAsync() => client.QuitAsync();
    public void Dispose() => client.Dispose();

    /// <summary>Starts the agent that lies next to this program.</summary>
    /// <exception cref="FileNotFoundException">It is not there.</exception>
    public static void StartAgent()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "vibranceGUI.Agent.exe");
        if (!File.Exists(path)) throw new FileNotFoundException("vibranceGUI.Agent.exe is missing next to vibranceGUI.exe.", path);
        using var _ = Process.Start(new ProcessStartInfo(path) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory });
    }
}
