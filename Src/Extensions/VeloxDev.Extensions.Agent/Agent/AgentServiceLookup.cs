using System;
using System.Collections.Generic;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.AI;

// Agent 侧的可选 seam 一律从树绑定的 graph scope 解析：未绑定容器时返回空，退回 scope 的显式配置。
internal static class AgentServiceLookup
{
    internal static IWorkflowServiceProvider? For(ITreeComponent? tree)
    {
        if (tree is null) return null;

        // 与 WorkflowBindingResolver.HostOf 同一条回退：树自己可以是 graph host，生成树则由 Helper 承担。
        var host = tree as IGraphServiceHost ?? tree.GetHelper() as IGraphServiceHost;
        return host?.Services;
    }

    internal static T? Get<T>(ITreeComponent? tree) where T : class
    {
        var provider = For(tree);
        if (provider is null) return null;

        try
        {
            return provider.TryGet<T>(out var value) ? value : null;
        }
        catch (InvalidOperationException)
        {
            // 门禁拒绝按未注册处理，与容器 Helper 的既有做法一致。
            return null;
        }
    }

    internal static IReadOnlyList<T> All<T>(ITreeComponent? tree) where T : class
    {
        var provider = For(tree);
        if (provider is null) return Array.Empty<T>();

        try
        {
            if (!provider.TryGet<IEnumerable<T>>(out var values) || values is null)
                return Array.Empty<T>();

            if (values is IReadOnlyList<T> list) return list;

            var copy = new List<T>();
            foreach (var value in values) copy.Add(value);
            return copy.Count == 0 ? Array.Empty<T>() : copy;
        }
        catch (InvalidOperationException)
        {
            return Array.Empty<T>();
        }
    }
}
