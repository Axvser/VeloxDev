using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using VeloxDev.MVVM;
using VeloxDev.Serialization;

namespace VeloxDev.AI.Pipelines;

/// <summary>
/// How <see cref="AgentTranscript.ToMarkdown"/> shapes its output. Every member has a shipped default, so a
/// host that wants the stock rendering passes nothing at all.
/// </summary>
public sealed class AgentMarkdownOptions
{
    /// <summary>
    /// The info string on the fence the reasoning is wrapped in — <c>thinking</c> by default. An empty
    /// string drops the fence and restores the bold paragraph it replaced.
    /// </summary>
    public string ReasoningFence { get; set; } = "thinking";

    /// <summary>
    /// The label above that fence, or <c>null</c> for none. Kept by default because it is what the panel
    /// showed before the fence existed; a host that would rather the block stands alone nulls it.
    /// </summary>
    public string? ReasoningHeading { get; set; } = "**思考：**";

    /// <summary>
    /// Whether reasoning and tool calls are rendered as collapsible <c>chat</c> fences instead of a
    /// fenced code block and one bullet list.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A <c>chat</c> fence is the folded status panel AvalonMarkdown 12 draws: one summary row with a
    /// state badge — a lightbulb while thinking, a check or a cross for a tool's outcome. It is off by
    /// default so a host whose renderer does not know the fence keeps the shipped shape; a host that
    /// does can fold the thinking and the tool payloads out of the reading path.
    /// </para>
    /// <para>
    /// When this is on, <see cref="ReasoningFence"/> and <see cref="ReasoningHeading"/> do not apply:
    /// the panel's own label and badge carry both.
    /// </para>
    /// </remarks>
    public bool ChatFences { get; set; }

    /// <summary>
    /// The longest tool payload, in characters, a <see cref="ChatFences"/> panel carries. <c>0</c> carries
    /// all of it.
    /// </summary>
    /// <remarks>
    /// The panel is rebuilt with the whole document on every render, so an unbounded payload would cross
    /// the control's bridge again on every fragment of a streamed answer. A truncated payload states how
    /// long the result actually was.
    /// </remarks>
    public int ToolDetailLimit { get; set; } = 4000;
}
