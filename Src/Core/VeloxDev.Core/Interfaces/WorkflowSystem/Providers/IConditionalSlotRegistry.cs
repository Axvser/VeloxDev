using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Optional capability of a node's Helper: the slot enumerators the node registered.
/// </summary>
/// <remarks>
/// <para>
/// A card that draws a node's ports needs two things a node does not publish through
/// <see cref="INodeComponent"/>: which side of the node each slot faces, and what an enumerated port is
/// called. The first is <see cref="ISlotComponent.Channel"/> and needs nothing added. The second lives on
/// the <see cref="IConditionalSlot"/> entries inside a <see cref="SlotEnumerator{TSlot}"/>, and the enumerator is
/// held in a property the node names itself — so a caller that holds only the node has no way to reach it.
/// </para>
/// <para>
/// This is where it reaches it. The node hands each enumerator over as it installs it — the generated
/// <c>InitializeWorkflowCore</c> calls <see cref="SlotEnumerator{TSlot}.Install"/>, which registers here — so the
/// enumerators are reachable from the node without anyone knowing what the properties are called.
/// </para>
/// <para>
/// Registration is a pair of methods rather than a mutable collection so the implementation owns how providers
/// are stored and read; a helper deriving from <c>NodeHelper&lt;T&gt;</c> can override <see cref="Providers"/>,
/// <see cref="Register"/> and <see cref="Unregister"/>. The capability is deliberately not a member of
/// <c>IWorkflow…ViewModelHelper</c>: adding members there would break every existing implementer, and a helper
/// whose node has no enumerators should not have to answer for it.
/// </para>
/// </remarks>
/// <seealso cref="IConditionalSlotProvider"/>
public interface IConditionalSlotRegistry
{
    /// <summary>
    /// The node's slot enumerators, in registration order.
    /// </summary>
    IReadOnlyList<IConditionalSlotProvider> Providers { get; }

    /// <summary>Registers <paramref name="provider"/> so its slots are visible through this registry.</summary>
    /// <remarks>Registering a provider that is already registered changes nothing.</remarks>
    void Register(IConditionalSlotProvider provider);

    /// <summary>Removes <paramref name="provider"/> from this registry.</summary>
    /// <remarks>Removing a provider that is not registered changes nothing.</remarks>
    void Unregister(IConditionalSlotProvider provider);
}
