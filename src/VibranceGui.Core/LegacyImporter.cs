using System.Collections.Immutable;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;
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

    private static ImmutableArray<(string ExeName, string Name, string Path, int Level)> ReadGames(string file)
    {
        try
        {
            using var reader = XmlReader.Create(file, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            return [.. XDocument.Load(reader).Descendants("ApplicationSetting").Select(Read).OfType<(string, string, string, int)>()];
        }
        catch (XmlException)
        {
            return [];
        }
    }

    private static (string, string, string, int)? Read(XElement setting)
    {
        string path = ((string?)setting.Element("FileName") ?? "").Trim();
        // Not Path.GetFileName: these are Windows paths, whatever system this runs on.
        string exe = path[(path.LastIndexOfAny(['\\', '/']) + 1)..];
        if (exe.Length == 0) return null;
        string name = ((string?)setting.Element("Name") ?? "").Trim();
        int.TryParse((string?)setting.Element("IngameLevel"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int level);
        return (exe, name, path, Math.Max(0, level));
    }
}
