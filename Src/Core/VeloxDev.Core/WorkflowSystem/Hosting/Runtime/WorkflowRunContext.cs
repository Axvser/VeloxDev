using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem.Transactions;

namespace VeloxDev.WorkflowSystem;

/// <summary>Owns a run-scoped provider together with the context it feeds.</summary>
public sealed class WorkflowRunContext : IDisposable
#if NET8_0_OR_GREATER
    , IAsyncDisposable
#endif
{
    private int disposed;

    internal WorkflowRunContext(RuntimeContext context) => Context = context;

    /// <summary>The context to pass to <see cref="RuntimeEngine.RunAsync(CompiledGraph, IRuntimeContext, CancellationToken, ExecutionCheckpoint?)"/>.</summary>
    public RuntimeContext Context { get; }

    /// <summary>Creates a run context whose run-scoped services are populated from the tree's graph scope.</summary>
    /// <param name="tree">The tree whose graph scope parents the run scope; <c>null</c> creates a context without services.</param>
    /// <returns>The context; disposing it disposes the run scope.</returns>
    public static WorkflowRunContext Create(ITreeComponent? tree = null)
        => new(CreateRuntimeContext(tree));

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        (Context.Services as IDisposable)?.Dispose();
    }

#if NET8_0_OR_GREATER
    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        if (Context.Services is IAsyncDisposable asyncDisposable)
            await asyncDisposable.DisposeAsync().ConfigureAwait(false);
        else
            (Context.Services as IDisposable)?.Dispose();
    }
#endif

    private static RuntimeContext CreateRuntimeContext(ITreeComponent? tree)
    {
        var context = new RuntimeContext();
        var graphHost = tree as IGraphServiceHost ?? tree?.GetHelper() as IGraphServiceHost;
        var graph = graphHost?.Services as IWorkflowServiceScope;
        var scope = WorkflowScopeFactory.TryCreate(WorkflowScopeKind.Runtime, graph);
        if (scope is null) return context;

        context.Services = scope;
        context.SignalPort = Get<IEngineSignalPort>(scope) ?? DefaultEngineSignalPort.Instance;
        context.SignalPublisher = Get<IEngineSignalPublisher>(scope) ?? NoOpEngineSignalPublisher.Instance;
        if (scope.TryGet<IEnumerable<IPipelineObservationSink>>(out var sinks))
            context.ObservationSinks = sinks.ToArray();
        context.ExecutionGate = Get<IExecutionGate>(scope);
        context.Observer = Get<IExecutionObserver>(scope);
        context.RetryPolicy = Get<INodeRetryPolicy>(scope);
        context.ErrorSink = Get<IExecutionErrorSink>(scope);
        context.Compensation = Get<IExecutionCompensation>(scope);
        context.CheckpointStore = Get<IExecutionCheckpointStore>(scope);

        // 2PC 是 opt-in：store 与开启的选项都在 run scope 里才创建协调器；缺一样都保持原来的至少一次行为。
        var transactionOptions = Get<TransactionOptions>(scope);
        var transactionStore = Get<ITransactionStore>(scope);
        if (transactionOptions is { Enabled: true } && transactionStore is not null)
        {
            context.Transactions = new TransactionCoordinator(
                transactionStore, transactionOptions, Get<ITransactionResourceResolver>(scope));
            context.TransactionsEnabled = true;
        }

        // 计划通道的接缝：驱动、执行器、汇合与循环策略都可由 run scope 覆盖；缺省实现由 DI 默认注册提供。
        context.NodeDriver = Get<INodeDriver>(scope) ?? DefaultNodeDriver.Instance;
        context.PlanExecutor = Get<IPlanExecutor>(scope);
        if (context.PlanExecutor is null && Get<IPlanExecutorFactory>(scope) is { } planExecutorFactory)
            context.PlanExecutor = planExecutorFactory.Create(context.NodeDriver);
        context.JoinPolicy = Get<IJoinPolicy>(scope);
        context.LoopPolicy = Get<ILoopPolicy>(scope);

        var options = Get<RuntimeOptions>(scope);
        if (options is not null)
        {
            if (options.MaxParallelBranches is { } max) context.MaxParallelBranches = max;
            if (options.RunTimeout is { } run) context.RunTimeout = run;
            if (options.NodeTimeout is { } node) context.NodeTimeout = node;
            if (options.NodeTimeoutPolicy is { } policy) context.NodeTimeoutPolicy = policy;
            if (options.LogWriter is { } writer) context.LogWriter = writer;
            if (options.MaxRetainedLogs is { } retained) context.MaxRetainedLogs = retained;
            if (options.HostRedirect is { } redirect) context.HostRedirect = redirect;
        }

        if (scope.TryGet<IEnumerable<IRuntimeContextConfigurator>>(out var configurators))
        {
            foreach (var configurator in configurators)
                configurator.Configure(context);
        }

        return context;
    }

    private static T? Get<T>(IWorkflowServiceProvider provider) where T : class
        => provider.TryGet<T>(out var value) ? value : null;
}
