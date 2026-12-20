using Microsoft.Extensions.AI;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Workflow;
using VeloxDev.Serialization;
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Sessions;
using VeloxDev.AI.Tools;
using VeloxDev.AI.Skills;
using VeloxDev.AI.SubAgents;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.AI.Workflow.Functions;

/// <summary>
/// One property of a live component, as the context tree describes it.
/// </summary>
/// <remarks>
/// The accessor is the one belonging to the type that <i>declares</i> the member, not the target's own: the
/// tree lists a derived type's inherited members through its base link, and only the declaring type's
/// generated switch has a case for them.
/// </remarks>
internal readonly struct TreeProperty(string name, AIContextNode node, IAIContextAccessor accessor)
{
    internal string Name => name;
    internal AIContextNode Node => node;
    internal IAIContextAccessor Accessor => accessor;

    internal bool CanRead => node.Has(AIContextFlags.CanRead);
    internal bool CanWrite => node.Has(AIContextFlags.CanWrite);
    internal bool IsSlotEnumerator => node.Has(AIContextFlags.IsSlotEnumerator);
    internal bool IsSingleSlot => node.Has(AIContextFlags.IsSingleSlot);
    internal bool IsSlotCollection => node.Has(AIContextFlags.IsSlotCollection);

    /// <summary>
    /// Whether this property holds one slot — by the compiled flag, or failing that by what it currently holds.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The flag is computed by the context-tree generator, which cannot see the interface another generator
    /// injects — so a type declared <c>[WorkflowBuilder.Slot&lt;T&gt;]</c> is only recognised as a slot once
    /// that generator knows the rule. A consumer built against an older one gets a property that is plainly a
    /// slot and is not flagged as one, and every name-based path here (listing, the property-to-slot map, the
    /// connect tools) silently skips it.
    /// </para>
    /// <para>
    /// The value cannot lie about this: a property holding an <see cref="ISlotComponent"/> holds a
    /// slot. Reading it costs one cast, and it is what keeps the tools working for a consumer whose generator
    /// predates the flag.
    /// </para>
    /// </remarks>
    internal bool HoldsASingleSlot(object target) => IsSingleSlot || Get(target) is ISlotComponent;

    /// <summary>The declared type, from the accessor's <c>typeof</c> literal.</summary>
    internal Type? Type => accessor.MemberType(name);

    /// <summary>
    /// Reads the member, treating a throwing getter the way the reflective walk did: as nothing to report.
    /// </summary>
    internal object? Get(object target)
    {
        try { return accessor.TryGet(target, name, out var value) ? value : null; }
        catch { return null; }
    }
}
