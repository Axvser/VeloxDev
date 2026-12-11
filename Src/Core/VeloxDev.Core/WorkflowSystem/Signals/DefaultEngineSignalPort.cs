using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;

/// <summary>The default signal port: dispatch to <see cref="IEngineSignalHandler"/> and validate the response.</summary>
/// <remarks>
/// <para>
/// Resolution is component first, helper second: the addressed component's handler wins; only when the component
/// is not a handler, or returned <see cref="EngineSignalResult.NotHandled"/>, is the component's
/// <see cref="INodeComponent.GetHelper"/> consulted. A handled response — including a handled <see langword="null"/>
/// — keeps ownership and stops the lookup.
/// </para>
/// <para>
/// The helper is always reached through a framework <see cref="NodeHelperSignalAdapter"/>. A helper never needs to
/// implement <see cref="IEngineSignalHandler"/>; the adapter forwards the signal to its free-mode entry. Adapters
/// are cached per helper identity, but the handler decision is re-evaluated on every call.
/// </para>
/// </remarks>
public sealed class DefaultEngineSignalPort : IEngineSignalPort
{
    /// <summary>The shared instance.</summary>
    public static DefaultEngineSignalPort Instance { get; } = new();

    private static readonly ConditionalWeakTable<INodeHelper, NodeHelperSignalAdapter> Adapters = new();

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
        // 组件权威：组件处理了就到此为止，包括 handled null。
        if (node is IEngineSignalHandler component)
        {
            var componentResponse = await component.HandleEngineSignalAsync(context, cancellationToken)
                .ConfigureAwait(false);

            if (componentResponse.Handled)
                return Validate(componentResponse, node, signal, fromHelper: false);
        }

        // 组件不是 handler 或明确 NotHandled：交给 helper 的信号适配器。
        var helper = node.GetHelper();
        if (helper is null)
            return new EngineSignalResponse<TResult>(false, default, null);

        var helperResponse = await AdapterFor(helper)
            .HandleEngineSignalAsync(context, cancellationToken)
            .ConfigureAwait(false);

        return helperResponse.Handled
            ? Validate(helperResponse, node, signal, fromHelper: true)
            : new EngineSignalResponse<TResult>(false, default, null);
    }

    /// <inheritdoc />
    public async Task SendObservationAsync(
        INodeComponent node,
        PipelineObservation observation,
        EngineSignalContext context,
        CancellationToken cancellationToken)
    {
        // 调用方（RuntimeEngine.PublishObservationAsync）已把信号与载荷放进上下文时直接复用，否则补一份。
        var observed =
            context.Signal is PipelineObservedSignal existing &&
            ReferenceEquals(existing.Observation, observation) &&
            ReferenceEquals(context.Payload, observation)
                ? context
                : context with
                {
                    Signal = new PipelineObservedSignal(observation),
                    Payload = observation,
                };

        if (node is IEngineSignalHandler component)
        {
            var componentResponse = await component.HandleEngineSignalAsync(observed, cancellationToken)
                .ConfigureAwait(false);

            if (componentResponse.Handled)
                return;
        }

        if (node.GetHelper() is { } helper)
            await AdapterFor(helper).HandleEngineSignalAsync(observed, cancellationToken).ConfigureAwait(false);
    }

    private static NodeHelperSignalAdapter AdapterFor(INodeHelper helper)
        => Adapters.GetValue(helper, static h => new NodeHelperSignalAdapter(h));

    // 已由处理者声明 Handled 的响应在这里做类型校验；失败即协议违约，调用方不得再回退。
    private static EngineSignalResponse<TResult> Validate<TResult>(
        EngineSignalResult response, INodeComponent node, IEngineSignal<TResult> signal, bool fromHelper)
    {
        // null 是引用/可空结果的合法值（例如 ResolveRedirect 的「不回退」）；值类型仍要求类型匹配。
        if (response.Value is null && default(TResult) is null)
            return new EngineSignalResponse<TResult>(true, default, response.Diagnostic);

        if (response.Value is TResult typed)
            return new EngineSignalResponse<TResult>(true, typed, response.Diagnostic);

        return new EngineSignalResponse<TResult>(false, default, new WorkflowDiagnostic(
            WorkflowDiagnosticLevel.Error,
            "SignalProtocolViolation",
            $"Signal '{signal.Kind}' returned '{response.Value?.GetType().Name ?? "null"}', " +
            $"expected '{typeof(TResult).Name}'" + (fromHelper ? " (helper)." : "."),
            node,
            signal.Kind));
    }
}
