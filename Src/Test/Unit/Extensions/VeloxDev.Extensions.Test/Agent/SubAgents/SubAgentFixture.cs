using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Skills;
using VeloxDev.AI.SubAgents;
using VeloxDev.AI.Workflow;
using VeloxDev.AI.Workflow.Functions;
using VeloxDev.WorkflowSystem;


namespace VeloxDev.Extensions.Test.Agent.SubAgents;

internal sealed class SubAgentFixture : IAsyncDisposable
{
    public SubAgentFixture(
        IChatClient? client = null,
        Func<WorkflowAgentScope, AIAgent>? factory = null,
        SynchronizationContext? ui = null,
        int? maxToolCalls = null,
        int? maxDepth = null,
        int? spawnBudget = null,
        SkillScope? skills = null,
        McpScope? mcp = null,
        IEnumerable<AITool>? customTools = null,
        AgentLanguages language = AgentLanguages.English)
    {
        Tree = new TreeDefaultViewModel();
        Tree.GetHelper().CreateNode(new NodeDefaultViewModel());

        Scope = new WorkflowAgentScope(Tree);
        if (maxToolCalls is { } cap) Scope.ConfigureMaxToolCalls(cap);
        Scope.SetSynchronizationContext(ui);
        Scope.ConfigurePromptLanguage(language);

        // Attached before the sub-agent subsystem, in the order the README documents for a host: the
        // narrowing reads these off the parent at spawn time, so what the parent is configured with has to
        // be settled first.
        if (skills is not null) Scope.SetSkills(skills);
        if (mcp is not null) Scope.SetMcps(mcp);
        if (customTools is not null) Scope.SetTools("Notes about the custom tools.", [.. customTools]);

        SubAgents = factory is not null
            ? new SubAgentScope(factory)
            : SubAgentScope.ForClient(client ?? new InstantChatClient());
        if (maxDepth is { } depth) SubAgents.SetSubAgentDepth(depth);
        if (spawnBudget is { } budget) SubAgents.SetSpawnBudget(budget);

        Scope.SetSubAgents(SubAgents);
    }

    public TreeDefaultViewModel Tree { get; }
    public WorkflowAgentScope Scope { get; }
    public SubAgentScope SubAgents { get; }

    /// <summary>The rows as they stand, read through the snapshot so a background child cannot race it.</summary>
    public IReadOnlyList<SubAgentSummary> Rows => SubAgents.Snapshot;

    /// <summary>
    /// The scope a spawned row stands for, reached the way the tree panel reaches it. This is what a test
    /// inspects to see what a child was actually given, as opposed to what it was told it was given.
    /// </summary>
    public WorkflowAgentScope ChildScope(string id) => SubAgents.SubAgentsOf(id)?.Parent
        ?? throw new InvalidOperationException($"No child scope for '{id}'.");

    /// <summary>The subsystem a spawned row may itself spawn with — the edge the tree panel walks.</summary>
    public SubAgentScope ChildSubAgents(string id) => SubAgents.SubAgentsOf(id)
        ?? throw new InvalidOperationException($"No child subsystem for '{id}'.");

    /// <summary>
    /// The subsystem of a descendant, reached by walking down from the root one row at a time.
    /// <para>
    /// A roster holds only its own direct children — deliberately, so one branch cannot enumerate another —
    /// so a grandchild is reachable only through the row that dispatched it. That is also the walk the tree
    /// panel makes, which is why the fixture does it here rather than holding a flat handle table a panel
    /// could never have.
    /// </para>
    /// </summary>
    public SubAgentScope DescendantSubAgents(params string[] path)
    {
        var scope = SubAgents;
        foreach (var id in path)
            scope = scope.SubAgentsOf(id)
                ?? throw new InvalidOperationException($"No child subsystem for '{id}' along that path.");
        return scope;
    }

    /// <summary>The workflow scope a descendant stands for, reached the same way.</summary>
    public WorkflowAgentScope DescendantScope(params string[] path)
        => DescendantSubAgents(path).Parent
            ?? throw new InvalidOperationException("The subsystem along that path was never attached to a scope.");

    /// <summary>One row from the immutable snapshot — the thread-safe half of the roster.</summary>
    public SubAgentSummary RowOf(string id) => Rows.FirstOrDefault(r => r.Id == id)
        ?? throw new InvalidOperationException($"No row '{id}'.");

