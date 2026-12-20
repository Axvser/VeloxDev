using Microsoft.Extensions.AI;

namespace VeloxDev.AI.Tools;

/// <summary>One registry entry pairing metadata with the raw tool implementation.</summary>
/// <param name="Descriptor">The tool's canonical metadata.</param>
/// <param name="Function">The raw function; it is wrapped once when selected for a model.</param>
public sealed record AgentToolRegistration(AgentToolDescriptor Descriptor, AIFunction Function);
