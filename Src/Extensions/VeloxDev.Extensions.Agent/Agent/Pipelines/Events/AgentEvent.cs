using System;
using System.Collections.Generic;
using Microsoft.Extensions.AI;

namespace VeloxDev.AI.Pipelines;

/// <summary>
/// One thing that happened inside an agent run.
/// <para>
/// This is the vocabulary the pipeline speaks. The demo host used to reconstruct it by hand — it looped
/// over <c>RunStreamingAsync</c> itself, read only <c>update.Text</c>, re-split it on sentence breaks and
/// pushed the pieces into its own chat list. Because that lived in host code rather than here, the same
/// three defects kept reappearing wherever it was rendered: text dropped after a tool call, tool calls
/// rendering as blank rows, and reasoning thrown away because <c>Text</c> never carried it.
/// </para>
/// <para>
/// Events are observations, not control flow: a stage may drop or rewrite them, but the run itself is
/// driven by the agent the pipeline is attached to.
/// </para>
/// </summary>
public abstract class AgentEvent
{
    /// <summary>When the pipeline observed this.</summary>
    public DateTimeOffset Timestamp { get; } = DateTimeOffset.Now;
}
