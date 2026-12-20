using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using VeloxDev.MVVM;
using VeloxDev.Serialization;

namespace VeloxDev.AI.Pipelines;

/// <summary>
/// One entry in the conversation.
/// <para>
/// A single type carrying a role rather than a class per role, matching the shape hosts already render:
/// a template binds <see cref="Role"/> and picks its own presentation, and a text-only host just prints
/// <see cref="Text"/>.
/// </para>
/// </summary>
public partial class AgentTranscriptEntry
{
    /// <summary>
    /// The entry's text. Grows in place while a streamed answer arrives — a host binding it sees the
    /// message build up rather than being handed a new object per fragment.
    /// </summary>
    [VeloxProperty] private string text = string.Empty;

    private AgentTranscriptEntry(AgentTranscriptRole role, string text)
    {
        Role = role;
        Text = text;
    }

    /// <summary>What this entry is.</summary>
    public AgentTranscriptRole Role { get; }

    /// <summary>When it was first created. Settable only by a restore, which reads it from the document.</summary>
    public DateTimeOffset Timestamp { get; private set; } = DateTimeOffset.Now;

    /// <summary>Tool name, for <see cref="AgentTranscriptRole.ToolCall"/>.</summary>
    public string ToolName { get; private set; } = string.Empty;

    /// <summary>How the tool ended, for <see cref="AgentTranscriptRole.ToolCall"/>.</summary>
    public AgentToolOutcome? Outcome { get; private set; }

    /// <summary>The tool's raw result payload, for a host that wants to show it expanded.</summary>
    public string Detail { get; private set; } = string.Empty;

    /// <summary>
    /// What a user turn attached besides text, in order. Empty for every other role and for a text-only
    /// user turn. The list is a display record — it does not retain the image bytes.
    /// </summary>
    public IReadOnlyList<AgentAttachment> Attachments { get; private set; } = [];

    /// <summary>
    /// Whether more fragments may be appended. Streamed answer and reasoning entries stay open until
    /// something else arrives; every other kind is complete the moment it is created.
    /// </summary>
    public bool IsStreaming => Role is AgentTranscriptRole.Assistant or AgentTranscriptRole.Reasoning;

    /// <summary>One collapsed line — what a compact host shows without expanding the payload.</summary>
    public string Summary => Role switch
    {
        AgentTranscriptRole.ToolCall => Outcome is null ? ToolName : $"{ToolName} · {Outcome}",
        _ => Text,
    };

    /// <summary>Whether there is a payload worth expanding into.</summary>
    public bool HasDetail => Detail.Length > 0;

    /// <summary>A message from the user.</summary>
    /// <param name="text">What the user said.</param>
    public static AgentTranscriptEntry User(string text) => User(text, null);

    /// <summary>A message from the user, with the images the turn carried.</summary>
    /// <param name="text">What the user said.</param>
    /// <param name="attachments">The images the turn carried, in order; empty for a text-only turn.</param>
    public static AgentTranscriptEntry User(string text, IReadOnlyList<AgentAttachment>? attachments)
        => new(AgentTranscriptRole.User, text)
        {
            Attachments = attachments ?? [],
        };

    /// <summary>A new, empty answer — fragments are appended as they arrive.</summary>
    public static AgentTranscriptEntry Assistant() => new(AgentTranscriptRole.Assistant, string.Empty);

    /// <summary>A new, empty reasoning block.</summary>
    public static AgentTranscriptEntry Reasoning() => new(AgentTranscriptRole.Reasoning, string.Empty);

    /// <summary>An error, rendered to the user.</summary>
    public static AgentTranscriptEntry Error(string text) => new(AgentTranscriptRole.Error, text);

    /// <summary>A completed tool call.</summary>
    public static AgentTranscriptEntry ToolCall(string toolName, string result, AgentToolOutcome outcome)
        => new(AgentTranscriptRole.ToolCall, string.Empty)
        {
            ToolName = toolName ?? string.Empty,
            Detail = result ?? string.Empty,
            Outcome = outcome,
        };

    /// <summary>An entry rebuilt from a stored transcript document.</summary>
    internal static AgentTranscriptEntry Restore(
        AgentTranscriptRole role, string text, DateTimeOffset timestamp,
        string toolName, string detail, AgentToolOutcome? outcome,
        IReadOnlyList<AgentAttachment>? attachments = null)
        => new(role, text)
        {
            Timestamp = timestamp,
            ToolName = toolName,
            Detail = detail,
            Outcome = outcome,
            Attachments = attachments ?? [],
        };

    /// <summary>
    /// Appends a fragment. Called by <see cref="AgentTranscript"/> while an entry is open.
    /// <para>
    /// Concatenated on arrival, so <see cref="Text"/> is always the whole answer so far: a host binds it
    /// directly, and deferring the concatenation to render time would leave that binding empty until
    /// something happened to read the transcript.
    /// </para>
    /// <para>
    /// Every call copies the whole answer, so the cost belongs to whoever decides the call rate:
    /// <see cref="TextPipeline"/> batches fragments and arrives here once per kilobyte rather than once per
    /// token. A caller that appends per fragment pays O(answer) per fragment and should not.
    /// </para>
    /// </summary>
    internal void Append(string fragment)
    {
        if (string.IsNullOrEmpty(fragment)) return;
        Text += fragment;
    }
}
