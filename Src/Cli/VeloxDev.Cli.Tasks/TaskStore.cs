using System.Text.Json;

namespace VeloxDev.Cli.Tasks;

/// <summary>The result of scanning the workspace for tasks.</summary>
public sealed record TaskScanResult(
    IReadOnlyList<TaskSummary> Tasks,
    IReadOnlyList<string> Warnings);

/// <summary>Owns the on-disk task layout beneath one workspace.</summary>
/// <remarks>
/// There is no workspace-wide registry: a task is a directory whose <c>.task.json</c> describes it, and listing
/// means scanning those files. Creation is guarded only by a short-lived create lock, which also makes the
/// optional request id idempotent. A broken task is reported and skipped rather than preventing the scan.
/// </remarks>
public sealed class TaskStore
{
    /// <summary>The largest accepted <c>.task.json</c>.</summary>
    public const int MaxMetadataBytes = 64 * 1024;

    /// <summary>The largest accepted task description.</summary>
    public const int MaxDescriptionLength = 4096;

    private static readonly TimeSpan CreateLockTimeout = TimeSpan.FromSeconds(30);
    private readonly Func<string> _idFactory;

    /// <summary>Creates a store over an existing workspace directory.</summary>
    /// <param name="workspace">The workspace root.</param>
    /// <param name="idFactory">Optional id source; tests use it to force a collision.</param>
    /// <exception cref="DirectoryNotFoundException">The workspace does not exist.</exception>
    public TaskStore(string workspace, Func<string>? idFactory = null)
    {
        _idFactory = idFactory ?? TaskId.NewId;
        Workspace = TaskPaths.NormalizeWorkspace(workspace);
        TasksRoot = Path.Combine(Workspace, TaskLayout.TasksDirectoryName);
        TrashRoot = Path.Combine(TasksRoot, TaskLayout.TrashDirectoryName);
        Directory.CreateDirectory(TasksRoot);
        Directory.CreateDirectory(TrashRoot);
    }

    /// <summary>The normalized workspace root.</summary>
    public string Workspace { get; }

    /// <summary>The directory holding every task.</summary>
    public string TasksRoot { get; }

    /// <summary>The soft-delete directory.</summary>
    public string TrashRoot { get; }

    /// <summary>Scans every direct child directory with a valid metadata file.</summary>
    public TaskScanResult List()
    {
        var tasks = new List<TaskSummary>();
        var warnings = new List<string>();
        foreach (var directory in Directory.EnumerateDirectories(TasksRoot))
        {
            var name = Path.GetFileName(directory);
            if (name.StartsWith('.')) continue;
            if (!TaskId.IsValid(name))
            {
                warnings.Add($"Ignored directory with an invalid task id: {name}");
                continue;
            }

            try
            {
                var metadata = Read(name);
                tasks.Add(new TaskSummary(
                    metadata.Id,
                    metadata.Description,
                    metadata.CreatedAt,
                    metadata.UpdatedAt,
                    metadata.Revision,
                    directory,
                    metadata.Owner));
            }
            catch (TaskStoreException ex)
            {
                warnings.Add($"{name}: {ex.Message}");
            }
        }

        return new TaskScanResult(
            [.. tasks.OrderByDescending(task => task.CreatedAt).ThenBy(task => task.Id, StringComparer.Ordinal)],
            warnings);
    }

    /// <summary>Reads and validates one task's metadata.</summary>
    /// <exception cref="TaskStoreException">The task is missing, has no metadata or is invalid.</exception>
    public TaskMetadata Read(string id)
    {
        var normalized = TaskId.Normalize(id);
        var directory = DirectoryFor(normalized);
        if (!Directory.Exists(directory))
            throw new TaskStoreException($"Task '{normalized}' does not exist.");

        var path = Path.Combine(directory, TaskLayout.MetadataFileName);
        if (!File.Exists(path))
            throw new TaskMetadataException(path, "the file does not exist.");

        TaskMetadata? metadata;
        try
        {
            metadata = JsonSerializer.Deserialize<TaskMetadata>(
                AtomicFile.ReadAllText(path, MaxMetadataBytes), TaskJson.Options);
        }
        catch (JsonException ex)
        {
            throw new TaskMetadataException(path, "the JSON cannot be parsed.", ex);
        }

        if (metadata is null)
            throw new TaskMetadataException(path, "the document is empty.");
        ValidateMetadata(metadata, normalized, directory);
        return metadata;
    }

