using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;

/// <summary>Adapts one <see cref="INodeHelper"/> to the engine-signal seam.</summary>
/// <remarks>
/// <para>
/// The adapter is the single framework path from an engine signal to a node helper: a helper never implements
/// <see cref="IEngineSignalHandler"/> itself. Each result signal is forwarded to the matching free-mode entry
/// (<see cref="INodeFreeMode"/>) so free mode and engine-signal mode share one execution point; observations go to
/// <see cref="INodeFreeMode.OnPipelineObservedAsync"/>.
/// </para>
/// <para>
/// A free-mode entry returning <see langword="null"/> means the helper has no opinion and is reported as
/// <see cref="EngineSignalResult.NotHandled"/>. <see cref="INodeHelper.ReceiveAsync"/> is always reported as handled:
/// the node executed even when it returned <see langword="null"/>. A helper that does not implement
/// <see cref="INodeFreeMode"/> keeps only the receive path; every other signal stays not handled.
/// </para>
/// </remarks>
/// <seealso cref="INodeFreeMode"/>
public sealed class NodeHelperSignalAdapter : IEngineSignalHandler
{
    private readonly INodeHelper _helper;
    private readonly INodeFreeMode? _freeMode;

    /// <summary>Wraps <paramref name="helper"/>.</summary>
    /// <param name="helper">The helper whose free-mode entries answer engine signals.</param>
    /// <exception cref="ArgumentNullException"><paramref name="helper"/> is <see langword="null"/>.</exception>
    public NodeHelperSignalAdapter(INodeHelper helper)
    {
        _helper = helper ?? throw new ArgumentNullException(nameof(helper));
        _freeMode = helper as INodeFreeMode;
    }

    /// <summary>The wrapped helper.</summary>
    public INodeHelper Helper => _helper;

    /// <inheritdoc />
    public async Task<EngineSignalResult> HandleEngineSignalAsync(
        EngineSignalContext context,
        CancellationToken cancellationToken)
    {
        switch (context.Signal)
        {
            case PipelineObservedSignal observed:
                return await ObserveAsync(observed.Observation, cancellationToken).ConfigureAwait(false);

            // 接收即执行：返回 null 也是一次已完成的驱动，不能当作未处理。
            case ReceiveSignal receive:
                return EngineSignalResult.Ok(
                    await _helper.ReceiveAsync(receive.Context, cancellationToken).ConfigureAwait(false));
        }

        if (_freeMode is null)
            return EngineSignalResult.NotHandled;

        switch (context.Signal)
        {
            case CompileValidateEdgeSignal compile:
                return Handled(await _freeMode
                    .ValidateEdgeAsync(compile.Sender, compile.Receiver, compile.Value, cancellationToken)
                    .ConfigureAwait(false));

            case RuntimeValidateEdgeSignal runtime:
                return Handled(await _freeMode
                    .ValidateEdgeAsync(runtime.Sender, runtime.Receiver, runtime.Value, cancellationToken)
                    .ConfigureAwait(false));

            case ResolveRedirectSignal redirect:
                return Handled(await _freeMode
                    .ResolveRedirectAsync(redirect.Context, cancellationToken).ConfigureAwait(false));

            case ProvideRouterContextSignal:
                return Handled(await _freeMode.GetRouteTableAsync(cancellationToken).ConfigureAwait(false));

            case CompileResolveRouteKeySignal compileKey:
                return Handled(await _freeMode
                    .ResolveRouteKeyAsync(compileKey.Payload, cancellationToken).ConfigureAwait(false));

            case RuntimeResolveRouteKeySignal runtimeKey:
                return Handled(await _freeMode
                    .ResolveRouteKeyAsync(runtimeKey.Payload, cancellationToken).ConfigureAwait(false));

            case ProvideJoinPolicySignal:
                return Handled(_freeMode.GetJoinPolicy());

            case ProvideLoopPolicySignal:
                return Handled(_freeMode.GetLoopPolicy());

            default:
                return EngineSignalResult.NotHandled;
        }
    }

    private async Task<EngineSignalResult> ObserveAsync(
        PipelineObservation observation,
        CancellationToken cancellationToken)
    {
        if (_freeMode is null) return EngineSignalResult.NotHandled;

        await _freeMode.OnPipelineObservedAsync(observation, cancellationToken).ConfigureAwait(false);
        return EngineSignalResult.Ok();
    }

    // null 是「没有意见」，交回引擎默认；值类型仍由端口的 Validate 做类型校验。
    private static EngineSignalResult Handled(object? value)
        => value is null ? EngineSignalResult.NotHandled : EngineSignalResult.Ok(value);
}
