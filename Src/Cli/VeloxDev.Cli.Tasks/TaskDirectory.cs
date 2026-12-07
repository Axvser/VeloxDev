using System.Text.Json;

namespace VeloxDev.Cli.Tasks;

/// <summary>A task addressed by its own directory rather than through a workspace scan.</summary>
/// <remarks>
/// The worker uses this form because its filesystem root is the task directory itself — that is what keeps one
/// worker from seeing any sibling task. The id still comes from the directory name and must match the metadata.
/// </remarks>
public sealed class TaskDirectory
{
    private TaskDirectory(string directory, string id)
    {
        Directory = directory;
        Id = id;
    }

    /// <summary>The full task directory.</summary>
    public string Directory { get; }

    /// <summary>The validated task id.</summary>
    public string Id { get; }

    /// <summary>The imported, never-loaded resource directory.</summary>
    public string SourceDirectory => Path.Combine(Directory, TaskLayout.SourceDirectoryName);

    /// <summary>The wrapper's disposable snapshot root.</summary>
    public string RuntimeDirectory => Path.Combine(Directory, TaskLayout.RuntimeDirectoryName);

    /// <summary>The canonical archive path.</summary>
    public string ArchivePath => TaskPaths.ResolveInside(Directory, TaskLayout.ArchiveRelativePath, "Archive");

    /// <summary>The canonical manifest path.</summary>
    public string ManifestPath => TaskPaths.ResolveInside(Directory, TaskLayout.ManifestRelativePath, "Manifest");

    /// <summary>The exclusive open/edit lock.</summary>
    public string LockPath => Path.Combine(Directory, TaskLayout.LockFileName);

    /// <summary>Opens and validates an existing task directory.</summary>
    public static TaskDirectory Open(string directory)
    {
        var full = Path.GetFullPath(directory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!System.IO.Directory.Exists(full))
            throw new TaskStoreException($"The task directory does not exist: {full}");

        var id = Path.GetFileName(full);
        if (!TaskId.IsValid(id))
            throw new TaskMetadataException(full, "the directory name is not a valid task id.");
        return new TaskDirectory(full, id);
    }

    /// <summary>Reads and validates the metadata.</summary>
    public TaskMetadata Read()
    {
        var path = Path.Combine(Directory, TaskLayout.MetadataFileName);
        if (!File.Exists(path))
            throw new TaskMetadataException(path, "the file does not exist.");

        TaskMetadata? metadata;
        try
        {
            metadata = JsonSerializer.Deserialize<TaskMetadata>(
                AtomicFile.ReadAllText(path, TaskStore.MaxMetadataBytes), TaskJson.Options);
        }
        catch (JsonException ex)
        {
            throw new TaskMetadataException(path, "the JSON cannot be parsed.", ex);
        }

        if (metadata is null)
            throw new TaskMetadataException(path, "the document is empty.");
        TaskStore.ValidateMetadata(metadata, Id, Directory);
        return metadata;
    }

    /// <summary>Atomically replaces the metadata. Callers must hold the task lock.</summary>
    public void Write(TaskMetadata metadata)
    {
        TaskStore.ValidateMetadata(metadata, Id, Directory);
        TaskStore.WriteMetadata(Directory, metadata);
    }

    /// <summary>Acquires the exclusive writer lock.</summary>
    public TaskLock Acquire(TimeSpan timeout) => TaskLock.Acquire(LockPath, timeout);
}
