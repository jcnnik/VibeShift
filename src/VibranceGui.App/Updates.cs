using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VibranceGui.App;

/// <summary>A newer version on GitHub.</summary>
internal sealed record Update(string Version, string Url, string Sha256);

/// <summary>
/// Looks for a newer release and installs it when the user says so. Only the window and the tray card do this. The
/// agent never uses the network. No WPF types, so the tests can run it.
/// </summary>
internal static class Updates
{
    public const string Page = "https://github.com/jcnnik/vibranceGUI/releases/latest";
    private const string Latest = "https://api.github.com/repos/jcnnik/vibranceGUI/releases/latest";
    private const string Downloads = "https://github.com/jcnnik/vibranceGUI/releases/download/";
    private const string OldFolder = "vibranceGUI.old", NewFolder = "vibranceGUI.new";

    private static readonly TimeSpan Rest = TimeSpan.FromHours(6), Retry = TimeSpan.FromMinutes(15);

    /// <summary>The package this copy came from: with .NET inside, or for PCs that have it.</summary>
    private static string Package => RuntimeEnvironment.GetRuntimeDirectory().StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase)
        ? "vibranceGUI-win-x64.zip" : "vibranceGUI-win-x64-needs-dotnet-10.zip";

    /// <returns>Null if there is nothing newer, or if GitHub cannot be reached.</returns>
    public static async Task<Update?> FindAsync()
    {
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "vibranceGUI");
        string answer = Path.Combine(folder, "release.json");
        try
        {
            if (File.GetLastWriteTimeUtc(answer) < DateTime.UtcNow - Rest)
            {
                using var http = Client(TimeSpan.FromSeconds(10));
                Directory.CreateDirectory(folder);
                // Counts as an attempt even if GitHub does not answer, so that not every opened card asks again.
                if (!File.Exists(answer)) await File.WriteAllTextAsync(answer, "{}");
                File.SetLastWriteTimeUtc(answer, DateTime.UtcNow - Rest + Retry);
                await File.WriteAllTextAsync(answer, await http.GetStringAsync(Latest));
            }
            return Read(await File.ReadAllTextAsync(answer), Package, typeof(Updates).Assembly.GetName().Version!);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException or JsonException)
        {
            return null; // Not worth a message. The next time will do.
        }
    }

    /// <exception cref="JsonException">This is not an answer of GitHub.</exception>
    internal static Update? Read(string json, string package, Version current)
    {
        var release = JsonSerializer.Deserialize<Release>(json);
        string version = release?.Tag?.TrimStart('v') ?? "";
        if (!Version.TryParse(version, out var number) || number <= current) return null;
        var asset = release!.Assets?.FirstOrDefault(a => a.Name == package);
        const string sha256 = "sha256:";
        return asset is { Url: { } url, Digest: { } digest } && url.StartsWith(Downloads, StringComparison.Ordinal) && digest.StartsWith(sha256, StringComparison.Ordinal)
            ? new Update(version, url, digest[sha256.Length..])
            : null;
    }

    /// <summary>Downloads the update and puts it in the place of this copy, which keeps running until it ends.</summary>
    public static async Task InstallAsync(Update update, string folder)
    {
        using var http = Client(TimeSpan.FromMinutes(5));
        byte[] zip = await http.GetByteArrayAsync(update.Url);
        await Task.Run(() => Replace(zip, update.Sha256, folder));
    }

    /// <summary>All files or none: if one cannot be replaced, the others come back.</summary>
    /// <exception cref="InvalidDataException">The download is not what GitHub announced.</exception>
    internal static void Replace(byte[] zip, string sha256, string folder)
    {
        if (!Convert.ToHexString(SHA256.HashData(zip)).Equals(sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The download is damaged.");

        RemoveLeftovers(folder);
        string next = Path.Combine(folder, NewFolder), old = Path.Combine(folder, OldFolder);
        Directory.CreateDirectory(next);
        Directory.CreateDirectory(old);
        var replaced = new List<string>();
        try
        {
            using (var archive = new ZipArchive(new MemoryStream(zip)))
            {
                foreach (var entry in archive.Entries)
                {
                    // Only plain files, so nothing can end up outside of the folder.
                    if (entry.FullName.Length == 0 || entry.FullName.AsSpan().ContainsAny('/', '\\', ':')) throw new InvalidDataException("The download has unexpected content.");
                    entry.ExtractToFile(Path.Combine(next, entry.FullName));
                }
            }
            string[] names = [.. Directory.GetFiles(next).Select(f => Path.GetFileName(f))];
            if (!names.Contains("vibranceGUI.exe") || !names.Contains("vibranceGUI.Agent.exe")) throw new InvalidDataException("The download is incomplete.");

            foreach (string name in names)
            {
                // Windows allows to move a program while it runs, but not to overwrite it.
                string target = Path.Combine(folder, name);
                if (File.Exists(target)) File.Move(target, Path.Combine(old, name));
                replaced.Add(name);
                File.Move(Path.Combine(next, name), target);
            }
        }
        catch
        {
            bool allBack = true;
            foreach (string name in replaced)
            {
                string target = Path.Combine(folder, name), before = Path.Combine(old, name);
                try
                {
                    if (File.Exists(before)) File.Move(before, target, overwrite: true);
                    else File.Delete(target);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    allBack = false; // The others still have to come back.
                }
            }
            if (allBack) RemoveLeftovers(folder);
            throw;
        }
        RemoveLeftovers(folder);
    }

    /// <summary>
    /// The files of the last version can be deleted only after it has ended, so the next start tries again. If an update
    /// was interrupted, what it had already moved away comes back first.
    /// </summary>
    public static void RemoveLeftovers(string folder)
    {
        string old = Path.Combine(folder, OldFolder);
        try
        {
            foreach (string file in Directory.Exists(old) ? Directory.GetFiles(old) : [])
            {
                string target = Path.Combine(folder, Path.GetFileName(file));
                if (!File.Exists(target)) File.Move(file, target);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return; // Without them the program may be incomplete, so they have to stay.
        }
        foreach (string name in new[] { NewFolder, OldFolder })
        {
            string path = Path.Combine(folder, name);
            try
            {
                if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Still in use.
            }
        }
    }

    private static HttpClient Client(TimeSpan timeout)
    {
        var http = new HttpClient { Timeout = timeout, MaxResponseContentBufferSize = 300 << 20 };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("vibranceGUI"); // GitHub refuses requests without a name.
        return http;
    }

    private sealed record Release([property: JsonPropertyName("tag_name")] string? Tag, [property: JsonPropertyName("assets")] Asset[]? Assets);

    private sealed record Asset(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("browser_download_url")] string? Url,
        [property: JsonPropertyName("digest")] string? Digest);
}
