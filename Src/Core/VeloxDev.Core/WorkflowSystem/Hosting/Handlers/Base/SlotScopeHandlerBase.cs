using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Base slot handler that forwards every method to the next handler.</summary>
public abstract class SlotScopeHandlerBase : ISlotScopeHandler
{
    /// <inheritdoc />
    public virtual void SetChannel(ISlotComponent slot, SlotChannel channel, SlotChannelNext next)
        => next(slot, channel);

    /// <inheritdoc />
    public virtual void UpdateState(ISlotComponent slot, SlotActionNext next) => next(slot);

    /// <inheritdoc />
    public virtual void SendConnection(ISlotComponent slot, SlotActionNext next) => next(slot);

    /// <inheritdoc />
    public virtual void ReceiveConnection(ISlotComponent slot, SlotActionNext next) => next(slot);

    /// <inheritdoc />
    public virtual void Delete(ISlotComponent slot, SlotActionNext next) => next(slot);
}
