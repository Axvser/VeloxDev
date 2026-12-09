using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Graph-scoped slot method customization.</summary>
public interface ISlotScopeHandler
{
    /// <summary>Sets the slot's channel.</summary>
    void SetChannel(ISlotComponent slot, SlotChannel channel, SlotChannelNext next);

    /// <summary>Recomputes the slot's connection state.</summary>
    void UpdateState(ISlotComponent slot, SlotActionNext next);

    /// <summary>Starts a connection from this slot.</summary>
    void SendConnection(ISlotComponent slot, SlotActionNext next);

    /// <summary>Accepts a connection at this slot.</summary>
    void ReceiveConnection(ISlotComponent slot, SlotActionNext next);

    /// <summary>Deletes the slot and its links.</summary>
    void Delete(ISlotComponent slot, SlotActionNext next);
}
