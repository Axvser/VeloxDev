namespace VeloxDev.WorkflowSystem;

/// <summary>
/// The single slot-part resolution contract: find parts, resolve the coordinate host, count them, hash their
/// identity and expose the cheap generation counter. Adapters implement this instead of the three historical
/// locator interfaces separately.
/// </summary>
public interface ISlotPartResolver : ISlotPartLocator, ISlotPartIdentityLocator, ISlotPartGenerationLocator
{
}
