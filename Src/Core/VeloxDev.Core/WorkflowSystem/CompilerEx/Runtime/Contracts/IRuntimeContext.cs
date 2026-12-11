using System.Collections.ObjectModel;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;


/// <summary>
/// One runtime execution session, composed from the state a node actually reads. The engine passes this object
/// directly to <see cref="INodeHelper.ReceiveAsync"/> as the task context; the inherited <see cref="ITaskContext.Input"/>
/// carries each node's delivery.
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
