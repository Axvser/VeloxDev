using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Continues a node's receive signal down the scope handler chain.</summary>
public delegate Task<object?> NodeReceiveNext(
    INodeComponent node, ITaskContext context, CancellationToken cancellationToken);
