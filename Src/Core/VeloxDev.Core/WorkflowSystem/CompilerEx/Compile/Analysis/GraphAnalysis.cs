using System.Collections.Generic;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 一次形状分析的结果：检测到的模式 / 形状、SCC 与诊断。
// Mode 是检测出的最小可执行类别；RequestedMode 只决定要不要把不匹配记成错误。
internal sealed class GraphAnalysis
{
    public GraphAnalysis(
        GraphTopology topology,
        GraphMode mode,
        GraphShape shape,
        IReadOnlyList<StronglyConnectedComponent> components,
        IReadOnlyList<PlanDiagnostic> diagnostics)
    {
        Topology = topology;
        Mode = mode;
        Shape = shape;
        Components = components;
        Diagnostics = diagnostics;
    }

    public GraphTopology Topology { get; }

    public GraphMode Mode { get; }

    public GraphShape Shape { get; }

    public IReadOnlyList<StronglyConnectedComponent> Components { get; }

    public IReadOnlyList<PlanDiagnostic> Diagnostics { get; }

    public bool HasErrors
    {
        get
        {
            foreach (var diagnostic in Diagnostics)
                if (diagnostic.Level == WorkflowDiagnosticLevel.Error) return true;
            return false;
        }
    }
}
