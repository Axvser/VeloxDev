using VeloxDev.WorkflowSystem;

namespace Demo.ViewModels.Workflow.Helper;

/// <summary>
/// Stateless broadcast helper for selectors: broadcasts only to the downstream of the **specified slot**
/// (the branch matching the currently selected value), rather than fanning out across all output slots.
/// Bool/Enum selectors use it to follow a single branch in stateless (non-compiled-broadcast) mode.
/// </summary>
internal static class SelectorBroadcast
{
    /// <summary>
    /// Delivers the data only to <paramref name="slot"/>'s downstream targets (each passes the owner's RuntimeValidateEdge gate, consistent with <c>StandardBroadcastAsync</c>). A null slot does nothing.
    /// </summary>
    public static async Task ToSlotAsync(INodeComponent owner, ISlotComponent? slot, object? data, CancellationToken ct)
    {
        if (slot is null) return;

        foreach (var receiver in slot.Targets.ToArray())
        {
            ct.ThrowIfCancellationRequested();
            var receiverNode = receiver.Parent;
            if (receiverNode is null) continue;

            var ctx = new TaskContext(NodeInput.Single(new InputArrival(value: data)), slot, receiver);
            var signal = new RuntimeValidateEdgeSignal(slot, receiver, data);
            var response = await DefaultEngineSignalPort.Instance.SendAsync(
                owner,
                signal,
                new EngineSignalContext(
                    signal, owner, ctx, null, ctx, data, NoOpEngineSignalPublisher.Instance),
                ct).ConfigureAwait(false);
            if (response.Handled && !response.Value)
                continue;

            receiverNode.ReceiveCommand.Execute(ctx);
        }
    }
}
