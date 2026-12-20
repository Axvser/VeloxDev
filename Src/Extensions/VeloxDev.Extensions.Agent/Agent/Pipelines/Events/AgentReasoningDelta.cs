using System;
using System.Collections.Generic;
using Microsoft.Extensions.AI;

namespace VeloxDev.AI.Pipelines;

/// <summary>
/// A fragment of the model's reasoning — the thinking it did before answering.
/// <para>
/// Recovered from <c>TextReasoningContent</c>, which is the only place it lives: <c>AgentResponseUpdate.Text</c>
/// concatenates text-bearing content of the answer and never carried this, which is why reading
/// <c>update.Text</c> alone silently discarded it.
/// </para>
/// <para>
/// Model-dependent by nature: an endpoint that does not emit reasoning produces no such events, and the
/// pipeline does not invent any.
/// </para>
/// </summary>
public sealed class AgentReasoningDelta(string text) : AgentEvent
{
    /// <summary>The fragment.</summary>
    public string Text { get; } = text;
}
