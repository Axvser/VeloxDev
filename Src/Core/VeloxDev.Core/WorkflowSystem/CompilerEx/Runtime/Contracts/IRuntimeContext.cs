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
