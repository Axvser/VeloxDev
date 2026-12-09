using System.Collections.ObjectModel;
using VeloxDev.AI;
using VeloxDev.MVVM;

namespace VeloxDev.WorkflowSystem;


/// <summary>The behaviour behind an <see cref="ISlotComponent"/>.</summary>
public interface ISlotHelper : IWorkflowHelper
{
    /// <summary>Raised after a target slot is added.</summary>
    public event EventHandler<ISlotComponent>? TargetAdded;

    /// <summary>Raised after a target slot is removed.</summary>
    public event EventHandler<ISlotComponent>? TargetRemoved;

    /// <summary>Raised after a source slot is added.</summary>
    public event EventHandler<ISlotComponent>? SourceAdded;

    /// <summary>Raised after a source slot is removed.</summary>
    public event EventHandler<ISlotComponent>? SourceRemoved;

    /// <summary>Attaches this helper to <paramref name="slot"/>.</summary>
    public void Install(ISlotComponent slot);

    /// <summary>Detaches this helper from <paramref name="slot"/>.</summary>
    public void Uninstall(ISlotComponent slot);

    /// <summary>Sets the slot's channel to <paramref name="channel"/>.</summary>
    public void SetChannel(SlotChannel channel);

    /// <summary>Recomputes the slot's connection state.</summary>
    public void UpdateState();

    /// <summary>Starts a connection from this slot as the sender.</summary>
    public void SendConnection();

    /// <summary>Accepts a connection at this slot as the receiver.</summary>
    public void ReceiveConnection();

    /// <summary>Deletes this slot and its links.</summary>
    public void Delete();
}
