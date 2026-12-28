using System.Globalization;

namespace VibranceGui.Core;

/// <summary>Plain text log for problems. Nothing is written while everything works.</summary>
public sealed class FileLog(string directory, TimeProvider? clock = null)
{
    private const long LargestSize = 256 * 1024;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public string FilePath { get; } = Path.Combine(directory, "vibranceGUI.log");

    public void Write(string message)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var file = new FileInfo(FilePath);
            if (file.Exists && file.Length > LargestSize) File.Move(FilePath, FilePath + ".old", overwrite: true);
            string time = _clock.GetLocalNow().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            File.AppendAllText(FilePath, $"{time}  {message}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // There is no better place to report that the log cannot be written.
        }
    }
}
