using System.Collections.Immutable;
using System.Text.Json;

namespace VibranceGui.Core;

/// <summary>What has to be written back to one display if the app dies while a game level is active.</summary>
/// <param name="Applied">The value the app wrote. If the display shows something else later, somebody changed it on purpose.</param>
public sealed record RecoveryEntry(string DisplayId, int Restore, int Applied, NativeRange Range);

public sealed record RecoveryRecord(ImmutableArray<RecoveryEntry> Displays);

public interface IRecoveryStore
{
    ImmutableArray<RecoveryEntry> Load();
    void Save(ImmutableArray<RecoveryEntry> entries);
}

/// <summary>A small file that exists only while at least one display is not at its desktop level.</summary>
public sealed class RecoveryStore(string directory) : IRecoveryStore
{
    public string FilePath { get; } = Path.Combine(directory, "restore.json");

    public ImmutableArray<RecoveryEntry> Load()
    {
        if (!File.Exists(FilePath)) return [];
        try
        {
            var record = JsonSerializer.Deserialize(File.ReadAllText(FilePath), FileJson.Default.RecoveryRecord);
            return record is null || record.Displays.IsDefault
                ? []
                : [.. record.Displays.Where(d => d is not null && !string.IsNullOrEmpty(d.DisplayId))];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public void Save(ImmutableArray<RecoveryEntry> entries)
    {
        if (entries.IsEmpty)
        {
            if (File.Exists(FilePath)) File.Delete(FilePath);
            return;
        }
        AtomicFile.Write(FilePath, JsonSerializer.Serialize(new RecoveryRecord(entries), FileJson.Default.RecoveryRecord), flush: false);
    }
}
