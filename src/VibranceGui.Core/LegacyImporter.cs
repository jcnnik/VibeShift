using System.Globalization;
using VibranceGui.Ipc;

namespace VibranceGui.Core;

/// <summary>
/// Reads the settings of the original vibranceGUI (vibranceGUI.ini and applicationData.xml). The old files are not
/// changed, so the original keeps working next to this version.
/// </summary>
public static class LegacyImporter
{
    /// <summary>The original stored NVIDIA levels as 0 to 63.</summary>
    private static readonly NativeRange OldRange = new(0, 0, 63);

    public static AppSettings? TryImport(string directory)
    {
        string ini = Path.Combine(directory, "vibranceGUI.ini");
        string xml = Path.Combine(directory, "applicationData.xml");
        if (!File.Exists(ini) && !File.Exists(xml)) return null;

        int? desktop = File.Exists(ini) ? ReadDesktopLevel(File.ReadAllLines(ini)) : null;
        var games = File.Exists(xml) ? ReadGames(xml) : [];

        // The same files were used on AMD, with saturation from 0 to 300. Those numbers mean something else here, so
        // only the list of games is taken over.
        bool amd = desktop > OldRange.Max || games.Any(g => g.Level > OldRange.Max);

        return new AppSettings
        {
            DesktopLevel = desktop is int level && !amd ? OldRange.ToLevel(level) : null,
            Profiles = [.. games.Select(g => new Profile
            {
                ExeName = g.ExeName,
                Name = g.Name,
                ExePath = g.Path,
                Level = amd ? Level.DefaultForGames : OldRange.ToLevel(g.Level)
            })]
        }.Normalize();
    }

    private static int? ReadDesktopLevel(IEnumerable<string> lines)
    {
        foreach (string line in lines)
        {
            int split = line.IndexOf('=');
            if (split > 0 && line.AsSpan(0, split).Trim().Equals("inactiveValue", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(line.AsSpan(split + 1).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
                && value >= 0)
                return value;
        }
        return null;
    }

    /// <summary>
    /// The file was always written by XmlSerializer, so its form is known exactly. A real XML parser would more than
    /// double the size of the agent, for something that happens once.
    /// </summary>
    private static List<(string ExeName, string Name, string Path, int Level)> ReadGames(string file)
    {
        var games = new List<(string, string, string, int)>();
        string rest = File.ReadAllText(file);
        while (TakeElement(ref rest, "ApplicationSetting") is { } setting)
        {
            string path = Text(setting, "FileName");
            // Not Path.GetFileName: these are Windows paths, whatever system this runs on.
            string exe = path[(path.LastIndexOfAny(['\\', '/']) + 1)..];
            if (exe.Length == 0) continue;
            int.TryParse(Text(setting, "IngameLevel"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int level);
            games.Add((exe, Text(setting, "Name"), path, Math.Max(0, level)));
        }
        return games;

        static string Text(string setting, string name) =>
            (TakeElement(ref setting, name) ?? "").Replace("&lt;", "<").Replace("&gt;", ">").Replace("&amp;", "&").Trim();
    }

    /// <summary>Returns the content of the next element with this name and cuts it off.</summary>
    private static string? TakeElement(ref string xml, string name)
    {
        int start = xml.IndexOf($"<{name}>", StringComparison.Ordinal);
        if (start < 0) return null;
        start += name.Length + 2;
        int end = xml.IndexOf($"</{name}>", start, StringComparison.Ordinal);
        if (end < 0) return null;
        string content = xml[start..end];
        xml = xml[(end + name.Length + 3)..];
        return content;
    }
}
