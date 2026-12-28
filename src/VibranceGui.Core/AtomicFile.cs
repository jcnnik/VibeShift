using System.Text;

namespace VibranceGui.Core;

/// <summary>Writes a file so that a crash leaves either the old or the new content, never half of one.</summary>
internal static class AtomicFile
{
    /// <param name="flush">Also survive a power failure. Costs a few milliseconds.</param>
    public static void Write(string path, string content, string? backupPath = null, bool flush = true)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(Encoding.UTF8.GetBytes(content));
            stream.Flush(flushToDisk: flush);
        }
        if (backupPath is not null && File.Exists(path)) File.Replace(temp, path, backupPath, ignoreMetadataErrors: true);
        else File.Move(temp, path, overwrite: true);
    }
}
