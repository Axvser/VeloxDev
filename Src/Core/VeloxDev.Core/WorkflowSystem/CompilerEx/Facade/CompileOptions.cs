using System;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>Compiler tuning values for <see cref="WorkflowEngine.CompileAsync(ITreeComponent, CompileOptions?, System.Threading.CancellationToken)"/>.</summary>
public sealed record CompileOptions
{
    /// <summary>The compilation role; defaults to <see cref="CompileRole.Root"/>.</summary>
    public CompileRole Role { get; init; } = CompileRole.Root;

    /// <summary>
    /// Overrides the compile-time route key query. The default sends <c>CompileResolveRouteKey</c> to the node,
    /// which keeps dynamic routers dynamic.
    /// </summary>
    public Func<INodeComponent, Task<object?>>? RouteKeyResolver { get; init; }

    /// <summary>Called on every <see cref="CompileContext"/> before it is handed to a node or edge gate.</summary>
    public Action<CompileContext>? ConfigureContext { get; init; }
}
