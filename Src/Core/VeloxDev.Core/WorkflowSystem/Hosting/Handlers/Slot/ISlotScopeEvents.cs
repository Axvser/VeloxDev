using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Graph-scoped slot event subscription.</summary>
public interface ISlotScopeEvents
{
    /// <summary>Called after a target slot is added.</summary>
    void TargetAdded(ISlotComponent slot, ISlotComponent target);

    /// <summary>Called after a target slot is removed.</summary>
    void TargetRemoved(ISlotComponent slot, ISlotComponent target);

    /// <summary>Called after a source slot is added.</summary>
    void SourceAdded(ISlotComponent slot, ISlotComponent source);

    /// <summary>Called after a source slot is removed.</summary>
    void SourceRemoved(ISlotComponent slot, ISlotComponent source);

    /// <summary>Called before the channel changes; the argument's handle can refuse it.</summary>
    void ChannelChanging(ISlotComponent slot, SlotChannelEventArgs args);

    /// <summary>Called after the channel changed.</summary>
    void ChannelChanged(ISlotComponent slot, SlotChannelEventArgs args);
}
