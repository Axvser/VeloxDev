using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Base slot event handler that ignores every event.</summary>
public abstract class SlotScopeEventsBase : ISlotScopeEvents
{
    /// <inheritdoc />
    public virtual void TargetAdded(ISlotComponent slot, ISlotComponent target) { }

    /// <inheritdoc />
    public virtual void TargetRemoved(ISlotComponent slot, ISlotComponent target) { }

    /// <inheritdoc />
    public virtual void SourceAdded(ISlotComponent slot, ISlotComponent source) { }

    /// <inheritdoc />
    public virtual void SourceRemoved(ISlotComponent slot, ISlotComponent source) { }

    /// <inheritdoc />
    public virtual void ChannelChanging(ISlotComponent slot, SlotChannelEventArgs args) { }

    /// <inheritdoc />
    public virtual void ChannelChanged(ISlotComponent slot, SlotChannelEventArgs args) { }
}
