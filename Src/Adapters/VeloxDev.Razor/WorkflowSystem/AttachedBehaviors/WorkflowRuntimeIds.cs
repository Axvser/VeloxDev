using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace VeloxDev.WorkflowSystem.AttachedBehaviors;

/// <summary>
/// Assigns stable, process-lifetime unique ids to workflow components by reference, so Blazor
/// elements can carry a <c>data-*-id</c> attribute that round-trips through JavaScript and
/// resolves back to the same object. The ids are stable across re-renders because the key is the
/// component instance itself (reference equality, held weakly). Public so demo/template link views
/// can stamp their endpoint slots with the same ids the adapter behaviors use for node/slot DOM
/// elements — the zoom JS then re-syncs link curves from those live slots in the collapse frame.
/// </summary>
public static class WorkflowRuntimeIds
{
    private static readonly ConditionalWeakTable<object, string> Ids = new();

    // 反向索引：TryFind 每槽每批调用一次，扫 CWT 是 O(组件总数)。值保持弱引用，
    // 组件被回收后不立刻清理整张表：命中到已死项时摘掉它，并按周期做一次全表清扫。
    private static readonly Dictionary<string, WeakReference<object>> ById = new(StringComparer.Ordinal);
    private static readonly object Sync = new();
    private static int _sweepCounter;

    /// <summary>
    /// Gets the stable id for the specified workflow component, assigning one on first use.
    /// </summary>
    public static string Get(object component)
    {
        if (Ids.TryGetValue(component, out var existing))
        {
            return existing;
        }

        lock (Sync)
        {
            if (Ids.TryGetValue(component, out existing))
            {
                return existing;
            }

            var id = Guid.NewGuid().ToString("N");
            Ids.Add(component, id);
            ById[id] = new WeakReference<object>(component);
            if (++_sweepCounter >= 4096)
            {
                _sweepCounter = 0;
                SweepDeadLocked();
            }

            return id;
        }
    }

    /// <summary>
    /// Attempts to resolve a component back from a previously assigned id.
    /// </summary>
    public static bool TryFind<T>(string? id, out T? value)
        where T : class
    {
        if (string.IsNullOrEmpty(id))
        {
            value = null;
            return false;
        }

        lock (Sync)
        {
            if (!ById.TryGetValue(id, out var weak))
            {
                value = null;
                return false;
            }

            if (!weak.TryGetTarget(out var target))
            {
                ById.Remove(id);
                value = null;
                return false;
            }

            // 类型不匹配不能摘项：同一个 id 会先按节点查、再按插槽查。
            if (target is T typed)
            {
                value = typed;
                return true;
            }

            value = null;
            return false;
        }
    }

    /// <summary>
    /// Enumerates all currently registered ids (used by diagnostics/tests).
    /// </summary>
    public static IEnumerable<KeyValuePair<object, string>> Enumerate()
        => Ids;

    // 一次清扫收集死键再删，避免边遍历边改字典。
    private static void SweepDeadLocked()
    {
        List<string>? dead = null;
        foreach (var pair in ById)
        {
            if (!pair.Value.TryGetTarget(out _))
            {
                (dead ??= []).Add(pair.Key);
            }
        }

        if (dead is null)
        {
            return;
        }

        foreach (var key in dead)
        {
            ById.Remove(key);
        }
    }
}
