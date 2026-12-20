using Microsoft.Extensions.AI;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Tools;
using VeloxDev.AI.Workflow.Functions;
using VeloxDev.AI.Workflow;
using VeloxDev.Serialization;

namespace VeloxDev.AI.SubAgents;

/// <summary>
/// The Agent-facing view of <see cref="SubAgentScope"/>: dispatch a background sub-agent, wait for it, read
/// what it concluded, survey the roster, and cancel one.
/// <para>
/// Reach the model through <see cref="SubAgentScope.CreateContextProvider"/>, which contributes these tools
/// already wrapped so they obey the composing host's policy. Use <see cref="CreateTools(ToolPipeline, AgentPipeline)"/>
/// directly only when assembling providers by hand; the parameterless <see cref="CreateTools()"/> returns
/// them unwrapped, with no marshalling or accounting.
/// </para>
/// <para>
/// All five are asynchronous in shape even where the work is immediate. That is the contract rather than an
/// implementation detail: <c>SpawnSubAgent</c> returns a handle and runs the child in the background, so a
/// caller never waits on a child inside a tool call, and a host reading the schema sees dispatch-and-poll
/// rather than call-and-block.
/// </para>
/// </summary>
public sealed class SubAgentAgentToolkit(SubAgentScope scope, WorkflowAgentScope host)
{
    private readonly SubAgentScope _scope = scope ?? throw new ArgumentNullException(nameof(scope));
    private readonly WorkflowAgentScope _host = host ?? throw new ArgumentNullException(nameof(host));

    /// <summary>
    /// The names of the tools this toolkit registers. Exposed so that a host composing several tool sources
    /// can classify them without repeating the literals — all five are read-only with respect to the
    /// workflow graph, so a workflow host must keep them out of its mutation budget and out of its dirty
    /// marking. The workflow toolkit reads them from here for exactly that.
    /// </summary>
    public static readonly string[] ToolNames =
        ["SpawnSubAgent", "WaitSubAgents", "GetSubAgentResult", "ListSubAgents", "CancelSubAgent"];

    /// <summary>Builds the sub-agent toolkit's registrations for the shared tool registry.</summary>
    public IReadOnlyList<AgentToolRegistration> BuildRegistrations()
    {
        var functions = new AIFunction[]
        {
            AIFunctionFactory.Create(SpawnSubAgent, ToolNames[0]),
            AIFunctionFactory.Create(WaitSubAgents, ToolNames[1]),
            AIFunctionFactory.Create(GetSubAgentResult, ToolNames[2]),
            AIFunctionFactory.Create(ListSubAgents, ToolNames[3]),
            AIFunctionFactory.Create(CancelSubAgent, ToolNames[4]),
        };
        var result = new AgentToolRegistration[ToolNames.Length];
        for (var i = 0; i < ToolNames.Length; i++)
        {
            var name = ToolNames[i];
            var category = name switch
            {
                "WaitSubAgents" or "GetSubAgentResult" or "ListSubAgents" => AgentActionCategory.Read,
                "CancelSubAgent" => AgentActionCategory.Interact,
                _ => AgentActionCategory.Execute,
            };
            result[i] = new AgentToolRegistration(
                new AgentToolDescriptor
                {
                    Name = name,
                    Source = new AgentToolSource(AgentToolSourceKind.SubAgent),
                    PermissionCategory = category,
                    BudgetBucket = AgentToolBudgetBucket.Read,
                    TakesTreeGate = !IsWaitTool(name),
                },
                functions[i]);
        }
        return result;
    }

    /// <summary>
    /// Every tool this toolkit can offer, ignoring the host's switches.
    /// </summary>
    public IList<AITool> CreateAllTools()
        => [.. BuildRegistrations().Select(registration => (AITool)registration.Function)];

    /// <summary>Creates the tools, unwrapped, omitting the ones the host switched off.</summary>
    public IList<AITool> CreateTools()
        => [.. CreateAllTools().Where(tool => _host.IsToolEnabled(tool.Name))];

    /// <summary>
    /// Creates the tools wrapped so that every call obeys <paramref name="tools"/>.
    /// </summary>
    public IList<AITool> CreateTools(ToolPipeline tools, AgentPipeline? pipeline = null)
    {
        if (tools is null) throw new ArgumentNullException(nameof(tools));
        return [.. new AgentToolRegistry(BuildRegistrations())
            .SelectTools(WorkflowToolCategory.All, _host.IsToolEnabled, tools, pipeline)];
    }

