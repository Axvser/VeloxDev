using System.Threading;

namespace VeloxDev.WorkflowSystem;

/// <summary>Exposes the host synchronization context a workflow component was installed under.</summary>
public interface IWorkflowHostContext
{
    /// <summary>The installing host's <see cref="SynchronizationContext"/>, or <see langword="null"/> when none was captured.</summary>
    SynchronizationContext? HostContext { get; }
}
