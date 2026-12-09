using System;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.DependencyInjection;

/// <summary>Compiler tuning values for <see cref="WorkflowApp.Compile(ITreeComponent, WorkflowCompileOptions?)"/>.</summary>
public sealed record WorkflowCompileOptions
{
    /// <summary>The compilation role; defaults to <see cref="CompileRole.Root"/>.</summary>
    public CompileRole Role { get; init; } = CompileRole.Root;

    /// <summary>
    /// The entry node. When omitted, <see cref="WorkflowApp.Compile(ITreeComponent, WorkflowCompileOptions?)"/>
    /// uses the tree's unique <see cref="WorkflowEntryAttribute"/> node.
    /// </summary>
    public INodeComponent? Entry { get; init; }

    /// <summary>
    /// Overrides the compile-time route key query. The default asks the router with a <c>null</c> payload, which
    /// keeps dynamic routers dynamic.
    /// </summary>
    public Func<ICompileTimeRouter, Task<object?>>? RouteKeyResolver { get; init; }

    /// <summary>Called on every <see cref="CompileContext"/> before it is handed to a node or edge gate.</summary>
    public Action<CompileContext>? ConfigureContext { get; init; }
}
