using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VeloxDev.Cli.Tasks;

/// <summary>Resources to copy into a task's <c>source/</c> directory.</summary>
/// <param name="ArchivePath">Absolute path of the archive to copy.</param>
/// <param name="AssemblyPaths">Absolute paths of dependency assemblies.</param>
/// <param name="Packages">Package declarations preserved in the generated manifest.</param>
/// <param name="RootType">Concrete tree type, or <c>null</c>.</param>
/// <param name="AllowExecution">Whether the manifest asks to allow node execution.</param>
/// <param name="AllowedCommands">Component commands the manifest allowlists.</param>
/// <param name="SourceRoots">The only roots import sources may come from.</param>
public sealed record TaskImportRequest(
    string ArchivePath,
    IReadOnlyList<string> AssemblyPaths,
    IReadOnlyList<TaskPackage> Packages,
    string? RootType,
    bool AllowExecution,
    IReadOnlyList<string> AllowedCommands,
    IReadOnlyList<string> SourceRoots);

/// <summary>The disposable copy a worker loads.</summary>
public sealed record TaskSnapshot(
    string Directory,
    string ArchivePath,
    string ManifestPath);

/// <summary>Copies resources into a task, builds runtime snapshots and removes stale snapshots.</summary>
public static class TaskImporter
{
    /// <summary>The largest single imported file.</summary>
    public const long MaxResourceBytes = 512L * 1024 * 1024;

    private static readonly JsonSerializerOptions ManifestOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Replaces a closed task's <c>source/</c> contents and metadata hashes.</summary>
    /// <exception cref="TaskBusyException">A worker currently owns the task.</exception>
    /// <exception cref="TaskPathException">A source path is outside every allowed root.</exception>
    public static TaskMetadata Import(
        TaskStore store,
        string id,
        TaskImportRequest request,
        TimeSpan? timeout = null)
    {
        var normalized = TaskId.Normalize(id);
        var archiveSource = ValidateSource(request.ArchivePath, request.SourceRoots, "Archive");
        var assemblySources = request.AssemblyPaths
            .Select(path => ValidateSource(path, request.SourceRoots, "Assembly"))
            .ToArray();

        using var taskLock = store.Acquire(normalized, timeout ?? TimeSpan.Zero);
        var metadata = store.Read(normalized);
        var taskDirectory = store.DirectoryFor(normalized);
        var source = store.SourceDirectory(normalized);

        var library = Path.Combine(source, "lib");
        if (Directory.Exists(library)) Directory.Delete(library, recursive: true);

        var archiveTarget = TaskPaths.ResolveInside(taskDirectory, TaskLayout.ArchiveRelativePath, "Archive");
        AtomicFile.WriteAllBytes(archiveTarget, File.ReadAllBytes(archiveSource));

        var assemblies = new List<string>();
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [TaskLayout.ArchiveRelativePath] = HashFile(archiveTarget),
        };

