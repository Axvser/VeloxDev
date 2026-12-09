using System;
using System.Collections.Generic;
using System.ComponentModel;
using Microsoft.Extensions.AI;
using VeloxDev.AI;

namespace Demo.DependencyInjection;

/// <summary>
/// Adds one read-only tool the workflow toolkit cannot know about: a short description of what this sample
/// graph demonstrates.
/// </summary>
public sealed class DemoToolProvider : IAgentToolProvider
{
    /// <inheritdoc />
    public string? PromptContext =>
        "The host adds GetDemoScene: call it once when you need to know what this sample graph is for.";

    /// <inheritdoc />
    public bool QueryOnly => true;

    /// <inheritdoc />
    public IReadOnlyList<AITool> CreateTools() =>
        [AIFunctionFactory.Create((Func<string>)GetDemoScene, nameof(GetDemoScene))];

    [Description("Describes the sample graph: its controller, the Python pipeline, its parallel analyzers and the publish step. Read-only.")]
    private static string GetDemoScene() =>
        "Controller → Ticker → Source Selector → Generate Dataset → three parallel analyzers → Merge Report "
        + "→ Publish (retry) → Audit (redirect) → Enum Selector → three reports. "
        + "The controller seeds the payload; the Python nodes do the computation; the publish step retries once.";
}
