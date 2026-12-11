using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;

// 一次自由模式查询的结果。Handled 与 Value 分开：handled null（组件拒绝回退）也是一次回答，
// 未处理才交回引擎默认。Value 只在 Handled 为 true 时有意义。
internal readonly struct FreeModeResult<T>
{
    private FreeModeResult(bool handled, T? value)
    {
        Handled = handled;
        Value = value;
    }

    public bool Handled { get; }

    public T? Value { get; }

    public static FreeModeResult<T> NotHandled => default;

    public static FreeModeResult<T> Of(T? value) => new(true, value);
}

// 引擎执行点 → 节点自由模式入口的唯一框架分派。
// 组件实现 IEngineSignalHandler 时经配置的端口问组件（端口自己会在组件 NotHandled 时把信号交给 helper 适配器）；
// 组件不是 handler 时直接问 helper 的 INodeFreeMode。两条路都落到同一个 helper 入口，且不会重复调用。
// 自由模式入口返回 null 一律视为「没有意见」，由引擎应用自己的默认（含宿主策略）。
internal static class NodeFreeModeDispatch
{
    // helper 是否选择了自由模式。
    public static INodeFreeMode? FreeModeOf(INodeComponent node) => node.GetHelper() as INodeFreeMode;

    private static bool IsHandler(INodeComponent node) => node is IEngineSignalHandler;

    // 运行期边校验。
    public static Task<FreeModeResult<bool>> ValidateEdgeAsync(
        INodeComponent node,
        RuntimeValidateEdgeSignal signal,
        EngineSignalContext context,
        IEngineSignalPort port,
        CancellationToken ct)
        => QueryAsync(
            node, signal, context, port,
            async (mode, token) =>
            {
                var verdict = await mode
                    .ValidateEdgeAsync(signal.Sender, signal.Receiver, signal.Value, token)
                    .ConfigureAwait(false);
                return verdict is { } value
                    ? FreeModeResult<bool>.Of(value)
                    : FreeModeResult<bool>.NotHandled;
            },
            ct);

    // 编译期边校验。
    public static Task<FreeModeResult<bool>> ValidateEdgeAsync(
        INodeComponent node,
        CompileValidateEdgeSignal signal,
        EngineSignalContext context,
        IEngineSignalPort port,
        CancellationToken ct)
        => QueryAsync(
            node, signal, context, port,
            async (mode, token) =>
            {
                var verdict = await mode
                    .ValidateEdgeAsync(signal.Sender, signal.Receiver, signal.Value, token)
                    .ConfigureAwait(false);
                return verdict is { } value
                    ? FreeModeResult<bool>.Of(value)
                    : FreeModeResult<bool>.NotHandled;
            },
            ct);

    // 重定向解析；helper 返回 null = 没有意见（不是「拒绝」）。
    public static Task<FreeModeResult<INodeComponent?>> ResolveRedirectAsync(
        INodeComponent node,
        ResolveRedirectSignal signal,
        EngineSignalContext context,
        IEngineSignalPort port,
        CancellationToken ct)
        => QueryAsync(
            node, signal, context, port,
            async (mode, token) =>
            {
                var target = await mode.ResolveRedirectAsync(signal.Context, token).ConfigureAwait(false);
                return target is null
                    ? FreeModeResult<INodeComponent?>.NotHandled
                    : FreeModeResult<INodeComponent?>.Of(target);
            },
            ct);

    // 路由器分支表。
    public static Task<FreeModeResult<RouteTable?>> GetRouteTableAsync(
        INodeComponent node,
        ProvideRouterContextSignal signal,
        EngineSignalContext context,
        IEngineSignalPort port,
        CancellationToken ct)
        => QueryAsync(
            node, signal, context, port,
            async (mode, token) =>
            {
                var table = await mode.GetRouteTableAsync(token).ConfigureAwait(false);
                return table is null ? FreeModeResult<RouteTable?>.NotHandled : FreeModeResult<RouteTable?>.Of(table);
            },
            ct);

