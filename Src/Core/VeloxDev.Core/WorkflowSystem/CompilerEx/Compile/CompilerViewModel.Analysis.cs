using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// P0 前置校验：结构化编译器只有 PNFJ 一种表达能力，所以先用分析器证明形状，
// 不成立就带出具体边名抛错。代价是每趟 Root 编译多一次 O(V+E) 的只读信号遍历
// （ProvideRouterContext / CompileResolveRouteKey / CompileValidateEdge）；无分叉的链在 PNFJ 解析器里直接通过，
// 有环图在 SCC 处即返回，支配树分析只在「无环且有分叉」时发生。它不写任何编译身份，
// 也不改变被接受图的产物。Terminal 角色不在此调用，以保留既有的漏斗错误契约。
public sealed partial class CompilerViewModel
{
    private async Task ValidatePnfjShapeAsync(INodeComponent start, CancellationToken ct)
    {
        var topology = await ResolveTopologyBuilder().BuildAsync(
            new GraphTopologyRequest(
                new[] { start },
                new GraphTopologyOptions(),
                RestrictTo: null,
                RouteKeyResolver: compileTimeRouteKeyResolver,
                ConfigureContext: compileContextConfigurator,
                SignalPort: signalPort,
                Services: compileServices),
            ct).ConfigureAwait(false);

        var analysis = ResolveAnalyzer().Analyze(
            topology, new CompilePlanOptions { RequestedMode = GraphMode.Pnfj });

        if (!analysis.HasErrors) return;

        var errors = new List<WorkflowCompilationError>();
        foreach (var diagnostic in analysis.Diagnostics)
        {
            if (diagnostic.Level != WorkflowDiagnosticLevel.Error) continue;
            errors.Add(new WorkflowCompilationError(diagnostic.Code, diagnostic.Message, diagnostic.Node));
        }

        throw new WorkflowCompilationException(errors);
    }
}
