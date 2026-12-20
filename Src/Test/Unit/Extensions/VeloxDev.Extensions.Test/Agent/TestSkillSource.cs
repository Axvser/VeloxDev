using System.Collections.Generic;
using VeloxDev.AI;
using VeloxDev.AI.Skills;

namespace VeloxDev.Extensions.Test.Agent;

/// <summary>A deterministic host skill source with seven embedded-style skills.</summary>
internal sealed class TestSkillSource : ISkillSource
{
    private static readonly string[] Names =
    [
        "compiler-usage",
        "connection-validation",
        "discovery-flow",
        "node-creation",
        "operation-ordering",
        "slot-enumerator",
        "smart-layout",
    ];

    public SkillSourceKind Kind => SkillSourceKind.Embedded;

    public IReadOnlyList<SkillDescriptor> Discover()
    {
        var result = new SkillDescriptor[Names.Length];
        for (var i = 0; i < Names.Length; i++)
        {
            result[i] = new SkillDescriptor
            {
                Name = Names[i],
                Description = $"Test skill {Names[i]}.",
                Source = SkillSourceKind.Embedded,
            };
        }
        return result;
    }

    public string? ReadBody(string skillName, AgentLanguages language)
    {
        var display = skillName switch
        {
            "compiler-usage" => "CompilerUsage",
            "connection-validation" => "ConnectionValidation",
            "discovery-flow" => "DiscoveryFlow",
            "node-creation" => "NodeCreation",
            "operation-ordering" => "OperationOrdering",
            "slot-enumerator" => "SlotEnumerator",
            "smart-layout" => "Smart Layout",
            _ => null,
        };
        return display is null ? null : $"## Skill: {display}\n\n{skillName} body.";
    }

    public string? ReadResource(string skillName, string relativePath, AgentLanguages language) => null;
}
