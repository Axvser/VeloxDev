using System.Collections.Generic;
using System.Text;

namespace VeloxDev.Generators.Writers
{
    // 生成 IEngineSignalHandler 的根/派生实现。根写 virtual，派生写 override，partial 都是私有的可选实现。
    internal static class SignalHandlerWriter
    {
        private const string Ns = "global::VeloxDev.WorkflowSystem";
        private const string TaskType = "global::System.Threading.Tasks.Task";
        private const string TokenType = "global::System.Threading.CancellationToken";

        private static readonly (string Partial, string Signal, string Result)[] ResultSignals =
        [
            ("OnProvideRouterContext", "ProvideRouterContextSignal", $"{Ns}.RouteTable?"),
            ("OnCompileResolveRouteKey", "CompileResolveRouteKeySignal", "object?"),
            ("OnCompileValidateEdge", "CompileValidateEdgeSignal", "bool"),
            ("OnReceive", "ReceiveSignal", "object?"),
            ("OnRuntimeResolveRouteKey", "RuntimeResolveRouteKeySignal", "object?"),
            ("OnRuntimeValidateEdge", "RuntimeValidateEdgeSignal", "bool"),
            ("OnResolveRedirect", "ResolveRedirectSignal", $"{Ns}.INodeComponent?"),
            ("OnProvideJoinPolicy", "ProvideJoinPolicySignal", $"{Ns}.JoinPolicyKind?"),
            ("OnProvideLoopPolicy", "ProvideLoopPolicySignal", $"{Ns}.LoopPolicyOptions?"),
        ];

        // 只有主体是组件、且组件能据此行动的观察才生成 partial；DI-only 的 kind 在这里没有名字。
        private static readonly string[] ComponentObservations =
        [
            "NodeCompiled",
            "NodeCompileSkipped",
            "NodeJoinRegistered",
            "RouteKeyResolved",
            "BranchCompiled",
            "EdgePruned",
            "EntryPointRegistered",
            "EntryPointOpened",
            "EntryPointClosed",
            "BranchStarting",
            "BranchStarted",
            "BranchCompleted",
            "BranchSkipped",
            "ParallelGroupStarting",
            "ParallelGroupStarted",
            "ParallelGroupCompleted",
            "ParallelGroupFailed",
            "NodeStarted",
            "NodeSucceeded",
            "NodeFailed",
            "NodeRetried",
            "NodeSkipped",
            "NodeTimedOut",
            "NodeCancelled",
            "NodeInputAggregated",
            "NodeStatusChanged",
            "NodeTargetReached",
            "NodeCompensating",
            "NodeCompensated",
            "NodeCompensationFailed",
            "DagNodeReady",
            "DagJoinSatisfied",
            "DagNodeSkipped",
            "DagLoopIterationStarted",
            "DagLoopIterationCompleted",
            "RedirectAccepted",
            "RedirectRejected",
            "RedirectLimitExceeded",
        ];

        internal static string Generate(bool isDerived)
        {
            var sb = new StringBuilder();
            if (isDerived) AppendDerivedMethod(sb);
            else AppendRootMethod(sb);
            AppendPartials(sb);
            return sb.ToString();
        }

        private static void AppendRootMethod(StringBuilder sb)
        {
            sb.AppendLine($$"""
                    public virtual async {{TaskType}}<{{Ns}}.EngineSignalResult> HandleEngineSignalAsync(
                        {{Ns}}.EngineSignalContext context,
                        {{TokenType}} cancellationToken)
                    {
                        switch (context.Signal)
                        {
            """);
            AppendObservationCase(sb, isDerived: false);
            foreach (var signal in ResultSignals)
                AppendResultCase(sb, signal, isDerived: false);
            sb.AppendLine($$"""
                            default:
                                return {{Ns}}.EngineSignalResult.NotHandled;
                        }
                    }
            """);
        }

        private static void AppendDerivedMethod(StringBuilder sb)
        {
            sb.AppendLine($$"""
                    public override async {{TaskType}}<{{Ns}}.EngineSignalResult> HandleEngineSignalAsync(
                        {{Ns}}.EngineSignalContext context,
                        {{TokenType}} cancellationToken)
                    {
                        var baseResult = await base.HandleEngineSignalAsync(context, cancellationToken)
                            .ConfigureAwait(false);

                        switch (context.Signal)
                        {
            """);
            AppendObservationCase(sb, isDerived: true);
            foreach (var signal in ResultSignals)
                AppendResultCase(sb, signal, isDerived: true);
            sb.AppendLine($$"""
                            default:
                                return baseResult;
                        }
                    }
            """);
        }

        private static void AppendObservationCase(StringBuilder sb, bool isDerived)
        {
            var inner = new StringBuilder();
            foreach (var kind in ComponentObservations)
            {
                inner.AppendLine($"                        case {Ns}.PipelineObservationKind.{kind}:");
                inner.AppendLine($"                            On{kind}(observed.Observation);");
                inner.AppendLine("                            break;");
            }

            var tail = isDerived ? "return baseResult;" : $"return {Ns}.EngineSignalResult.Ok();";

            sb.AppendLine($$"""
                            case {{Ns}}.PipelineObservedSignal observed:
                                OnPipelineObserved(observed.Observation);
                                switch (observed.Observation.Kind)
                                {
            {{inner.ToString().TrimEnd()}}
                                }
                                {{tail}}
            """);
        }

        private static void AppendResultCase(
            StringBuilder sb, (string Partial, string Signal, string Result) signal, bool isDerived)
        {
            var resultType = $"{Ns}.AsyncSignalResult<{signal.Result}>";
            var complete = isDerived
                ? $$"""
                                if (result.Handled)
                                    return await {{Ns}}.AsyncSignalResultExtensions
                                        .CompleteAsync(result).ConfigureAwait(false);
                                return baseResult;
                """
                : $$"""
                                return await {{Ns}}.AsyncSignalResultExtensions
                                    .CompleteAsync(result).ConfigureAwait(false);
                """;

            sb.AppendLine($$"""
                            case {{Ns}}.{{signal.Signal}}:
                            {
                                {{resultType}} result = default;
                                {{signal.Partial}}(context, cancellationToken, ref result);
            {{complete.TrimEnd()}}
                            }
            """);
        }

        private static void AppendPartials(StringBuilder sb)
        {
            sb.AppendLine($"        partial void OnPipelineObserved({Ns}.PipelineObservation observation);");
            foreach (var kind in ComponentObservations)
                sb.AppendLine($"        partial void On{kind}({Ns}.PipelineObservation observation);");

            foreach (var signal in ResultSignals)
            {
                sb.AppendLine($$"""
                            partial void {{signal.Partial}}(
                                {{Ns}}.EngineSignalContext context,
                                {{TokenType}} cancellationToken,
                                ref {{Ns}}.AsyncSignalResult<{{signal.Result}}> result);
                """);
            }
        }
    }
}
