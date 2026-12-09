using System.Collections.Generic;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;


/// <summary>
/// One line of a compiled graph's outline: how deep it sits, what kind of segment it is, and a short label.
/// </summary>
/// <param name="Depth">Nesting depth, <c>0</c> at the graph's own entries — what a list view indents by.</param>
/// <param name="Kind">
/// <c>"Execute"</c>, <c>"Branch"</c> or <c>"Parallel"</c> — the same three words the Agent's projection of a compiled
/// graph already uses, so the two do not drift into separate vocabularies.
/// </param>
/// <param name="Label">A compact description: the nodes of a chain, or the router and its keys.</param>
/// <param name="Nodes">The nodes this line names, in order. Empty for a segment that names none.</param>
public readonly record struct CompiledOutlineRow(
    int Depth,
    string Kind,
    string Label,
    IReadOnlyList<INodeComponent> Nodes);
