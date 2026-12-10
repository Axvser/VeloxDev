namespace VeloxDev.Cli.Tasks;

/// <summary>The fixed file and directory names inside one workspace.</summary>
public static class TaskLayout
{
    /// <summary>The directory holding every task; task ids are its direct children.</summary>
    public const string TasksDirectoryName = "tasks";

    /// <summary>The task's self-description file.</summary>
    public const string MetadataFileName = ".task.json";

    /// <summary>The exclusive open/edit lock inside a task directory.</summary>
    public const string LockFileName = ".lock";

    /// <summary>The short-lived lock guarding task creation and request-id lookup.</summary>
    public const string CreateLockFileName = ".create.lock";

    /// <summary>Imported, never-loaded resources.</summary>
    public const string SourceDirectoryName = "source";

    /// <summary>Disposable snapshots loaded by workers.</summary>
    public const string RuntimeDirectoryName = "runtime";

    /// <summary>Run CSV exports and worker state.</summary>
    public const string RunsDirectoryName = "runs";

    /// <summary>Checkpoint files.</summary>
    public const string CheckpointsDirectoryName = "checkpoints";

    /// <summary>Plugin-owned per-task state.</summary>
    public const string StateDirectoryName = "state";

    /// <summary>Soft-deleted tasks.</summary>
    public const string TrashDirectoryName = ".trash";

    /// <summary>The canonical archive name under <c>source/</c>.</summary>
    public const string ArchiveFileName = "workflow.vxwf";

    /// <summary>The canonical manifest name under <c>source/</c>.</summary>
    public const string ManifestFileName = "workflow.vxwf.manifest.json";

    /// <summary>The archive path stored in <see cref="TaskMetadata.Archive"/>.</summary>
    public const string ArchiveRelativePath = SourceDirectoryName + "/" + ArchiveFileName;

    /// <summary>The manifest path stored next to the archive.</summary>
    public const string ManifestRelativePath = SourceDirectoryName + "/" + ManifestFileName;
}