    // 路由器的运行期分支键。
    public static Task<FreeModeResult<object?>> ResolveRouteKeyAsync(
        INodeComponent node,
        RuntimeResolveRouteKeySignal signal,
        EngineSignalContext context,
        IEngineSignalPort port,
        CancellationToken ct)
        => QueryAsync(
            node, signal, context, port,
            async (mode, token) =>
            {
                var key = await mode.ResolveRouteKeyAsync(signal.Payload, token).ConfigureAwait(false);
                return key is null ? FreeModeResult<object?>.NotHandled : FreeModeResult<object?>.Of(key);
            },
            ct);

    // 路由器的编译期分支键。
    public static Task<FreeModeResult<object?>> ResolveRouteKeyAsync(
        INodeComponent node,
        CompileResolveRouteKeySignal signal,
        EngineSignalContext context,
        IEngineSignalPort port,
        CancellationToken ct)
        => QueryAsync(
            node, signal, context, port,
            async (mode, token) =>
            {
                var key = await mode.ResolveRouteKeyAsync(signal.Payload, token).ConfigureAwait(false);
                return key is null ? FreeModeResult<object?>.NotHandled : FreeModeResult<object?>.Of(key);
            },
            ct);

    // 节点希望的汇合策略。
    public static Task<FreeModeResult<JoinPolicyKind?>> GetJoinPolicyAsync(
        INodeComponent node,
        ProvideJoinPolicySignal signal,
        EngineSignalContext context,
        IEngineSignalPort port,
        CancellationToken ct)
        => QueryAsync(
            node, signal, context, port,
            static (mode, _) =>
            {
                var policy = mode.GetJoinPolicy();
                return Task.FromResult(policy is { } value
                    ? FreeModeResult<JoinPolicyKind?>.Of(value)
                    : FreeModeResult<JoinPolicyKind?>.NotHandled);
            },
            ct);

    // 节点希望的循环策略。
    public static Task<FreeModeResult<LoopPolicyOptions?>> GetLoopPolicyAsync(
        INodeComponent node,
        ProvideLoopPolicySignal signal,
        EngineSignalContext context,
        IEngineSignalPort port,
        CancellationToken ct)
        => QueryAsync(
            node, signal, context, port,
            static (mode, _) =>
            {
                var policy = mode.GetLoopPolicy();
                return Task.FromResult(policy is null
                    ? FreeModeResult<LoopPolicyOptions?>.NotHandled
                    : FreeModeResult<LoopPolicyOptions?>.Of(policy));
            },
            ct);

    // 把一条观察交给组件或它的 helper。
    public static async Task ObserveAsync(
        INodeComponent node,
        PipelineObservation observation,
        EngineSignalContext context,
        IEngineSignalPort port,
        CancellationToken ct)
    {
        // 组件权威；端口在组件不是 handler / NotHandled 时经适配器交给 helper。
        if (IsHandler(node))
        {
            await port.SendObservationAsync(node, observation, context, ct).ConfigureAwait(false);
            return;
        }

        if (FreeModeOf(node) is { } mode)
            await mode.OnPipelineObservedAsync(observation, ct).ConfigureAwait(false);
    }

    // 一次接收驱动。Receive 在 INodeHelper 上而不在 INodeFreeMode 上，所以只能经端口/适配器转发。
    public static Task<EngineSignalResponse<object?>> ReceiveAsync(
        INodeComponent node,
        ReceiveSignal signal,
        EngineSignalContext context,
        IEngineSignalPort port,
        CancellationToken ct)
        => port.SendAsync(node, signal, context, ct);

    private static async Task<FreeModeResult<T>> QueryAsync<T>(
        INodeComponent node,
        IEngineSignal<T> signal,
        EngineSignalContext context,
        IEngineSignalPort port,
        Func<INodeFreeMode, CancellationToken, Task<FreeModeResult<T>>> freeMode,
        CancellationToken ct)
    {
        // 组件是 handler 时由端口完成组件→适配器的完整解析（协议校验也在端口里）。
        if (IsHandler(node))
        {
            var response = await port.SendAsync(node, signal, context, ct).ConfigureAwait(false);
            return response.Handled ? FreeModeResult<T>.Of(response.Value) : FreeModeResult<T>.NotHandled;
        }

        // 组件不是 handler：直接问 helper 的自由模式入口，不经端口二次解析，保证不会重复调用。
        if (FreeModeOf(node) is { } mode)
            return await freeMode(mode, ct).ConfigureAwait(false);

        return FreeModeResult<T>.NotHandled;
    }
}
