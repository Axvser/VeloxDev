using System.Collections.Generic;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 通用执行器映射 JoinPolicyKind 用的内置汇合策略。
// 全部无状态：到达/死亡位图与已收值就是全部输入，可跨运行共享。
// 死边 = 源节点完成却没投递到本汇合（未选中的条件分支、被跳过的节点、被抑制的回边）。
// WaitAll 把死边当作「声明的输入永远到不了」并报 Deadlock；WaitAllActive 视其为未激活、直接忽略。
internal static class JoinPolicies
{
    public static IJoinPolicy Single { get; } = new SingleJoinPolicy();

    public static IJoinPolicy WaitAll { get; } = new WaitAllJoinPolicy(strict: true);

    public static IJoinPolicy WaitAllActive { get; } = new WaitAllActiveJoinPolicy();

    public static IJoinPolicy WaitAny { get; } = new WaitAnyJoinPolicy();

    public static IJoinPolicy For(JoinPolicyKind kind) => kind switch
    {
        JoinPolicyKind.WaitAll => WaitAll,
        JoinPolicyKind.WaitAllActive => WaitAllActive,
        JoinPolicyKind.WaitAny => WaitAny,
        _ => Single,
    };

    internal static bool IsSet(ulong[] mask, int index)
        => mask is not null && (uint)index < (uint)(mask.Length * 64) && (mask[index >> 6] & (1UL << (index & 63))) != 0;

    private sealed class SingleJoinPolicy : IJoinPolicy
    {
        public JoinDecision Decide(in JoinContext context)
        {
            var incoming = context.Incoming;
            if (incoming.Count == 0) return new JoinDecision(JoinOutcome.Ready, []);

            if (IsSet(context.DeadMask, 0))
                return new JoinDecision(JoinOutcome.Skip, null, "the only input is inactive");

            return IsSet(context.ArrivedMask, 0)
                ? new JoinDecision(JoinOutcome.Ready, [incoming[0].Id])
                : new JoinDecision(JoinOutcome.Wait);
        }
    }

    private sealed class WaitAllJoinPolicy(bool strict) : IJoinPolicy
    {
        public JoinDecision Decide(in JoinContext context)
        {
            var incoming = context.Incoming;
            var ids = new List<int>(incoming.Count);
            var anyDead = false;

            for (var i = 0; i < incoming.Count; i++)
            {
                if (IsSet(context.DeadMask, i))
                {
                    anyDead = true;
                    continue;
                }

                if (IsSet(context.ArrivedMask, i))
                {
                    ids.Add(incoming[i].Id);
                    continue;
                }

                return new JoinDecision(JoinOutcome.Wait);
            }

            if (anyDead)
            {
                return strict
                    ? new JoinDecision(JoinOutcome.Deadlock, null, "a declared input can never arrive")
                    : new JoinDecision(JoinOutcome.Skip, null, "a declared input is inactive");
            }

            return new JoinDecision(JoinOutcome.Ready, ids);
        }
    }

    private sealed class WaitAllActiveJoinPolicy : IJoinPolicy
    {
        public JoinDecision Decide(in JoinContext context)
        {
            var incoming = context.Incoming;
            var ids = new List<int>(incoming.Count);

            for (var i = 0; i < incoming.Count; i++)
            {
                if (IsSet(context.ArrivedMask, i))
                {
                    ids.Add(incoming[i].Id);
                    continue;
                }

                if (IsSet(context.DeadMask, i))
                    continue;   // 本 token 未激活，不阻塞

                return new JoinDecision(JoinOutcome.Wait);
            }

            return ids.Count == 0
                ? new JoinDecision(JoinOutcome.Skip, null, "every input is inactive")
                : new JoinDecision(JoinOutcome.Ready, ids);
        }
    }

    private sealed class WaitAnyJoinPolicy : IJoinPolicy
    {
        public JoinDecision Decide(in JoinContext context)
        {
            var incoming = context.Incoming;
            var anyPending = false;

            for (var i = 0; i < incoming.Count; i++)
            {
                if (IsSet(context.ArrivedMask, i))
                    return new JoinDecision(JoinOutcome.Ready, [incoming[i].Id], "first arrival wins");

                if (!IsSet(context.DeadMask, i)) anyPending = true;
            }

            return anyPending
                ? new JoinDecision(JoinOutcome.Wait)
                : new JoinDecision(JoinOutcome.Skip, null, "every input is inactive");
        }
    }
}
