using System.Text.Json;
using System.Text.Json.Serialization;

namespace VeloxDev.Cli.Tasks;

/// <summary>One pinned package declared by a task manifest.</summary>
public sealed record TaskPackage(
    string Id,
    string Version,
    string? TargetFramework = null,
    string? Sha256 = null,
    bool RequireSignature = false);

/// <summary>The resources copied into a task's <c>source/</c> directory.</summary>
public sealed record TaskResources(
    IReadOnlyList<string> Assemblies,
    IReadOnlyList<TaskPackage> Packages)
{
    /// <summary>The default empty resource set.</summary>
    public static TaskResources Empty { get; } = new([], []);
}

/// <summary>The persistent description stored at <c>&lt;task&gt;/.task.json</c>.</summary>
/// <remarks>
/// Every path is relative to the task directory and is re-validated on read. Live worker state — dirty flag,
/// process id, last error — deliberately stays out of this file so that saving it is rare and atomic.
/// </remarks>
public sealed record TaskMetadata
{
    /// <summary>The current schema version.</summary>
    public const int CurrentSchema = 1;

    /// <summary>Schema version; unknown versions are rejected.</summary>
    [JsonPropertyName("schema")]
    public int Schema { get; init; } = CurrentSchema;

    /// <summary>Task id; must match the directory name.</summary>
    [JsonPropertyName("id")]
    public string Id { get; init; } = "";

    /// <summary>Human-facing description; the only searchable field.</summary>
    [JsonPropertyName("description")]
    public string Description { get; init; } = "";

    /// <summary>Optional client key used to make task creation idempotent.</summary>
    [JsonPropertyName("requestId")]
    public string? RequestId { get; init; }

    /// <summary>Authenticated principal that created the task, or <c>null</c> for workspace-owned tasks.</summary>
    [JsonPropertyName("owner")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Owner { get; init; }

    /// <summary>Creation time in UTC.</summary>
    [JsonPropertyName("createdAt")]
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>Last metadata or archive update in UTC.</summary>
    [JsonPropertyName("updatedAt")]
    public DateTimeOffset UpdatedAt { get; init; }

    /// <summary>Monotonic save counter; incremented on every archive write.</summary>
    [JsonPropertyName("revision")]
    public long Revision { get; init; }

    /// <summary>Relative path of the canonical archive under the task directory.</summary>
    [JsonPropertyName("archive")]
    public string Archive { get; init; } = TaskLayout.ArchiveRelativePath;

    /// <summary>Concrete tree type used when the archive carries no root marker.</summary>
    [JsonPropertyName("rootType")]
    public string? RootType { get; init; }

    /// <summary>Copied dependencies and package declarations.</summary>
    [JsonPropertyName("resources")]
    public TaskResources Resources { get; init; } = TaskResources.Empty;

    /// <summary>Relative path → SHA-256 (lowercase hex) for every imported file.</summary>
    [JsonPropertyName("hashes")]
    public IReadOnlyDictionary<string, string> Hashes { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>The searchable part of a task, returned by <see cref="TaskStore.List"/>.</summary>
public sealed record TaskSummary(
    string Id,
    string Description,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    long Revision,
    string Directory,
    string? Owner = null);

/// <summary>Static JSON settings shared by every metadata read and write.</summary>
public static class TaskJson
{
    /// <summary>Indented, camelCase, comment-free metadata JSON.</summary>
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };
}
