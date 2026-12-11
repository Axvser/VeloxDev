using System;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>The arguments of one <see cref="IPlanCompiler.CompileAsync"/> call.</summary>
/// <param name="Node">The node the compilation starts from.</param>
/// <param name="Role">Whether <paramref name="Node"/> is the root or the result terminal.</param>
/// <param name="Options">The plan-compilation options.</param>
/// <param name="RouteKeyResolver">Overrides the compile-time route key query.</param>
/// <param name="ConfigureContext">Called on every <see cref="CompileContext"/> before the compiler uses it.</param>
public readonly record struct CompilePlanRequest(
    INodeComponent Node,
    CompileRole Role,
    WorkflowCompileOptions Options,
    Func<INodeComponent, Task<object?>>? RouteKeyResolver = null,
    Action<CompileContext>? ConfigureContext = null);
