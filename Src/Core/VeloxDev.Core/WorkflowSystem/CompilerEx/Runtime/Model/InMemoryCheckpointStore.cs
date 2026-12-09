using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;


/// <summary>
/// The checkpoint store that keeps the place in memory — enough for a run that pauses and resumes inside one
/// process, and the default a host gets when it asks for checkpointing without wanting to write files.
/// </summary>
/// <remarks>
/// Concurrent saves are serialised with a lock: the engine can have two fan-out branches saving at once. The
/// checkpoint handed in is kept as it is, so a host that plans to mutate one afterwards should hand over a copy.
/// </remarks>
public sealed class InMemoryCheckpointStore : IExecutionCheckpointStore
{
    private readonly object _lock = new();
    private ExecutionCheckpoint? _checkpoint;

    /// <summary>Whether anything has been saved.</summary>
    public bool HasCheckpoint
    {
        get { lock (_lock) return _checkpoint is not null; }
    }

    /// <inheritdoc />
    public Task SaveAsync(ExecutionCheckpoint checkpoint, CancellationToken cancellationToken)
    {
        lock (_lock) _checkpoint = checkpoint;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<ExecutionCheckpoint?> LoadAsync(CancellationToken cancellationToken)
    {
        lock (_lock) return Task.FromResult(_checkpoint);
    }

    /// <summary>Drops what was saved — for a host whose run is finished and whose place is no longer worth keeping.</summary>
    public void Clear()
    {
        lock (_lock) _checkpoint = null;
    }
}