        if (assemblySources.Length > 0) Directory.CreateDirectory(library);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var assembly in assemblySources)
        {
            var name = Path.GetFileName(assembly);
            if (!seen.Add(name))
                throw new TaskStoreException($"Two imported assemblies share the file name '{name}'.");

            var target = Path.Combine(library, name);
            var resolved = TaskPaths.EnsureInside(taskDirectory, target, "Assembly");
            File.Copy(assembly, resolved, overwrite: true);
            var relative = TaskPaths.ToRelative(taskDirectory, resolved);
            assemblies.Add(relative);
            hashes[relative] = HashFile(resolved);
        }

        var manifestTarget = TaskPaths.ResolveInside(taskDirectory, TaskLayout.ManifestRelativePath, "Manifest");
        var manifest = new
        {
            assemblies = assemblies.Select(path => path[(TaskLayout.SourceDirectoryName.Length + 1)..]).ToArray(),
            packages = request.Packages,
            rootType = request.RootType,
            allowExecution = request.AllowExecution,
            allowedCommands = request.AllowedCommands,
        };
        AtomicFile.WriteAllText(manifestTarget, JsonSerializer.Serialize(manifest, ManifestOptions));
        hashes[TaskLayout.ManifestRelativePath] = HashFile(manifestTarget);

        var next = metadata with
        {
            RootType = request.RootType,
            Resources = new TaskResources(assemblies, request.Packages),
            Hashes = hashes,
            Revision = metadata.Revision + 1,
            UpdatedAt = DateTimeOffset.UtcNow,
        };

        // 锁已在本方法内持有；直接写元数据，避免 TaskStore.Update 再拿一次同一把锁。
        AtomicFile.WriteAllText(
            Path.Combine(taskDirectory, TaskLayout.MetadataFileName),
            JsonSerializer.Serialize(next, TaskJson.Options));
        return next;
    }

    /// <summary>Copies <c>source/</c> into <c>runtime/&lt;openId&gt;</c> and verifies stored hashes.</summary>
    /// <exception cref="TaskStoreException">A hash does not match or the source contains a link.</exception>
    public static TaskSnapshot CreateSnapshot(TaskStore store, TaskMetadata metadata, string openId)
        => CreateSnapshot(
            store.DirectoryFor(metadata.Id),
            store.SourceDirectory(metadata.Id),
            store.RuntimeDirectory(metadata.Id),
            metadata,
            openId);

    /// <summary>Copies a directly addressed task's <c>source/</c> into a disposable snapshot.</summary>
    public static TaskSnapshot CreateSnapshot(TaskDirectory task, TaskMetadata metadata, string openId)
        => CreateSnapshot(task.Directory, task.SourceDirectory, task.RuntimeDirectory, metadata, openId);

    private static TaskSnapshot CreateSnapshot(
        string taskDirectory, string source, string runtimeRoot, TaskMetadata metadata, string openId)
    {
        if (!IsSafeSegment(openId))
            throw new TaskStoreException($"'{openId}' is not a safe snapshot id.");

        var runtime = Path.Combine(runtimeRoot, openId);
        if (Directory.Exists(runtime)) Directory.Delete(runtime, recursive: true);
        Directory.CreateDirectory(runtime);

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var info = new FileInfo(file);
            if (TaskPaths.IsLink(info))
                throw new TaskStoreException($"The task source contains a link: {file}");

            var relative = TaskPaths.ToRelative(source, file);
            var target = TaskPaths.ResolveInside(runtime, relative, "Snapshot file");
            var directory = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.Copy(file, target, overwrite: true);

            if (metadata.Hashes.TryGetValue(
                $"{TaskLayout.SourceDirectoryName}/{relative}", out var expected))
            {
                var actual = HashFile(target);
                if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
                    throw new TaskStoreException(
                        $"The task resource '{relative}' changed on disk; re-import it before opening the task.");
            }
        }

        return new TaskSnapshot(
            runtime,
            TaskPaths.ResolveInside(runtime, TaskLayout.ArchiveFileName, "Archive"),
            TaskPaths.ResolveInside(runtime, TaskLayout.ManifestFileName, "Manifest"));
    }

    /// <summary>Deletes every runtime snapshot except the one named by <paramref name="keepOpenId"/>.</summary>
    public static void CleanupRuntime(TaskStore store, string id, string? keepOpenId = null)
        => CleanupRuntime(store.RuntimeDirectory(id), keepOpenId);

    /// <summary>Deletes every runtime snapshot except the one named by <paramref name="keepOpenId"/>.</summary>
    public static void CleanupRuntime(TaskDirectory task, string? keepOpenId = null)
        => CleanupRuntime(task.RuntimeDirectory, keepOpenId);

    private static void CleanupRuntime(string runtime, string? keepOpenId)
    {
        if (!Directory.Exists(runtime)) return;
        foreach (var directory in Directory.EnumerateDirectories(runtime))
        {
            if (keepOpenId is not null &&
                string.Equals(Path.GetFileName(directory), keepOpenId, StringComparison.Ordinal))
            {
                continue;
            }

            try { Directory.Delete(directory, recursive: true); }
            catch { /* a loaded DLL may still hold it on Windows; the next startup retries */ }
        }
    }

    /// <summary>Computes the lowercase SHA-256 of one file.</summary>
    public static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static string ValidateSource(string path, IReadOnlyList<string> roots, string what)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new TaskStoreException($"{what} path is required.");
        if (roots.Count == 0)
            throw new TaskPathException(what, path);

        var full = Path.GetFullPath(path);
        if (!File.Exists(full))
            throw new TaskStoreException($"{what} was not found: {full}");

        var info = new FileInfo(full);
        if (TaskPaths.IsLink(info))
            throw new TaskPathException(what, full);
        if (info.Length > MaxResourceBytes)
            throw new TaskStoreException($"{what} exceeds the {MaxResourceBytes}-byte import limit: {full}");

        foreach (var root in roots)
        {
            try
            {
                TaskPaths.EnsureInside(root, full, what);
                return full;
            }
            catch (TaskPathException)
            {
                // 尝试下一个允许的根。
            }
        }

        throw new TaskPathException(what, full);
    }

    private static bool IsSafeSegment(string value)
        => value.Length > 0
           && value is not "." and not ".."
           && value.IndexOfAny(['/', '\\', ':', '\0']) < 0;
}
