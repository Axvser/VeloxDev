using Microsoft.Extensions.AI;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Tools;
using VeloxDev.AI.Workflow.Functions;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using VeloxDev.AI;
using VeloxDev.Serialization;

namespace VeloxDev.AI.Skills;

/// <summary>
/// The Agent-facing view of <see cref="SkillScope"/>: list the discovered skills, load one's text,
/// switch one off, and read a skill's bundled resources. Its shape mirrors <c>McpAgentToolkit</c> — the
/// same "host and agent operate one shared data layer" arrangement.
/// <para>
/// Reach the model through <see cref="SkillScope.CreateContextProvider"/>, which contributes these tools
/// already wrapped so they obey the composing host's policy. Use <see cref="CreateTools(ToolPipeline)"/>
/// directly only when assembling providers by hand; the parameterless <see cref="CreateTools()"/> returns
/// them unwrapped, with no marshalling or accounting.
/// </para>
/// <para>
/// They are read-only with respect to any graph they are used beside, and the workflow toolkit's
/// query/mutation classification reads their names from <see cref="ToolNames"/>, so that holds whether a
/// provider contributes them or a host registers them.
/// </para>
/// <para>
/// The tool names <c>load_skill</c> and <c>read_skill_resource</c> follow the Agent Skills convention so
/// a model already familiar with it picks them up without extra instruction.
/// </para>
/// </summary>
public sealed class SkillAgentToolkit(SkillScope scope)
{
    private readonly SkillScope _scope = scope ?? throw new ArgumentNullException(nameof(scope));

    /// <summary>
    /// Prompt language recorded alongside the scope's, so this no
    /// longer changes which text a tool reads; it is retained for source compatibility. Defaults to English.
    /// </summary>
    public AgentLanguages Language { get; set; } = AgentLanguages.English;

    /// <summary>
    /// The names of the tools this toolkit registers. Exposed so that a host composing several tool
    /// sources can classify them without repeating the literals — in particular, all four are read-only
    /// with respect to the workflow graph, so a workflow host must keep them out of its mutation budget
    /// and out of its dirty marking.
    /// </summary>
    public static readonly string[] ToolNames =
        ["ListSkills", "load_skill", "UnloadSkill", "read_skill_resource"];

    /// <summary>Builds the skill toolkit's registrations for the shared tool registry.</summary>
    public IReadOnlyList<AgentToolRegistration> BuildRegistrations()
    {
        var functions = new AIFunction[]
        {
            AIFunctionFactory.Create(ListSkills, ToolNames[0]),
            AIFunctionFactory.Create(LoadSkill, ToolNames[1]),
            AIFunctionFactory.Create(UnloadSkill, ToolNames[2]),
            AIFunctionFactory.Create(ReadSkillResource, ToolNames[3]),
        };
        var result = new AgentToolRegistration[ToolNames.Length];
        for (var i = 0; i < ToolNames.Length; i++)
        {
            var name = ToolNames[i];
            result[i] = new AgentToolRegistration(
                new AgentToolDescriptor
                {
                    Name = name,
                    Source = new AgentToolSource(AgentToolSourceKind.Skill),
                    RequiredPermissions = name is "load_skill" or "UnloadSkill"
                        ? AgentPermissions.Configure
                        : AgentPermissions.Observe,
                    BudgetBucket = AgentToolBudgetBucket.Read,
                },
                functions[i]);
        }
        return result;
    }

    /// <summary>Creates the skill management tools, unwrapped.</summary>
    public IList<AITool> CreateTools()
        => [.. BuildRegistrations().Select(registration => (AITool)registration.Function)];

    /// <summary>
    /// Creates the skill management tools wrapped so that every call obeys <paramref name="tools"/>.
    /// </summary>
    public IList<AITool> CreateTools(ToolPipeline tools, AgentPipeline? pipeline = null)
    {
        if (tools is null) throw new ArgumentNullException(nameof(tools));
        return [.. new AgentToolRegistry(BuildRegistrations())
            .SelectTools(WorkflowToolCategory.All, _ => true, tools, pipeline)];
    }

