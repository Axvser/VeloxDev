namespace VeloxDev.Cli.Tasks;

/// <summary>A task-store failure the caller can report without leaking a stack trace.</summary>
public class TaskStoreException : Exception
{
    /// <summary>Creates an exception with a human-readable message.</summary>
    public TaskStoreException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>The task is open by another writer.</summary>
public sealed class TaskBusyException : TaskStoreException
{
    /// <summary>Creates an exception naming the task.</summary>
    public TaskBusyException(string taskId, Exception? inner = null)
        : base($"Task '{taskId}' is open by another writer.", inner) { }
}

/// <summary>A task path escaped its allowed root or was not a safe relative path.</summary>
public sealed class TaskPathException : TaskStoreException
{
    /// <summary>Creates an exception naming the rejected path.</summary>
    public TaskPathException(string what, string path)
        : base($"{what} '{path}' is outside the task directory or is not a safe relative path.") { }
}

/// <summary>The metadata file is missing, corrupt or from an unsupported schema.</summary>
public sealed class TaskMetadataException : TaskStoreException
{
    /// <summary>Creates an exception naming the file.</summary>
    public TaskMetadataException(string path, string reason, Exception? inner = null)
        : base($"Task metadata '{path}' is invalid: {reason}", inner) { }
}
