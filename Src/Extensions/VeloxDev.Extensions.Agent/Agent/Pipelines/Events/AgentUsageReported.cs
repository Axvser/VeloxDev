using System;
using System.Collections.Generic;
using Microsoft.Extensions.AI;

namespace VeloxDev.AI.Pipelines;

/// <summary>
/// Token usage the provider reported during a streaming run. The framework may deliver it as a
/// <see cref="UsageContent"/> inside an update rather than on the final response, so it is published as its
/// own event; a host that adds these to the non-streaming <see cref="AgentTurnCompleted.Usage"/> has the
/// whole turn.
/// </summary>
public sealed class AgentUsageReported(UsageDetails usage) : AgentEvent
{
    /// <summary>The reported counts.</summary>
    public UsageDetails Usage { get; } = usage ?? throw new ArgumentNullException(nameof(usage));
}