    [Description("Lists discovered skills with source, state, enabled flag, bundled resource paths, error and aggregate counts.")]
    private string ListSkills()
    {
        var arr = new VeloxJsonArray();
        foreach (var skill in _scope.Status.Skills.OrderBy(s => s.Source).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
        {
            arr.Add(new VeloxJsonObject
            {
                ["name"] = skill.Name,
                ["description"] = skill.Description,
                ["source"] = skill.Source.ToString(),
                ["state"] = skill.State.ToString(),
                ["stateText"] = skill.StateText,
                ["enabled"] = skill.IsEnabled,
                ["resourceCount"] = skill.ResourceCount,
                ["resourceNames"] = VeloxJsonValue.From(skill.ResourceNames),
                ["error"] = skill.Error,
            });
        }

        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["skillCount"] = _scope.Status.Skills.Count,
            ["activeCount"] = _scope.Status.ActiveCount,
            ["errorCount"] = _scope.Status.ErrorCount,
            ["skills"] = arr,
        }.ToJson();
    }

    [Description("Loads a skill's full text and enables it. File skills expose their body only through this call.")]
    private string LoadSkill(
        [Description("Skill name exactly as reported by ListSkills.")] string skillName)
    {
        var skill = _scope.Find(skillName);
        if (skill is null)
            return Error($"Skill '{skillName}' not found. Use ListSkills to see the available skills.");
        if (!skill.IsReady)
            return Error($"Skill '{skillName}' is not readable: {skill.Error ?? skill.StateText}");

        _scope.Enable(skill.Name);

        var body = _scope.ReadSkillBody(skill.Name, Language);
        if (string.IsNullOrWhiteSpace(body))
            return Error($"Skill '{skillName}' is marked ready but produced no text.");

        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["skill"] = skill.Name,
            ["source"] = skill.Source.ToString(),
            ["resourceCount"] = skill.ResourceCount,
            ["resourceNames"] = VeloxJsonValue.From(skill.ResourceNames),
            ["content"] = body,
        }.ToJson();
    }

    [Description("Switches a skill off without unloading or rediscovering it.")]
    private string UnloadSkill(
        [Description("Skill name exactly as reported by ListSkills.")] string skillName)
    {
        var skill = _scope.Find(skillName);
        if (skill is null)
            return Error($"Skill '{skillName}' not found. Use ListSkills to see the available skills.");

        _scope.Disable(skill.Name);
        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["skill"] = skill.Name,
            ["message"] = $"'{skill.Name}' switched off.",
        }.ToJson();
    }

    [Description("Reads a resource bundled with a file skill by skill name and relative path from its resourceNames.")]
    private string ReadSkillResource(
        [Description("Skill name exactly as reported by ListSkills.")] string skillName,
        [Description("Resource path inside the skill, e.g. \"references/model.md\".")] string relativePath)
    {
        var skill = _scope.Find(skillName);
        if (skill is null)
            return Error($"Skill '{skillName}' not found. Use ListSkills to see the available skills.");
        if (skill.ResourceCount == 0)
            return Error($"Skill '{skillName}' ships no resources. Embedded skills carry their text inline; only the skill's own text is available.");

        var content = _scope.ReadSkillResource(skill.Name, relativePath, Language);
        if (content is null)
            return Error($"Resource '{relativePath}' not found in skill '{skillName}'.");

        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["skill"] = skill.Name,
            ["resource"] = relativePath,
            ["content"] = content,
        }.ToJson();
    }

    /// <summary>Shared error envelope: <c>{"status":"error","message":…}</c>.</summary>
    private static string Error(string message)
        => throw new AgentToolException(AgentToolErrorCodes.Failed, message);
}
