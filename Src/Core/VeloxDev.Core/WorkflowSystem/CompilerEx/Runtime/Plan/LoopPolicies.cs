using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 没有运行期 ILoopPolicy 覆盖时使用的内置循环策略。
// While/DoWhile 到达上限即失败：上限到了说明守卫从未生效，是图的 bug 而不是正常退出。
// FixedCount 到数正常退出；TokenUntilEmpty 回边不再产出即退出。回边活性就是常规守卫。
internal static class LoopPolicies
{
    public static ILoopPolicy Default { get; } = new MaxIterationsLoopPolicy();

    // 节点自由模式入口在运行期给出的策略覆盖：按它自己的上限与终止方式判定。
    public static ILoopPolicy For(LoopPolicyOptions options) => new OptionsLoopPolicy(options);

    public static LoopDecision Decide(
        LoopRegion region,
        int iteration,
        bool backEdgeActive,
        ILoopPolicy? overridePolicy,
        WorkflowToken token)
    {
        if (!backEdgeActive)
            return new LoopDecision(LoopDecisionKind.Exit, "the back edge is inactive");

        if (overridePolicy is not null)
            return overridePolicy.Decide(new LoopContext(region, token, iteration, backEdgeActive));

        return Default.Decide(new LoopContext(region, token, iteration, backEdgeActive));
    }

    private sealed class OptionsLoopPolicy(LoopPolicyOptions options) : ILoopPolicy
    {
        public LoopDecision Decide(in LoopContext context)
        {
            if (!context.BackEdgeActive)
                return new LoopDecision(LoopDecisionKind.Exit, "the back edge is inactive");

            // 0 = 用编译期写进区域的默认上限；选项自带正数才覆盖它。
            var cap = options.MaxIterations > 0 ? options.MaxIterations : context.Region.MaxIterations;
            var atCap = cap > 0 && context.Iteration + 1 >= cap;
            return options.Kind switch
            {
                LoopPolicyKind.FixedCount => atCap
                    ? new LoopDecision(LoopDecisionKind.Exit, "the fixed iteration count was reached")
                    : new LoopDecision(LoopDecisionKind.Continue),
                LoopPolicyKind.TokenUntilEmpty => atCap
                    ? new LoopDecision(LoopDecisionKind.Fail, "the token iteration cap was reached")
                    : new LoopDecision(LoopDecisionKind.Continue),
                _ => atCap
                    ? new LoopDecision(
                        options.StrictIterationLimit ? LoopDecisionKind.Fail : LoopDecisionKind.Exit,
                        "the loop iteration cap was reached")
                    : new LoopDecision(LoopDecisionKind.Continue),
            };
        }
    }

    private sealed class MaxIterationsLoopPolicy : ILoopPolicy
    {
        public LoopDecision Decide(in LoopContext context)
        {
            if (!context.BackEdgeActive)
                return new LoopDecision(LoopDecisionKind.Exit, "the back edge is inactive");

            var region = context.Region;
            var next = context.Iteration + 1;
            var atCap = region.MaxIterations > 0 && next >= region.MaxIterations;

            if (region.Policy == LoopPolicyKind.FixedCount)
            {
                return atCap
                    ? new LoopDecision(LoopDecisionKind.Exit, "the fixed iteration count was reached")
                    : new LoopDecision(LoopDecisionKind.Continue);
            }

            if (region.Policy == LoopPolicyKind.TokenUntilEmpty)
            {
                return atCap
                    ? new LoopDecision(LoopDecisionKind.Fail, "the token iteration cap was reached")
                    : new LoopDecision(LoopDecisionKind.Continue);
            }

            return atCap
                ? new LoopDecision(LoopDecisionKind.Fail, "the loop iteration cap was reached")
                : new LoopDecision(LoopDecisionKind.Continue);
        }
    }
}
