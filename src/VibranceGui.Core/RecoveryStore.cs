using System.Collections.Immutable;
using System.Text.Json;

namespace VibranceGui.Core;

/// <summary>What has to be written back to one display if the app dies while a game level is active.</summary>
/// <param name="Applied">The value the app wrote. If the display shows something else later, somebody changed it on purpose.</param>
/// <param name="Previous">The game level before that one, which the driver still has if the app died before it could write.</param>
public sealed record RecoveryEntry(string DisplayId, int Restore, int Applied, NativeRange Range, int? Previous = null);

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
            var record = JsonSerializer.Deserialize(Read(), FileJson.Default.RecoveryRecord);
            return record is null || record.Displays.IsDefault
                ? []
                : [.. record.Displays.Where(d => d is not null && !string.IsNullOrEmpty(d.DisplayId))];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>A virus scanner or a backup may hold the file for a moment, and without it a display would keep its game level.</summary>
    private string Read()
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return File.ReadAllText(FilePath);
            }
            catch (IOException) when (attempt < 5)
            {
                Thread.Sleep(50);
            }
        }
    }

    public void Save(ImmutableArray<RecoveryEntry> entries)
    {
        if (entries.IsEmpty)
        {
            if (File.Exists(FilePath)) File.Delete(FilePath);
            return;
        }
        AtomicFile.Write(FilePath, JsonSerializer.Serialize(new RecoveryRecord(entries), FileJson.Default.RecoveryRecord));
    }
}