    /// <summary>Creates a task directory, its skeleton archive and its metadata.</summary>
    /// <param name="description">Human-facing description.</param>
    /// <param name="requestId">Optional idempotency key; an existing task with the same key is returned.</param>
    /// <param name="archiveJson">Initial archive document.</param>
    /// <param name="manifestJson">Initial sidecar manifest document.</param>
    /// <param name="rootType">Optional concrete tree type.</param>
    /// <param name="owner">Authenticated principal that owns the task, or <c>null</c> for a workspace-owned task.</param>
    public TaskMetadata Create(
        string description,
        string? requestId,
        string archiveJson,
        string manifestJson,
        string? rootType = null,
        string? owner = null)
        => CreateOrGet(description, requestId, archiveJson, manifestJson, rootType, owner).Metadata;

    /// <summary>Creates a task, or returns the existing one when <paramref name="requestId"/> already exists.</summary>
    public (TaskMetadata Metadata, bool Created) CreateOrGet(
        string description,
        string? requestId,
        string archiveJson,
        string manifestJson,
        string? rootType = null,
        string? owner = null)
    {
        var trimmed = NormalizeDescription(description);
        using var createLock = TaskLock.Acquire(
            Path.Combine(TasksRoot, TaskLayout.CreateLockFileName), CreateLockTimeout);

        if (!string.IsNullOrWhiteSpace(requestId))
        {
            var existing = FindByRequestId(requestId.Trim());
            if (existing is not null) return (existing, false);
        }

        for (var attempt = 0; attempt < 16; attempt++)
        {
            var id = _idFactory();
            var directory = DirectoryFor(id);
            if (Directory.Exists(directory)) continue;

            Directory.CreateDirectory(directory);
            try
            {
                var source = SourceDirectory(id);
                Directory.CreateDirectory(source);
                Directory.CreateDirectory(RuntimeDirectory(id));
                Directory.CreateDirectory(RunsDirectory(id));
                Directory.CreateDirectory(CheckpointsDirectory(id));

                var archivePath = TaskPaths.ResolveInside(directory, TaskLayout.ArchiveRelativePath, "Archive");
                var manifestPath = TaskPaths.ResolveInside(directory, TaskLayout.ManifestRelativePath, "Manifest");
                AtomicFile.WriteAllText(archivePath, archiveJson);
                AtomicFile.WriteAllText(manifestPath, manifestJson);

                var now = DateTimeOffset.UtcNow;
                var metadata = new TaskMetadata
                {
                    Id = id,
                    Description = trimmed,
                    RequestId = string.IsNullOrWhiteSpace(requestId) ? null : requestId.Trim(),
                    CreatedAt = now,
                    UpdatedAt = now,
                    Revision = 0,
                    RootType = rootType,
                    Owner = string.IsNullOrWhiteSpace(owner) ? null : owner.Trim(),
                    Hashes = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        [TaskLayout.ArchiveRelativePath] = HashFile(archivePath),
                        [TaskLayout.ManifestRelativePath] = HashFile(manifestPath),
                    },
                };

                WriteMetadata(directory, metadata);
                return (metadata, true);
            }
            catch
            {
                try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
                throw;
            }
        }

