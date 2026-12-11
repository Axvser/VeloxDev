using System;
using System.Collections.ObjectModel;
using System.Linq;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// The plan compiler's shared environment: compile services, signal port, observation sinks and the diagnostic
/// collector. The public entry point is <see cref="IPlanCompiler.CompileAsync"/> (see
/// <c>CompilerViewModel.Plan.cs</c>); every mode, including PNFJ, is emitted as one <see cref="GraphPlan"/>.
/// </summary>
public sealed partial class CompilerViewModel
{
    private IWorkflowServiceProvider? compileServices;
    private Func<INodeComponent, Task<object?>>? compileTimeRouteKeyResolver;
    private Action<CompileContext>? compileContextConfigurator;
    private IEngineSignalPort signalPort = DefaultEngineSignalPort.Instance;
    private IEngineSignalPublisher signalPublisher = NoOpEngineSignalPublisher.Instance;
    private CompileSignalPublisher? compilePublisher;
    private IReadOnlyList<IPipelineObservationSink> observationSinks = [];

    [VeloxProperty] private ObservableCollection<CompiledGraph> _graphs = [];

    /// <summary>The most recent compilation result, kept for hosts that bind the compile output.</summary>
    /// <remarks>The plan pipeline no longer populates this itself; a host that wants the result keeps it with
    /// <see cref="ReplaceGraphs"/> after calling <c>WorkflowEngine.CompileAsync</c>.</remarks>
    public void ReplaceGraphs(IEnumerable<CompiledGraph> graphs)
    {
        _graphs.Clear();
        if (graphs is null) return;
        foreach (var graph in graphs) _graphs.Add(graph);
    }

    private EngineSignalContext CreateSignalContext(
        IEngineSignal signal, INodeComponent node, CompileContext? compile)
        => new(signal, node, compile, compile, null, null, signalPublisher);

    // 信号优先，旧接口只是迁移期的 fallback。
    private async Task<bool> ValidateEdgeAsync(
        INodeComponent node,
        ISlotComponent sender,
        ISlotComponent receiver,
        CompileContext compile,
        CancellationToken ct)
    {
        var signal = new CompileValidateEdgeSignal(sender, receiver);
        var response = await signalPort
            .SendAsync(node, signal, CreateSignalContext(signal, node, compile), ct)
            .ConfigureAwait(false);

        // 没有 handler / NotHandled ⇒ 默认允许。
        return response.Handled ? response.Value : true;
    }

    // 观察是诊断：fire-and-forget，异常吞掉，不改变编译结果。
    private void Observe(
        INodeComponent node,
        PipelineObservationKind kind,
        CompileContext? compile,
        object? value = null,
        WorkflowDiagnostic? diagnostic = null,
        string? message = null)
    {
        var observation = new PipelineObservation(
            kind,
            EngineSignalPhase.Compile,
            0,
            DateTimeOffset.UtcNow,
            node,
            compile,
            null,
            diagnostic,
            null,
            value,
            message);

        // fire-and-forget 会在编译返回之后才跑；端口、publisher、sink 必须在调用点捕获。
        _ = ObserveAsync(
            node, observation, compile, signalPort, observationSinks, signalPublisher);
    }

    private static async Task ObserveAsync(
        INodeComponent node,
        PipelineObservation observation,
        CompileContext? compile,
        IEngineSignalPort port,
        IReadOnlyList<IPipelineObservationSink> sinks,
        IEngineSignalPublisher publisher)
    {
        try
        {
            var signal = new PipelineObservedSignal(observation);
            var context = new EngineSignalContext(
                signal, node, compile, compile, null, observation, publisher);
            await port
                .SendObservationAsync(node, observation, context, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch
        {
            // 观察是诊断，不得改变编译。
        }

        foreach (var sink in sinks)
        {
            try
            {
                await sink.OnObservedAsync(observation, CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // 一个 sink 的 bug 不影响编译或其它 sink。
            }
        }
    }

    private void ThrowIfCompileDiagnosticsFailed()
    {
        var errors = compilePublisher?.Diagnostics
            .Where(d => d.Level == WorkflowDiagnosticLevel.Error)
            .Select(d => new WorkflowCompilationError(d.Code, d.Message, d.Node, d.Exception))
            .ToArray();

        if (errors is { Length: > 0 })
            throw new WorkflowCompilationException(errors);
    }

    private sealed class CompileSignalPublisher : IEngineSignalPublisher
    {
        public List<WorkflowDiagnostic> Diagnostics { get; } = [];

        public Task PublishAsync(IEngineSignalSource signal, CancellationToken ct)
        {
            if (signal is CompileDiagnosticSignal diagnostic)
                Diagnostics.Add(diagnostic.Diagnostic);

            return Task.CompletedTask;
        }
    }
}
