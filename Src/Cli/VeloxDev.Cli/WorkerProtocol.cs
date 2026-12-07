using System.Text;
using System.Text.Json;

namespace VeloxDev.Cli;

/// <summary>A request from the MCP server to one isolated worker.</summary>
internal sealed class WorkerRequest
{
    public int Id { get; set; }
    public string Op { get; set; } = "";
    public Dictionary<string, JsonElement> Args { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string? String(string name)
        => Args.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    public int? Int(string name)
        => Args.TryGetValue(name, out var value) && value.TryGetInt32(out var number) ? number : null;
}

/// <summary>One authenticated NDJSON frame in either direction.</summary>
internal sealed class WorkerFrame
{
    public int Id { get; set; }
    public bool? Ok { get; set; }
    public string? Op { get; set; }
    public string? Event { get; set; }
    public string? Result { get; set; }
    public string? Error { get; set; }
    public int? Port { get; set; }
    public int? Pid { get; set; }
    public string? Token { get; set; }
    public string? Tool { get; set; }
    public Dictionary<string, JsonElement>? Args { get; set; }
    public string? TaskId { get; set; }
    public string? SurfaceHash { get; set; }
    public string[]? Tools { get; set; }
    public long? Revision { get; set; }
    public bool? Dirty { get; set; }
    public bool? Save { get; set; }
}

internal static class WorkerProtocol
{
    public const int MaxFrameChars = 8 * 1024 * 1024;
    public const int AuthTimeoutMs = 15_000;
    public const int IdleTimeoutMs = 24 * 60 * 60 * 1000;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    public static async Task WriteAsync(Stream stream, WorkerFrame frame, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(frame, Options) + "\n";
        if (json.Length > MaxFrameChars)
            throw new InvalidDataException("Worker control frame exceeds the size limit.");
        var bytes = Encoding.UTF8.GetBytes(json);
        await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public static async Task<WorkerFrame?> ReadAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new List<byte>(1024);
        while (true)
        {
            var one = new byte[1];
            var read = await stream.ReadAsync(one, ct).ConfigureAwait(false);
            if (read == 0) return buffer.Count == 0 ? null : throw new InvalidDataException("Truncated worker frame.");
            if (one[0] == (byte)'\n')
            {
                var json = Encoding.UTF8.GetString(buffer.ToArray());
                return JsonSerializer.Deserialize<WorkerFrame>(json, Options)
                    ?? throw new InvalidDataException("Empty worker frame.");
            }
            buffer.Add(one[0]);
            if (buffer.Count > MaxFrameChars)
                throw new InvalidDataException("Worker control frame exceeds the size limit.");
        }
    }
}
