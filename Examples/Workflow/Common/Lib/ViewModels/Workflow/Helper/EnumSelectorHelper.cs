using System.Threading;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace Demo.ViewModels.Workflow.Helper;

public class EnumSelectorHelper : NodeHelper<EnumSelectorNodeViewModel>
{
    // LastRouted is bound to the UI, and the engine may drive this body on a pool continuation.
    private SynchronizationContext? _host;

    /// <inheritdoc />
    public override void Install(INodeComponent node)
    {
        _host = SynchronizationContext.Current;
        base.Install(node);
    }

    /// <inheritdoc />
    public override Task<object?> ReceiveAsync(ITaskContext ctx, CancellationToken ct)
        => UiDispatch.RunAsync(_host, () => ReceiveCoreAsync(ctx, ct));

    private async Task<object?> ReceiveCoreAsync(ITaskContext ctx, CancellationToken ct)
    {
        if (Component is null) return null;

        // Compiled execution: the engine passes RuntimeContext (IRuntimeContext + ITaskContext); the sequence number is fixed at compile time.
        // Only record the routing direction; do not rewrite the badge. The router is routing-only: it must pass
        // the incoming payload through (return ctx.Input.Value), otherwise the selected branch would see a null input.
        if (ctx is IRuntimeContext)
        {
            Component.LastRouted = Component.SelectedValue is { } sv ? $"[{sv}]" : "[?]";
            return ctx.Input.Value;
        }

        var context = NetworkFlowContext.From(ctx.Input.Value);
        context.Variables.TryGetValue("selector.value", out var valueKey);

        object? routeValue = null;
        if (valueKey is not null && Component.EnumType is Type selectorType)
        {
            try { routeValue = Enum.Parse(selectorType, valueKey, true); } catch { }
        }
        routeValue ??= Component.SelectedValue;

        Component.LastRouted = routeValue is not null ? $"[{routeValue}]" : "[?]";
        // Do not write LastExecutionOrder here: the number badge belongs to the compiled run, and a
        // non-compiler start must not disturb it.

        // Auto-forward downstream (AutoBroadcast, default true): in stateless mode, broadcast only along the branch matching the **currently selected value**.
        if (Component.AutoBroadcast && routeValue is not null)
            await SelectorBroadcast.ToSlotAsync(Component, Component.GetSlotForValue(routeValue), context, ct);

        return context;
    }
}
