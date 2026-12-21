using System;
using System.Collections.Generic;
using System.Threading;
using VeloxDev.AI.Safety;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.AI.Workflow;

/// <summary>
/// Captures lightweight snapshots of workflow tree state and computes
/// diffs between snapshots, enabling the Agent to track changes with
/// minimal context instead of re-reading the full state each turn.
/// </summary>
public sealed class WorkflowStateTracker(ITreeComponent tree)
{
    private readonly ITreeComponent _tree = tree ?? throw new ArgumentNullException(nameof(tree));
    private readonly object _sync = new();
    private CompactGraph? _stateBaseline;
    private long _stateVersion;

    // 进程内全局单调：两个 tracker 各自从 1 开始时，A 的版本会被 B 误认成自己的基线。
    private static long stateVersionSequence;

    /// <summary>
    /// Returns a versioned compact snapshot of the workflow, or the delta since the version the caller holds.
    /// </summary>
    /// <param name="sinceVersion">
    /// The <c>version</c> a previous call returned. Passing the tracker's last issued version yields a delta;
    /// any other value (including <see langword="null"/>) yields a full snapshot.
    /// </param>
    /// <param name="maxValueChars">
    /// The longest scalar value to inline. Longer values become a <c>{length, hash}</c> descriptor. <c>0</c>
    /// means no cap.
    /// </param>
    /// <param name="compact">
    /// <see langword="true"/> for compact JSON; <see langword="false"/> for an indented document.
    /// </param>
    /// <param name="maxNodes">
    /// The most node rows to return from <paramref name="nodeOffset"/>; <c>0</c> means every remaining node.
    /// </param>
    /// <param name="nodeOffset">
    /// The zero-based node row to start from. A negative value is refused.
    /// </param>
    /// <param name="skeleton">
    /// <see langword="true"/> for a topology-only node list (<c>[id, type]</c>) and link list
    /// (<c>[id, sender, receiver]</c>), with no geometry, slots or properties.
    /// </param>
    /// <returns>The snapshot or delta as JSON text.</returns>
    /// <remarks>
    /// <para>
    /// A diff is only ever computed against a version this tracker issued and still remembers. A caller whose
    /// context was compacted, or that passes a version this tracker never handed out, receives a full snapshot
    /// with <c>status:"full"</c> and a <c>reason</c> instead of a diff against the wrong baseline.
    /// </para>
    /// <para>
    /// A paged or skeleton reply is deliberately not resumable: it carries <c>resumable:false</c>, no version and
    /// does not become the baseline, because the caller has seen only part of the graph. A later delta must start
    /// from a fresh unpaged full reply.
    /// </para>
    /// </remarks>
    /// <param name="permissions">The caller's granted permission bits.</param>
    public string GetWorkflowState(
        long? sinceVersion = null, int maxValueChars = 256, bool compact = true,
        int maxNodes = 0, int nodeOffset = 0, bool skeleton = false,
        AgentPermissions permissions = AgentPermissions.All)
    {
        if (nodeOffset < 0)
            throw new AgentToolException(
                AgentToolErrorCodes.InvalidArgument, "nodeOffset must be 0 or greater.");

        lock (_sync)
        {
            // 每次调用都按当前树重建，模型改完图直接再读即可。
            var current = WorkflowStateProjector.Capture(_tree, permissions);
            VeloxJsonObject result;

            // 分页与骨架都是局部视图：它们不签发版本，也不写入基线——模型只看到了一部分，
            // 不能拿它算增量。旧基线也一并作废，下一次不带 sinceVersion 的完整读会重新建立基线。
            if (skeleton || maxNodes > 0 || nodeOffset > 0)
            {
                _stateBaseline = null;
                result = WorkflowStateProjector.BuildPartial(
                    current, skeleton, maxNodes, nodeOffset, maxValueChars,
                    skeleton ? "skeleton" : "paged");
            }
            else if (sinceVersion is { } baseline && baseline == _stateVersion && _stateBaseline is not null)
            {
                _stateVersion = Interlocked.Increment(ref stateVersionSequence);
                result = WorkflowStateProjector.BuildDiff(
                    _stateBaseline, current, baseline, _stateVersion, maxValueChars);
                _stateBaseline = current;
            }
            else
            {
                string reason;
                if (sinceVersion is null)
                    reason = "initial";
                else if (_stateBaseline is null || sinceVersion.Value > _stateVersion)
                    reason = "unknown";
                else
                    reason = "stale";

                _stateVersion = Interlocked.Increment(ref stateVersionSequence);
                result = WorkflowStateProjector.BuildFull(current, _stateVersion, reason, maxValueChars);
                _stateBaseline = current;
            }

            return result.ToJson(compact ? VeloxJsonFormat.Compact : VeloxJsonFormat.Indented);
        }
    }

    internal static string GetRuntimeId(object component)
    {
        // Convention: every workflow component's Helper provides a stable RuntimeId (the source
        // generator implements IRuntimeIdentifiable on all workflow components). Falling back to
        // GetHashCode would yield a value that is neither stable across runs nor meaningful — so a
        // missing RuntimeId is an error, not something to paper over.
        if (component is IRuntimeIdentifiable identifiable)
            return identifiable.RuntimeId;
        throw new InvalidOperationException(
            $"'{AgentTypeNames.SimpleOf(component)}' does not implement IRuntimeIdentifiable — a stable RuntimeId (declared on every workflow component; the generator emits it) is required.");
    }

    /// <summary>
    /// Captures the scalar and enum properties the context tree records for a component.
    /// </summary>
    /// <remarks>
    /// The member list, their read/write status and their declared types all come from the tree; only the values
    /// are read from the live object, through its generated accessor.
    /// </remarks>
    private static void AppendScalarProps(VeloxJsonObject obj, object target)
    {
        foreach (var property in ScalarProperties(target))
            obj[property.Key] = property.Value is Enum enumeration
                ? enumeration.ToString()
                : property.Value is null ? VeloxJsonValue.Null : VeloxJsonValue.From(property.Value);
    }

    // 紧凑投影与旧快照共用同一份属性抽取，保证两条读路径看到的成员集合一致。
    internal static IEnumerable<KeyValuePair<string, object?>> ScalarProperties(
        object target,
        AgentPermissions permissions = AgentPermissions.All)
    {
        var accessor = AIContextTreeRegistry.FindAccessor(target);
        if (accessor is null) yield break;

        foreach (var member in AIContextDirectory.Shared.MembersAcross(accessor.TypeName, "Properties", permissions))
        {
            if (!member.Has(AIContextFlags.CanRead)) continue;
            if (accessor.MemberType(member.Name) is not { } memberType) continue;
            if (!IsScalarType(memberType) && !memberType.IsEnum) continue;

            object? value;
            try
            {
                value = accessor.TryGet(target, member.Name, out var read) ? read : null;
            }
            catch
            {
                // 读取会抛的成员按「读不到」处理：一个属性不该让整张快照失败。
                continue;
            }

            yield return new KeyValuePair<string, object?>(member.Name, value);
        }
    }

    internal static bool IsScalarType(Type type)
        => type == typeof(string) || type == typeof(int) || type == typeof(double) || type == typeof(bool)
           || type == typeof(long) || type == typeof(float) || type == typeof(decimal);
}
