using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VibranceGui.App;

/// <summary>What belongs to the window alone, so it is not part of the agent's settings.</summary>
internal static class WindowSettings
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "vibranceGUI", "window.json");

    public static bool Rain { get; private set; } = true;

    public static void Load()
    {
        try
        {
            if (File.Exists(FilePath) && JsonSerializer.Deserialize(File.ReadAllBytes(FilePath), WindowJson.Default.WindowFile) is { } saved) Rain = saved.Rain;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Not worth a message: it rains by default.
        }
    }

    public static void SetRain(bool rain)
    {
        Rain = rain;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllBytes(FilePath, JsonSerializer.SerializeToUtf8Bytes(new WindowFile(rain), WindowJson.Default.WindowFile));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // It still applies until the window is closed.
        }
    }
}

internal sealed record WindowFile(bool Rain = true);

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(WindowFile))]
internal sealed partial class WindowJson : JsonSerializerContext;
