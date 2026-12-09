using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Continues an asynchronous node signal down the scope handler chain.</summary>
public delegate Task NodeAsyncNext(
    INodeComponent node, object? parameter, CancellationToken cancellationToken);
