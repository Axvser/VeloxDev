using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Workflow;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.AI.Sessions;

/// <summary>What one session message carries.</summary>
public enum AgentMessageKind
{
    /// <summary>System instructions or context contributed to the model.</summary>
    SystemContext,

    /// <summary>A user message, including attachments.</summary>
    UserMessage,

    /// <summary>A fragment of the model's reasoning.</summary>
    Reasoning,

    /// <summary>A tool is about to run; the content is a <see cref="ToolInvocation"/>.</summary>
    ToolCall,

    /// <summary>A tool finished; the content is an <see cref="AgentToolResult"/>.</summary>
    ToolResult,

    /// <summary>A fragment of the model's visible answer.</summary>
    AssistantText,

    /// <summary>Media produced by the model.</summary>
    Media,

    /// <summary>Token usage reported by the provider.</summary>
    Usage,

    /// <summary>A turn started.</summary>
    TurnStarted,

    /// <summary>A turn completed.</summary>
    TurnCompleted,

    /// <summary>A turn failed or was cancelled.</summary>
    TurnFaulted,
}