    // 等孩子的那个工具不能持有树门：它要等到子代理跑完才返回，而子代理继续跑就要取同一把门 ——
    // 持门等待等于把双方一起锁死（只能等到超时）。它不读写工作流图，放行它是安全的。
    private static bool IsWaitTool(string name) => string.Equals(name, ToolNames[1], StringComparison.Ordinal);

    // ────────────────────────── the tools ──────────────────────────

    [Description("Dispatches a background sub-agent for one task and returns immediately with its id. Omitted capability arguments inherit the caller's capabilities; empty lists grant none. Unavailable requested capabilities are reported in 'dropped'.")]
    private Task<string> SpawnSubAgent(
        [Description("Task for the sub-agent to carry out.")] string task,
        [Description("Optional display title for the host's sub-agent panel; generated when omitted.")] string? name = null,
        [Description("Exact tools the sub-agent may use. Omitted inherits; empty grants none.")] string[]? allowedTools = null,
        [Description("Skills the sub-agent may read, by the names ListSkills reports. Omitted inherits; empty grants none.")] string[]? allowedSkills = null,
        [Description("MCP servers the sub-agent may use, by the names ListMcpServers reports. Omitted inherits; empty grants none.")] string[]? allowedMcpServers = null,
        [Description("Maximum total tool calls for the sub-agent and its descendants. Omitted uses the grantable remainder.")] int? maxToolCalls = null,
        [Description("Separate cap on read-only calls. Omitted inherits.")] int? maxReadToolCalls = null,
        [Description("Separate cap on graph-changing calls. Omitted inherits.")] int? maxWriteToolCalls = null,
        [Description("Whether the sub-agent may run node business code. Default false.")] bool? allowNodeExecution = null,
        [Description("Generic node commands the sub-agent may run, e.g. \"ReceiveCommand\". Default none.")] string[]? allowedGenericCommands = null,
        [Description("Ignored.")] bool? autoMarkDirty = null,
        [Description("Free-form context appended to the sub-agent's briefing.")] string? notes = null,
        [Description("Optional host-registered model name; omitted uses the host's default.")] string? model = null)
        => Task.FromResult(Spawn(new SubAgentRequest
        {
            Task = task,
            Name = name,
            AllowedTools = allowedTools,
            AllowedSkills = allowedSkills,
            AllowedMcpServers = allowedMcpServers,
            MaxToolCalls = maxToolCalls,
            MaxReadToolCalls = maxReadToolCalls,
            MaxWriteToolCalls = maxWriteToolCalls,
            AllowNodeExecution = allowNodeExecution,
            AllowedGenericCommands = allowedGenericCommands,
            AutoMarkDirty = autoMarkDirty,
            Notes = notes,
            Model = model,
        }));

