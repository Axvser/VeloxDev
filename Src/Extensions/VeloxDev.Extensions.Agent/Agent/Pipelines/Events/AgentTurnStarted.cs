using System;
using System.Collections.Generic;
using Microsoft.Extensions.AI;

namespace VeloxDev.AI.Pipelines;

/// <summary>A run began. Carries the prompt that started it, and the images it attached.</summary>
public sealed class AgentTurnStarted : AgentEvent
{
    /// <summary>A text-only turn.</summary>
    /// <param name="kind">Whether this came from <c>RunAsync</c> or <c>RunStreamingAsync</c>.</param>
    /// <param name="prompt">The user message that started the run.</param>
    public AgentTurnStarted(AgentRunKind kind, string? prompt)
        : this(kind, prompt, null)
    {
    }

    /// <summary>A turn with optional image attachments.</summary>
    /// <param name="kind">Whether this came from <c>RunAsync</c> or <c>RunStreamingAsync</c>.</param>
    /// <param name="prompt">The user message that started the run.</param>
    /// <param name="attachments">The images the message carried, in order.</param>
    public AgentTurnStarted(AgentRunKind kind, string? prompt, IReadOnlyList<AgentAttachment>? attachments)
    {
        Kind = kind;
        Prompt = prompt;
        Attachments = attachments ?? [];
    }

    /// <summary>Whether this came from <c>RunAsync</c> or <c>RunStreamingAsync</c>.</summary>
    public AgentRunKind Kind { get; }

    /// <summary>The user message that started the run, when one was passed.</summary>
    public string? Prompt { get; }

    /// <summary>
    /// The images the user message carried, in order. Empty for a text-only turn. The attachment is the
    /// display record (name, media type, size), not the pixel data.
    /// </summary>
    public IReadOnlyList<AgentAttachment> Attachments { get; }
}
