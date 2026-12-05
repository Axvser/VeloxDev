using System.Collections.ObjectModel;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// One runtime execution session, composed from the state a node actually reads. The engine passes this object
/// directly to <see cref="INodeHelper.ReceiveAsync"/> as the task context.
/// </summary>
public interface IRuntimeContext :
    ITaskContext,
    IRunIdentity,
    IRunProgress,
    IRunLog,
    IDataflowContext,
    ISharedVariables,
    IRedirectState
{
}

/// <summary>Stable identity of one run session.</summary>
public interface IRunIdentity
{
    /// <summary>Unique identifier of this run session.</summary>
    Guid Uid { get; set; }

    /// <summary>The run this session belongs to, or <see langword="null"/> before the engine assigns one.</summary>
    string? RunId { get; set; }

    /// <summary>Next execution sequence number (auto-incremented where the implementation supports it).</summary>
    int Sequence { get; set; }
}

/// <summary>Where the run currently is, and how it ended.</summary>
public interface IRunProgress
{
    /// <summary>Whether a run is in progress.</summary>
    bool IsRunning { get; set; }

    /// <summary>Index of the current node within its chain.</summary>
    int NodeIndex { get; set; }

    /// <summary>The CompileSegment currently executing.</summary>
    CompileSegment? CurrentEntry { get; set; }

    /// <summary>Current branch key.</summary>
    object? BranchKey { get; set; }

    /// <summary>Optional target node a result/terminal run tracks.</summary>
    INodeComponent? Target { get; set; }

    /// <summary>Whether <see cref="Target"/> was actually driven during this run.</summary>
    bool TargetReached { get; set; }

    /// <summary>How the run ended; <see cref="RunOutcome.Unknown"/> until it ends.</summary>
    RunOutcome Outcome { get; set; }
}

/// <summary>The run's log surface and the node-facing report methods.</summary>
public interface IRunLog
{
    /// <summary>Runtime logs (with sequence prefixes).</summary>
    ObservableCollection<string> Logs { get; set; }

    /// <summary>Pushes a plain log line (with a sequence prefix).</summary>
    void Log(string entry);

    /// <summary>Pushes a warning line; the run continues with the node's returned value.</summary>
    void Warn(string message);

    /// <summary>Pushes an error line and stops the drive unless a redirect contract places the run.</summary>
    void Error(string message);

    /// <summary><see cref="Warn"/> plus the host's record.</summary>
    Task WarnAsync(string message);

    /// <summary><see cref="Error"/> plus the host's record.</summary>
    Task ErrorAsync(string message);
}

/// <summary>The chained payload and the output registry used by join points.</summary>
public interface IDataflowContext
{
    /// <summary>Registers a node's output for this run (a failed drive registers <see langword="null"/>).</summary>
    void RegisterOutput(INodeComponent node, object? value);

    /// <summary>Clears the output registry at the start of each run.</summary>
    void ResetOutputs();

    /// <summary>Collects the outputs of a group of input nodes into a read-only dictionary.</summary>
    IReadOnlyDictionary<INodeComponent, object?> CollectGroupedInputs(IEnumerable<INodeComponent> inputNodes);
}

/// <summary>The run-wide blackboard readable and writable by nodes, the engine and the UI.</summary>
public interface ISharedVariables
{
    /// <summary>Writes a shared variable (ignored when the key is empty).</summary>
    void Set(string key, object? value);

    /// <summary>Reads a shared variable.</summary>
    bool TryGet(string key, out object? value);
}

/// <summary>The redirect and terminal-state flags owned by the current drive.</summary>
public interface IRedirectState
{
    /// <summary>Whether this drive reported a warning or an error.</summary>
    bool RedirectRequested { get; set; }

    /// <summary>Whether the flow ended early with an error that no redirect contract could place.</summary>
    bool EndedWithError { get; set; }

    /// <summary>The engine-requested redirect target Order for the next pass.</summary>
    int? PendingRedirectTarget { get; set; }

    /// <summary>The re-run target Order of the current pass.</summary>
    int? ActiveRedirectTarget { get; set; }
}
