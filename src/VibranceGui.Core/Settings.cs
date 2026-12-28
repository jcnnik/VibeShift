using System.Collections.Immutable;
using System.Text.Json.Serialization;
using VibranceGui.Ipc;

namespace VibranceGui.Core;

/// <summary>Immutable settings snapshot. Change it with <c>with</c>.</summary>
public sealed record AppSettings
{
    public const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;

    /// <summary>
    /// Level outside of games. Null means: leave the desktop alone and go back to whatever each display had before the
    /// game got focus.
    /// </summary>
    public int? DesktopLevel { get; init; }

    public string? PauseHotkey { get; init; }

    public ImmutableArray<Profile> Profiles { get; init; } = [];

    /// <summary>The generated equality of a record compares arrays by reference, which is of no use here.</summary>
    public bool SameAs(AppSettings other) =>
        DesktopLevel == other.DesktopLevel && PauseHotkey == other.PauseHotkey && Profiles.AsSpan().SequenceEqual(other.Profiles.AsSpan());

    /// <summary>Brings values from a hand-edited file, an older version or a client into a valid state.</summary>
    public AppSettings Normalize()
    {
        var games = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var profiles = ImmutableArray.CreateBuilder<Profile>();
        foreach (var profile in Profiles.IsDefault ? [] : Profiles)
        {
            string exeName = profile?.ExeName?.Trim() ?? "";
            if (exeName.Length == 0 || !games.Add(exeName)) continue;
            string id = profile!.Id ?? "";
            while (id.Length == 0 || !ids.Add(id)) id = Guid.NewGuid().ToString("N")[..8];
            profiles.Add(profile with { Id = id, ExeName = exeName, Name = profile.Name?.Trim() ?? "", Level = Ipc.Level.Clamp(profile.Level) });
        }
        return this with
        {
            Version = CurrentVersion,
            DesktopLevel = DesktopLevel is int level ? Ipc.Level.Clamp(level) : null,
            PauseHotkey = string.IsNullOrWhiteSpace(PauseHotkey) ? null : PauseHotkey.Trim(),
            Profiles = profiles.ToImmutable()
        };
    }
}

/// <summary>Files on disk, meant to be readable.</summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    RespectRequiredConstructorParameters = true,
    GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(RecoveryRecord))]
internal sealed partial class FileJson : JsonSerializerContext;
