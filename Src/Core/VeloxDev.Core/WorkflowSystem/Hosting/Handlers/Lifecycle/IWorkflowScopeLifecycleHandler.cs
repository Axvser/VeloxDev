using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>
/// Graph-scoped lifecycle handler shared by every component helper. Registering it replaces the old
/// <c>ITreeBehavior</c> / <c>ISlotBehavior</c> / <c>ILinkBehavior</c> install hooks.
/// </summary>
public interface IWorkflowScopeLifecycleHandler
{
    /// <summary>Called after the helper is installed.</summary>
    void Installed(IWorkflowComponent component);

    /// <summary>Called before the helper is uninstalled.</summary>
    void Uninstalling(IWorkflowComponent component);

    /// <summary>Called before the component closes.</summary>
    void Closing(IWorkflowComponent component);

    /// <summary>Closes the component; call <paramref name="next"/> to continue.</summary>
    Task CloseAsync(IWorkflowComponent component, Func<Task> next);

    /// <summary>Called after the component has closed.</summary>
    void Closed(IWorkflowComponent component);
}
