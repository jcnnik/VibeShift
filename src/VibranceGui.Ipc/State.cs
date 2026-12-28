using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

namespace VibranceGui.Ipc;

/// <summary>Levels are percentages on the scale of the NVIDIA Control Panel.</summary>
public static class Level
{
    /// <summary>The picture is unchanged.</summary>
    public const int Min = 50;
    public const int Max = 100;
    public const int DefaultForGames = 75;

    public static int Clamp(int level) => Math.Clamp(level, Min, Max);

    /// <summary>What the user sees: 0 is the normal picture and 100 is as much colour as the driver can add.</summary>
    public static int Shown(int level) => (level - Min) * 100 / (Max - Min);
}

/// <summary>One game and the level to use while it has focus.</summary>
public sealed record Profile
{
    public Profile() { }

    /// <summary>
    /// For reading JSON. Properties that are missing there get the default values from here; the ones below would be
    /// ignored by the generated code.
    /// </summary>
    [JsonConstructor, SetsRequiredMembers]
    public Profile(
        string exeName, string id = "", string name = "", string? exePath = null,
        int level = Ipc.Level.DefaultForGames, bool onlyGameDisplay = true, bool enabled = true)
    {
        ExeName = exeName;
        Id = id;
        Name = name;
        ExePath = exePath;
        Level = level;
        OnlyGameDisplay = onlyGameDisplay;
        Enabled = enabled;
    }

    /// <summary>Identifies the profile for as long as it exists. The agent fills in a missing one.</summary>
    public string Id { get; init; } = "";

    /// <summary>File name of the executable with extension, for example "cs2.exe". Games are recognized by it.</summary>
    public required string ExeName { get; init; }

    /// <summary>Empty if the user did not choose a name.</summary>
    public string Name { get; init; } = "";

    /// <summary>Full path if known. Only used to show an icon, never to recognize the game.</summary>
    public string? ExePath { get; init; }

    public int Level { get; init; } = Ipc.Level.DefaultForGames;

    /// <summary>False applies the level to every display that supports it.</summary>
    public bool OnlyGameDisplay { get; init; } = true;

    public bool Enabled { get; init; } = true;

    /// <summary>The name, or the file name without extension if there is none.</summary>
    [JsonIgnore]
    public string DisplayName => Name.Length > 0 ? Name
        : ExeName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? ExeName[..^4]
        : ExeName;
}

/// <summary>A connected display.</summary>
public sealed record DisplayState
{
    /// <summary>Stays the same across restarts. Use it for <see cref="AgentClient.PreviewAsync"/>.</summary>
    public required string Id { get; init; }

    /// <summary>Current Windows name, such as \\.\DISPLAY1.</summary>
    public string DeviceName { get; init; } = "";

    /// <summary>Name of the monitor, such as "MAG 272QP X24".</summary>
    public string FriendlyName { get; init; } = "";

    public bool Primary { get; init; }

    /// <summary>Null if Windows did not say.</summary>
    public bool? Hdr { get; init; }

    /// <summary>False for displays that are not connected to an NVIDIA GPU. Their level means nothing.</summary>
    public bool SupportsVibrance { get; init; }

    /// <summary>The level the display should have right now.</summary>
    public int Level { get; init; } = Ipc.Level.Min;

    /// <summary>The level of the active profile applies here.</summary>
    public bool InGame { get; init; }

    /// <summary>A preview is running here.</summary>
    public bool InPreview { get; init; }

    /// <summary>Why the driver did not accept the level, or null.</summary>
    public string? Error { get; init; }
}

/// <summary>Everything the window shows.</summary>
public sealed record AgentState
{
    public string AgentVersion { get; init; } = "";

    /// <summary>While paused, all displays stay at the desktop level.</summary>
    public bool Paused { get; init; }

    /// <summary>
    /// Level outside of games. Null means that the agent leaves the desktop alone and puts each display back to
    /// whatever it had before the game.
    /// </summary>
    public int? DesktopLevel { get; init; }

    public ImmutableArray<Profile> Profiles { get; init; } = [];

    /// <summary>Profile of the game that has focus. Null on the desktop and while paused.</summary>
    public string? ActiveProfileId { get; init; }

    public ImmutableArray<DisplayState> Displays { get; init; } = [];

    /// <summary>The agent starts with Windows.</summary>
    public bool Autostart { get; init; }

    /// <summary>Windows starts another copy in place of this one, usually the original.</summary>
    public bool AnotherAutostart { get; init; }

    /// <summary>For example "Ctrl+Alt+V", or null if there is none.</summary>
    public string? PauseHotkey { get; init; }

    /// <summary>A problem with the driver as a whole, such as no NVIDIA driver. Ready to be shown.</summary>
    public string? Error { get; init; }

    /// <summary>Something worth knowing about the settings, such as a repaired file. Ready to be shown.</summary>
    public string? Notice { get; init; }

    [JsonIgnore]
    public Profile? ActiveProfile
    {
        get
        {
            foreach (var profile in Profiles)
            {
                if (profile.Id == ActiveProfileId) return profile;
            }
            return null;
        }
    }
}
