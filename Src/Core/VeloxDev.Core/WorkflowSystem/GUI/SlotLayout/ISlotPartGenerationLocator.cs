namespace VeloxDev.WorkflowSystem;

/// <summary>
/// An optional extension of <see cref="ISlotPartIdentityLocator"/> that reports a cheap counter which changes
/// whenever the realized slot controls may have been rebuilt, added or removed.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="ISlotPartIdentityLocator.ComputeSlotIdentity"/> walks every realized control, so calling it on every
/// layout pass is the per-node CPU cost of the slot sync. A platform can maintain a counter incremented on the events
/// that recreate containers — an item source replacement, a collection change, container recycling — and the pipeline
/// then recomputes the control identity only when that counter or the model slot instance set changed.
/// </para>
/// <para>
/// A locator that does not implement this interface keeps the old behaviour: the identity is hashed on every layout
/// request. The counter must be safe to read on the platform UI thread and must not walk the visual tree.
/// </para>
/// </remarks>
public interface ISlotPartGenerationLocator
{
    /// <summary>Gets a counter that changes whenever the realized slot controls may differ.</summary>
    /// <returns>
    /// A value that must change when a realized control is created, destroyed or replaced. It must not depend on the
    /// model slot instances, and reading it must not walk the visual tree.
    /// </returns>
    int? GetChildrenGeneration();
}
