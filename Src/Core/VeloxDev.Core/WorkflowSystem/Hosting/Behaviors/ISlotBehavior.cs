namespace VeloxDev.WorkflowSystem;


/// <summary>Optional graph-scoped behaviour attached to a slot helper after it is installed.</summary>
public interface ISlotBehavior
{
    /// <summary>Called once after the slot helper is installed.</summary>
    void Attach(ISlotHelper helper, ISlotComponent slot);

    /// <summary>Called once before the slot helper is uninstalled.</summary>
    void Detach(ISlotHelper helper, ISlotComponent slot);
}
