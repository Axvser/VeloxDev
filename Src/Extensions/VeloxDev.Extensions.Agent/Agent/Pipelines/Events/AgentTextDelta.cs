using System;
using System.Collections.Generic;
using Microsoft.Extensions.AI;

namespace VeloxDev.AI.Pipelines;

/// <summary>
/// A fragment of the answer the user is meant to read.
/// <para>
/// Deliberately a raw fragment rather than a whole sentence: the splitting the demos used to do was lossy
/// (it could sit on a fragment until the next punctuation mark, and dropped anything after a tool call),
/// and where a message ends is <see cref="AgentTranscript"/>'s decision, not the model's punctuation.
/// </para>
/// </summary>
public sealed class AgentTextDelta(string text) : AgentEvent
{
    /// <summary>The fragment.</summary>
    public string Text { get; } = text;
}
