using Microsoft.Extensions.AI;
using System;
using System.ComponentModel;
using System.Linq;
using VeloxDev.AI.Safety;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.AI.Workflow.Functions;

public sealed partial class WorkflowAgentToolkit : IDisposable
{
    // ────────────────────────── Layout ──────────────────────────

    [Description("Runs the tree's registered automatic layout and writes the anchors in one undoable action. Returns the applied/skipped counts, changed count, cost (overlaps, crossings, displacement, measured flag), bounds and diagnostics.")]
    private string ArrangeLayout()
    {
        try
        {
            // 布局算法、默认选项与结果模型归 Core；这里只把调用转过去。
            var result = Tree.Arrange(new WorkflowLayoutOptions());
            var solution = result.Solution;
            var cost = solution.Cost;
            var bounds = cost.Bounds;
            var diagnostics = new VeloxJsonArray();
            foreach (var message in solution.Diagnostics) diagnostics.Add(message);

            return new VeloxJsonObject
            {
                ["status"] = "ok",
                ["applied"] = result.Applied,
                ["appliedCount"] = result.AppliedCount,
                ["skipped"] = result.SkippedCount,
                ["changedCount"] = solution.Placements.Count(static placement => placement.Moved),
                ["totalPlacements"] = solution.Placements.Count,
                ["cost"] = new VeloxJsonObject
                {
                    ["measured"] = cost.CostMeasured,
                    ["overlaps"] = cost.Overlaps,
                    ["overlapArea"] = cost.OverlapArea,
                    ["crossings"] = cost.Crossings,
                    ["crossingsApproximate"] = cost.CrossingsApproximate,
                    ["displacement"] = cost.Displacement,
                    ["maxDisplacement"] = cost.MaxDisplacement,
                },
                ["bounds"] = new VeloxJsonObject
                {
                    ["l"] = bounds.Left,
                    ["t"] = bounds.Top,
                    ["w"] = bounds.Width,
                    ["h"] = bounds.Height,
                },
                ["diagnostics"] = diagnostics,
            }.ToJson();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Error($"Layout failed: {ex.Message}");
        }
    }
}
