using System;
using System.Collections.Generic;
using Microsoft.Extensions.AI;

namespace VeloxDev.AI.Pipelines;

/// <summary>
/// The model produced media — an image, audio clip, document or any other <see cref="AIContent"/> that is
/// not text or reasoning. The host decides how to render or store it.
/// <para>
/// The event carries the content block itself (bytes for a <see cref="DataContent"/>, a location for a
/// <see cref="UriContent"/>) plus the display record. It is the output-side counterpart of the input-side
/// <see cref="AgentMedia"/>: the pipeline does not put either into the transcript, because a host that
/// renders an image needs the block while a transcript needs a name.
/// </para>
/// </summary>
public sealed class AgentMediaReceived(AgentAttachment attachment, AIContent content) : AgentEvent
{
    /// <summary>The display record: name, media type, size or location.</summary>
    public AgentAttachment Attachment { get; } = attachment ?? throw new ArgumentNullException(nameof(attachment));

    /// <summary>The content block the provider returned.</summary>
    public AIContent Content { get; } = content ?? throw new ArgumentNullException(nameof(content));
}
