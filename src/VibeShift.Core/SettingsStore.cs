using System.Text.Json;

namespace VibeShift.Core;

public enum LoadOutcome
{
    /// <summary>The settings file was read.</summary>
    Loaded,

    /// <summary>There was no settings file and nothing to import.</summary>
    FirstRun,

    /// <summary>Settings of the original vibranceGUI were taken over.</summary>
    ImportedLegacy,

    /// <summary>Settings from the time when this program was still called vibranceGUI.</summary>
    Renamed,

    /// <summary>The settings file was damaged; the previous version was used.</summary>
    RestoredFromBackup,

    /// <summary>The settings file was damaged and there was no usable backup.</summary>
    Reset
}

/// <param name="CorruptFile">Where the damaged file was moved to, if there was one.</param>
public sealed record LoadResult(AppSettings Settings, LoadOutcome Outcome, string? CorruptFile = null);

/// <summary>
/// Keeps the settings in one JSON file. The previous version stays next to it as a backup, and a damaged file is
/// renamed instead of overwritten.
/// </summary>
/// <param name="oldDirectory">Where vibranceGUI keeps its settings. Nothing is changed there.</param>
public sealed class SettingsStore(string directory, TimeProvider? clock = null, string? oldDirectory = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public string FilePath { get; } = Path.Combine(directory, "settings.json");
    public string BackupPath => FilePath + ".bak";

    /// <exception cref="IOException">The file exists but cannot be read. Nothing was changed.</exception>
    public LoadResult Load()
    {
        string? corrupt = null;
        if (File.Exists(FilePath))
        {
            if (TryParse(File.ReadAllText(FilePath)) is { } settings) return new(settings, LoadOutcome.Loaded);
            corrupt = SetAside();
        }

        // Without a settings file a backup can only mean that writing was interrupted or that the file was damaged.
        if (File.Exists(BackupPath) && TryParse(File.ReadAllText(BackupPath)) is { } backup)
            return new(backup, LoadOutcome.RestoredFromBackup, corrupt);

        if (corrupt is not null) return new(new AppSettings(), LoadOutcome.Reset, corrupt);

        string old = oldDirectory ?? directory, oldFile = Path.Combine(old, "settings.json");
        if (File.Exists(oldFile) && TryParse(File.ReadAllText(oldFile)) is { } renamed) return new(renamed, LoadOutcome.Renamed);
        if (LegacyImporter.TryImport(old) is { } legacy) return new(legacy, LoadOutcome.ImportedLegacy);

        return new(new AppSettings(), LoadOutcome.FirstRun);
    }

    public void Save(AppSettings settings) =>
        AtomicFile.Write(FilePath, JsonSerializer.Serialize(settings.Normalize(), FileJson.Default.AppSettings), BackupPath);

    private static AppSettings? TryParse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize(json, FileJson.Default.AppSettings)?.Normalize();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private string SetAside()
    {
        string stamp = _clock.GetUtcNow().ToString("yyyyMMdd-HHmmss");
        string target = Path.Combine(directory, $"settings.corrupt-{stamp}.json");
        for (int n = 2; File.Exists(target); n++) target = Path.Combine(directory, $"settings.corrupt-{stamp}-{n}.json");
        File.Move(FilePath, target);
        return target;
    }
}
