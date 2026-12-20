namespace VeloxDev.AI;

/// <summary>The outcome for one property in an agent property patch.</summary>
/// <param name="Property">The property name.</param>
/// <param name="Status">One of <c>ok</c>, <c>skipped</c>, <c>rejected</c> or <c>error</c>.</param>
/// <param name="Reason">The reason when the property was not written.</param>
public sealed record AgentPropertyPatchItem(string Property, string Status, string? Reason = null);
