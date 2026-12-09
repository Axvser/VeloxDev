using System.Collections.Generic;
using Demo.ViewModels;
using VeloxDev.AI.Workflow;
using VeloxDev.WorkflowSystem;

namespace Demo.DependencyInjection;

/// <summary>
/// The demo's domain check: a Python node without a script compiles, but fails the moment the engine drives it.
/// </summary>
public sealed class DemoTreeValidator : IWorkflowTreeValidator
{
    /// <inheritdoc />
    public string Name => "Demo";

    /// <inheritdoc />
    public IEnumerable<WorkflowValidationIssue> Validate(ITreeComponent tree)
    {
        for (var index = 0; index < tree.Nodes.Count; index++)
        {
            if (tree.Nodes[index] is not PythonScriptNodeViewModel python) continue;
            if (!string.IsNullOrWhiteSpace(python.Script)) continue;

            var id = (python as IRuntimeIdentifiable)?.RuntimeId;
            yield return new WorkflowValidationIssue(
                "warn",
                index,
                id,
                "Python node has no script; it will fail when the engine drives it.",
                "DEMO001");
        }
    }
}
