using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VibranceGui.Ipc;

/// <summary>
/// One JSON object per line, UTF-8, both ways. Requests carry an id that comes back with the answer. After
/// "subscribe", the agent also sends lines with an event name.
/// </summary>
public static class Protocol
{
    /// <summary>Raised with every change that an older counterpart would misunderstand.</summary>
    public const int Version = 1;

    /// <summary>Far more than any real message needs. Whoever sends more does not speak this protocol.</summary>
    public const int LongestLine = 256 * 1024;

    public const string GetState = "getState";
    public const string Subscribe = "subscribe";
    public const string SetDesktopLevel = "setDesktopLevel";
    public const string SetProfileLevel = "setProfileLevel";
    public const string SaveProfiles = "saveProfiles";
    public const string SetPaused = "setPaused";
    public const string Preview = "preview";
    public const string SetAutostart = "setAutostart";
    public const string SetPauseHotkey = "setPauseHotkey";
    public const string Show = "show";
    public const string Quit = "quit";

    public const string StateEvent = "state";
    public const string ShowEvent = "show";
    public const string QuitEvent = "quit";

    /// <summary>One name per logon session, because pipe names are shared by all users of a PC.</summary>
    public static string PipeName(int sessionId) => $"vibranceGUI.agent.{sessionId}";

    public static byte[] Encode(AgentMessage message) => Line(JsonSerializer.SerializeToUtf8Bytes(message, WireJson.Default.AgentMessage));
    public static byte[] Encode(AgentRequest request) => Line(JsonSerializer.SerializeToUtf8Bytes(request, WireJson.Default.AgentRequest));

    /// <exception cref="JsonException">The line is not a message.</exception>
    public static AgentMessage DecodeMessage(ReadOnlySpan<byte> line) =>
        JsonSerializer.Deserialize(line, WireJson.Default.AgentMessage) ?? throw new JsonException("Empty message.");

    /// <exception cref="JsonException">The line is not a request.</exception>
    public static AgentRequest DecodeRequest(ReadOnlySpan<byte> line) =>
        JsonSerializer.Deserialize(line, WireJson.Default.AgentRequest) ?? throw new JsonException("Empty request.");

    private static byte[] Line(byte[] json)
    {
        Array.Resize(ref json, json.Length + 1);
        json[^1] = (byte)'\n';
        return json;
    }
}

/// <summary>Only the fields that the command needs are set.</summary>
public sealed record AgentRequest
{
    public int Id { get; init; }
    public string Cmd { get; init; } = "";

    /// <summary>For setDesktopLevel (null: leave the desktop alone), setProfileLevel and preview.</summary>
    public int? Level { get; init; }

    /// <summary>For setProfileLevel.</summary>
    public string? ProfileId { get; init; }

    /// <summary>For saveProfiles.</summary>
    public ImmutableArray<Profile>? Profiles { get; init; }

    /// <summary>For preview. Zero ends a running one.</summary>
    public double? Seconds { get; init; }

    /// <summary>For preview. Null for all displays.</summary>
    public string? DisplayId { get; init; }

    /// <summary>For setPaused and setAutostart.</summary>
    public bool? Enabled { get; init; }

    /// <summary>For setPauseHotkey. Null removes it.</summary>
    public string? Hotkey { get; init; }
}

/// <summary>An answer (with id) or an event (with a name).</summary>
public sealed record AgentMessage
{
    public int? Id { get; init; }
    public bool? Ok { get; init; }
    public string? Error { get; init; }
    public string? Event { get; init; }

    /// <summary>Only with the answer to "subscribe": see <see cref="Protocol.Version"/>.</summary>
    public int? Protocol { get; init; }

    public AgentState? State { get; init; }

    /// <summary>Answer to "show": whether there was another window that could come to the front.</summary>
    public bool? Shown { get; init; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    RespectRequiredConstructorParameters = true,
    GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(AgentRequest))]
[JsonSerializable(typeof(AgentMessage))]
internal sealed partial class WireJson : JsonSerializerContext;

/// <summary>Cuts a stream of bytes into lines.</summary>
public sealed class LineReader
{
    private byte[] _buffer = [];
    private int _length;

    public delegate void LineHandler(ReadOnlySpan<byte> line);

    /// <returns>False if a line got too long. The stream is unusable from then on.</returns>
    public bool Append(ReadOnlySpan<byte> bytes, LineHandler onLine)
    {
        while (true)
        {
            int end = bytes.IndexOf((byte)'\n');
            var part = end < 0 ? bytes : bytes[..end];
            if (_length + part.Length > Protocol.LongestLine) return false;
            if (end < 0)
            {
                Keep(part);
                return true;
            }
            if (_length == 0)
            {
                Emit(part, onLine);
            }
            else
            {
                Keep(part);
                var line = _buffer;
                int length = _length;
                _buffer = []; // Long lines are rare, so do not hold on to the memory.
                _length = 0;
                Emit(line.AsSpan(0, length), onLine);
            }
            bytes = bytes[(end + 1)..];
        }
    }

    private static void Emit(ReadOnlySpan<byte> line, LineHandler onLine)
    {
        line = line.TrimEnd((byte)'\r');
        if (!line.IsEmpty) onLine(line);
    }

    private void Keep(ReadOnlySpan<byte> part)
    {
        if (part.IsEmpty) return;
        if (_length + part.Length > _buffer.Length) Array.Resize(ref _buffer, Math.Max(_length + part.Length, _buffer.Length * 2));
        part.CopyTo(_buffer.AsSpan(_length));
        _length += part.Length;
    }
}
