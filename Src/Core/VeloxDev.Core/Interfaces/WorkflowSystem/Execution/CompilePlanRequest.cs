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
    Action<CompileContext>? ConfigureContext = null)
{
    // 编译钩子只有这一条优先级：seam 上的显式值胜过选项；门面与拓扑请求传的都是已解析值。
    internal (Func<INodeComponent, Task<object?>>? RouteKeyResolver, Action<CompileContext>? ConfigureContext) ResolveHooks()
    {
        var options = Options ?? new WorkflowCompileOptions();
        return (RouteKeyResolver ?? options.RouteKeyResolver, ConfigureContext ?? options.ConfigureContext);
    }
}
