using System;
using System.Collections.Generic;
using VeloxDev.AI;
using VeloxDev.AI.Skills;

namespace Demo.DependencyInjection;

/// <summary>
/// Contributes one on-demand skill that explains the sample graph, so the model does not have to infer the
/// demo's intent from node titles alone.
/// </summary>
public sealed class DemoSkillSource : ISkillSource
{
    /// <summary>The skill's stable name, also used by <c>load_skill</c>.</summary>
    public const string SkillName = "workflow-demo";

    private const string Body = """
        # Workflow demo

        This graph is the VeloxDev sample: a controller seeds a payload, a ticker drives it, a source selector
        chooses between synthetic data and a sampled dataset, a Python node generates the dataset, three Python
        analyzers run in parallel, a merge collects their outputs, and a publish step retries once.

        Use `GetWorkflowState` before editing: the graph is deliberately wired from left to right and its
        analyzers are independent branches. Prefer `RunCompiledWorkflow` on the controller when you need to
        see the chain run; individual node execution is for debugging one step.
        """;

    /// <inheritdoc />
    public SkillSourceKind Kind => SkillSourceKind.File;

    /// <inheritdoc />
    public IReadOnlyList<SkillDescriptor> Discover() =>
    [
        new SkillDescriptor
        {
            Name = SkillName,
            Description = "Explains the sample graph's nodes, branches and intended execution order.",
            Source = SkillSourceKind.File,
        },
    ];

    /// <inheritdoc />
    public string? ReadBody(string skillName, AgentLanguages language)
        => string.Equals(skillName, SkillName, StringComparison.OrdinalIgnoreCase) ? Body : null;

    /// <inheritdoc />
    public string? ReadResource(string skillName, string relativePath, AgentLanguages language) => null;
}
