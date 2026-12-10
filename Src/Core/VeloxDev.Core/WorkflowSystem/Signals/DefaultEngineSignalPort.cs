using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;

/// <summary>The default signal port: dispatch to <see cref="IEngineSignalHandler"/> and validate the response.</summary>
/// <remarks>
/// A component that does not implement <see cref="IEngineSignalHandler"/> reports
/// <see cref="EngineSignalResult.NotHandled"/>; the pipeline's compatibility fallback decides what to do next.
/// </remarks>
public sealed class DefaultEngineSignalPort : IEngineSignalPort
{
    /// <summary>The shared instance.</summary>
    public static DefaultEngineSignalPort Instance { get; } = new();

    private DefaultEngineSignalPort()
    {
    }

    /// <inheritdoc />
    public async Task<EngineSignalResponse<TResult>> SendAsync<TResult>(
        INodeComponent node,
        IEngineSignal<TResult> signal,
        EngineSignalContext context,
        CancellationToken cancellationToken)
    {
        if (node is not IEngineSignalHandler handler)
            return new EngineSignalResponse<TResult>(false, default, null);

        var response = await handler.HandleEngineSignalAsync(context, cancellationToken)
            .ConfigureAwait(false);

        if (!response.Handled)
            return new EngineSignalResponse<TResult>(false, default, response.Diagnostic);

        // null 是引用/可空结果的合法值（例如 ResolveRedirect 的「不回退」）；值类型仍要求类型匹配。
        if (response.Value is null && default(TResult) is null)
            return new EngineSignalResponse<TResult>(true, default, response.Diagnostic);

        if (response.Value is TResult typed)
            return new EngineSignalResponse<TResult>(true, typed, response.Diagnostic);

        return new EngineSignalResponse<TResult>(false, default, new WorkflowDiagnostic(
            WorkflowDiagnosticLevel.Error,
            "SignalProtocolViolation",
            $"Signal '{signal.Kind}' returned '{response.Value?.GetType().Name ?? "null"}', " +
            $"expected '{typeof(TResult).Name}'.",
            node,
            signal.Kind));
    }

    /// <inheritdoc />
    public async Task SendObservationAsync(
        INodeComponent node,
        PipelineObservation observation,
        EngineSignalContext context,
        CancellationToken cancellationToken)
    {
        if (node is not IEngineSignalHandler handler)
            return;

        var observed = context with
        {
            Signal = new PipelineObservedSignal(observation),
            Payload = observation,
        };

        await handler.HandleEngineSignalAsync(observed, cancellationToken).ConfigureAwait(false);
    }
}