        throw new TaskStoreException("Could not allocate a unique task id.");
    }

    /// <summary>Rewrites metadata while holding the task's exclusive lock.</summary>
    /// <exception cref="TaskBusyException">A worker currently owns the task.</exception>
    public TaskMetadata Update(string id, Func<TaskMetadata, TaskMetadata> update, TimeSpan? timeout = null)
    {
        var normalized = TaskId.Normalize(id);
        using var taskLock = Acquire(normalized, timeout ?? TimeSpan.Zero);
        var current = Read(normalized);
        var next = update(current) with { UpdatedAt = DateTimeOffset.UtcNow };
        ValidateMetadata(next, normalized, DirectoryFor(normalized));
        WriteMetadata(DirectoryFor(normalized), next);
        return next;
    }

    /// <summary>Renames a closed task's description.</summary>
    public TaskMetadata Rename(string id, string description)
        => Update(id, metadata => metadata with { Description = NormalizeDescription(description) });

    /// <summary>Moves a closed task to the trash, or deletes it permanently.</summary>
    public void Delete(string id, bool permanently)
    {
        var normalized = TaskId.Normalize(id);
        var directory = DirectoryFor(normalized);

        // 先证明没有 writer，再释放锁：Windows 不允许删除/移动仍被本进程持有的 .lock。
        var taskLock = Acquire(normalized, TimeSpan.Zero);
        taskLock.Dispose();

        if (permanently)
        {
            Directory.Delete(directory, recursive: true);
            return;
        }

        var target = Path.Combine(
            TrashRoot, $"{normalized}-{DateTimeOffset.UtcNow:yyyyMMddHHmmssfff}");
        Directory.Move(directory, target);
    }

    /// <summary>Acquires one task's exclusive writer lock.</summary>
    /// <exception cref="TaskBusyException">Another writer owns it.</exception>
    public TaskLock Acquire(string id, TimeSpan timeout)
    {
        var normalized = TaskId.Normalize(id);
        return TaskLock.Acquire(TaskLockPath(normalized), timeout);
    }

    /// <summary>The task directory for a validated id.</summary>
    public string DirectoryFor(string id)
        => Path.Combine(TasksRoot, TaskId.Normalize(id));

    /// <summary>The imported, never-loaded resource directory.</summary>
    public string SourceDirectory(string id) => Path.Combine(DirectoryFor(id), TaskLayout.SourceDirectoryName);

    /// <summary>The worker snapshot directory.</summary>
    public string RuntimeDirectory(string id) => Path.Combine(DirectoryFor(id), TaskLayout.RuntimeDirectoryName);

    /// <summary>The run-output directory.</summary>
    public string RunsDirectory(string id) => Path.Combine(DirectoryFor(id), TaskLayout.RunsDirectoryName);

    /// <summary>The checkpoint directory.</summary>
    public string CheckpointsDirectory(string id) => Path.Combine(DirectoryFor(id), TaskLayout.CheckpointsDirectoryName);

    /// <summary>The task's exclusive lock file.</summary>
    public string TaskLockPath(string id) => Path.Combine(DirectoryFor(id), TaskLayout.LockFileName);

    /// <summary>The canonical archive path.</summary>
    public string ArchivePath(string id)
        => TaskPaths.ResolveInside(DirectoryFor(id), TaskLayout.ArchiveRelativePath, "Archive");

    /// <summary>The canonical manifest path.</summary>
    public string ManifestPath(string id)
        => TaskPaths.ResolveInside(DirectoryFor(id), TaskLayout.ManifestRelativePath, "Manifest");

    /// <summary>Returns the task with this request id, or <c>null</c>.</summary>
    public TaskMetadata? FindByRequestId(string requestId)
    {
        foreach (var directory in Directory.EnumerateDirectories(TasksRoot))
        {
            var name = Path.GetFileName(directory);
            if (!TaskId.IsValid(name)) continue;
            try
            {
                var metadata = Read(name);
                if (string.Equals(metadata.RequestId, requestId, StringComparison.Ordinal))
                    return metadata;
            }
            catch (TaskStoreException)
            {
                // 损坏的任务不参与 request-id 去重；扫描时会单独报告。
            }
        }

        return null;
    }

    private static string NormalizeDescription(string description)
    {
        var trimmed = (description ?? "").Trim();
        if (trimmed.Length == 0)
            throw new TaskStoreException("A task description is required.");
        if (trimmed.Length > MaxDescriptionLength)
            throw new TaskStoreException($"A task description may be at most {MaxDescriptionLength} characters.");
        return trimmed;
    }

    internal static void WriteMetadata(string directory, TaskMetadata metadata)
        => AtomicFile.WriteAllText(
            Path.Combine(directory, TaskLayout.MetadataFileName),
            JsonSerializer.Serialize(metadata, TaskJson.Options));

    internal static void ValidateMetadata(TaskMetadata metadata, string id, string directory)
    {
        var path = Path.Combine(directory, TaskLayout.MetadataFileName);
        if (metadata.Schema != TaskMetadata.CurrentSchema)
            throw new TaskMetadataException(path, $"unsupported schema {metadata.Schema}.");
        if (!string.Equals(metadata.Id, id, StringComparison.Ordinal))
            throw new TaskMetadataException(path, $"id '{metadata.Id}' does not match its directory.");
        if (string.IsNullOrWhiteSpace(metadata.Description) || metadata.Description.Length > MaxDescriptionLength)
            throw new TaskMetadataException(path, "the description is empty or too long.");
        if (metadata.Owner is { Length: > 256 } or { Length: 0 })
            throw new TaskMetadataException(path, "the owner is empty or too long.");

        TaskPaths.ResolveInside(directory, metadata.Archive, "Archive");
        foreach (var assembly in metadata.Resources.Assemblies)
            TaskPaths.ResolveInside(directory, assembly, "Assembly");
        foreach (var relative in metadata.Hashes.Keys)
            TaskPaths.ResolveInside(directory, relative, "Hash entry");
    }

    private static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)).ToLowerInvariant();
    }
}