    /// <summary>
    /// One row as the panel holds it. Only for the spawn-time fields the snapshot reduces — the granted
    /// names — which a test asserts on; anything thread-sensitive goes through <see cref="RowOf"/>.
    /// </summary>
    public SubAgentStatusViewModel RowVm(string id) => SubAgents.Children.FirstOrDefault(r => r.Id == id)
        ?? throw new InvalidOperationException($"No row '{id}'.");

    /// <summary>
    /// The workflow tool surface a scope actually offers, reached the way the model reaches it rather than
    /// rebuilt by hand. Comparing this with what a spawn reported is what turns "capability narrowing" from
    /// a claim in a row into a fact about the child.
    /// </summary>
    public static HashSet<string> SurfaceOf(WorkflowAgentScope scope)
        => [.. scope.ProvideTools().Select(t => t.Name)];

    private static IReadOnlyList<AITool> ScopeTools(WorkflowAgentScope scope)
        => [.. scope.CreateContextProviders().OfType<WorkflowAgentContextProvider>().Single().BuildContext().Tools ?? []];

    /// <summary>Everything a scope's model is actually shown, from every source there is.</summary>
    /// <remarks>
    /// <see cref="SurfaceOf"/> is the workflow toolkit alone. That is the whole surface for a scope with no
    /// subsystems attached and only part of it for one that has them — and the part it leaves out is exactly
    /// what changes when a grant does, so a claim about "what the child holds" has to be made against this.
    /// </remarks>
    public static HashSet<string> FullSurfaceOf(WorkflowAgentScope scope)
    {
        var all = SurfaceOf(scope);
        all.UnionWith(SubAgentSurfaceOf(scope));
        all.UnionWith(SkillSurfaceOf(scope));
        all.UnionWith(McpSurfaceOf(scope));
        return all;
    }

    /// <summary>The sub-agent tools a scope's providers contribute, which the workflow toolkit never holds.</summary>
    public static HashSet<string> SubAgentSurfaceOf(WorkflowAgentScope scope)
        => [.. ScopeTools(scope)
            .Select(t => t.Name)
            .Where(SubAgentAgentToolkit.ToolNames.Contains)];

    /// <summary>
    /// The skill tools a scope's providers contribute. Reached this way rather than through
    /// <see cref="SurfaceOf"/> because the skill tools never enter the workflow toolkit — they arrive with
    /// the skill subsystem's own provider, which is exactly why narrowing them could not be a matter of
    /// tool names and had to be a narrowed view of the source instead.
    /// </summary>
    public static HashSet<string> SkillSurfaceOf(WorkflowAgentScope scope)
        => [.. ScopeTools(scope)
            .Select(t => t.Name)
            .Where(SkillAgentToolkit.ToolNames.Contains)];

    /// <summary>The MCP tools a scope's providers contribute, for the same reason as the skill ones.</summary>
public static HashSet<string> McpSurfaceOf(WorkflowAgentScope scope)
        => [.. ScopeTools(scope)
            .Select(t => t.Name)
            .Where(n => McpAgentToolkit.ToolNames.Contains(n)
                        || n.StartsWith("mcp__", StringComparison.Ordinal))];

    /// <summary>The custom tools a scope's own toolkit holds, by name.</summary>
    public static HashSet<string> CustomSurfaceOf(WorkflowAgentScope scope, IEnumerable<string> candidates)
        => [.. scope.ProvideTools()
            .Where(t => candidates.Contains(t.Name, StringComparer.Ordinal))
            .Select(t => t.Name)];

    /// <summary>
    /// Everything a scope's providers would put in front of its model this turn, concatenated — the closest
    /// a test can get to what the model reads, which is where a child's briefing about its own grant lives.
    /// <para>
    /// Written as three typed folds rather than one over <see cref="AIContextProvider"/>, because
    /// <c>BuildContext</c> is internal to each subsystem's own provider type and does not exist on the base.
    /// </para>
    /// </summary>
    public static string PromptOf(WorkflowAgentScope scope)
    {
        var parts = new List<string>();
        foreach (var provider in scope.CreateContextProviders())
            parts.Add(provider switch
            {
                WorkflowAgentContextProvider p => p.BuildContext().Instructions ?? string.Empty,
                SubAgentAgentContextProvider p => p.BuildContext().Instructions ?? string.Empty,
                SkillAgentContextProvider p => p.BuildContext().Instructions ?? string.Empty,
                McpAgentContextProvider p => p.BuildContext().Instructions ?? string.Empty,
                _ => string.Empty,
            });

        return string.Join("\n", parts);
    }

