using System;
using System.Text;
using VeloxDev.AI;

namespace VeloxDev.AI.Workflow;

public partial class WorkflowAgentScope
{
    private readonly object _envelopeGate = new();
    private long _envelopeKey = -1;
    private string _envelope = string.Empty;

    /// <summary>Cache key for the per-turn instructions: scope version and selection revision.</summary>
    internal long ContextKey
        => unchecked((Version << 32) | (WorkflowAgentSelection.RevisionFor(Tree) & 0xFFFFFFFFL));

    /// <summary>
    /// The runtime instructions this scope contributes on every invocation: selected nodes, the configured
    /// output language, and host-provided custom-tool guidance.
    /// </summary>
    internal string BuildDynamicInstructions()
    {
        EnsureScopedTools();
        var key = ContextKey;
        if (_envelopeKey == key) return _envelope;

        lock (_envelopeGate)
        {
            if (_envelopeKey != key)
            {
                _envelope = RenderDynamicInstructions();
                _envelopeKey = key;
            }
            return _envelope;
        }
    }

    private string RenderDynamicInstructions()
    {
        var sb = new StringBuilder();
        var selection = WorkflowAgentSelection.Render(Tree);
        if (!string.IsNullOrEmpty(selection)) sb.Append(selection);

        if (Config.OutputLanguage is { } outputLanguage)
        {
            sb.AppendLine("## Output Language");
            sb.AppendLine();
            sb.AppendLine($"Always use {outputLanguage.GetDisplayName()} ({outputLanguage.ToLanguageCode()}) for all output.");
            sb.AppendLine();
        }

        if (_customToolPrompt.Length > 0)
        {
            sb.AppendLine("## Custom Tools");
            sb.AppendLine();
            sb.AppendLine(_customToolPrompt.ToString().TrimEnd());
            sb.AppendLine();
        }

        AppendPermissionAuthorization(sb);
        return sb.ToString();
    }
}
