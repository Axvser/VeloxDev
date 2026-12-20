using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI.Workflow;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Test.Agent.Workflow;

/// <summary>
/// A snapshot read is a read-modify-write of the baseline. Two callers arriving together must not both
/// build against "no previous snapshot" and both report the full state.
/// </summary>
[TestClass]
public class WorkflowStateTrackerConcurrencyTests
{
    /// <summary>
    /// Both calls are held inside their snapshot build. Exactly one must find no baseline and answer
    /// <c>full</c>; the other must see the baseline the first committed and answer <c>diff</c>.
    /// </summary>
    [TestMethod]
    public async Task ConcurrentChangeReads_SerialiseSoExactlyOneReturnsFull()
    {
        var tree = new BlockingTree();
        var tracker = new WorkflowStateTracker(tree);

        var baseline = System.Text.Json.JsonDocument.Parse(tracker.GetWorkflowState()).RootElement
            .GetProperty("version").GetInt64();
        var first = Task.Run(() => tracker.GetWorkflowState(sinceVersion: baseline));
        var second = Task.Run(() => tracker.GetWorkflowState(sinceVersion: baseline));
        var results = await Task.WhenAll(first, second);

        Assert.AreEqual(1, tree.MaxConcurrent, "snapshot builds must not run against the same baseline at once");

        var statuses = results.Select(StatusOf).ToArray();
        Assert.AreEqual(1, statuses.Count(s => s == "full"), "the stale second read falls back to full");
        Assert.AreEqual(1, statuses.Count(s => s == "diff"), "exactly one read diffs against the baseline");
    }

    private static string? StatusOf(string json)
        => JsonDocument.Parse(json).RootElement.GetProperty("status").GetString();

    // Nodes 的 getter 会短暂留住每个调用方，未加锁的两个读取必然重叠，最大并发便可观测。

    // 空命令，让树桩满足组件接口。
}
