using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Continues a node's access signal down the scope handler chain.</summary>
public delegate Task<bool> NodeAccessNext(
    INodeComponent node, IAccessContext context, CancellationToken cancellationToken);