    private string Spawn(SubAgentRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Task))
            return Refused("A sub-agent needs a task. Say what it should do and dispatch it again.");

        var id = _scope.TrySpawn(request, out var refusal);
        if (id is null || refusal is not null)
            return Refused(refusal ?? "The sub-agent was not dispatched.");

        var row = _scope.Snapshot.FirstOrDefault(s => s.Id == id);
        var dropped = row?.DroppedRequests ?? [];
        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["id"] = id,
            ["name"] = row?.Name ?? string.Empty,
            ["depth"] = row?.Depth ?? 0,
            ["maxToolCalls"] = row?.MaxToolCalls,
            ["grantedToolCount"] = row?.GrantedToolCount ?? 0,
            ["grantedSkillCount"] = row?.GrantedSkillCount ?? 0,
            ["grantedMcpServerCount"] = row?.GrantedMcpServerCount ?? 0,
            ["dropped"] = VeloxJsonValue.From(dropped),
            ["message"] = dropped.Count > 0
                ? "Dispatched, but not with everything you asked for — read \"dropped\". Call WaitSubAgents to collect its report."
                : "Dispatched. Call WaitSubAgents to collect its report.",
        }.ToJson();
    }

    [Description("Waits for dispatched sub-agents to finish or until timeoutMs elapses, then returns each one's state and completed reports. Specific ids limit the wait; omitted waits for all running sub-agents.")]
    private async Task<string> WaitSubAgents(
        [Description("The ids to wait for, as returned by SpawnSubAgent. Omitted, every sub-agent still running is waited for.")] string[]? ids = null,
        [Description("Maximum wait in milliseconds. Default 60000.")] int? timeoutMs = null)
    {
        var timeout = Math.Max(0, timeoutMs ?? 60_000);
        var (rows, timedOut) = await _scope.WaitAsync(ids, timeout).ConfigureAwait(false);

        var agents = new VeloxJsonArray();
        foreach (var row in rows)
        {
            var agent = new VeloxJsonObject
            {
                ["id"] = row.Id,
                ["name"] = row.Name,
                ["depth"] = row.Depth,
                ["state"] = row.State.ToString(),
                ["stateText"] = row.StateText,
                ["callCount"] = row.CallCount,
            };

            if (row.Result is { Length: > 0 } result)
            {
                var (text, truncated) = Truncate(result, 4000);
                agent["result"] = text;
                if (truncated) agent["truncated"] = true;
            }
            if (row.Error is { Length: > 0 } error) agent["error"] = error;
            if (row.DroppedRequests.Count > 0) agent["dropped"] = VeloxJsonValue.From(row.DroppedRequests);

            agents.Add(agent);
        }

        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["timedOut"] = timedOut,
            ["agents"] = agents,
            ["message"] = rows.Count == 0
                ? "No sub-agent matched. Nothing is running that you dispatched."
                : timedOut
                    ? "The timeout elapsed before every sub-agent finished; the ones still running are marked as such. Wait again to collect them."
                    : "Every sub-agent you waited for has finished.",
        }.ToJson();
    }

    [Description("Reads one sub-agent's state and, when finished, its full report. maxChars caps the report (default 64 KiB); 0 removes the cap.")]
    private Task<string> GetSubAgentResult(
        [Description("The id returned by SpawnSubAgent.")] string id,
        [Description("Maximum characters of the report text. 0 = no cap.")] int maxChars = 65536)
        => Task.FromResult(Describe(_scope.GetResult(id), id, maxChars));

    [Description("Lists the sub-agents this agent dispatched with state, depth, call count and a task preview.")]
    private Task<string> ListSubAgents()
    {
        var rows = _scope.List();
        var agents = new VeloxJsonArray();
        foreach (var row in rows)
        {
            var (task, _) = Truncate(row.Task, 120);
            agents.Add(new VeloxJsonObject
            {
                ["id"] = row.Id,
                ["name"] = row.Name,
                ["depth"] = row.Depth,
                ["state"] = row.State.ToString(),
                ["stateText"] = row.StateText,
                ["callCount"] = row.CallCount,
                ["task"] = task,
            });
        }

        return Task.FromResult(new VeloxJsonObject
        {
            ["status"] = "ok",
            ["count"] = rows.Count,
            ["running"] = rows.Count(r => r.IsRunning),
            ["agents"] = agents,
        }.ToJson());
    }

    [Description("Stops a dispatched sub-agent and reports it as Cancelled.")]
    private Task<string> CancelSubAgent(
        [Description("The id returned by SpawnSubAgent.")] string id)
        => Task.FromResult(Describe(_scope.Cancel(id), id));

    // ────────────────────────── rendering ──────────────────────────

    /// <summary>
    /// The live block: what the model's own children are doing right now, and — for a spawned agent — the
    /// facts of its own dispatch that no provider of its own could otherwise know.
    /// </summary>
    internal string BuildRosterBlock()
    {
        var sb = new StringBuilder();

        var briefing = _scope.Briefing;
        if (briefing is not null) AppendBriefing(sb, briefing, MayDispatch);

        var rows = _scope.Snapshot;
        if (rows.Count > 0)
        {
            if (sb.Length > 0) sb.AppendLine();
            sb.AppendLine("### Your sub-agents");
            foreach (var row in rows)
            {
                var (task, _) = Truncate(row.Task, 100);
                sb.Append("- ").Append(row.Name)
                  .Append(" [").Append(row.Id[..8]).Append("] ")
                  .Append(row.State)
                  .Append(" · ").Append(row.CallCount).Append(" calls")
                  .Append(" · ").Append(task);

                if (row.Result is { Length: > 0 } result)
                {
                    var (preview, _) = Truncate(result.Replace('\n', ' '), 200);
                    sb.AppendLine().Append("  → ").Append(preview);
                }
                else if (row.Error is { Length: > 0 } error)
                {
                    sb.AppendLine().Append("  ! ").Append(error);
                }
                else
                {
                    sb.AppendLine();
                }
            }
        }

        return sb.ToString().TrimEnd();
    }

    private static void AppendBriefing(StringBuilder sb, ChildBriefing briefing, bool mayDispatch)
    {
        sb.AppendLine("## About you");
        sb.AppendLine();
        sb.AppendLine($"You are a background sub-agent at depth {briefing.Depth}.");
        if (briefing.MaxToolCalls is { } budget)
            sb.AppendLine($"You and anything you dispatch may make at most {budget} tool calls in total.");
        if (!string.IsNullOrWhiteSpace(briefing.Notes))
            sb.AppendLine($"The agent that dispatched you added: {briefing.Notes!.Trim()}");

        // Skills and servers are named here only when the spawn narrowed them. They are then part of what
        // this spawn granted rather than of the host's standing configuration — a child given two of its
        // parent's nine skills has no other way to learn which two — and when nothing was narrowed the
        // child's own skill and MCP providers already say what they contribute, so reading out the roster
        // again is pure length on every turn.
        if (briefing.Narrowed && briefing.GrantedSkills.Count > 0)
            sb.AppendLine().AppendLine("Skills you may read, and no others: " + string.Join(", ", briefing.GrantedSkills) + ".");
        if (briefing.Narrowed && briefing.GrantedMcpServers.Count > 0)
            sb.AppendLine().AppendLine("MCP servers you may use: " + string.Join(", ", briefing.GrantedMcpServers) + ".");

        if (briefing.Dropped.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("It asked for these on your behalf and did not get them — you do not have them:");
            foreach (var line in briefing.Dropped) sb.Append("- ").AppendLine(line);
        }

        if (!briefing.CanSpawn)
            sb.AppendLine().AppendLine("Sub-agent dispatch is unavailable: you are at the depth limit.");
        else if (mayDispatch)
            sb.AppendLine().AppendLine("Sub-agent dispatch is available; dispatched sub-agents spend from the same budget.");
    }

    /// <summary>
    /// Whether this scope's own model is offered the dispatch tool. Read off the switch the toolkit filters by,
    /// so this and <see cref="CreateTools()"/> cannot disagree about what the model can see.
    /// </summary>
    private bool MayDispatch => _host.IsToolEnabled(ToolNames[0]);

    /// <summary>One child, described for the two tools that report a single handle.</summary>
    private static string Describe(SubAgentSummary? row, string id, int maxChars = 0)
    {
        if (row is null)
            return Refused($"No sub-agent with id '{id}' was dispatched by you. Call ListSubAgents to see the ones you dispatched.");

        var result = new VeloxJsonObject
        {
            ["status"] = "ok",
            ["id"] = row.Id,
            ["name"] = row.Name,
            ["depth"] = row.Depth,
            ["state"] = row.State.ToString(),
            ["stateText"] = row.StateText,
            ["callCount"] = row.CallCount,
            ["maxToolCalls"] = row.MaxToolCalls,
            ["grantedToolCount"] = row.GrantedToolCount,
            ["grantedSkillCount"] = row.GrantedSkillCount,
            ["grantedMcpServerCount"] = row.GrantedMcpServerCount,
        };

        if (row.DroppedRequests.Count > 0) result["dropped"] = VeloxJsonValue.From(row.DroppedRequests);
        if (row.Result is { Length: > 0 })
        {
            if (maxChars > 0)
            {
                var (text, truncated) = Truncate(row.Result, maxChars);
                result["result"] = text;
                if (truncated) result["truncated"] = true;
            }
            else
            {
                result["result"] = row.Result;
            }
        }
        if (row.Error is { Length: > 0 }) result["error"] = row.Error;

        return result.ToJson();
    }

    /// <summary>
    /// Cuts a payload to fit a caller's context, saying whether it did. The marker is put inside the text
    /// rather than only in a flag: a model reading the value alone must be able to tell a complete report
    /// from one that was cut, or it will treat a truncated conclusion as the whole answer.
    /// </summary>
    private static (string Text, bool Truncated) Truncate(string text, int limit)
        => text.Length <= limit
            ? (text, false)
            : (text[..limit] + $"\n…[truncated: {text.Length - limit} more characters — call GetSubAgentResult for the whole report]", true);

    private static string Refused(string message)
        => throw new AgentToolException(AgentToolErrorCodes.Failed, message);
}
