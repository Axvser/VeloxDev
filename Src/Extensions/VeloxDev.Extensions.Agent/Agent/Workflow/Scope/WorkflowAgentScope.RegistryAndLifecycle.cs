using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Compaction;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Sessions;
using Microsoft.Extensions.AI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Skills;
using VeloxDev.AI.SubAgents;
using VeloxDev.AI.Tools;
using VeloxDev.AI.Workflow.Functions;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.AI.Workflow;

public partial class WorkflowAgentScope
{
    internal long ToolCatalogVersion
    {
        get
        {
            unchecked
            {
                var h = Version;
                h = h * 31 + (Mcp?.Version ?? 0);
                return h;
            }
        }
    }

    private AgentToolRegistry? _toolRegistry;
    private long _toolRegistryVersion;
    private readonly object _toolRegistryLock = new();

    /// <summary>The single registry of every tool this scope can offer.</summary>
    internal AgentToolRegistry ToolRegistry
    {
        get
        {
            var version = ToolCatalogVersion;
            lock (_toolRegistryLock)
            {
                if (_toolRegistry is null || _toolRegistryVersion != version)
                {
                    _toolRegistry = BuildToolRegistry();
                    _toolRegistryVersion = ToolCatalogVersion;
                }
                return _toolRegistry;
            }
        }
    }

    private AgentToolRegistry BuildToolRegistry()
    {
        var registrations = new List<AgentToolRegistration>();
        registrations.AddRange(CreateToolkit().BuildToolRegistrations());

        if (Skills is not null)
        {
            var skillToolkit = new SkillAgentToolkit(Skills) { Language = _defaultLanguage };
            registrations.AddRange(skillToolkit.BuildRegistrations());
        }

        if (SubAgents is not null)
        {
            var subAgentToolkit = new SubAgentAgentToolkit(SubAgents, this);
            registrations.AddRange(subAgentToolkit.BuildRegistrations());
        }

        if (Mcp is not null)
        {
            var mcpToolkit = new McpAgentToolkit(Mcp, Mcp.RegisteredServers);
            registrations.AddRange(mcpToolkit.BuildAllRegistrations());
        }

        return new AgentToolRegistry(registrations);
    }

    internal bool TryGetToolDescriptor(string toolName, out AgentToolDescriptor descriptor)
    {
        if (ToolRegistry.TryGet(toolName, out var registration))
        {
            descriptor = registration.Descriptor;
            return true;
        }
        descriptor = null!;
        return false;
    }

    /// <summary>
    /// The tools this scope offers on every invocation: every registered source, wrapped once so they
    /// obey the shared policy.
    /// </summary>
    internal IReadOnlyList<AITool> BuildDynamicTools()
        => [.. ToolRegistry.SelectTools(WorkflowToolCategory.All, IsToolEnabled, SharedTools, Pipeline)];

    /// <summary>Advances <see cref="Version"/>, invalidating any provider render cached against it.</summary>
    private void BumpVersion()
    {
        Interlocked.Increment(ref _version);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Appends the library's embedded skill corpus to a statically built prompt — unless skills are under
    /// dynamic management, where the skill subsystem's own provider renders them per turn and appending
    /// them here as well would duplicate the whole corpus.
    /// <para>
    /// Which of the two happens is decided here, by whether a skill scope was attached <i>at this moment</i>
    /// — but the string this went into is one a host freezes into the agent's instructions, so the decision
    /// is not reversible by a later <c>WithSkills</c>. That case is recorded rather than ignored; see
    /// <see cref="AttachSkillProvider"/>.
    /// </para>
    /// </summary>
    private void AppendEmbeddedSkills(StringBuilder result)
    {
        if (Skills is not null) return;
        _embeddedSkillsFrozenIntoPrompt = true;
        result.AppendLine(AgentEmbeddedResources.ReadAllSkills(SystemName).TrimEnd());
        result.AppendLine();
    }

    private void AppendPreloadedComponentSummaries(StringBuilder result)
    {
        void AppendSummary(Type t, AgentLanguages lang)
        {
            var classContexts = AgentContextCollector.GetAgentContext(t, lang);
            var summary = classContexts.Length > 0 ? string.Join(" | ", classContexts) : "*no developer instructions*";
            result.AppendLine($"- `{t.FullName}` — {summary}");
        }

        foreach (var kvp in CustomerEnums)
            foreach (var t in kvp.Value) AppendSummary(t, kvp.Key);
        foreach (var kvp in CustomerInterfaces)
            foreach (var t in kvp.Value) AppendSummary(t, kvp.Key);
        foreach (var kvp in CustomerComponents)
            foreach (var t in kvp.Value) AppendSummary(t, kvp.Key);
        foreach (var kvp in CustomerData)
            foreach (var t in kvp.Value) AppendSummary(t, kvp.Key);
    }

    /// <summary>
    /// All mode: full context for framework-built-in data types (Anchor, Offset, Size).
    /// </summary>
    public string ProvideFrameworkDataContext(AgentLanguages language = AgentLanguages.English)
    {
        var result = new StringBuilder();
        foreach (var name in TreeTypeNames($"{AIContextTreeRegistry.FrameworkRoot}/Data"))
        {
            if (AgentTypeResolver.ResolveType(name) is { } t)
                result.AppendLine(AgentContextCollector.GetDataContext(t, language));
        }
        return result.ToString();
    }

    /// <summary>
    /// All mode: full context for developer-registered data types, each in the language it was registered under.
    /// </summary>
    public string ProvideCustomerDataContext()
    {
        var result = new StringBuilder();
        foreach (var kvp in CustomerData)
            foreach (var t in kvp.Value)
                result.AppendLine(AgentContextCollector.GetDataContext(t, kvp.Key));
        return result.ToString();
    }

    /// <summary>
    /// Releases what this scope owns: running sub-agents are cancelled and awaited, and every MCP connection
    /// is torn down (for a locally launched server, its process ends). Safe to call more than once; the
    /// skill scope holds no external resource.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        // 运行作用域归 toolkit 持有；scope 结束时先取消、等后台运行收尾，再释放。
        if (_toolkit is not null)
            await _toolkit.DisposeAsync().ConfigureAwait(false);

        if (SubAgents is { } subAgents)
            await subAgents.DisposeAsync().ConfigureAwait(false);

        if (Mcp is { } mcp)
            await mcp.DisposeAsync().ConfigureAwait(false);
    }
}