    /// <summary>Every tool a scope's providers contribute, whichever subsystem they come from.</summary>
    public static AIFunction ProviderToolOf(WorkflowAgentScope scope, string toolName)
        => ScopeTools(scope).OfType<AIFunction>()
            .FirstOrDefault(t => string.Equals(t.Name, toolName, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"No provider of that scope contributes '{toolName}'.");

    /// <summary>The tools the sub-agent subsystem contributes to the host — the five it manages children with.</summary>
    public IEnumerable<AITool> Tools
        => ScopeTools(Scope).Where(t => SubAgentAgentToolkit.ToolNames.Contains(t.Name));

    /// <summary>Invokes one of the sub-agent tools and returns its text result.</summary>
    public string Invoke(string toolName, params (string Name, object? Value)[] args)
    {
        var tool = Tools.OfType<AIFunction>()
            .FirstOrDefault(t => string.Equals(t.Name, toolName, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Tool '{toolName}' was not contributed.");

        return InvokeTool(tool, args);
    }

    /// <summary>
    /// Invokes one tool of a scope's own surface, reached the way the model reaches it — wrapped, gated by
    /// that scope's budget, and counted against its ledger.
    /// </summary>
    public static string InvokeOn(WorkflowAgentScope scope, string toolName, params (string Name, object? Value)[] args)
    {
        var tool = scope.ProvideTools().OfType<AIFunction>()
            .FirstOrDefault(t => string.Equals(t.Name, toolName, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Tool '{toolName}' is not on that scope's surface.");

        return InvokeTool(tool, args);
    }

    /// <summary>Invokes a tool directly, bypassing the surface filter the scope applies.</summary>
    public static string InvokeTool(AIFunction tool, params (string Name, object? Value)[] args)
    {
        var aiArgs = new AIFunctionArguments();
        foreach (var (name, value) in args)
            if (value is not null) aiArgs[name] = value;

        var result = tool.InvokeAsync(aiArgs, CancellationToken.None).AsTask().GetAwaiter().GetResult();
        return result switch
        {
            string text => text,
            JsonElement element => element.GetString() ?? string.Empty,
            _ => result?.ToString() ?? string.Empty,
        };
    }

    /// <summary>Finds a tool by name among those a toolkit can offer, whether or not the switch is on.</summary>
    public static AIFunction ToolOn(WorkflowAgentToolkit toolkit, string toolName)
        => (AIFunction?)toolkit.CreateAllTools()
            .FirstOrDefault(t => string.Equals(t.Name, toolName, StringComparison.OrdinalIgnoreCase))
        ?? throw new InvalidOperationException($"Tool '{toolName}' is not in that toolkit.");

    /// <summary>
    /// One of the sub-agent tools as a given scope contributes it. Used to ask a <i>child</i> what it can
    /// see, which is the only way to show that a child's view of the roster does not include its siblings.
    /// </summary>
    public static AIFunction SubAgentToolOf(WorkflowAgentScope scope, string toolName)
        => ScopeTools(scope).OfType<AIFunction>()
            .FirstOrDefault(t => string.Equals(t.Name, toolName, StringComparison.OrdinalIgnoreCase))
        ?? throw new InvalidOperationException($"'{toolName}' was not contributed to that scope.");

    /// <summary>Dispatches a child and returns its id, failing loudly on a refusal.</summary>
    public string Spawn(string task, params (string Name, object? Value)[] args)
    {
        var reply = JObject.Parse(Invoke("SpawnSubAgent", [("task", task), .. args]));
        if ((string?)reply["status"] != "ok")
            throw new InvalidOperationException($"The spawn was refused: {reply["message"]}");
        return (string)reply["id"]!;
    }

    /// <summary>Waits until the predicate holds, so a background child can settle.</summary>
    public static void WaitFor(Func<bool> predicate, int timeoutMs = 5000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!predicate())
        {
            if (Environment.TickCount64 > deadline) throw new TimeoutException($"The condition was not met within {timeoutMs} ms.");
            Thread.Sleep(5);
        }
    }

    public async ValueTask DisposeAsync() => await SubAgents.DisposeAsync().ConfigureAwait(false);
}