using Microsoft.Extensions.AI;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Workflow;
using VeloxDev.Serialization;
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Sessions;
using VeloxDev.AI.Skills;
using VeloxDev.AI.SubAgents;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.AI.Workflow.Functions;

/// <summary>
/// Provides MAF-compatible <see cref="AITool"/> instances that give an Agent
/// full operational control over a single <see cref="ITreeComponent"/>.
/// All JSON output uses <see cref="VeloxJsonFormat.Compact"/> to minimize token consumption.
/// </summary>
public sealed class WorkflowAgentToolkit : IDisposable
{
    private readonly WorkflowAgentScope _scope;
    private WorkflowStateTracker _tracker;
    private readonly ToolCallLedger _ledger;
    private ITreeComponent Tree => _scope.Tree;

    // 最近一次编译的产物：GetCompileStatus 不重新编译，编译身份从这张图上读。
    private CompiledGraph? _lastCompiledGraph;

    /// <summary>
    /// Creates the toolkit for a scope that owns the session's tool-call allowance.
    /// </summary>
    public WorkflowAgentToolkit(WorkflowAgentScope scope) : this(scope, null)
    {
    }

    /// <summary>
    /// Creates the toolkit for a scope whose allowance is a share of another scope's.
    /// </summary>
    /// <param name="scope">The scope being served.</param>
    /// <param name="outerLedger">
    /// The ledger of the scope that spawned <paramref name="scope"/>, or <c>null</c> when nobody did. Every
    /// call counted here is counted there too, which is what makes <paramref name="scope"/>'s caps a
    /// narrowing of its parent's rather than a second budget beside it.
    /// </param>
    internal WorkflowAgentToolkit(WorkflowAgentScope scope, ToolCallLedger? outerLedger)
    {
        _scope = scope ?? throw new ArgumentNullException(nameof(scope));
        _tracker = new WorkflowStateTracker(_scope.Tree);
        _ledger = new ToolCallLedger(_scope, outerLedger);
    }

    // 树被换掉后，绑定旧树的 tracker、编译产物、检查点位置与后台句柄都作废。
    internal void OnTreeChanged(AgentSessionRouter sessionRouter)
    {
        _tracker = new WorkflowStateTracker(_scope.Tree);
        _lastCompiledGraph = null;
        _lastCheckpointStore = null;
        if (_tools is not null) _tools.SessionRouter = sessionRouter;

        var runs = TakeRuns();
        foreach (var run in runs)
        {
            run.Cts.Cancel();
            run.Dispose();
        }
    }

    /// <summary>
    /// This scope's place in the session's call accounting — handed to a spawned sub-agent's toolkit as its
    /// <paramref name="outerLedger"/>.
    /// </summary>
    internal ToolCallLedger Ledger => _ledger;

    /// <summary>
    /// Creates the AI tools for workflow operations within the scoped tree, optionally restricted
    /// to the given <see cref="WorkflowToolCategory"/> flags. Every tool is wrapped with
    /// <see cref="TrackedAIFunction"/> so that tracking is invoked after each call.
    /// Developer-registered custom tools are always included regardless of <paramref name="categories"/>.
    /// <para>
    /// Tools switched off via <see cref="WorkflowAgentScope.SetToolEnabled"/> are omitted, whichever
    /// category is asked for — this method is the single point that decides what reaches the model, so a
    /// switch cannot be honoured in one path and ignored in another.
    /// </para>
    /// </summary>
    public IList<AITool> CreateTools(WorkflowToolCategory categories = WorkflowToolCategory.All)
        => [.. CreateAllTools(categories).Where(t =>
            string.Equals(t.Name, ResetBudgetToolName, StringComparison.OrdinalIgnoreCase)
            || _scope.IsToolEnabled(t.Name))];

    /// <summary>
    /// Every tool this toolkit can offer — the built-ins for <paramref name="categories"/>, the custom
    /// ones, and no per-tool filtering. This is what a host UI enumerates to show the switchable surface;
    /// <see cref="CreateTools(WorkflowToolCategory)"/> is what the model is shown.
    /// </summary>
    internal IList<AITool> CreateAllTools(WorkflowToolCategory categories = WorkflowToolCategory.All)
    {
        // toolkit 可能早于树的容器绑定创建；这里再试一次，已物化时是空操作。
        _scope.EnsureScopedTools();

        AITool T(Delegate method, string name, AgentActionCategory action)
            => new TrackedAIFunction(AIFunctionFactory.Create(method, name), Tools, _scope.Pipeline, action);

        var tools = new List<AITool>();

        void Add(WorkflowToolCategory category, params AITool[] items)
        {
            if ((categories & category) == category)
                tools.AddRange(items);
        }

        // ── Query (read-only inspection) ──
        Add(WorkflowToolCategory.Query,
            T(ListNodes, nameof(ListNodes), AgentActionCategory.Read),
            T(GetAgentSelection, nameof(GetAgentSelection), AgentActionCategory.Read),
            T(GetNodeDetail, nameof(GetNodeDetail), AgentActionCategory.Read),
            T(GetNodeDetailById, nameof(GetNodeDetailById), AgentActionCategory.Read),
            T(ReadComponentProperty, nameof(ReadComponentProperty), AgentActionCategory.Read),
            T(ListConnections, nameof(ListConnections), AgentActionCategory.Read),
            T(GetTypeSchema, nameof(GetTypeSchema), AgentActionCategory.Read),
            T(GetWorkflowSummary, nameof(GetWorkflowSummary), AgentActionCategory.Read),
            T(GetComponentContext, nameof(GetComponentContext), AgentActionCategory.Read),
            T(ListComponentCommands, nameof(ListComponentCommands), AgentActionCategory.Read),
            T(FindNodes, nameof(FindNodes), AgentActionCategory.Read),
            T(ResolveSlotId, nameof(ResolveSlotId), AgentActionCategory.Read),
            T(ListSlotProperties, nameof(ListSlotProperties), AgentActionCategory.Read),
            T(GetEnumSlotByValue, nameof(GetEnumSlotByValue), AgentActionCategory.Read),
            T(GetLinkDetail, nameof(GetLinkDetail), AgentActionCategory.Read),
            T(ListCreatableTypes, nameof(ListCreatableTypes), AgentActionCategory.Read),
            T(ValidateWorkflow, nameof(ValidateWorkflow), AgentActionCategory.Read),
            T(GetFullTopology, nameof(GetFullTopology), AgentActionCategory.Read),
            T(GetWorkflowState, nameof(GetWorkflowState), AgentActionCategory.Read),
            T(CompileWorkflow, nameof(CompileWorkflow), AgentActionCategory.Read),
            T(CompileNodeResult, nameof(CompileNodeResult), AgentActionCategory.Read),
            T(InspectPlan, nameof(InspectPlan), AgentActionCategory.Read),
            T(InspectEngineGraph, nameof(InspectEngineGraph), AgentActionCategory.Read),
            T(GetCompileStatus, nameof(GetCompileStatus), AgentActionCategory.Read),
            T(GetExecutionLog, nameof(GetExecutionLog), AgentActionCategory.Read),
            T(SerializeWorkflow, nameof(SerializeWorkflow), AgentActionCategory.Read),
            T(LocateNode, nameof(LocateNode), AgentActionCategory.Read),
            T(LocateSlot, nameof(LocateSlot), AgentActionCategory.Read),
            T(LocateLink, nameof(LocateLink), AgentActionCategory.Read),
            T(ListCompiledRuns, nameof(ListCompiledRuns), AgentActionCategory.Read));

        // ── State tracking / diff / dirty ──
        Add(WorkflowToolCategory.State,
            T(TakeSnapshot, nameof(TakeSnapshot), AgentActionCategory.Read),
            T(GetChangesSinceSnapshot, nameof(GetChangesSinceSnapshot), AgentActionCategory.Read),
            T(MarkDirty, nameof(MarkDirty), AgentActionCategory.Edit));

        // ── Structural mutation (each tool executes exactly one component command — no bundled
        // multi-step gestures, so the framework's undo/redo stack stays the source of truth) ──
        Add(WorkflowToolCategory.Mutation,
            T(MoveNode, nameof(MoveNode), AgentActionCategory.Edit),
            T(SetNodePosition, nameof(SetNodePosition), AgentActionCategory.Edit),
            T(ResizeNode, nameof(ResizeNode), AgentActionCategory.Edit),
            T(DeleteNode, nameof(DeleteNode), AgentActionCategory.Edit),
            T(DeleteSlot, nameof(DeleteSlot), AgentActionCategory.Edit),
            T(ConnectSlots, nameof(ConnectSlots), AgentActionCategory.Edit),
            T(ConnectSlotsById, nameof(ConnectSlotsById), AgentActionCategory.Edit),
            T(ConnectByProperty, nameof(ConnectByProperty), AgentActionCategory.Edit),
            T(DisconnectSlots, nameof(DisconnectSlots), AgentActionCategory.Edit),
            T(DisconnectSlotsById, nameof(DisconnectSlotsById), AgentActionCategory.Edit),
            T(SetSlotChannel, nameof(SetSlotChannel), AgentActionCategory.Edit),
            T(SetEnumSlotChannel, nameof(SetEnumSlotChannel), AgentActionCategory.Edit),
            T(ConnectEnumSlot, nameof(ConnectEnumSlot), AgentActionCategory.Edit),
            T(PatchNodeProperties, nameof(PatchNodeProperties), AgentActionCategory.Edit),
            T(PatchComponentById, nameof(PatchComponentById), AgentActionCategory.Edit),
            T(CreateNode, nameof(CreateNode), AgentActionCategory.Edit),
            T(CreateSlotOnNode, nameof(CreateSlotOnNode), AgentActionCategory.Edit),
            T(AddSlotToCollection, nameof(AddSlotToCollection), AgentActionCategory.Edit),
            T(RemoveSlotFromCollection, nameof(RemoveSlotFromCollection), AgentActionCategory.Edit),
            T(SetEnumSlotCollection, nameof(SetEnumSlotCollection), AgentActionCategory.Edit),
            T(Undo, nameof(Undo), AgentActionCategory.Edit),
            T(Redo, nameof(Redo), AgentActionCategory.Edit),
            T(ClearHistory, nameof(ClearHistory), AgentActionCategory.Edit),
            T(LoadWorkflow, nameof(LoadWorkflow), AgentActionCategory.Edit),
            T(ClearFinishedRuns, nameof(ClearFinishedRuns), AgentActionCategory.Read));

        // File-backed save/load exist only when the host names a directory. They take a relative path, so the
        // model cannot choose an arbitrary location; a scope without the directory keeps the old surface.
        if (_scope.WorkflowDirectory is not null
            && (categories & WorkflowToolCategory.Mutation) == WorkflowToolCategory.Mutation)
        {
            tools.Add(T(SaveWorkflowToFile, nameof(SaveWorkflowToFile), AgentActionCategory.Edit));
            tools.Add(T(LoadWorkflowFromFile, nameof(LoadWorkflowFromFile), AgentActionCategory.Edit));
        }

        // ── Node execution (gated by WithAllowNodeExecution) ──
        Add(WorkflowToolCategory.Execution,
            T(ExecuteNode, nameof(ExecuteNode), AgentActionCategory.Execute),
            T(ExecuteNodes, nameof(ExecuteNodes), AgentActionCategory.Execute),
            T(BroadcastNode, nameof(BroadcastNode), AgentActionCategory.Execute),
            T(ReverseBroadcastNode, nameof(ReverseBroadcastNode), AgentActionCategory.Execute),
            // Chain-level entry: drives the compiled graph with the execution engine
            // (the demo's Run path). Distinct from ExecuteNode (node-level EXEC).
            T(RunCompiledWorkflow, nameof(RunCompiledWorkflow), AgentActionCategory.Execute),
            // Terminal/result entry: compute a single node's result from its ancestor cone.
            T(GetNodeResult, nameof(GetNodeResult), AgentActionCategory.Execute),
            // The same run, but handed back as a handle so the Agent can hold / let go / stop / follow it.
            T(StartCompiledWorkflow, nameof(StartCompiledWorkflow), AgentActionCategory.Execute),
            T(ContinueCompiledWorkflow, nameof(ContinueCompiledWorkflow), AgentActionCategory.Execute),
            T(GetCompiledRunStatus, nameof(GetCompiledRunStatus), AgentActionCategory.Read),
            T(PauseCompiledRun, nameof(PauseCompiledRun), AgentActionCategory.Execute),
            T(ResumeCompiledRun, nameof(ResumeCompiledRun), AgentActionCategory.Execute),
            T(StopCompiledRun, nameof(StopCompiledRun), AgentActionCategory.Execute));

        // ── Generic command execution (gated by WithAllowedGenericCommands) ──
        Add(WorkflowToolCategory.Command,
            T(ExecuteCommandOnNode, nameof(ExecuteCommandOnNode), AgentActionCategory.Execute),
            T(ExecuteCommandById, nameof(ExecuteCommandById), AgentActionCategory.Execute));

        // ── Graph traversal ──
        Add(WorkflowToolCategory.Graph,
            T(SearchForward, nameof(SearchForward), AgentActionCategory.Read),
            T(SearchReverse, nameof(SearchReverse), AgentActionCategory.Read),
            T(SearchAllRelative, nameof(SearchAllRelative), AgentActionCategory.Read),
            T(IsConnected, nameof(IsConnected), AgentActionCategory.Read),
            T(FindPath, nameof(FindPath), AgentActionCategory.Read));

        // ── Layout ──
        // The tree owns the solution: these tools read the registered IWorkflowLayoutSolver, preview it
        // without writing (DryRun), or run it through the same Tree.Arrange path the GUI menu uses.
        Add(WorkflowToolCategory.Layout,
            T(GetLayoutInfo, nameof(GetLayoutInfo), AgentActionCategory.Read),
            T(PreviewLayout, nameof(PreviewLayout), AgentActionCategory.Read),
            T(ArrangeLayout, nameof(ArrangeLayout), AgentActionCategory.Edit));

        // ── Analytics ──
        Add(WorkflowToolCategory.Analytics,
            T(GetNodeStatistics, nameof(GetNodeStatistics), AgentActionCategory.Read));

        // ── Composite ──
        // No composite/bundled tools: every operation is a single component-command step so the
        // undo/redo stack (owned by Core) is never bypassed or double-submitted.

        // ── Interaction (only registered when handlers are configured AND level > 0) ──
        // Registered whenever the host gave a handler, and never gated by the mode: asking is how a plan gets
        // agreed to, so a mode that removed these would leave the Agent able only to refuse.
        if (_scope.HasSelectionHandler)
            Add(WorkflowToolCategory.Interaction, T(RequestSelection, nameof(RequestSelection), AgentActionCategory.Interact));
        if (_scope.HasConfirmationHandler)
            Add(WorkflowToolCategory.Interaction, T(RequestConfirmation, nameof(RequestConfirmation), AgentActionCategory.Interact));

        // Merge developer-registered custom tools (always included). AIFunction-typed tools are
        // wrapped with TrackedAIFunction so they get the same UI-thread marshalling, MaxToolCalls
        // accounting, ToolCalled callback and auto-dirty handling as the built-in tools. Non-AIFunction
        // tools (e.g. raw MCP client tools) are added as-is.
        // Always offered, whatever categories were asked for: this is the way out of a budget the host set,
        // and it would be useless if it disappeared exactly when the budget ran out.
        // The Agent's own two mode transitions. Registered when there is a handler to ask, like the other
        // interaction tools: entering plan is a change the user should see, and exiting it is what turns a
        // plan into work — neither is something to do silently. There is no tool for a wider mode.
        if (_scope.HasConfirmationHandler)
        {
            tools.Add(T(EnterPlanMode, nameof(EnterPlanMode), AgentActionCategory.Interact));
            tools.Add(T(ExitPlanMode, nameof(ExitPlanMode), AgentActionCategory.Interact));
        }

        tools.Add(T(ResetToolCallLimit, ResetBudgetToolName, AgentActionCategory.Interact));

        foreach (var tool in _scope.CustomTools)
            tools.Add(WrapTool(tool, AgentActionCategory.Execute));
        foreach (var tool in _scope.QueryOnlyCustomTools)
            tools.Add(WrapTool(tool, AgentActionCategory.Read));

        // Deliberately unfiltered — the switches are applied by CreateTools, which is what the model is
        // shown. Filtering here as well would hide a switched-off tool from a host UI that needs to list it
        // in order to switch it back on.
        return tools;
    }

    /// <summary>
    /// Wraps an <c>AIFunction</c> with <see cref="TrackedAIFunction"/> so it receives the same tracking
    /// (UI marshal, call counting, callback, auto-dirty) as the built-in tools — used for both
    /// developer-registered tools and tools sourced from outside, such as a connected MCP server.
    /// Non-<c>AIFunction</c> tools are returned unchanged.
    /// </summary>
    internal AITool WrapTool(AITool tool, AgentActionCategory category = AgentActionCategory.Execute)
        => tool is AIFunction fn ? new TrackedAIFunction(fn, Tools, _scope.Pipeline, category) : tool;

    private ToolPipeline? _tools;

    /// <summary>
    /// This toolkit's tool seam: marshal onto the scope's UI context, and enforce the three call budgets
    /// before a call runs.
    /// <para>
    /// <b>One instance per scope, shared with everything the scope composes.</b> The subsystem context
    /// providers are handed this same reference, so a tool sourced from MCP or a skill is gated by the same
    /// budgets as a built-in one. Its hooks read the scope live, so <c>With*</c> calls made <i>after</i>
    /// the subsystems were attached still reach their tools.
    /// </para>
    /// <para>
    /// Built lazily so it can read <see cref="WorkflowAgentScope.UIContext"/>, which a host is free to
    /// register after this toolkit exists. It holds no reference to the scope's pipeline — the gates and
    /// the chain are separate, and the toolkit hands both to each wrapper.
    /// </para>
    /// </summary>
    internal ToolPipeline Tools => _tools ??= new ToolPipeline(() => _scope.Transcript, () => _scope.UIContext)
    {
        Refuse = CheckInvocation,
        Confirm = ConfirmMutationAsync,
        MaxResultChars = () => _scope.MaxToolResultChars,
        ToolGate = () => _scope.TreeGate,
        SessionRouter = _scope.SessionRouter,
    };

    /// <summary>
    /// The human gate. Asked after the budget gate and before the body, for anything that is not a read-only
    /// query — a read has nothing to approve, and asking about one would train the user to click through
    /// dialogs.
    /// <para>
    /// Lives on this shared policy rather than in each slice, so a single switch reaches the workflow
    /// built-ins, the host's own tools and every MCP server's tools alike, exactly as
    /// <see cref="CheckInvocation"/> does. A denial is reported as <see cref="AgentToolOutcome.Refused"/> and
    /// never reaches the body.
    /// </para>
    /// <para>
    /// The key handed to the confirmation handler is the tool name, so a host answering "allow for the
    /// session" approves that tool for the rest of the session rather than one call. Coarser than the
    /// framework's per-argument approval, and the right granularity here: the host is answering "may the
    /// Agent use this capability", not auditing a particular argument list.
    /// </para>
    /// </summary>
    private sealed class DecisionBox(PermissionDecision value)
    {
        public PermissionDecision Value { get; } = value;
    }

    // 一次工具调用只评估一次策略：判断为 Ask/Allow 的同一结果同时供 Refuse 与 Confirm 两个钩子使用，
    // 非幂等的宿主 judge 不会因为两道闸各调一次而给出不同答案。
    private readonly ConditionalWeakTable<ToolInvocation, DecisionBox> _decisions = new();

    private PermissionDecision EvaluateOnce(ToolInvocation invocation)
    {
        if (_decisions.TryGetValue(invocation, out var cached))
            return cached.Value;

        var decision = _scope.PermissionPolicy.Evaluate(invocation);
        try
        {
            _decisions.Add(invocation, new DecisionBox(decision));
        }
        catch (ArgumentException)
        {
            // 并发重复评估同一实例时保留先到的那一份。
            if (_decisions.TryGetValue(invocation, out var existing)) return existing.Value;
        }

        return decision;
    }

    private async ValueTask<string?> ConfirmMutationAsync(ToolInvocation invocation, CancellationToken cancellationToken)
    {
        var decision = EvaluateOnce(invocation);
        _decisions.Remove(invocation);

        // Denied calls are already gone by the time this hook runs — this is the second gate, and the policy
        // is evaluated by both so that either hook is correct on its own. Allow is the common case: the mode
        // settled it, and a settled call must not turn into a dialog.
        if (decision == PermissionDecision.Deny) return _scope.DescribePermissionRefusal(invocation);
        if (decision == PermissionDecision.Allow) return null;

        var toolName = invocation.Name;
        var description = $"The Agent wants to call the tool '{toolName}'. "
                        + $"{_scope.PermissionMode} mode puts {invocation.Category} actions to you.";
        if (await _scope.ResolveConfirmationAsync(toolName, description))
            return null;

        // Same shape as the budget refusals: say what happened, and close the two ways round it — retrying,
        // and finding another tool that makes the same change.
        return $"'{toolName}' was not approved by the user. The call did not run. "
             + "Do not retry it, and do not look for another tool that makes the same change — "
             + "ask the user what they want instead.";
    }

    /// <summary>
    /// The stage that turns a completed call into conversation state: it counts the call against the three
    /// budgets' counters, raises the scope's callback, and marks the tree dirty.
    /// <para>
    /// This used to be the policy's <c>AfterCall</c> delegate, which could only ever feed one observer and
    /// never saw a refusal or a failure. Registered by the scope on its pipeline.
    /// </para>
    /// </summary>
    internal IAgentPipelineStage CreateAccountingStage() => new AccountingStage(this);

    private sealed class AccountingStage(WorkflowAgentToolkit owner) : IAgentPipelineStage
    {
        public async ValueTask OnEventAsync(
            AgentEvent agentEvent, Func<AgentEvent, ValueTask> next, CancellationToken cancellationToken)
        {
            if (agentEvent is AgentToolCallCompleted completed)
            {
                // Succeeded only for the counters: a refused call never ran its body, and a failed one may have
                // produced nothing worth counting. A failure is still marked dirty below, because an edit that
                // threw halfway may have left the graph changed.
                if (completed.Outcome == AgentToolOutcome.Succeeded)
                    await owner.AccountAsync(completed.ToolName, completed.Result).ConfigureAwait(false);
                else if (completed.Outcome == AgentToolOutcome.Failed)
                    owner.MarkTreeDirty();
            }

            await next(agentEvent).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The pre-flight gate: returns the refusal message when a configured call limit is already reached,
    /// or <c>null</c> to let the call through. Runs inside the marshalled block, before the tool body.
    /// </summary>
    private string? CheckInvocation(ToolInvocation invocation)
    {
        var toolName = invocation.Name;

        // The escape hatch survives every gate it exists to open — including the host's per-tool switch.
        // Refusing it exactly when the budget is spent would leave the session with no way forward at all.
        if (string.Equals(toolName, ResetBudgetToolName, StringComparison.OrdinalIgnoreCase))
            return null;

        // A tool the host switched off is refused here, not merely filtered out of the workflow tool list:
        // this hook is shared by every slice the scope composes — MCP's and the skills' providers are given
        // this same policy — so one switch reaches all of them. Filtering alone would only reach the
        // workflow built-ins, and a switch on, say, "ListSkills" would silently do nothing.
        if (!_scope.IsToolEnabled(toolName))
            return $"'{toolName}' is disabled by host policy. Do not try to work around it — use another tool or report it to the user.";

        // ── What the session's mode allows at all ──
        // Before the budget, deliberately: a call the mode refuses must not be described as a budget problem,
        // or the model asks for a larger budget and retries something no budget would have allowed.
        if (EvaluateOnce(invocation) == PermissionDecision.Deny)
            return _scope.DescribePermissionRefusal(invocation);

        // ── The call-count budgets ──
        // Bypass does not enforce them. The mode's promise is that nothing is put to the user, and a count
        // the model could only get past by asking is exactly that — the mode would be a dialog it cannot
        // reach. Nothing is charged either (AccountAsync skips Spend), so a configured number cannot be
        // consumed by work the mode calls free; a sub-agent's grant is still one less than its parent's,
        // which is what keeps depth bounded without the shared pot. The token cap below still applies: it
        // is a spend limit, not a call count.
        if (_scope.PermissionPolicy.Mode != AgentPermissionMode.Bypass)
        {
            // ── The session's shared allowance, when this scope is spending somebody else's ──
            // Asked before this scope's own share, because it is the harder wall and the only one the model
            // cannot reason its way around: when the tree is out, no call of any kind is accepted, so naming
            // a per-kind limit here would explain the refusal with the wrong limit. Skipped at the root,
            // where it would be the same counter measured against the same cap and would report one wall as
            // two.
            var root = _ledger.Root;
            bool isQueryTool = IsQueryTool(toolName);
            if (!ReferenceEquals(root, _ledger))
            {
                var (treeSpent, rootRead, rootWrite) = root.Usage;
                if (root.Owner.MaxToolCalls is { } ceiling && treeSpent >= ceiling)
                    return BudgetRefusal($"The session's tool-call budget ({ceiling}) is spent.");
                if (isQueryTool && root.Owner.MaxReadToolCalls is { } readCeiling && rootRead >= readCeiling)
                    return BudgetRefusal($"The session's query tool-call budget ({readCeiling}) is spent.");
                if (!isQueryTool && root.Owner.MaxWriteToolCalls is { } writeCeiling && rootWrite >= writeCeiling)
                    return BudgetRefusal($"The session's mutation tool-call budget ({writeCeiling}) is spent.");
            }

            var (spent, readCalls, writeCalls) = _ledger.Usage;
            if (_scope.MaxToolCalls.HasValue && spent >= _scope.MaxToolCalls.Value)
                return BudgetRefusal($"Tool call limit ({_scope.MaxToolCalls.Value}) reached.");

            if (!isQueryTool && _scope.MaxWriteToolCalls.HasValue && writeCalls >= _scope.MaxWriteToolCalls.Value)
                return BudgetRefusal($"Mutation tool call limit ({_scope.MaxWriteToolCalls.Value}) reached.");
            if (isQueryTool && _scope.MaxReadToolCalls.HasValue && readCalls >= _scope.MaxReadToolCalls.Value)
                return BudgetRefusal($"Query tool call limit ({_scope.MaxReadToolCalls.Value}) reached.");
        }

        // A token cap is a cap on the whole run, not on one kind of call. It is checked last because a
        // call-count refusal is more actionable, and the model should hear the narrower wall first.
        // 子 scope 共享同一计数，并沿父链检查每一层设置的上限。
        for (var current = _scope; current is not null; current = current.TokenBudgetParent)
        {
            if (current.MaxTokens.HasValue && _scope.TotalTokens >= current.MaxTokens.Value)
                return BudgetRefusal($"Token budget ({current.MaxTokens.Value}) reached.");
        }

        return null;
    }

    /// <summary>
    /// Tool names that are purely read-only queries; they are charged to the read budget and never to the write one.
    /// </summary>
    private static readonly HashSet<string> QueryToolNames = BuildQueryToolNames();

    /// <summary>
    /// Builds <see cref="QueryToolNames"/>, including the skill tools by name from their own toolkit.
    /// <para>
    /// A skill tool changes what the model is shown and never the workflow graph, so it belongs on this
    /// side regardless of how it reaches the agent — whether the host registered it or the skill context
    /// provider contributed it. Taking the names from <see cref="SkillAgentToolkit.ToolNames"/> rather
    /// than repeating the literals keeps the two in step.
    /// </para>
    /// </summary>
    private static HashSet<string> BuildQueryToolNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ListNodes", "GetAgentSelection", "GetNodeDetail", "GetNodeDetailById", "ReadComponentProperty",
            "ListConnections", "GetTypeSchema",
            "GetWorkflowSummary", "GetComponentContext",
            "ListComponentCommands", "GetChangesSinceSnapshot", "TakeSnapshot",
            "GetFullTopology", "FindNodes", "ResolveSlotId", "ListSlotProperties",
            "GetWorkflowState",
            "GetEnumSlotByValue", "GetLinkDetail", "GetNodeStatistics", "ListCreatableTypes",
            "ValidateWorkflow", "SearchForward", "SearchReverse", "SearchAllRelative",
            "IsConnected", "FindPath", "RequestSelection", "RequestConfirmation",
            "EnterPlanMode", "ExitPlanMode", "ResetToolCallLimit",
            "CompileWorkflow", "CompileNodeResult", "InspectPlan", "InspectEngineGraph",
            "GetCompileStatus", "GetExecutionLog", "GetCompiledRunStatus",
            "GetLayoutInfo", "PreviewLayout", "SerializeWorkflow",
            "LocateNode", "LocateSlot", "LocateLink", "ListCompiledRuns",
            "ClearFinishedRuns",
        };

        foreach (var name in SkillAgentToolkit.ToolNames)
            names.Add(name);

        foreach (var name in SubAgentAgentToolkit.ToolNames)
            names.Add(name);

        // MCP 只并入只读的那几个：Load/Unload/Add/SetArguments 会安装软件、拆连接，不是查询。
        foreach (var name in McpAgentToolkit.ReadToolNames)
            names.Add(name);

        return names;
    }

    /// <summary>
    /// Counts a completed call, raises the scope's callback, and marks the tree dirty.
    /// </summary>
    /// <remarks>
    /// Marking is unconditional — every call, every category. The workflow's frame driver coalesces repeated marks
    /// into one layout/virtualization pass, so the cost of marking after a query is a flag exchange, and the cost of
    /// <i>not</i> marking after an edit is a canvas that silently shows the old graph.
    /// </remarks>
    private async Task AccountAsync(string toolName, string result)
    {
        // The budget's own tool does not spend the budget — and this is not a nicety. Accounting runs after
        // the tool body, so counting the reset would increment the counter the reset had just zeroed and
        // leave the session refused again: the reset would undo itself.
        if (IsBudgetTool(toolName))
        {
            await _scope.RaiseToolCalledAsync(toolName, result, _ledger.Usage.ToolCalls).ConfigureAwait(false);
            MarkTreeDirty();
            return;
        }

        // Bypass does not count at all: the ledger is the budget, and this mode has none. Skipping the spend
        // also keeps a sub-agent's allowance from shrinking as the tree works — the grant it was handed is
        // still one less than its parent's, so depth stays bounded without a shared pot.
        if (_scope.PermissionPolicy.Mode != AgentPermissionMode.Bypass)
            _ledger.Spend(IsQueryTool(toolName));

        await _scope.RaiseToolCalledAsync(toolName, result, _ledger.Usage.ToolCalls).ConfigureAwait(false);
        MarkTreeDirty();
    }

    /// <summary>Marks the scope's tree dirty so the host's frame driver recomputes the canvas.</summary>
    internal void MarkTreeDirty() => Tree.GetHelper().MarkDirty();

    /// <summary>Whether the name belongs to a tool that manages the budget rather than spending it.</summary>
    private static bool IsBudgetTool(string toolName)
        => string.Equals(toolName, ResetBudgetToolName, StringComparison.OrdinalIgnoreCase);

    /// <summary>The tool that can reopen a spent tool-call budget.</summary>
    internal const string ResetBudgetToolName = "ResetToolCallLimit";

    /// <summary>
    /// The operation key the reset asks its confirmation under, so a host UI can present it as one decision
    /// and the user's "always" covers the rest of the session.
    /// </summary>
    internal const string ResetBudgetOperationKey = "extend-tool-call-budget";

    [Description("Asks the user to extend this session's tool-call budget. This is the ONLY way to continue after a call is refused for reaching a limit. Call it as soon as a tool reports that a limit was reached — do not retry the refused tool first, and do not assume the answer is yes. The user must agree; until they do, no further tool calls are accepted. Answers with whether the budget was reopened.")]
    private async Task<string> ResetToolCallLimit(CancellationToken cancellationToken = default)
    {
        var exhausted = DescribeExhaustedLimit();
        if (exhausted is null)
            return Ok("No tool-call limit is currently reached; there is nothing to extend.");

        // No mode reopens a budget this gate is enforcing on its own, Bypass included: what is enforced is
        // the host's number, so the only way past it is the user's answer. With no handler there is no
        // answer, and no answer denies. (In Bypass the three call counts never reach here — the gate skips
        // them, and DescribeExhaustedLimit no longer reports them — so this path is the token cap.)
        // Asking is the whole safety property: the Agent cannot widen its own budget, it can only put the
        // question to the user. With no confirmation handler registered the answer is no — an unanswerable
        // prompt must deny, never silently allow.
        var allowed = await _scope.ResolveConfirmationAsync(
            ResetBudgetOperationKey,
            $"The Agent has reached its tool-call limit ({exhausted}). Allow the budget to be reset so it can continue?").ConfigureAwait(false);

        if (!allowed)
            return new VeloxJsonObject
            {
                ["status"] = "denied",
                ["message"] = "The user did not allow more tool calls. Stop calling tools and report what you have done and what remains.",
            }.ToJson();

        // The whole chain, not this scope's share alone: the user agreed to reopen the budget, and a
        // session whose root allowance is still spent would refuse the very next call — the extension would
        // undo itself. At the root the chain is this scope, so the behaviour is unchanged.
        _ledger.ResetChain();
        _scope.ResetTokenUsage();

        return Ok("Tool-call budget reset by the user. You may continue.");
    }

    /// <summary>
    /// How much of each call budget <i>this scope</i> has spent — its own share, not the whole tree's.
    /// <para>
    /// Deliberately local even though a tree-wide count exists: this is what the scope's capability
    /// envelope measures against its own caps, and a spawned scope reporting the session's total would
    /// describe itself as exhausted the moment its parent had spent the cap that governs the two of them
    /// differently. Read without a lock — the counters are only ever moved by <see cref="Interlocked"/>, so
    /// a torn read is not possible and a stale one is harmless.
    /// </para>
    /// <para>
    /// A tuple rather than three properties so a reader gets one consistent-enough picture; the scope's
    /// capability envelope and <see cref="DescribeExhaustedLimit"/> both read it, so the two cannot drift
    /// into describing the same budget differently.
    /// </para>
    /// </summary>
    internal (int ToolCalls, int ReadCalls, int WriteCalls) CallUsage => _ledger.Usage;

    /// <summary>
    /// Describes whichever limit is currently reached, or <c>null</c> when none is. Used both to decide
    /// whether there is anything to extend and to tell the user what exactly ran out.
    /// </summary>
    private string? DescribeExhaustedLimit()
    {
        var (toolCalls, readCalls, writeCalls) = CallUsage;
        var parts = new List<string>();

        // Bypass does not enforce the three call counts (CheckInvocation), so a spent count is not a limit
        // the user could meaningfully extend — asking about it would reopen nothing the gate was holding
        // shut. Only the token cap can still be reached in that mode.
        if (_scope.PermissionPolicy.Mode != AgentPermissionMode.Bypass)
        {
            var root = _ledger.Root;
            if (!ReferenceEquals(root, _ledger))
            {
                var (rootSpent, rootRead, rootWrite) = root.Usage;
                if (root.Owner.MaxToolCalls is { } rootCeiling && rootSpent >= rootCeiling)
                    parts.Add($"{rootSpent}/{rootCeiling} session tool calls");
                if (root.Owner.MaxReadToolCalls is { } rootReadCeiling && rootRead >= rootReadCeiling)
                    parts.Add($"{rootRead}/{rootReadCeiling} session read calls");
                if (root.Owner.MaxWriteToolCalls is { } rootWriteCeiling && rootWrite >= rootWriteCeiling)
                    parts.Add($"{rootWrite}/{rootWriteCeiling} session mutating calls");
            }

            if (_scope.MaxToolCalls.HasValue && toolCalls >= _scope.MaxToolCalls.Value)
                parts.Add($"{toolCalls}/{_scope.MaxToolCalls.Value} tool calls");
            if (_scope.MaxReadToolCalls.HasValue && readCalls >= _scope.MaxReadToolCalls.Value)
                parts.Add($"{readCalls}/{_scope.MaxReadToolCalls.Value} read calls");
            if (_scope.MaxWriteToolCalls.HasValue && writeCalls >= _scope.MaxWriteToolCalls.Value)
                parts.Add($"{writeCalls}/{_scope.MaxWriteToolCalls.Value} mutating calls");
        }

        for (var current = _scope; current is not null; current = current.TokenBudgetParent)
        {
            if (current.MaxTokens.HasValue && _scope.TotalTokens >= current.MaxTokens.Value)
            {
                parts.Add($"{_scope.TotalTokens}/{current.MaxTokens.Value} tokens");
                break;
            }
        }

        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    /// <summary>
    /// A budget refusal, worded for whoever hit it.
    /// <para>
    /// Both kinds of scope are now sent to <see cref="ResetBudgetToolName"/>, because both hold it — a
    /// spawned child is handed the parent's interaction configuration along with the tool, so its reset
    /// reaches the user exactly as the parent's does. What differs is the duty the refusal adds: a child has
    /// a dispatcher suspended on its result, so it is told to report upward as well rather than sit still.
    /// Telling it to call a tool that refuses is what this message used to do, and it taught the model to
    /// retry.
    /// </para>
    /// </summary>
    private string BudgetRefusal(string cause)
    {
        var text = LimitRefusal(cause);
        return ReferenceEquals(_ledger.Root, _ledger)
            ? text
            : text + " You were dispatched by another agent that is waiting on this run: if the task cannot "
                   + "be finished, report what you have done and what remains.";
    }

    /// <summary>
    /// A budget refusal. It names <see cref="ResetBudgetToolName"/> because the model cannot see the limit
    /// itself — only this message — and a refusal with no way out is where a run used to simply stop.
    /// </summary>
    private static string LimitRefusal(string cause)
        => $"{cause} No further tool calls are accepted until the budget is extended. "
         + $"If the task is unfinished, call {ResetBudgetToolName} — it asks the user, and only their agreement reopens the budget. "
         + "Do not retry this call, and do not tell the user you can continue without it.";

    /// <summary>
    /// Whether a tool is a read-only query (a built-in <see cref="QueryToolNames"/> entry or a
    /// registered query-only custom tool).
    /// </summary>
    private bool IsQueryTool(string toolName)
        => QueryToolNames.Contains(toolName) || _scope.IsQueryOnlyCustomTool(toolName);

    // ────────────────────────── Query Functions ──────────────────────────

    [Description("Lists all nodes. Returns compact JSON: [{i,id,t,x,y,l,w,h,slots,...props}]. x/y/w/h are WORLD coordinates — the same frame CreateNode and SetNodePosition take, unaffected by the canvas zoom. Use GetNodeDetail for full info. maxNodes keeps the first N nodes; with a cap the reply becomes {status,totalNodes,returnedNodes,truncated,nodes} — check 'truncated' before treating it as the whole graph.")]
    private string ListNodes(
        [Description("Maximum nodes to return, from the start of the node list. 0 = all (the reply is then a bare array).")] int maxNodes = 0)
    {
        var nodes = Tree.Nodes;
        var limit = maxNodes > 0 ? Math.Min(maxNodes, nodes.Count) : nodes.Count;
        var result = new VeloxJsonArray();
        for (int i = 0; i < limit; i++)
        {
            var node = nodes[i];
            var world = node.GetWorldAnchor();
            var size = node.GetWorldSize();
            var obj = new VeloxJsonObject
            {
                ["i"] = i,
                ["id"] = GetComponentId(node),
                ["t"] = node.GetType().Name,
                ["x"] = world.Horizontal,
                ["y"] = world.Vertical,
                ["l"] = world.Layer,
                ["w"] = size.Width,
                ["h"] = size.Height,
                ["slots"] = node.Slots.Count,
            };
            AppendScalarProperties(obj, node);
            result.Add(obj);
        }

        if (maxNodes <= 0) return result.ToJson();

        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["totalNodes"] = nodes.Count,
            ["returnedNodes"] = result.Count,
            ["truncated"] = result.Count < nodes.Count,
            ["nodes"] = result,
        }.ToJson();
    }

    [Description("Returns the nodes the user currently has selected for the Agent (Ctrl+click on a canvas node in the desktop demos). Use this when asked which node is selected, or when a request says 'the selected node'. An empty list means nothing is selected — do not infer a selection from ListNodes. The same selection is repeated in this turn's dynamic prompt under 'Current Node Selection'.")]
    private string GetAgentSelection()
    {
        var selected = Tree.GetAgentSelection();
        var nodes = new VeloxJsonArray();

        foreach (var node in selected)
        {
            nodes.Add(new VeloxJsonObject
            {
                ["i"] = IndexOfNode(node),
                ["id"] = GetComponentId(node),
                ["t"] = AgentTypeNames.SimpleOf(node),
            });
        }

        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["count"] = selected.Count,
            ["nodes"] = nodes,
        }.ToJson();
    }

    [Description("Gets full detail of a node by index: properties, slots with connections. x/y/w/h are WORLD coordinates — the same frame CreateNode and SetNodePosition take, unaffected by the canvas zoom. Scalar/enum values longer than maxValueChars appear as {length,hash,readWith} instead of their text; read one back with ReadComponentProperty using this node's id and the property name. Use ListComponentCommands for commands.")]
    private string GetNodeDetail(
        [Description("Zero-based index of the node.")] int nodeIndex,
        [Description("Longest scalar/enum value to inline. Longer values become {length,hash,readWith}. 0 = no cap.")] int maxValueChars = 256)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        return BuildNodeDetailJson(node, nodeIndex, maxValueChars);
    }

    [Description("Gets full detail of a node by runtime ID. Stable across add/remove. Scalar/enum values longer than maxValueChars appear as {length,hash,readWith}; read one back with ReadComponentProperty using this id and the property name.")]
    private string GetNodeDetailById(
        [Description("Runtime ID of the node.")] string runtimeId,
        [Description("Longest scalar/enum value to inline. Longer values become {length,hash,readWith}. 0 = no cap.")] int maxValueChars = 256)
    {
        var (node, index) = FindNodeById(runtimeId);
        if (node == null)
            return Error(
                $"Node '{runtimeId}' not found. Runtime IDs belong to the currently loaded tree; after " +
                "LoadWorkflow / LoadWorkflowFromFile or a tree replacement, call ListNodes or FindNodes to get the current ID.");
        return BuildNodeDetailJson(node, index, maxValueChars);
    }

    private string BuildNodeDetailJson(INodeComponent node, int nodeIndex, int maxValueChars)
    {
        var world = node.GetWorldAnchor();
        var size = node.GetWorldSize();
        var obj = new VeloxJsonObject
        {
            ["i"] = nodeIndex,
            ["id"] = GetComponentId(node),
            ["t"] = node.GetType().Name,
            ["fullType"] = node.GetType().FullName,
            ["x"] = world.Horizontal,
            ["y"] = world.Vertical,
            ["l"] = world.Layer,
            ["w"] = size.Width,
            ["h"] = size.Height,
        };

        AppendScalarProperties(obj, node, maxValueChars);

        // Build slot→property name mapping for richer context
        var slotPropertyMap = BuildSlotPropertyMap(node);

        var slotsArr = new VeloxJsonArray();
        for (int s = 0; s < node.Slots.Count; s++)
        {
            var slot = node.Slots[s];
            var slotObj = new VeloxJsonObject
            {
                ["si"] = s,
                ["id"] = GetComponentId(slot),
                ["ch"] = slot.Channel.ToString(),
                ["st"] = slot.State.ToString(),
            };
            if (slotPropertyMap.TryGetValue(slot, out var propName))
                slotObj["prop"] = propName;

            if (slot.Targets.Count > 0)
            {
                var targets = new VeloxJsonArray();
                foreach (var t in slot.Targets)
                {
                    if (t.Parent != null)
                        targets.Add($"{GetComponentId(t.Parent)}:{GetComponentId(t)}");
                }
                slotObj["tgt"] = targets;
            }

            if (slot.Sources.Count > 0)
            {
                var sources = new VeloxJsonArray();
                foreach (var src in slot.Sources)
                {
                    if (src.Parent != null)
                        sources.Add($"{GetComponentId(src.Parent)}:{GetComponentId(src)}");
                }
                slotObj["src"] = sources;
            }

            AppendScalarProperties(slotObj, slot, maxValueChars);
            slotsArr.Add(slotObj);
        }
        obj["slots"] = slotsArr;

        return obj.ToJson();
    }

    [Description("Reads one scalar or enum property of any component (node, slot or link) by runtime ID, in chunks. Use this when GetNodeDetail or GetWorkflowState reports a value as {length,hash,readWith} — that descriptor means the text was too large to inline. offset and maxChars count UTF-16 characters. Pass the returned nextOffset back as offset to get the next chunk; nextOffset is null on the last chunk. totalLength and hash describe the whole value, so concatenating chunks in order rebuilds it exactly. To keep chunks from two versions apart, pass the hash from the first reply as expectedHash: if the value changed, the reply is status:'stale' with the new totalLength/hash and no chunk — restart at offset 0.")]
    private string ReadComponentProperty(
        [Description("Runtime ID of the component (node, slot or link).")] string runtimeId,
        [Description("Property name as reported by GetNodeDetail, GetWorkflowState or ListNodes.")] string propertyName,
        [Description("UTF-16 character offset into the value. Default 0.")] int offset = 0,
        [Description("Maximum characters in this chunk. Default 8192; must be positive and at most 65536.")] int maxChars = 8192,
        [Description("Optional hash of the whole value from an earlier reply. When supplied and the value differs, the reply is status:'stale'.")] string? expectedHash = null)
    {
        const int hardMaxChars = 65536;

        if (offset < 0)
            return PropertyReadError(runtimeId, propertyName, "offset must be 0 or greater.");
        if (maxChars <= 0)
            return PropertyReadError(runtimeId, propertyName, "maxChars must be greater than 0.");
        if (maxChars > hardMaxChars)
            return PropertyReadError(
                runtimeId, propertyName, $"maxChars must be at most {hardMaxChars}; {maxChars} is too large.");

        var component = FindComponentById(runtimeId);
        if (component is null)
            return PropertyReadError(
                runtimeId, propertyName,
                $"Component '{runtimeId}' was not found. Runtime IDs belong to the currently loaded tree; " +
                "after LoadWorkflow / LoadWorkflowFromFile or a tree replacement, call ListNodes or FindNodes to get the current ID.");

        object? raw = null;
        var found = false;
        foreach (var property in WorkflowStateTracker.ScalarProperties(component))
        {
            if (!string.Equals(property.Key, propertyName, StringComparison.Ordinal)) continue;
            raw = property.Value;
            found = true;
            break;
        }

        if (!found)
        {
            // 同一份 AIContext 数据能区分三种失败：没这个成员、有但不是标量、有但读不出来。
            var declared = FindProperty(component, propertyName);
            if (declared is null)
                return PropertyReadError(
                    runtimeId, propertyName,
                    $"Property '{propertyName}' was not found on {AgentTypeNames.SimpleOf(component)}. " +
                    "Check the spelling against GetNodeDetail or GetWorkflowState.");
            if (!declared.Value.CanRead)
                return PropertyReadError(
                    runtimeId, propertyName, $"Property '{propertyName}' is not readable.");
            if (declared.Value.Type is not { } declaredType
                || (!WorkflowStateTracker.IsScalarType(declaredType) && !declaredType.IsEnum))
                return PropertyReadError(
                    runtimeId, propertyName,
                    $"Property '{propertyName}' is not a scalar or enum ({declared.Value.Type?.Name ?? "unknown"}); " +
                    "ReadComponentProperty reads only scalar and enum values.");
            return PropertyReadError(
                runtimeId, propertyName,
                $"Property '{propertyName}' is declared as a scalar but could not be read from " +
                $"{AgentTypeNames.SimpleOf(component)}.");
        }

        // 状态快照与这里必须同源：CompactValue 的规范化文本同时给出长度与 FNV 指纹。
        var compact = CompactValue.Of(raw);
        var text = compact.Text ?? string.Empty;
        var totalLength = text.Length;
        var hash = compact.Hash;

        if (expectedHash is not null && !string.Equals(expectedHash, hash, StringComparison.OrdinalIgnoreCase))
        {
            var stale = new VeloxJsonObject
            {
                ["status"] = "stale",
                ["id"] = runtimeId,
                ["property"] = propertyName,
                ["offset"] = offset,
                ["maxChars"] = maxChars,
                ["totalLength"] = totalLength,
                ["hash"] = hash,
                ["expectedHash"] = expectedHash,
                ["nextOffset"] = VeloxJsonValue.Null,
                ["message"] = $"The value changed since expectedHash was captured (now {totalLength} characters, hash {hash}). " +
                              "No chunk was returned; restart at offset 0.",
            };
            if (raw is null) stale["null"] = true;
            return stale.ToJson();
        }

        string chunk;
        int? nextOffset;
        if (offset >= totalLength)
        {
            // 越过末尾是合法的：返回空块，不再指向下一块。
            chunk = string.Empty;
            nextOffset = null;
        }
        else
        {
            // 只有字符串按 maxChars 切；数字/布尔/枚举的文本一次性给完。
            var take = raw is string ? Math.Min(maxChars, totalLength - offset) : totalLength - offset;
            chunk = text.Substring(offset, take);
            var end = offset + take;
            nextOffset = end < totalLength ? end : null;
        }

        var result = new VeloxJsonObject
        {
            ["status"] = "ok",
            ["id"] = runtimeId,
            ["property"] = propertyName,
            ["offset"] = offset,
            ["maxChars"] = maxChars,
            ["totalLength"] = totalLength,
            ["chunk"] = chunk,
            ["nextOffset"] = nextOffset.HasValue ? VeloxJsonValue.From(nextOffset.Value) : VeloxJsonValue.Null,
            ["hash"] = hash,
        };
        if (raw is null) result["null"] = true;
        return result.ToJson();
    }

    // 分块读的错误形状带上 id / property，模型不必从 message 里再解析它们。
    private static string PropertyReadError(string runtimeId, string propertyName, string message)
        => new VeloxJsonObject
        {
            ["status"] = "error",
            ["id"] = runtimeId,
            ["property"] = propertyName,
            ["message"] = message,
        }.ToJson();

    [Description("Lists visible connections, compact (id / sid / rid). Without arguments it keeps the original bare array. Pass nodeIndex to keep only links touching that node and direction to choose out / in / any; maxLinks + offset page the result. A filtered or paged reply is an envelope with total / returned / truncated / nextOffset.")]
    private string ListConnections(
        [Description("Optional node index. Only links whose sender or receiver belongs to this node are returned.")] int? nodeIndex = null,
        [Description("With nodeIndex: 'out' keeps links sent by the node, 'in' keeps links received by it, 'any' keeps both. Default 'any'.")] string direction = "any",
        [Description("Number of matching links to skip. Default 0.")] int offset = 0,
        [Description("Maximum links to return. 0 = all.")] int maxLinks = 0)
    {
        INodeComponent? node = null;
        if (nodeIndex.HasValue && !TryGetNode(nodeIndex.Value, out node, out var nodeError))
            return nodeError;

        var dir = (direction ?? "any").Trim().ToLowerInvariant();
        if (dir is not ("out" or "in" or "any"))
            return Error("direction must be 'out', 'in' or 'any'.");

        var matched = new List<ILinkComponent>();
        foreach (var link in Tree.Links)
        {
            if (!link.IsVisible) continue;

            if (node is not null)
            {
                var outgoing = ReferenceEquals(link.Sender?.Parent, node);
                var incoming = ReferenceEquals(link.Receiver?.Parent, node);
                var keep = dir switch
                {
                    "out" => outgoing,
                    "in" => incoming,
                    _ => outgoing || incoming,
                };
                if (!keep) continue;
            }

            matched.Add(link);
        }

        var bareArray = node is null && offset <= 0 && maxLinks <= 0;
        var skip = Math.Max(0, offset);
        var take = maxLinks > 0 ? maxLinks : matched.Count;
        var page = matched.Skip(skip).Take(take).ToList();

        var links = new VeloxJsonArray();
        foreach (var link in page)
        {
            links.Add(new VeloxJsonObject
            {
                ["id"] = GetComponentId(link),
                ["sid"] = link.Sender != null ? GetComponentId(link.Sender) : null,
                ["rid"] = link.Receiver != null ? GetComponentId(link.Receiver) : null,
            });
        }

        if (bareArray) return links.ToJson();

        var end = skip + page.Count;
        var envelope = new VeloxJsonObject
        {
            ["status"] = "ok",
            ["total"] = matched.Count,
            ["returned"] = page.Count,
            ["truncated"] = end < matched.Count,
            ["links"] = links,
        };
        if (end < matched.Count) envelope["nextOffset"] = end;
        return envelope.ToJson();
    }

    [Description("Scrolls the host's canvas so the node sits at the viewport center. Read-only with respect to the graph; returns an error when no surface navigator is attached (the host is not showing this tree). Zoom is preserved.")]
    private string LocateNode(
        [Description("Node index.")] int nodeIndex)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        return node.Locate()
            ? Ok($"Node {nodeIndex} centered in the viewport.")
            : Error("The node could not be located: no surface navigator is attached, or the node has no finite position.");
    }

    [Description("Scrolls the host's canvas so the slot's parent node sits at the viewport center. Read-only; returns an error when no surface navigator is attached.")]
    private string LocateSlot(
        [Description("Node index.")] int nodeIndex,
        [Description("Slot index within the node.")] int slotIndex)
    {
        if (!TryGetSlot(nodeIndex, slotIndex, out var slot, out var error)) return error;
        return slot!.Locate()
            ? Ok($"Slot [{nodeIndex}][{slotIndex}] centered in the viewport.")
            : Error("The slot could not be located: no surface navigator is attached, or its node has no finite position.");
    }

    [Description("Scrolls the host's canvas so the midpoint of the link's endpoint nodes sits at the viewport center. Read-only; returns an error when no surface navigator is attached.")]
    private string LocateLink(
        [Description("Link runtime ID.")] string linkId)
    {
        if (FindComponentById(linkId) is not ILinkComponent link)
            return Error($"Link '{linkId}' not found.");
        return link.Locate()
            ? Ok($"Link '{linkId}' centered in the viewport.")
            : Error("The link could not be located: no surface navigator is attached, or its endpoints have no finite position.");
    }

    [Description("Moves a node by relative offset. Coordinate system: +offsetX = rightward, +offsetY = downward (origin is top-left). Mirrors GUI node-drag exactly: dispatches MoveCommand with an Offset delta, so the delta is applied in view space and scaled to world, and the node's z-order (Anchor.Layer) is preserved. NOT undoable (Core's move has no undo entry).")]
    private async Task<string> MoveNode(
        [Description("Node index.")] int nodeIndex,
        [Description("Horizontal offset px.")] double offsetX,
        [Description("Vertical offset px.")] double offsetY,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        var n = node;
        // MoveCommand, not SetAnchorCommand: `node.Anchor`'s getter returns the value *collapsed* by the
        // canvas Scale, so reading it and writing the sum back as an absolute anchor lands the node at
        // roughly half the intended distance whenever the user is zoomed out — which is exactly when an
        // agent is arranging a large graph. MoveCommand is the path a drag takes, so the offset is
        // interpreted as view-space and converted with the live scale.
        await WaitForCommandAsync(n.MoveCommand, new Offset(offsetX, offsetY), cancellationToken);
        RefreshSlotAnchors(n);
        return Ok($"Moved {nodeIndex} by ({offsetX},{offsetY}).");
    }

    [Description("Sets absolute position of a node. Coordinate system: origin (0,0) is top-left; left (X) increases rightward, top (Y) increases downward. Mirrors GUI node placement: dispatches SetAnchorCommand, which is NOT undoable (Core's move command has no undo entry). Z-order is left alone unless you pass layer.")]
    private async Task<string> SetNodePosition(
        [Description("Node index.")] int nodeIndex,
        [Description("Left px.")] double left,
        [Description("Top px.")] double top,
        [Description("Layer (z-order). Omit to keep the node's current layer — passing a value replaces it.")] int? layer = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        var n = node;
        // An omitted layer keeps the current one. Defaulting it to 0 would silently drop every positioned
        // node to the bottom of the z-order, which reads as a rendering bug rather than a tool result.
        // Safe to read: Anchor.Collapse keeps Layer, only Horizontal/Vertical are scale-dependent.
        var effectiveLayer = layer ?? n.Anchor.Layer;
        await WaitForCommandAsync(n.SetAnchorCommand, new Anchor(left, top, effectiveLayer), cancellationToken);
        RefreshSlotAnchors(n);
        return Ok($"Position {nodeIndex} → ({left},{top},{effectiveLayer}).");
    }

    [Description("Resizes a node. Dispatches SetSizeCommand, which is NOT undoable (mirrors Core's resize semantics).")]
    private async Task<string> ResizeNode(
        [Description("Node index.")] int nodeIndex,
        [Description("Width px.")] double width,
        [Description("Height px.")] double height,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        var n = node;
        var oldWorld = n.GetWorldSize();
        var oldSize = new Size(oldWorld.Width, oldWorld.Height);
        var newSize = new Size(width, height);
        if (oldSize.Width == newSize.Width && oldSize.Height == newSize.Height)
            return Ok($"Resized {nodeIndex} → ({width},{height}).");
        await WaitForCommandAsync(n.SetSizeCommand, newSize, cancellationToken);
        RefreshSlotAnchors(n);
        return Ok($"Resized {nodeIndex} → ({width},{height}).");
    }

    [Description("Deletes a node. Cascade: auto-deletes all child slots and their connections — no need to delete them first.")]
    private async Task<string> DeleteNode(
        [Description("Node index.")] int nodeIndex,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        await WaitForCommandAsync(node.DeleteCommand, null, cancellationToken);
        return Ok($"Node {nodeIndex} deleted.");
    }

    [Description("Deletes a slot and its connections.")]
    private async Task<string> DeleteSlot(
        [Description("Node index.")] int nodeIndex,
        [Description("Slot index within the node.")] int slotIndex,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetSlot(nodeIndex, slotIndex, out var slot, out var error)) return error;
        await WaitForCommandAsync(slot.DeleteCommand, null, cancellationToken);
        return Ok($"Slot [{nodeIndex}][{slotIndex}] deleted.");
    }

    [Description("Connects slots by node and slot index. Indices shift on SlotEnumerator nodes — use only after ListSlotProperties confirms a stable index. Returns the sender/receiver property names so you can switch to property routing.")]
    private async Task<string> ConnectSlots(
        [Description("Sender node index.")] int senderNodeIndex,
        [Description("Sender slot index.")] int senderSlotIndex,
        [Description("Receiver node index.")] int receiverNodeIndex,
        [Description("Receiver slot index.")] int receiverSlotIndex,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetSlot(senderNodeIndex, senderSlotIndex, out var senderSlot, out var error)) return error;
        if (!TryGetSlot(receiverNodeIndex, receiverSlotIndex, out var receiverSlot, out error)) return error;

        // Preflight: resolve property names so failure diagnostics are actionable
        var senderPropMap = BuildSlotPropertyMap(Tree.Nodes[senderNodeIndex]);
        var receiverPropMap = BuildSlotPropertyMap(Tree.Nodes[receiverNodeIndex]);
        senderPropMap.TryGetValue(senderSlot!, out var senderPropHint);
        receiverPropMap.TryGetValue(receiverSlot!, out var receiverPropHint);

        await SendReceiveAsync(senderSlot!, receiverSlot!, cancellationToken);

        bool connected = VerifyConnection(senderSlot!, receiverSlot!);
        if (!connected)
        {
            var rejected = (VeloxJsonObject)VeloxJsonValue.Parse(ConnectionRejected(senderSlot!, receiverSlot!,
                $"[{senderNodeIndex}][{senderSlotIndex}]", $"[{receiverNodeIndex}][{receiverSlotIndex}]"));
            if (senderPropHint != null)
                rejected["senderProperty"] = senderPropHint;
            if (receiverPropHint != null)
                rejected["receiverProperty"] = receiverPropHint;
            rejected["preferredAlternative"] = $"ConnectByProperty senderNode={senderNodeIndex} senderProperty={senderPropHint ?? "?"} receiverNode={receiverNodeIndex} receiverProperty={receiverPropHint ?? "?"}";
            return rejected.ToJson();
        }

        var result = new VeloxJsonObject
        {
            ["status"] = "ok",
            ["message"] = $"Connected [{senderNodeIndex}][{senderSlotIndex}]→[{receiverNodeIndex}][{receiverSlotIndex}].",
        };
        if (senderPropHint != null) result["senderProperty"] = senderPropHint;
        if (receiverPropHint != null) result["receiverProperty"] = receiverPropHint;
        if (senderPropHint != null && receiverPropHint != null)
            result["preferPropertyRoute"] = $"Next time use ConnectByProperty senderNode={senderNodeIndex} senderProperty={senderPropHint} receiverNode={receiverNodeIndex} receiverProperty={receiverPropHint}";
        return result.ToJson();
    }

    [Description("Connects two slots by their runtime IDs. IDs are stable across UI redraws but NOT across SlotEnumerator reconfiguration — use only with IDs obtained after the latest collection configuration. The framework may silently reject: check `status` in the response; a rejected connection returns `rejected` with `reasons` and a hint.")]
    private async Task<string> ConnectSlotsById(
        [Description("Runtime ID of the sender slot.")] string senderSlotId,
        [Description("Runtime ID of the receiver slot.")] string receiverSlotId,
        CancellationToken cancellationToken = default)
    {
        if (FindComponentById(senderSlotId) is not ISlotComponent sender) return Error($"Sender slot '{senderSlotId}' not found.");
        if (FindComponentById(receiverSlotId) is not ISlotComponent receiver) return Error($"Receiver slot '{receiverSlotId}' not found.");

        // Preflight: resolve property names for richer diagnostics
        var senderPropHint = sender.Parent != null ? (BuildSlotPropertyMap(sender.Parent).TryGetValue(sender, out var sp) ? sp : null) : null;
        var receiverPropHint = receiver.Parent != null ? (BuildSlotPropertyMap(receiver.Parent).TryGetValue(receiver, out var rp) ? rp : null) : null;

        await SendReceiveAsync(sender, receiver, cancellationToken);

        bool connected = VerifyConnection(sender, receiver);
        if (!connected)
        {
            var rejected = (VeloxJsonObject)VeloxJsonValue.Parse(ConnectionRejected(sender, receiver, senderSlotId, receiverSlotId));
            if (senderPropHint != null) rejected["senderProperty"] = senderPropHint;
            if (receiverPropHint != null) rejected["receiverProperty"] = receiverPropHint;
            return rejected.ToJson();
        }

        var result = new VeloxJsonObject { ["status"] = "ok", ["message"] = $"Connected {senderSlotId}→{receiverSlotId}." };
        if (senderPropHint != null) result["senderProperty"] = senderPropHint;
        if (receiverPropHint != null) result["receiverProperty"] = receiverPropHint;
        return result.ToJson();
    }

    [Description("Removes a connection between two slots by node/slot indices.")]
    private async Task<string> DisconnectSlots(
        [Description("Sender node index.")] int senderNodeIndex,
        [Description("Sender slot index.")] int senderSlotIndex,
        [Description("Receiver node index.")] int receiverNodeIndex,
        [Description("Receiver slot index.")] int receiverSlotIndex,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetSlot(senderNodeIndex, senderSlotIndex, out var senderSlot, out var error)) return error;
        if (!TryGetSlot(receiverNodeIndex, receiverSlotIndex, out var receiverSlot, out error)) return error;

        if (Tree.LinksMap.TryGetValue(senderSlot!, out var dic) && dic.TryGetValue(receiverSlot!, out var link))
        {
            await WaitForCommandAsync(link.DeleteCommand, null, cancellationToken);
            return Ok($"Disconnected [{senderNodeIndex}][{senderSlotIndex}]✕[{receiverNodeIndex}][{receiverSlotIndex}].");
        }
        return Error("No connection found between the specified slots.");
    }

    [Description("Executes ReceiveCommand on a node and WAITS until the node actually completes. Returns 'ok' only after real completion; returns an error if the receive fails or exceeds timeoutMs. Disabled by default: the host must call WithAllowNodeExecution(true) on the scope.")]
    private async Task<string> ExecuteNode(
        [Description("Node index.")] int nodeIndex,
        [Description("Optional parameter (becomes the node's single input arrival, nullable).")] string? parameter = null,
        [Description("Optional timeout in milliseconds. Omit to wait indefinitely (the tool call's own cancellation still applies).")] int? timeoutMs = null,
        CancellationToken cancellationToken = default)
    {
        if (!_scope.AllowNodeExecution)
            return Error("ExecuteNode is disabled by host policy. The host must enable node execution via WithAllowNodeExecution(true).");
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        try
        {
            await WaitForCommandAsync(node.ReceiveCommand,
                new TaskContext(NodeInput.Single(new InputArrival(value: parameter))), cancellationToken, timeoutMs);
            return Ok($"Receive on node {nodeIndex} completed.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return Error($"Receive on node {nodeIndex} was cancelled.");
        }
        catch (Exception ex)
        {
            return Error($"Receive on node {nodeIndex} failed: {ex.Message}");
        }
    }

    [Description("Executes BroadcastCommand on a node to forward data along connections, and waits until the broadcast command completes (downstream dispatch itself is fire-and-forget). Disabled by default: requires WithAllowNodeExecution(true).")]
    private async Task<string> BroadcastNode(
        [Description("Node index.")] int nodeIndex,
        [Description("Optional parameter.")] string? parameter = null,
        [Description("Optional timeout in milliseconds.")] int? timeoutMs = null,
        CancellationToken cancellationToken = default)
    {
        if (!_scope.AllowNodeExecution)
            return Error("BroadcastNode is disabled by host policy. The host must enable node execution via WithAllowNodeExecution(true).");
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        try
        {
            await WaitForCommandAsync(node.BroadcastCommand, parameter, cancellationToken, timeoutMs);
            return Ok($"Broadcast on node {nodeIndex} completed.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Error($"Broadcast on node {nodeIndex} failed: {ex.Message}");
        }
    }

    [Description("Undoes the last action.")]
    private async Task<string> Undo(CancellationToken cancellationToken = default)
    {
        await WaitForCommandAsync(Tree.UndoCommand, null, cancellationToken);
        return Ok("Undo.");
    }

    [Description("Redoes the last undone action.")]
    private async Task<string> Redo(CancellationToken cancellationToken = default)
    {
        await WaitForCommandAsync(Tree.RedoCommand, null, cancellationToken);
        return Ok("Redo.");
    }

    /// <summary>
    /// Clears the entire undo/redo history. The canvas state is left untouched — only the
    /// recorded mutation trail is dropped. Use after a batch op the user must not undo through
    /// (e.g. ClearCanvas), so the user cannot walk back past the boundary.
    /// </summary>
    [Description("Clears the entire undo/redo history WITHOUT touching the canvas. The workflow state stays as-is; only the recorded mutation trail is dropped. Use after a bulk operation (e.g. clearing the canvas) so undo cannot walk back past the boundary.")]
    private string ClearHistory()
    {
        Tree.GetHelper().ClearHistory();
        return Ok("Undo/redo history cleared (canvas untouched).");
    }

    // ────────────────────────── Introspection Functions ──────────────────────────

    [Description("Gets JSON schema of a .NET type by full name. Returns properties, types, defaults. maxChars caps the document; an over-long schema is replaced by a truncation envelope naming the original length.")]
    private string GetTypeSchema(
        [Description("Fully-qualified type name.")] string fullTypeName,
        [Description("Maximum characters of the schema document. 0 = no cap.")] int maxChars = 32768)
    {
        var type = TypeIntrospector.ResolveType(fullTypeName);
        if (type == null)
            return Error($"Type '{fullTypeName}' not found.");

        return CapText(TypeIntrospector.GetTypeSchema(type), maxChars, "type schema");
    }

    [Description("Patches custom properties on a node. Rejects: command-backed props (Anchor,Size), framework-managed props (Parent,Slots,RuntimeId,Helper), and source-gen slot props (InputSlot,OutputSlot etc). Use dedicated tools for those. NOT undoable: direct property writes are not history entries.")]
    private string PatchNodeProperties(
        [Description("Node index.")] int nodeIndex,
        [Description("JSON patch object, e.g. '{\"Title\":\"New\"}'.")] string jsonPatch)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        var result = ComponentPatcher.ApplyPatch(node, jsonPatch);
        RefreshSlotAnchorsIfEnumSlotNode(node);
        return result;
    }

    [Description("Patches custom properties on any component by runtime ID. Same rejection rules as PatchNodeProperties, and likewise NOT undoable.")]
    private string PatchComponentById(
        [Description("Runtime ID of the component.")] string runtimeId,
        [Description("JSON patch object.")] string jsonPatch)
    {
        var component = FindComponentById(runtimeId);
        if (component == null) return Error($"Component '{runtimeId}' not found.");
        var result = ComponentPatcher.ApplyPatch(component, jsonPatch);
        if (component is INodeComponent patchedNode)
            RefreshSlotAnchorsIfEnumSlotNode(patchedNode);
        return result;
    }

    // ────────────────────────── Progressive Context Functions ──────────────────────────

    [Description("High-level summary: node/link counts, distinct types, tree ID. Call first to orient.")]
    private string GetWorkflowSummary()
    {
        var nodeTypes = Tree.Nodes.Select(n => n.GetType().Name).Distinct().ToArray();
        var obj = new VeloxJsonObject
        {
            ["treeId"] = GetComponentId(Tree),
            ["treeType"] = Tree.GetType().Name,
            ["nodeCount"] = Tree.Nodes.Count,
            ["linkCount"] = Tree.Links.Count(l => l.IsVisible),
            ["nodeTypes"] = VeloxJsonValue.From(nodeTypes),
        };
        return obj.ToJson();
    }

    [Description("Gets AgentContext docs for a .NET type. Use to learn about properties/commands on demand. The language argument maps any value containing 'Chinese' to Chinese and every other value to English. maxChars caps the document; an over-long table is replaced by a truncation envelope naming the original length.")]
    private string GetComponentContext(
        [Description("Fully-qualified type name.")] string fullTypeName,
        [Description("A language name; 'Chinese' (or a name containing it) selects Chinese, anything else English.")] string language = "English",
        [Description("Maximum characters of the documentation. 0 = no cap.")] int maxChars = 32768)
    {
        var lang = language is not null && language.Contains("Chinese", StringComparison.OrdinalIgnoreCase)
            ? AgentLanguages.Chinese
            : AgentLanguages.English;

        var type = TypeIntrospector.ResolveType(fullTypeName);
        if (type == null)
            return Error($"Type '{fullTypeName}' not found.");

        // 值对象（Anchor / Offset / CellKey 这类）在目录里是 Data 那一档：没有命令，也没有「权威默认值」可言。
        // 按 Type 的形状猜会把它渲染成 Class，与 ProvideFrameworkDataContext / WithData 给同一条目的形状不一致，
        // 而 Fields 那一档只有 Data 会读 —— 一个声明成字段的成员在 Class 下根本不会出现。
        var context = type.IsEnum
            ? AgentContextCollector.GetEnumContext(type, lang)
            : type.IsInterface
                ? AgentContextCollector.GetInterfaceContext(type, lang)
                : AgentContextTreeRenderer.TryEntry(type, out var entry) && entry.Kind == AIContextNodeKind.DataType
                    ? AgentContextCollector.GetDataContext(type, lang)
                    : AgentContextCollector.GetClassContext(type, lang);

        return CapText(context, maxChars, "component context");
    }

    [Description("Switches this session to Plan mode: you may read and propose, but nothing that changes the graph, runs it, or changes what the session can reach will run until the mode moves. Use it when the user asks for a plan, or before a large change you want looked at first. The user has to agree. Switch back with ExitPlanMode once the plan is agreed.")]
    private async Task<string> EnterPlanMode()
    {
        if (_scope.PermissionMode == AgentPermissionMode.Plan)
            return new VeloxJsonObject { ["status"] = "ok", ["mode"] = "Plan", ["message"] = "Already planning." }.ToJson();

        if (!await _scope.ResolveConfirmationAsync(
                "mode:plan",
                "The Agent wants to switch this session to Plan mode \u2014 it may read and propose, but nothing that changes the graph will run until you agree to change something."))
        {
            return new VeloxJsonObject
            {
                ["status"] = "denied",
                ["message"] = "The user declined to switch to Plan mode. Carry on in the current mode, or ask what they want.",
            }.ToJson();
        }

        _scope.EnterPlan();
        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["mode"] = "Plan",
            ["message"] = "Planning. Survey what you need, say what you would change and why, and put the choice to the user. Nothing that changes the graph will run until they agree and you call ExitPlanMode.",
        }.ToJson();
    }

    [Description("Leaves Plan mode, restoring the mode the session was in before it entered. Call it once the user has agreed to the plan and you are ready to make the changes. The user has to agree to this too.")]
    private async Task<string> ExitPlanMode()
    {
        if (_scope.PermissionMode != AgentPermissionMode.Plan)
            return new VeloxJsonObject
            {
                ["status"] = "error",
                ["message"] = $"This session is in {_scope.PermissionMode} mode, not Plan. Nothing to leave.",
            }.ToJson();

        if (!await _scope.ResolveConfirmationAsync(
                "mode:build",
                "The Agent wants to leave Plan mode and start making the changes the two of you agreed on."))
        {
            return new VeloxJsonObject
            {
                ["status"] = "denied",
                ["message"] = "The user declined to leave Plan mode. Keep planning, or ask what they want.",
            }.ToJson();
        }

        _scope.ExitPlan();
        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["mode"] = _scope.PermissionMode.ToString(),
            ["message"] = $"Back in {_scope.PermissionMode} mode. Carry out the plan.",
        }.ToJson();
    }

    [Description("Lists commands on a node: name and parameter type.")]
    private string ListComponentCommands(
        [Description("Node index.")] int nodeIndex)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;

        var cmds = CommandInvoker.DiscoverCommands(node);
        var arr = new VeloxJsonArray();
        foreach (var cmd in cmds)
        {
            arr.Add(new VeloxJsonObject
            {
                ["n"] = cmd.Name,
                ["p"] = cmd.ParameterType?.Name,
            });
        }
        return arr.ToJson();
    }

    // ────────────────────────── State Tracking / Diff Functions ──────────────────────────

    [Description("Takes a state snapshot. Returns version number + summary counts only. Use GetChangesSinceSnapshot for diffs.")]
    private string TakeSnapshot()
    {
        _tracker.TakeSnapshot();
        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["version"] = _tracker.Version,
            ["nodeCount"] = Tree.Nodes.Count,
            ["linkCount"] = Tree.Links.Count(l => l.IsVisible),
        }.ToJson();
    }

    [Description("Returns diff since last snapshot: added/removed/modified nodes and links only.")]
    private string GetChangesSinceSnapshot()
    {
        return _tracker.GetChangesSinceLastSnapshot();
    }

    [Description("Returns a compact, versioned snapshot of the whole graph, or only what changed since the version you pass. First call (or any stale/missing sinceVersion) returns a full snapshot: nodeCols + nodes rows and linkCols + links rows, keyed by RuntimeId. Pass the returned version as sinceVersion to get only addedNodes/removedNodes/modifiedNodes and addedLinks/removedLinks. Property values longer than maxValueChars appear as {length,hash,readWith} instead of their text, so a large script is never dumped; read one back with ReadComponentProperty using its node id and property name. Prefer this over ListNodes + ListConnections when you need a state refresh. If your context was compacted and you no longer hold the previous snapshot, omit sinceVersion — a version alone cannot prove you still have the baseline. Pass maxNodes/nodeOffset to page the node rows (links are kept only when both endpoints are in the returned page). Set skeleton=true for a topology-only list of [id,type] rows and [id,sender,receiver] links. A paged or skeleton reply has resumable:false and no version: only an unpaged full reply can establish a baseline for a later delta.")]
    private string GetWorkflowState(
        [Description("The version a previous GetWorkflowState reply returned. Omit (or pass a stale value) for a full snapshot.")] long? sinceVersion = null,
        [Description("Longest property value to inline. Longer values become {length,hash,readWith}. 0 = no cap.")] int maxValueChars = 256,
        [Description("true = compact JSON (default); false = indented JSON.")] bool compact = true,
        [Description("Maximum node rows to return from nodeOffset. 0 = all remaining. Paging makes the reply non-resumable (no version).")] int maxNodes = 0,
        [Description("Zero-based node row to start from. Must be 0 or greater. Paging makes the reply non-resumable (no version).")] int nodeOffset = 0,
        [Description("true = cheap topology only: node rows are [id,type] and links are [id,sender,receiver], with no geometry, slots or properties. Not a baseline for a delta.")] bool skeleton = false)
    {
        return _tracker.GetWorkflowState(sinceVersion, maxValueChars, compact, maxNodes, nodeOffset, skeleton);
    }

    [Description("Marks the workflow tree as dirty so the view refreshes consistently. When the host has not enabled automatic dirty marking, call it exactly once at the end of a mutation task; when it has, the framework already does it.")]
    private string MarkDirty()
    {
        Tree.GetHelper().MarkDirty();
        return Ok("Tree marked dirty.");
    }

    // ────────────────────────── Generic Command Execution ──────────────────────────

    [Description("Executes any command on a node by index. Use ListComponentCommands to discover available commands. Disabled by default: the host must allowlist the command via WithAllowedGenericCommands.")]
    private async Task<string> ExecuteCommandOnNode(
        [Description("Node index.")] int nodeIndex,
        [Description("Command name, e.g. 'ReceiveCommand'. 'Command' suffix optional.")] string commandName,
        [Description("JSON parameter, or null.")] string? jsonParameter = null,
        CancellationToken cancellationToken = default)
    {
        if (!_scope.IsGenericCommandAllowed(commandName))
            return Error($"Generic command execution is disabled by host policy. The host must allowlist '{commandName}' via WithAllowedGenericCommands.");
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        var result = await CommandInvoker.InvokeAsync(node, commandName, jsonParameter, cancellationToken);
        RefreshSlotAnchorsIfEnumSlotNode(node);
        return result;
    }

    [Description("Executes any command on a component by runtime ID. Works for nodes, slots, links. Disabled by default: the host must allowlist the command via WithAllowedGenericCommands.")]
    private async Task<string> ExecuteCommandById(
        [Description("Runtime ID.")] string runtimeId,
        [Description("Command name.")] string commandName,
        [Description("JSON parameter, or null.")] string? jsonParameter = null,
        CancellationToken cancellationToken = default)
    {
        if (!_scope.IsGenericCommandAllowed(commandName))
            return Error($"Generic command execution is disabled by host policy. The host must allowlist '{commandName}' via WithAllowedGenericCommands.");
        var component = FindComponentById(runtimeId);
        if (component == null)
            return Error($"Component '{runtimeId}' not found.");
        var result = await CommandInvoker.InvokeAsync(component, commandName, jsonParameter, cancellationToken);
        if (component is INodeComponent cmdNode)
            RefreshSlotAnchorsIfEnumSlotNode(cmdNode);
        return result;
    }

    [Description("Creates a node (via CreateNodeCommand — never modify the Nodes collection directly). Width/height: 0 reads the type's default ([DefaultSize]) if declared, else 300×260. Position auto-offsets to avoid overlap. A node whose ports are selector-driven is created with NO ports — its slots exist only once a selector has been set — so configure them with SetEnumSlotCollection before connecting anything to it. ListSlotProperties reporting count:0 on a SlotEnumerator property means exactly that, not that the property is missing.")]
    private async Task<string> CreateNode(
        [Description("Fully-qualified type name.")] string fullTypeName,
        [Description("Left px. Consider existing node positions to avoid overlap.")] double left = 0,
        [Description("Top px. Consider existing node positions to avoid overlap.")] double top = 0,
        [Description("Width px. 0 = type's default size (fallback 300×260). Use GetComponentContext to discover the exact default.")] double width = 0,
        [Description("Height px. 0 = type's default size (fallback 300×260). Use GetComponentContext to discover the exact default.")] double height = 0,
        CancellationToken cancellationToken = default)
    {
        var type = TypeIntrospector.ResolveType(fullTypeName);
        if (type == null)
            return Error($"Type '{fullTypeName}' not found.");
        if (!typeof(INodeComponent).IsAssignableFrom(type))
            return Error($"'{fullTypeName}' does not implement INodeComponent.");

        var nodeAccessor = AIContextTreeRegistry.FindAccessor(type.FullName ?? type.Name);
        if (nodeAccessor is null) return Error($"Type '{fullTypeName}' is not in the agent context tree.");
        if (!nodeAccessor.HasPublicParameterlessConstructor)
            return Error($"'{fullTypeName}' cannot be created with no arguments.");

        // Resolve a non-zero size: the caller's explicit value wins; otherwise read the node's real
        // default baked into the field initializer by the generator ([DefaultSize]), which survives
        // construction. Only fall back to the deterministic 300×260 if the type declares no default at all.
        INodeComponent node;
        try
        {
            node = (INodeComponent)nodeAccessor.Create();
            if (width <= 0) width = node.Size.Width > 0 ? node.Size.Width : 300;
            if (height <= 0) height = node.Size.Height > 0 ? node.Size.Height : 260;
        }
        catch (Exception ex)
        {
            return Error($"Failed to create node: {ex.Message}");
        }

        // Auto-offset to avoid overlapping existing nodes using spatial query. The query runs in the
        // collapsed frame (QueryNodes reads Anchor's getter frame), while the caller's left/top/width/height
        // are world coordinates; convert the rectangle once instead of comparing the two frames.
        const double padding = 30;
        var scale = Tree.Layout?.Scale;
        bool moved = false;
        try
        {
            for (int attempt = 0; attempt < 100; attempt++)
            {
                // Query only nodes that intersect with the candidate region (padded)
                var viewTopLeft = new Anchor(left - padding, top - padding, 0).Collapse(scale);
                var viewSize = new Size(width + padding * 2, height + padding * 2).Collapse(scale);
                var queryViewport = new Viewport(
                    viewTopLeft.Horizontal, viewTopLeft.Vertical,
                    viewSize.Width, viewSize.Height);
                var nearby = Tree.QueryNodes(queryViewport);

                bool overlap = false;
                foreach (var existing in nearby)
                {
                    var existingAnchor = existing.GetWorldAnchor();
                    var existingSize = existing.GetWorldSize();
                    double ex = existingAnchor.Horizontal;
                    double ew = existingSize.Width;

                    // Shift right of the overlapping node
                    left = ex + ew + padding;
                    moved = true;
                    overlap = true;
                    break;
                }
                if (!overlap) break;
            }
        }
        catch
        {
            // Spatial map not enabled — fall back to linear scan, in the same world frame.
            for (int attempt = 0; attempt < 100; attempt++)
            {
                bool overlap = false;
                foreach (var existing in Tree.Nodes)
                {
                    var existingAnchor = existing.GetWorldAnchor();
                    var existingSize = existing.GetWorldSize();
                    double ex = existingAnchor.Horizontal;
                    double ey = existingAnchor.Vertical;
                    double ew = existingSize.Width;
                    double eh = existingSize.Height;

                    if (left < ex + ew + padding && left + width + padding > ex &&
                        top < ey + eh + padding && top + height + padding > ey)
                    {
                        overlap = true;
                        left = ex + ew + padding;
                        moved = true;
                        break;
                    }
                }
                if (!overlap) break;
            }
        }

        try
        {
            node.Anchor = new Anchor(left, top, 0);
            // Set size before adding to tree so the first Virtualize call (fired by
            // OnNodesChanged → Nodes.Add) already sees the correct bounds.  If size
            // were set afterwards the node would enter the spatial index with zero-size
            // bounds and miss the viewport check, causing it to never enter VisibleItems.
            node.Size = new Size(width, height);
            await WaitForCommandAsync(Tree.CreateNodeCommand, node, cancellationToken);
            var result = new VeloxJsonObject
            {
                ["status"] = "ok",
                ["id"] = GetComponentId(node),
                ["i"] = IndexOfNode(node),
                ["x"] = left,
                ["y"] = top,
                ["w"] = width,
                ["h"] = height,
            };
            if (moved)
                result["repositioned"] = true;
            return result.ToJson();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Error($"Failed to create node: {ex.Message}");
        }
    }

    [Description("Creates a dynamic slot on a node via CreateSlotCommand. Only use when the node does NOT already define typed slot properties (e.g. InputSlot/OutputSlot) — those are auto-created by source generator.")]
    private async Task<string> CreateSlotOnNode(
        [Description("Node index.")] int nodeIndex,
        [Description("Fully-qualified slot type name.")] string fullSlotTypeName,
        [Description("Channel: 'None','OneTarget','OneSource','OneBoth','MultipleTargets','MultipleSources','MultipleBoth'.")] string channel = "OneBoth",
        CancellationToken cancellationToken = default)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        if (!TryParseDefinedEnum(channel, out SlotChannel ch))
            return Error($"Invalid channel '{channel}'. Valid: {string.Join(", ", SelectorLabels(typeof(SlotChannel)))}.");

        var type = TypeIntrospector.ResolveType(fullSlotTypeName);
        if (type == null)
            return Error($"Type '{fullSlotTypeName}' not found.");
        if (!typeof(ISlotComponent).IsAssignableFrom(type))
            return Error($"'{fullSlotTypeName}' does not implement ISlotComponent.");

        var slotAccessor = AIContextTreeRegistry.FindAccessor(type.FullName ?? type.Name);
        if (slotAccessor is null) return Error($"Type '{fullSlotTypeName}' is not in the agent context tree.");
        if (!slotAccessor.HasPublicParameterlessConstructor)
            return Error($"'{fullSlotTypeName}' cannot be created with no arguments.");

        try
        {
            var slot = (ISlotComponent)slotAccessor.Create();
            slot.Channel = ch;
            await WaitForCommandAsync(node.CreateSlotCommand, slot, cancellationToken);
            return new VeloxJsonObject
            {
                ["status"] = "ok",
                ["id"] = GetComponentId(slot),
                ["si"] = node.Slots.IndexOf(slot),
            }.ToJson();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Error($"Failed to create slot: {ex.Message}");
        }
    }

    // ────────────────────────── Slot Collection Functions ──────────────────────────

    [Description("Lists slot properties on a node: named single slots, slot collection properties, and SlotEnumerator properties. Shows property name, whether it is a single slot, collection or SlotEnumerator, the current count and slot IDs.")]
    private string ListSlotProperties(
        [Description("Node index.")] int nodeIndex)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        var result = new VeloxJsonArray();

        foreach (var prop in PropertiesOf(node))
        {
            if (!prop.CanRead) continue;

            // SlotEnumerator<TSlot>
            if (prop.IsSlotEnumerator)
            {
                if (prop.Get(node) is not IConditionalSlotProvider enumerator) continue;

                var ids = new VeloxJsonArray();
                foreach (var item in enumerator.Slots)
                {
                    if (item.Slot is { } s) ids.Add(GetComponentId(s));
                }

                var entry = new VeloxJsonObject
                {
                    ["name"] = prop.Name,
                    ["collection"] = true,
                    ["slotEnumerator"] = true,
                    ["count"] = ids.Count,
                    ["ids"] = ids,
                    ["currentSelectorType"] = enumerator.SelectorTypeName,
                    ["hint"] = "Use SetEnumSlotCollection to set or change the enum/bool type.",
                };

                // Expose allowed selector types from [SlotSelectors] on the enumerator property itself.
                var allowedNames = GetAllowedEnumTypeDisplayNames(prop.Node);
                if (!string.IsNullOrEmpty(allowedNames))
                    entry["allowedSelectorTypes"] = VeloxJsonValue.From(allowedNames.Split([", "], StringSplitOptions.RemoveEmptyEntries));

                result.Add(entry);
                continue;
            }

            if (prop.HoldsASingleSlot(node))
            {
                var slot = prop.Get(node) as ISlotComponent;
                result.Add(new VeloxJsonObject
                {
                    ["name"] = prop.Name,
                    ["collection"] = false,
                    ["id"] = slot != null ? GetComponentId(slot) : null,
                    ["ch"] = slot?.Channel.ToString(),
                });
            }
            else if (prop.IsSlotCollection)
            {
                var col = prop.Get(node) as IList;
                var ids = new VeloxJsonArray();
                if (col != null)
                {
                    foreach (var item in col)
                    {
                        if (item is ISlotComponent s)
                            ids.Add(GetComponentId(s));
                    }
                }
                var entry = new VeloxJsonObject
                {
                    ["name"] = prop.Name,
                    ["collection"] = true,
                    ["count"] = col?.Count ?? 0,
                    ["ids"] = ids,
                };

                result.Add(entry);
            }
        }
        return result.ToJson();
    }

    [Description("Adds a new slot to a collection property on a node (e.g. OutputSlots). The slot is created via the node's CreateSlotComponent infrastructure and registered through the node's CreateSlotCommand (the native slot-mount path).")]
    private async Task<string> AddSlotToCollection(
        [Description("Node index.")] int nodeIndex,
        [Description("Name of the slot collection property, e.g. 'OutputSlots'.")] string propertyName,
        [Description("Fully-qualified slot type name.")] string fullSlotTypeName,
        [Description("Channel: 'None','OneTarget','OneSource','OneBoth','MultipleTargets','MultipleSources','MultipleBoth'.")] string channel = "MultipleBoth",
        CancellationToken cancellationToken = default)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        if (!TryParseDefinedEnum(channel, out SlotChannel ch))
            return Error($"Invalid channel '{channel}'. Valid: {string.Join(", ", SelectorLabels(typeof(SlotChannel)))}.");
        var prop = FindProperty(node, propertyName);
        if (prop is null) return Error($"Property '{propertyName}' not found on {AgentTypeNames.SimpleOf(node)}.");
        // 枚举器也带 IsSlotCollection 标志（它确实是槽的集合），但它的条目不落在 IList 里 —— 它的槽由选择器
        // 决定，增删要走 SetEnumSlotCollection。先把它分出去，否则下面那句「集合是空的」会把模型引到错的方向。
        if (prop.Value.IsSlotEnumerator)
            return Error($"Property '{propertyName}' is a SlotEnumerator — its slots come from the selector, not from this tool. Use 'SetEnumSlotCollection' to rebuild them.");
        if (!prop.Value.IsSlotCollection)
            return Error($"Property '{propertyName}' is not a slot collection.");

        if (prop.Value.Get(node) is not IList col) return Error($"Collection '{propertyName}' is null.");

        var slotType = TypeIntrospector.ResolveType(fullSlotTypeName);
        if (slotType == null) return Error($"Type '{fullSlotTypeName}' not found.");
        if (!typeof(ISlotComponent).IsAssignableFrom(slotType))
            return Error($"'{fullSlotTypeName}' does not implement ISlotComponent.");

        var slotAccessor = AIContextTreeRegistry.FindAccessor(slotType.FullName ?? slotType.Name);
        if (slotAccessor is null) return Error($"Type '{fullSlotTypeName}' is not in the agent context tree.");
        if (!slotAccessor.HasPublicParameterlessConstructor)
            return Error($"Type '{fullSlotTypeName}' cannot be created with no arguments.");

        try
        {
            var slot = (ISlotComponent)slotAccessor.Create();
            slot.Channel = ch;

            // CreateSlotCommand mounts the slot into the node and its slot collections (the same
            // path a human triggers by adding a slot via the GUI). It produces the framework's
            // undo entry — the toolkit never Submit()s its own gesture.
            await WaitForCommandAsync(node.CreateSlotCommand, slot, cancellationToken);

            return new VeloxJsonObject
            {
                ["status"] = "ok",
                ["id"] = GetComponentId(slot),
                ["count"] = col.Count,
            }.ToJson();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Error($"Failed to add slot: {ex.Message}");
        }
    }

    [Description("Removes a slot from a collection property on a node by slot runtime ID. Triggers the slot's DeleteCommand (the native slot-removal path).")]
    private async Task<string> RemoveSlotFromCollection(
        [Description("Node index.")] int nodeIndex,
        [Description("Name of the slot collection property, e.g. 'OutputSlots'.")] string propertyName,
        [Description("Runtime ID of the slot to remove.")] string slotRuntimeId,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        var prop = FindProperty(node, propertyName);
        if (prop is null) return Error($"Property '{propertyName}' not found on {AgentTypeNames.SimpleOf(node)}.");
        // 枚举器也带 IsSlotCollection 标志（它确实是槽的集合），但它的条目不落在 IList 里 —— 它的槽由选择器
        // 决定，增删要走 SetEnumSlotCollection。先把它分出去，否则下面那句「集合是空的」会把模型引到错的方向。
        if (prop.Value.IsSlotEnumerator)
            return Error($"Property '{propertyName}' is a SlotEnumerator — its slots come from the selector, not from this tool. Use 'SetEnumSlotCollection' to rebuild them.");
        if (!prop.Value.IsSlotCollection)
            return Error($"Property '{propertyName}' is not a slot collection.");

        if (prop.Value.Get(node) is not IList col) return Error($"Collection '{propertyName}' is null.");

        for (int i = 0; i < col.Count; i++)
        {
            if (col[i] is ISlotComponent slot && GetComponentId(slot) == slotRuntimeId)
            {
                var capturedSlot = slot;
                try
                {
                    await WaitForCommandAsync(capturedSlot.DeleteCommand, null, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    return Error($"Failed to remove slot '{slotRuntimeId}': {ex.Message}");
                }
                return Ok($"Removed slot '{slotRuntimeId}' from '{propertyName}'. Count={col.Count}.");
            }
        }
        return Error($"Slot '{slotRuntimeId}' not found in '{propertyName}'.");
    }

    [Description("Sets the selector of a SlotEnumerator on an EXISTING node. enum/bool: pass the type name in 'selectorTypeOrJson' (e.g. 'Demo.NetworkRequestMethod', 'System.Boolean'). Non-enum ISlotProvider: GetTypeSchema(type) first, then pass JSON in 'selectorTypeOrJson' and the type name in 'nonEnumTypeName'. Do NOT delete/recreate the node. New branches are auto re-wired onto the previous branches' downstream (by position); a reused type's connections are restored — do NOT manually rewire.")]
    private string SetEnumSlotCollection(
        [Description("Node index.")] int nodeIndex,
        [Description("Name of the slot collection or SlotEnumerator property, e.g. 'OutputSlots'.")] string propertyName,
        [Description("For enum/bool: fully-qualified type name (e.g. 'Demo.ViewModels.NetworkRequestMethod'). For non-enum ISlotProvider: JSON constructed after calling GetTypeSchema to understand the type structure.")] string selectorTypeOrJson,
        [Description("Only required for non-enum ISlotProvider selectors: the fully-qualified .NET type name. Call GetTypeSchema with this name first to inspect structure before constructing JSON. Leave empty for enum/bool selectors.")] string nonEnumTypeName = "")
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        var prop = FindProperty(node, propertyName);
        if (prop is null) return Error($"Property '{propertyName}' not found on {AgentTypeNames.SimpleOf(node)}.");

        // SlotEnumerator<TSlot> path
        if (prop.Value.IsSlotEnumerator)
        {
            if (prop.Value.Get(node) is not IConditionalSlotProvider enumerator)
                return Error($"SlotEnumerator '{propertyName}' is null.");

            // Determine whether we are in enum/bool mode or arbitrary-object mode
            bool isNonEnum = !string.IsNullOrWhiteSpace(nonEnumTypeName);

            if (isNonEnum)
            {
                // Non-enum path: deserialize JSON → concrete object, pass directly to SetSelector
                var targetType = TypeIntrospector.ResolveType(nonEnumTypeName);
                if (targetType == null) return Error($"Type '{nonEnumTypeName}' not found.");

                // Validate against [SlotSelectors] whitelist when present.
                if (prop.Value.Node.Has(AIContextFlags.HasSlotSelectors) && !IsEnumTypeAllowed(prop.Value.Node, targetType))
                {
                    var allowed = GetAllowedEnumTypeDisplayNames(prop.Value.Node);
                    return Error($"Selector type '{nonEnumTypeName}' is not allowed for '{propertyName}'. Allowed types: {allowed}");
                }

                object? selectorValue;
                try
                {
                    selectorValue = VeloxJsonSerializer.Deserialize(selectorTypeOrJson, targetType);
                }
                catch (Exception ex)
                {
                    // 解析不了的两种原因要分开说：类型名打得开但读写器没编出来，是「加 [Archivable]」，
                    // 而 JSON 写错了是别的问题。合成一句会把模型引到错的方向。
                    return VeloxJsonRegistry.ReaderFor(targetType) is null
                        ? Error($"'{nonEnumTypeName}' has no archive reader, so the host cannot rebuild it from JSON. " +
                                "A type takes part in the archive format only when the generator compiled a reader for it — " +
                                "add [Archivable] to it (or declare it from a type that is already in) and rebuild.")
                        : Error($"Failed to deserialize selector JSON as '{nonEnumTypeName}': {ex.Message}");
                }

                if (selectorValue == null) return Error($"Deserialized selector value is null.");
                if (!IsEnumeratorInstalled(enumerator, node)) return Error($"SlotEnumerator '{propertyName}' is not installed on node {nodeIndex} — mount the node first, then retry.");

                // SetSelector captures the previous state and submits its own undoable
                // ActionPair internally. Do NOT wrap it in another Submit here —
                // that would create nested undo entries and break Ctrl+Z semantics.
                try
                {
                    InvokeSetSelector(enumerator, selectorValue);
                }
                catch (Exception ex)
                {
                    return Error($"SetSelector failed: {ex.Message}");
                }

                return EnumeratorResult(targetType.FullName!, propertyName, enumerator);
            }

            // Enum/bool path (original behaviour)
            var selectorType = selectorTypeOrJson == "System.Boolean" || selectorTypeOrJson == "bool"
                ? typeof(bool)
                : TypeIntrospector.ResolveType(selectorTypeOrJson);
            if (selectorType == null) return Error($"Type '{selectorTypeOrJson}' not found.");
            if (!selectorType.IsEnum && selectorType != typeof(bool))
                return Error($"'{selectorTypeOrJson}' is not an enum or bool type. If you intended to pass a non-enum selector value, supply the type name in 'nonEnumTypeName' and JSON in 'selectorTypeOrJson'.");

            // Validate against [SlotSelectors] allowed types if present on the enumerator property.
            // Framework-owned enum types (SlotChannel, SlotState, …) are always valid regardless of
            // any developer-specified whitelist — they must never be blocked by [SlotSelectors].
            if (prop.Value.Node.Has(AIContextFlags.HasSlotSelectors) && !WorkflowAgentScope.IsFrameworkEnum(selectorType))
            {
                if (!IsEnumTypeAllowed(prop.Value.Node, selectorType))
                {
                    var allowed = GetAllowedEnumTypeDisplayNames(prop.Value.Node);
                    return Error($"Selector type '{selectorTypeOrJson}' is not allowed for '{propertyName}'. Allowed types: {allowed}");
                }
            }

            if (!IsEnumeratorInstalled(enumerator, node)) return Error($"SlotEnumerator '{propertyName}' is not installed on node {nodeIndex} — mount the node first, then retry.");

            // SetSelector captures the previous state (including old slots/links) and submits
            // its own undoable ActionPair internally. Call it directly — wrapping it in
            // another Submit created nested undo entries and required an anchor-refresh workaround.
            try
            {
                InvokeSetSelector(enumerator, selectorType);
            }
            catch (Exception ex)
            {
                return Error($"SetSelector failed: {ex.Message}");
            }

            return EnumeratorResult(selectorType.FullName!, propertyName, enumerator);
        }

        return Error($"Property '{propertyName}' is not a SlotEnumerator.");
    }

    /// <summary>
    /// The success shape both selector routes answer with: what was installed, and the slots that came of it.
    /// </summary>
    /// <remarks>
    /// The non-enum route used to answer without the slots — only <c>ok</c> and the type name. A model that had
    /// just handed over a provider therefore had no way to see what its JSON had produced, and the observed
    /// behaviour was a loop: set it, list it, set it again with fewer ports, list it again. Reporting the slots
    /// is what lets the caller stop, and it is what every other mutating tool here already does.
    /// </remarks>
    private static string EnumeratorResult(string selectorTypeName, string propertyName, IConditionalSlotProvider enumerator)
    {
        var slots = new VeloxJsonArray();
        foreach (var item in enumerator.Slots)
        {
            slots.Add(new VeloxJsonObject
            {
                ["id"] = GetComponentId(item.Slot),
                ["label"] = item.Name,
                ["value"] = item.Value?.ToString() ?? string.Empty,
            });
        }

        return new VeloxJsonObject
        {
            // `ok` 是这个工具一直以来的形状；`status` 是其余每个工具的形状，两个都发，
            // 免得只认 `status` 的读法把一次成功当成失败，转头去重试或改问宿主。
            ["status"] = "ok",
            ["ok"] = true,
            ["selectorType"] = selectorTypeName,
            ["property"] = propertyName,
            ["count"] = slots.Count,
            ["slots"] = slots,
        }.ToJson();
    }

    /// <summary>
    /// Builds a reverse map
    /// </summary>
    private static Dictionary<ISlotComponent, string> BuildSlotPropertyMap(INodeComponent node)
    {
        var map = new Dictionary<ISlotComponent, string>();

        foreach (var prop in PropertiesOf(node))
        {
            if (!prop.CanRead) continue;

            if (prop.HoldsASingleSlot(node))
            {
                if (prop.Get(node) is ISlotComponent slot)
                    map[slot] = prop.Name;
            }
            else if (prop.IsSlotEnumerator)
            {
                if (prop.Get(node) is not IConditionalSlotProvider enumerator) continue;

                for (int i = 0; i < enumerator.Slots.Count; i++)
                {
                    if (enumerator.Slots[i].Slot is { } s) map[s] = $"{prop.Name}[{i}]";
                }
            }
            else if (prop.IsSlotCollection)
            {
                if (prop.Get(node) is IList col)
                {
                    for (int i = 0; i < col.Count; i++)
                    {
                        if (col[i] is ISlotComponent s)
                            map[s] = $"{prop.Name}[{i}]";
                    }
                }
            }
        }
        return map;
    }

    // ────────────────────────── Graph Traversal Functions ──────────────────────────

    [Description("Searches downstream (forward) nodes from a starting node via BFS. Returns compact list of reachable nodes. Optionally filter by type name substring and limit depth.")]
    private string SearchForward(
        [Description("Starting node index.")] int nodeIndex,
        [Description("Optional type name substring filter (case-insensitive). null for all.")] string? typeName = null,
        [Description("Max BFS depth. 0 = unlimited.")] int maxDepth = 0)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        Func<INodeComponent, bool>? predicate = null;
        if (!string.IsNullOrEmpty(typeName))
            predicate = n => n.GetType().Name.IndexOf(typeName, StringComparison.OrdinalIgnoreCase) >= 0;
        var found = node.SearchForwardNodes(predicate, maxDepth);
        return BuildNodeListResult(found);
    }

    [Description("Searches upstream (reverse) nodes from a starting node via BFS. Returns compact list of reachable nodes.")]
    private string SearchReverse(
        [Description("Starting node index.")] int nodeIndex,
        [Description("Optional type name substring filter (case-insensitive). null for all.")] string? typeName = null,
        [Description("Max BFS depth. 0 = unlimited.")] int maxDepth = 0)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        Func<INodeComponent, bool>? predicate = null;
        if (!string.IsNullOrEmpty(typeName))
            predicate = n => n.GetType().Name.IndexOf(typeName, StringComparison.OrdinalIgnoreCase) >= 0;
        var found = node.SearchReverseNodes(predicate, maxDepth);
        return BuildNodeListResult(found);
    }

    [Description("Searches both upstream and downstream nodes from a starting node via BFS. Returns compact list of all reachable nodes in both directions.")]
    private string SearchAllRelative(
        [Description("Starting node index.")] int nodeIndex,
        [Description("Optional type name substring filter (case-insensitive). null for all.")] string? typeName = null,
        [Description("Max BFS depth. 0 = unlimited.")] int maxDepth = 0)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        Func<INodeComponent, bool>? predicate = null;
        if (!string.IsNullOrEmpty(typeName))
            predicate = n => n.GetType().Name.IndexOf(typeName, StringComparison.OrdinalIgnoreCase) >= 0;
        var found = node.SearchAllRelativeNodes(predicate, maxDepth);
        return BuildNodeListResult(found);
    }

    [Description("Checks if two nodes are connected (directly or transitively). Direction: 'forward' (source→target), 'reverse' (target→source), 'any' (either direction).")]
    private string IsConnected(
        [Description("Source node index.")] int sourceNodeIndex,
        [Description("Target node index.")] int targetNodeIndex,
        [Description("Direction: 'forward', 'reverse', or 'any'.")] string direction = "forward")
    {
        if (!TryGetNode(sourceNodeIndex, out var srcNode, out var error)) return error;
        if (!TryGetNode(targetNodeIndex, out var tgtNode, out error)) return error;
        var normalized = (direction ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized is not ("forward" or "reverse" or "any"))
            return Error("direction must be 'forward', 'reverse' or 'any'.");

        bool connected = false;
        if (normalized != "reverse")
            connected = srcNode!.SearchForwardNodes(n => ReferenceEquals(n, tgtNode)).Any();
        if (!connected && normalized != "forward")
            connected = srcNode!.SearchReverseNodes(n => ReferenceEquals(n, tgtNode)).Any();

        return new VeloxJsonObject { ["status"] = "ok", ["connected"] = connected, ["direction"] = normalized }.ToJson();
    }

    [Description("Finds the shortest forward path between two nodes. Returns ordered list of node IDs/indices from source to target, or empty if no path exists.")]
    private string FindPath(
        [Description("Source node index.")] int sourceNodeIndex,
        [Description("Target node index.")] int targetNodeIndex)
    {
        if (!TryGetNode(sourceNodeIndex, out var srcNode, out var error)) return error;
        if (!TryGetNode(targetNodeIndex, out var tgtNode, out error)) return error;

        // BFS to find shortest path
        var visited = new Dictionary<INodeComponent, INodeComponent?>();
        var queue = new Queue<INodeComponent>();
        visited[srcNode!] = null;
        queue.Enqueue(srcNode!);
        bool found = false;

        while (queue.Count > 0 && !found)
        {
            var current = queue.Dequeue();
            foreach (var slot in current.Slots)
            {
                foreach (var target in slot.Targets)
                {
                    if (target.Parent != null && !visited.ContainsKey(target.Parent))
                    {
                        visited[target.Parent] = current;
                        if (ReferenceEquals(target.Parent, tgtNode))
                        {
                            found = true;
                            break;
                        }
                        queue.Enqueue(target.Parent);
                    }
                }
                if (found) break;
            }
        }

        if (!found)
            return new VeloxJsonObject { ["status"] = "ok", ["found"] = false, ["path"] = new VeloxJsonArray() }.ToJson();

        // Reconstruct path
        var path = new List<VeloxJsonValue>();
        var step = tgtNode!;
        while (step != null)
        {
            path.Add(new VeloxJsonObject { ["i"] = IndexOfNode(step), ["id"] = GetComponentId(step), ["t"] = step.GetType().Name });
            visited.TryGetValue(step, out step!);
        }
        path.Reverse();
        return new VeloxJsonObject { ["status"] = "ok", ["found"] = true, ["length"] = path.Count, ["path"] = VeloxJsonValue.From(path) }.ToJson();
    }

    private string BuildNodeListResult(IEnumerable<INodeComponent> nodes)
    {
        var arr = new VeloxJsonArray();
        foreach (var n in nodes)
        {
            arr.Add(new VeloxJsonObject
            {
                ["i"] = IndexOfNode(n),
                ["id"] = GetComponentId(n),
                ["t"] = n.GetType().Name,
            });
        }
        return arr.ToJson();
    }

    // ────────────────────────── Reverse Broadcast ──────────────────────────

    [Description("Executes ReverseBroadcastCommand on a node to trigger ReceiveCommand on upstream (source) nodes, and waits until the reverse-broadcast command completes (upstream dispatch itself is fire-and-forget). Disabled by default: requires WithAllowNodeExecution(true).")]
    private async Task<string> ReverseBroadcastNode(
        [Description("Node index.")] int nodeIndex,
        [Description("Optional parameter.")] string? parameter = null,
        [Description("Optional timeout in milliseconds.")] int? timeoutMs = null,
        CancellationToken cancellationToken = default)
    {
        if (!_scope.AllowNodeExecution)
            return Error("ReverseBroadcastNode is disabled by host policy. The host must enable node execution via WithAllowNodeExecution(true).");
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        try
        {
            await WaitForCommandAsync(node.ReverseBroadcastCommand, parameter, cancellationToken, timeoutMs);
            return Ok($"Reverse broadcast on node {nodeIndex} completed.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Error($"Reverse broadcast on node {nodeIndex} failed: {ex.Message}");
        }
    }

    // ────────────────────────── Connection Management ──────────────────────────

    [Description("Removes a connection between two slots by their runtime IDs.")]
    private async Task<string> DisconnectSlotsById(
        [Description("Runtime ID of the sender slot.")] string senderSlotId,
        [Description("Runtime ID of the receiver slot.")] string receiverSlotId,
        CancellationToken cancellationToken = default)
    {
        if (FindComponentById(senderSlotId) is not ISlotComponent sender) return Error($"Sender slot '{senderSlotId}' not found.");
        if (FindComponentById(receiverSlotId) is not ISlotComponent receiver) return Error($"Receiver slot '{receiverSlotId}' not found.");

        if (Tree.LinksMap.TryGetValue(sender, out var dic) && dic.TryGetValue(receiver, out var link))
        {
            await WaitForCommandAsync(link.DeleteCommand, null, cancellationToken);
            return Ok($"Disconnected {senderSlotId}→{receiverSlotId}.");
        }
        return Error("No connection found between the specified slots.");
    }



    // ────────────────────────── Slot Channel ──────────────────────────

    [Description("Changes the channel type of a slot. Channels: 'None','OneTarget','OneSource','OneBoth','MultipleTargets','MultipleSources','MultipleBoth'. NOT undoable: this is a direct channel write, not a history entry.")]
    private async Task<string> SetSlotChannel(
        [Description("Node index.")] int nodeIndex,
        [Description("Slot index.")] int slotIndex,
        [Description("New channel type.")] string channel,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetSlot(nodeIndex, slotIndex, out var slot, out var error)) return error;
        if (!TryParseDefinedEnum(channel, out SlotChannel ch))
            return Error($"Invalid channel '{channel}'. Valid: {string.Join(", ", SelectorLabels(typeof(SlotChannel)))}.");
        await WaitForCommandAsync(slot.SetChannelCommand, ch, cancellationToken);
        return Ok($"Slot [{nodeIndex}][{slotIndex}] channel → {ch}.");
    }

    [Description("Gets runtime ID of a slot inside SlotEnumerator by condition value")]
    private string GetEnumSlotByValue(
        [Description("Node index")] int nodeIndex,
        [Description("SlotEnumerator property name")] string propertyName,
        [Description("Condition value: enum name or True/False")] string conditionValue)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        var prop = FindProperty(node, propertyName);
        if (prop is null || !prop.Value.IsSlotEnumerator)
            return Error($"'{propertyName}' is not SlotEnumerator on node [{nodeIndex}]");

        if (prop.Value.Get(node) is not IConditionalSlotProvider enumerator)
            return Error($"SlotEnumerator '{propertyName}' is null");

        if (enumerator.SelectorType is null)
            return Error($"No SelectorType set. Call SetEnumSlotCollection first");

        // 按标签匹配，而不是把名字解析成枚举值再查表：每个条目自己就带着它的选择器值，
        // 而把它从字符串变回枚举需要 `Enum.Parse(Type, …)` —— 那正是这里要绕开的反射。
        ISlotComponent? slot = null;
        foreach (var item in enumerator.Slots)
        {
            if (item.Value is null) continue;
            if (!string.Equals(item.Value.ToString(), conditionValue, StringComparison.OrdinalIgnoreCase)) continue;

            slot = item.Slot;
            break;
        }

        if (slot is null)
            return Error($"'{conditionValue}' not found in SlotEnumerator");

        return new VeloxJsonObject
        {
            ["ok"] = true,
            ["nodeIndex"] = nodeIndex,
            ["property"] = propertyName,
            ["condition"] = conditionValue,
            ["slotId"] = GetComponentId(slot),
            ["channel"] = slot.Channel.ToString()
        }.ToJson();
    }

    [Description("Sets SlotChannel of slot inside SlotEnumerator by condition value. NOT undoable: this is a direct channel write, not a history entry.")]
    private async Task<string> SetEnumSlotChannel(
        [Description("Node index")] int nodeIndex,
        [Description("SlotEnumerator property")] string propertyName,
        [Description("Condition value")] string conditionValue,
        [Description("New channel")] string channel,
        CancellationToken cancellationToken = default)
    {
        var getResult = GetEnumSlotByValue(nodeIndex, propertyName, conditionValue);
        var parsed = (VeloxJsonObject)VeloxJsonValue.Parse(getResult);
        if ((parsed["ok"] as VeloxJsonScalar)?.AsBoolean() != true) return getResult;

        var slotId = (parsed["slotId"] as VeloxJsonScalar)?.Text;
        if (string.IsNullOrEmpty(slotId)) return Error("No slotId returned");
        if (slotId is null || FindComponentById(slotId) is not ISlotComponent slot) return Error($"Slot '{slotId}' not found");
        if (!TryParseDefinedEnum(channel, out SlotChannel ch))
            return Error($"Invalid channel '{channel}'");

        await WaitForCommandAsync(slot.SetChannelCommand, ch, cancellationToken);
        RefreshSlotAnchorsIfEnumSlotNode((INodeComponent)Tree.Nodes[nodeIndex]);
        return Ok($"Slot '{conditionValue}' in {propertyName}[{nodeIndex}] channel set to {ch}");
    }

    [Description("Connects one slot of a sender SlotEnumerator (chosen by 'senderCondition') to a receiver slot. The receiver is either PLAIN — name its property in 'receiverSlot' (e.g. 'InputSlot'), or pass a numeric slot index — or a slot INSIDE another SlotEnumerator, which needs both 'receiverSlot' (that enumerator's property name) and 'receiverCondition' (which of its slots). A condition value is whatever the slots on that side answer to: an enum member name, 'True'/'False' for a bool selector, or the PORT NAME when the enumerator is driven by an ISlotProvider — the Python nodes' 'InputSlots' take e.g. 'stats'. Naming a SlotEnumerator in 'receiverSlot' while leaving 'receiverCondition' out is the common mistake: a SlotEnumerator is not itself a slot, and the refusal will say so.")]
    private async Task<string> ConnectEnumSlot(
        [Description("Sender node index")] int senderNodeIndex,
        [Description("Sender SlotEnumerator property")] string senderProperty,
        [Description("Which of the sender's slots: enum member name, 'True'/'False' for a bool selector, or the port name for an ISlotProvider-driven enumerator.")] string senderCondition,
        [Description("Receiver node index")] int receiverNodeIndex,
        [Description("Receiver slot: a plain slot's property name (e.g. 'InputSlot'), a numeric slot index, or — together with receiverCondition — the property name of the SlotEnumerator the receiver lives in.")] string receiverSlot,
        [Description("Which of the receiver SlotEnumerator's slots: enum member name, 'True'/'False' for a bool selector, or the port name for an ISlotProvider-driven enumerator. Required whenever 'receiverSlot' names a SlotEnumerator.")] string? receiverCondition = null,
        CancellationToken cancellationToken = default)
    {
        var senderResult = GetEnumSlotByValue(senderNodeIndex, senderProperty, senderCondition);
        var senderParsed = (VeloxJsonObject)VeloxJsonValue.Parse(senderResult);
        if ((senderParsed["ok"] as VeloxJsonScalar)?.AsBoolean() != true) return senderResult;

        var senderSlotId = (senderParsed["slotId"] as VeloxJsonScalar)?.Text;
        if (string.IsNullOrEmpty(senderSlotId)) return Error("No sender slotId");
        if (senderSlotId is null || FindComponentById(senderSlotId) is not ISlotComponent sender) return Error($"Sender '{senderSlotId}' not found");

        if (!TryGetNode(receiverNodeIndex, out var receiverNode, out var error)) return error;
        ISlotComponent? receiver;

        if (!string.IsNullOrEmpty(receiverCondition))
        {
            // Receiver is also a SlotEnumerator slot — resolve by condition value.
            var receiverResult = GetEnumSlotByValue(receiverNodeIndex, receiverSlot, receiverCondition!);
            var receiverParsed = (VeloxJsonObject)VeloxJsonValue.Parse(receiverResult);
            if ((receiverParsed["ok"] as VeloxJsonScalar)?.AsBoolean() != true) return receiverResult;
            var receiverSlotId = (receiverParsed["slotId"] as VeloxJsonScalar)?.Text;
            if (string.IsNullOrEmpty(receiverSlotId)) return Error("No receiver slotId");
            if (receiverSlotId is null || FindComponentById(receiverSlotId) is not ISlotComponent enumReceiver)
                return Error($"Receiver '{receiverSlotId}' not found");
            receiver = enumReceiver;
        }
        else if (int.TryParse(receiverSlot, out var receiverIndex))
        {
            if (!TryGetSlot(receiverNodeIndex, receiverIndex, out receiver, out error)) return error;
        }
        else
        {
            var prop = FindProperty(receiverNode!, receiverSlot);
            if (prop is null || !prop.Value.HoldsASingleSlot(receiverNode!))
                return Error(prop is not null && prop.Value.IsSlotEnumerator
                    ? $"'{receiverSlot}' is a SlotEnumerator on node [{receiverNodeIndex}] — pick one of its slots by passing receiverCondition (the port or member name), not the property itself."
                    : $"'{receiverSlot}' not a slot on node [{receiverNodeIndex}]");
            receiver = prop.Value.Get(receiverNode!) as ISlotComponent;
            if (receiver == null) return Error($"Slot '{receiverSlot}' is null");
        }

        if (receiver is null) return Error($"Receiver '{receiverSlot}' could not be resolved");
        await SendReceiveAsync(sender, receiver, cancellationToken);

        bool connected = receiver is not null && VerifyConnection(sender, receiver);
        var senderLabel = $"[{senderNodeIndex}].{senderProperty}[{senderCondition}]";
        var receiverLabel = $"[{receiverNodeIndex}].{receiverSlot}";
        if (!connected && receiver is not null)
            return ConnectionRejected(sender, receiver, senderLabel, receiverLabel);
        return Ok($"Connected {senderLabel} to {receiverLabel}");
    }

    // ────────────────────────── Link Inspection ──────────────────────────
    
    [Description("Gets full detail of a link by runtime ID: sender/receiver slots, parent nodes, properties.")]
    private string GetLinkDetail(
        [Description("Runtime ID of the link.")] string linkId)
    {
        if (FindComponentById(linkId) is not ILinkComponent component) return Error($"Link '{linkId}' not found.");

        var obj = new VeloxJsonObject
        {
            ["id"] = linkId,
            ["visible"] = component.IsVisible,
        };

        if (component.Sender != null)
        {
            obj["sender"] = new VeloxJsonObject
            {
                ["slotId"] = GetComponentId(component.Sender),
                ["nodeId"] = component.Sender.Parent != null ? GetComponentId(component.Sender.Parent) : null,
                ["nodeIndex"] = component.Sender.Parent != null ? IndexOfNode(component.Sender.Parent) : -1,
            };
        }
        if (component.Receiver != null)
        {
            obj["receiver"] = new VeloxJsonObject
            {
                ["slotId"] = GetComponentId(component.Receiver),
                ["nodeId"] = component.Receiver.Parent != null ? GetComponentId(component.Receiver.Parent) : null,
                ["nodeIndex"] = component.Receiver.Parent != null ? IndexOfNode(component.Receiver.Parent) : -1,
            };
        }

        AppendScalarProperties(obj, component);
        return obj.ToJson();
    }

    // ────────────────────────── Bulk Operations ──────────────────────────

    [Description("Executes ReceiveCommand on multiple nodes and WAITS for each to complete before returning. Optionally pass a parameter shared by all, and a per-node timeout. Disabled by default: requires WithAllowNodeExecution(true).")]
    private async Task<string> ExecuteNodes(
        [Description("JSON array of node indices, e.g. [0,1,2].")] string nodeIndicesJson,
        [Description("Optional parameter passed to each ReceiveCommand (becomes the node's single input arrival).")] string? parameter = null,
        [Description("Optional per-node timeout in milliseconds. Omit to wait indefinitely.")] int? timeoutMs = null,
        CancellationToken cancellationToken = default)
    {
        if (!_scope.AllowNodeExecution)
            return Error("ExecuteNodes is disabled by host policy. The host must enable node execution via WithAllowNodeExecution(true).");
        int[] indices;
        try { indices = [.. ((VeloxJsonArray)VeloxJsonValue.Parse(nodeIndicesJson)).Select(t => ((VeloxJsonScalar)t).AsInt32())]; }
        catch (Exception ex) { return Error($"Invalid JSON array: {ex.Message}"); }

        int completed = 0;
        var errors = new VeloxJsonArray();
        foreach (var idx in indices)
        {
            if (idx < 0 || idx >= Tree.Nodes.Count)
            {
                errors.Add($"Index {idx} out of range.");
                continue;
            }
            try
            {
                await WaitForCommandAsync(Tree.Nodes[idx].ReceiveCommand,
                    new TaskContext(NodeInput.Single(new InputArrival(value: parameter))), cancellationToken, timeoutMs);
                completed++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                errors.Add($"Node {idx}: {ex.Message}");
            }
        }

        var result = new VeloxJsonObject { ["status"] = "ok", ["completed"] = completed };
        if (errors.Count > 0) result["errors"] = errors;
        return result.ToJson();
    }

    // ────────────────────────── Compiled runs the Agent holds ──────────────────────────
    // RunCompiledWorkflow waits for the end; a run the Agent must be able to hold, let go or stop cannot. So a
    // second entry starts one and returns a handle, and these tools act on it. One registry per toolkit, i.e. per
    // scope — a handle means nothing outside the scope that started it.

    private sealed class CompiledRun(string handle, ManualExecutionGate gate) : IDisposable
    {
        public string Handle { get; } = handle;

        /// <summary>
        /// The run scope this session was built from, or <see langword="null"/> when the tree had no container.
        /// Disposing the run releases it exactly once; the engine reads services from the context while running.
        /// </summary>
        public WorkflowRunContext? Scope { get; set; }
        /// <summary>
        /// The gate the engine is actually waiting on. Settled once the session is built: a host that brings its
        /// own is adopted, so that pausing the run pauses the gate the run is parked on.
        /// </summary>
        public ManualExecutionGate Gate { get; set; } = gate;
        public RuntimeContext? Context { get; set; }
        public CancellationTokenSource Cts { get; } = new();
        public Task Task { get; set; } = Task.CompletedTask;

        // 引擎在跑的同时 `GetCompiledRunStatus` 会来读这份记录：`List<T>` 两边都用就会互相踩
        // （枚举中被 Append 会抛 "Collection was modified"）。写与读都从这把锁过。
        private readonly object _failuresGate = new();
        private readonly List<ExecutionError> _failures = [];

        /// <summary>What the run recorded, as records — the same failures the session logged, as data.</summary>
        public void AddFailure(ExecutionError error)
        {
            lock (_failuresGate) _failures.Add(error);
        }

        /// <summary>How many failures the run has recorded so far.</summary>
        public int FailureCount
        {
            get { lock (_failuresGate) return _failures.Count; }
        }

        /// <summary>A point-in-time copy of the recorded failures, safe to enumerate while the run is recording.</summary>
        public ExecutionError[] SnapshotFailures()
        {
            lock (_failuresGate) return [.. _failures];
        }

        /// <summary>Set only when the engine itself let an exception escape — a host contract that threw.</summary>
        public Exception? Escaped { get; set; }

        /// <summary>Releases the run scope and the cancellation source. Safe to call more than once.</summary>
        public void Dispose()
        {
            Scope?.Dispose();
            Scope = null;
            Cts.Dispose();
        }
    }

    /// <summary>Keeps every failure the run records, and passes it on to the host's own sink when there is one.</summary>
    private sealed class RecordingErrorSink(CompiledRun run, IExecutionErrorSink? downstream) : IExecutionErrorSink
    {
        public async Task OnErrorAsync(ExecutionError error, CancellationToken cancellationToken)
        {
            run.AddFailure(error);
            if (downstream is not null) await downstream.OnErrorAsync(error, cancellationToken);
        }
    }

    private readonly Dictionary<string, CompiledRun> _runs = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _runsGate = new();
    private int _runCounter;

    // ContinueCompiledWorkflow 没有句柄参数，「上一次运行留下的位置」只能按最近一次会话的存储找。
    // 宿主可以在 WithSessionConfiguration 里换掉 context.CheckpointStore；这时 scope 的默认存储里没有东西可读。
    private IExecutionCheckpointStore? _lastCheckpointStore;

    private string NextHandle() => $"run-{Interlocked.Increment(ref _runCounter)}";

    // 工具操作的门必须就是引擎在等的那把。宿主配了一把我们驱动不了的门时（`DelegateExecutionGate` 之类），
    // 暂停会作用在一把没人等的门上 —— 报 ok 却什么都没停住，比报错更糟，所以这里明说。
    private static bool RunsOnOurGate(CompiledRun run)
        => ReferenceEquals(run.Context?.ExecutionGate, run.Gate);

    private static string GateNotOurs(CompiledRun run)
        => Error($"Run '{run.Handle}' is held by an execution gate this tool cannot drive — the host brought its own. " +
                 "Pause and resume it through the host's controls; StopCompiledRun still works.");

    // 取消会话对应的后台运行：宿主没拿到句柄时，按它配置过的 RuntimeContext 找回 run。
    internal bool TryStopRun(IRuntimeContext context)
    {
        lock (_runsGate)
        {
            foreach (var run in _runs.Values)
            {
                if (!ReferenceEquals(run.Context, context)) continue;
                run.Cts.Cancel();
                return true;
            }
        }

        return false;
    }

    private bool TryGetRun(string handle, out CompiledRun run, out string error)
    {
        lock (_runsGate)
        {
            if (_runs.TryGetValue(handle, out var found))
            {
                run = found;
                error = string.Empty;
                return true;
            }
        }
        run = null!;
        error = Error($"Unknown run handle '{handle}'. Handles come from StartCompiledWorkflow / ContinueCompiledWorkflow and belong to one scope; list the run you started rather than inventing one.");
        return false;
    }

    /// <summary>
    /// The session a compiled run uses. The order is the contract: the scope's own settings first, then whatever
    /// the host registered with <c>WithSessionConfiguration</c>, then the two things these tools need — and each
    /// of those only fills in what is still unset, so a capability the host configured is never overwritten.
    /// </summary>
    private RuntimeContext NewSession(object? seed, INodeComponent? target, CompiledRun run)
    {
        // 从树的 graph scope 建 run scope：RuntimeServices 里的门、观察者、重试、错误汇、补偿、检查点和
        // RuntimeOptions 由 WorkflowRunContext 统一搬进上下文；未绑定容器时仍是裸上下文。
        var session = WorkflowRunContext.Create(_scope.Tree);
        run.Scope = session;
        var context = session.Context;

        try
        {
            context.Seed = seed;
            context.Target = target;
            // scope 的显式 LogWriter 优先；没有时保留 run scope 提供的那一个。
            if (_scope.LogWriter is { } writer) context.LogWriter = writer;

            _scope.SessionConfiguration?.Invoke(context);

            // PauseCompiledRun / ResumeCompiledRun 操作的是 run.Gate，所以 run.Gate 必须**就是引擎在等的那把**。
            // 宿主自己的设置在上一行刚跑完：它带了门时，`??=` 会让我们的门整个用不上 ——
            // 两个工具照样报 ok、`isPaused` 也如实反映那把没人等的门，**而运行根本没被停住**。
            if (context.ExecutionGate is ManualExecutionGate hostGate)
            {
                run.Gate = hostGate;                                             // 宿主自带：接过来，工具才操作得动
            }
            else
            {
                context.ExecutionGate ??= run.Gate;                              // 宿主没给：用我们的
            }

            context.CheckpointStore ??= _scope.EffectiveCheckpointStore;          // so ContinueCompiledWorkflow has a place to read
            _lastCheckpointStore = context.CheckpointStore;                      // the host may have replaced it above
            context.ErrorSink = new RecordingErrorSink(run, context.ErrorSink);
            return context;
        }
        catch
        {
            run.Scope = null;
            session.Dispose();
            throw;
        }
    }

    private static VeloxJsonObject FailureJson(ExecutionError failure) => new()
    {
        ["phase"] = failure.Phase.ToString(),
        ["level"] = failure.Level.ToString(),
        ["message"] = failure.Message,
        ["error"] = failure.Error?.Message is { } message ? message : VeloxJsonValue.Null,
        ["attempt"] = failure.Attempt,
        ["order"] = failure.Order,
    };

    /// <summary>The last lines of a session's log — a status answer is not the place to paste a thousand of them.</summary>
    private const int RunStatusLogTail = 40;

    private static VeloxJsonArray LogTail(IEnumerable<string> lines)
    {
        var all = lines.ToList();
        var tail = new VeloxJsonArray();
        foreach (var line in all.Skip(Math.Max(0, all.Count - RunStatusLogTail))) tail.Add(line);
        return tail;
    }

    // ────────────────────────── Chain Execution (Compiler) ──────────────────────────

    /// <summary>
    /// Compiles the sub-graph reachable from a start node (typically a controller) and runs it
    /// through the runtime engine (<see cref="RuntimeEngine"/>), exactly like the demo's Run
    /// button. The engine drives the CHAIN: it injects an <see cref="IRuntimeContext"/> session into
    /// every node, selects branches via the <c>RuntimeResolveRouteKey</c> signal,
    /// and handles redirects — the node's own ReceiveAsync executes in "compiled-step" mode and does
    /// NOT auto-broadcast (the engine owns downstream dispatch). This is the chain-level entry,
    /// distinct from <see cref="ExecuteNode"/> (node-level EXEC via ReceiveCommand).
    /// </summary>
    [Description("Runs the compiled workflow (chain-level execution) from a start node, typically a controller. Compiles the reachable sub-graph, creates a runtime session (IRuntimeContext), and drives the whole chain via the execution engine — the same entry the demo's Run button uses. Nodes execute their ReceiveAsync with an IRuntimeContext (compiled-step semantics; no auto-broadcast — the engine drives the chain). Returns the session outcome: runStatus (Completed/Stopped), outcome (Completed/Cancelled/Failed — the precise reading, since runStatus has to share 'Stopped' between a failure and a cancellation), execution log, final data, attempts, whether it ended with an error, failures (the same failures as records: phase/level/message/attempt/order), and logFile (an absolute path, present only when the host sent the lines to a file — open it with your own file tool to read the whole log rather than the returned excerpt). Disabled by default: requires WithAllowNodeExecution(true).")]
    private Task<string> RunCompiledWorkflow(
        [Description("Node index of the compile entry point (usually a controller).")] int startNodeIndex,
        [Description("Optional seed payload injected into the runtime session (becomes the run's entry seed).")] string? seed = null,
        [Description("Optional timeout in milliseconds. Omit to wait for the run to end.")] int? timeoutMs = null,
        CancellationToken cancellationToken = default)
        => RunCompiledRoleAsync(startNodeIndex, CompileRole.Root, nameof(RunCompiledWorkflow), seed, timeoutMs, cancellationToken);

    [Description("Computes a node's RESULT in isolation (Terminal role): discovers the node's ancestor cone — all upstream producers feeding it, traced backward from its input slots — and drives it with the execution engine from the cone's own entry frontier, so no controller/start node is needed. Routers inside the cone KEEP real branch selection: only the branch leading to this node is compiled, so the result exactly matches a normal run that took that branch. IMPORTANT error contract: if a router on the cone actually selects a SIBLING branch at runtime, the target is NOT reached — the tool returns status:error with message naming the target ('... was NOT reached ... No result was produced.') and no data; never treat another branch's final payload as this node's result. Returns targetReached:true when the node was driven. Disabled by default: requires WithAllowNodeExecution(true).")]
    private Task<string> GetNodeResult(
        [Description("Node index whose result to compute (its output becomes the run's final data).")] int nodeIndex,
        [Description("Optional seed payload injected into the runtime session (becomes the run's entry seed).")] string? seed = null,
        [Description("Optional timeout in milliseconds. Omit to wait for the run to end.")] int? timeoutMs = null,
        CancellationToken cancellationToken = default)
        => RunCompiledRoleAsync(nodeIndex, CompileRole.Terminal, nameof(GetNodeResult), seed, timeoutMs, cancellationToken);

    [Description("Starts a compiled workflow run (chain-level, same compile + engine path as RunCompiledWorkflow) and returns AT ONCE with a handle, instead of waiting for the run to end. Use it when the run may be long or may need holding: the handle is what PauseCompiledRun / ResumeCompiledRun / StopCompiledRun / GetCompiledRunStatus take. The run keeps going on the host's thread while you do other things — status is polled with GetCompiledRunStatus, whose 'outcome' tells you how it ended. Disabled by default: requires WithAllowNodeExecution(true).")]
    private Task<string> StartCompiledWorkflow(
        [Description("Node index of the compile entry point (usually a controller).")] int startNodeIndex,
        [Description("Optional seed payload injected into the runtime session (becomes the run's entry seed).")] string? seed = null)
        => StartCompiledAsync(startNodeIndex, seed, resume: false, nameof(StartCompiledWorkflow));

    [Description("Starts a compiled run that CARRIES ON from the last place a previous run left in the checkpoint store that run wrote to, instead of starting over: the nodes that place records as done are not driven again and what they produced is restored for the nodes behind them. Returns a handle at once, exactly like StartCompiledWorkflow. Use it after a run was stopped (StopCompiledRun) or ended badly, once whatever it needed has been fixed. Errors when there is no checkpoint to carry on from — run the workflow once first. Disabled by default: requires WithAllowNodeExecution(true).")]
    private Task<string> ContinueCompiledWorkflow(
        [Description("Node index of the compile entry point (usually a controller) — the same graph the checkpoint was taken over.")] int startNodeIndex,
        [Description("Optional seed payload injected into the runtime session.")] string? seed = null)
        => StartCompiledAsync(startNodeIndex, seed, resume: true, nameof(ContinueCompiledWorkflow));

    /// <summary>Shared body of the two background entries: compile, build the session, start driving, return a handle.</summary>
    private async Task<string> StartCompiledAsync(int nodeIndex, string? seed, bool resume, string toolName)
    {
        if (!_scope.AllowNodeExecution)
            return Error($"{toolName} is disabled by host policy. The host must enable node execution via WithAllowNodeExecution(true).");
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;

        try
        {
            ExecutionCheckpoint? place = null;
            if (resume)
            {
                var store = _lastCheckpointStore ?? _scope.EffectiveCheckpointStore;
                place = await store.LoadAsync(CancellationToken.None);
                if (place is null)
                    return Error("There is no checkpoint to carry on from: nothing has been written yet. Run the workflow once (StartCompiledWorkflow) and stop it mid-way, then continue.");
            }

            var graphs = await WorkflowEngine.CompileAsync(node, CompileRole.Root);
            if (graphs.Count == 0) return Error("Compile produced no graphs from this start node.");
            _lastCompiledGraph = graphs[0];

            var run = new CompiledRun(NextHandle(), new ManualExecutionGate());
            try
            {
                run.Context = NewSession(seed, target: null, run);
            }
            catch
            {
                run.Dispose();
                throw;
            }

            lock (_runsGate) _runs[run.Handle] = run;
            run.Task = DriveAsync(graphs[0], run, place);

            return new VeloxJsonObject
            {
                ["status"] = "ok",
                ["handle"] = run.Handle,
                ["resumed"] = resume,
                ["message"] = resume
                    ? "Carrying on from the last checkpoint. Poll GetCompiledRunStatus with the handle."
                    : "Run started. Poll GetCompiledRunStatus with the handle.",
            }.ToJson();
        }
        catch (Exception ex)
        {
            return Error($"Run failed to start: {ex.Message}");
        }
    }

    /// <summary>The run itself, in the background. An exception the engine lets escape is a host contract that threw.</summary>
    private static async Task DriveAsync(CompiledGraph graph, CompiledRun run, ExecutionCheckpoint? place)
    {
        try
        {
            await new RuntimeEngine().RunAsync(graph, run.Context!, run.Cts.Token, place);
        }
        catch (Exception ex)
        {
            run.Escaped = ex;
        }
    }

    [Description("Lists every compiled run handle this scope still holds, with its running state and outcome. Use when you have lost a handle; GetCompiledRunStatus reports the details of one.")]
    private string ListCompiledRuns()
    {
        var arr = new VeloxJsonArray();
        lock (_runsGate)
        {
            foreach (var run in _runs.Values.OrderBy(r => r.Handle, StringComparer.OrdinalIgnoreCase))
            {
                arr.Add(new VeloxJsonObject
                {
                    ["handle"] = run.Handle,
                    ["isRunning"] = !run.Task.IsCompleted,
                    ["outcome"] = run.Context?.Outcome.ToString(),
                    ["failureCount"] = run.FailureCount,
                });
            }
        }
        return new VeloxJsonObject { ["status"] = "ok", ["count"] = arr.Count, ["runs"] = arr }.ToJson();
    }

    [Description("Retires every finished compiled run handle this scope holds, releasing the run's task and cancellation source. Running handles are left alone. Use after collecting a run's status if you do not intend to ask again.")]
    private string ClearFinishedRuns()
    {
        var removed = 0;
        lock (_runsGate)
        {
            foreach (var handle in _runs.Where(kv => kv.Value.Task.IsCompleted).Select(kv => kv.Key).ToList())
            {
                if (!_runs.TryGetValue(handle, out var run)) continue;
                _runs.Remove(handle);
                run.Dispose();
                removed++;
            }
        }
        return Ok($"Cleared {removed} finished compiled run(s).");
    }

    /// <summary>
    /// Cancels every compiled run this toolkit still holds and releases its run scope and cancellation source.
    /// Safe to call more than once.
    /// </summary>
    public void Dispose()
    {
        var runs = TakeRuns();
        foreach (var run in runs)
        {
            run.Cts.Cancel();
            run.Dispose();
        }
    }

    /// <summary>
    /// Cancels every compiled run, waits for it to end, then releases its run scope and cancellation source.
    /// </summary>
    /// <returns>A task that completes when every held run has ended.</returns>
    public async ValueTask DisposeAsync()
    {
        var runs = TakeRuns();
        foreach (var run in runs) run.Cts.Cancel();

        foreach (var run in runs)
        {
            try
            {
                await run.Task.ConfigureAwait(false);
            }
            catch
            {
                // 运行自己的异常已经记在 run.Escaped 上；释放路径不再重抛。
            }

            run.Dispose();
        }
    }

    private CompiledRun[] TakeRuns()
    {
        lock (_runsGate)
        {
            var runs = new CompiledRun[_runs.Count];
            _runs.Values.CopyTo(runs, 0);
            _runs.Clear();
            return runs;
        }
    }

    [Description("Reports on a run started by StartCompiledWorkflow / ContinueCompiledWorkflow: isRunning, runStatus, outcome (Completed / Cancelled / Failed — the precise reading, since runStatus shares 'Stopped' between a failure and a cancellation), isPaused, attempts, endedWithError, the final data, failures (the failures the run recorded, as records: phase / level / message / attempt / order), the last lines of the log, and logFile (an absolute path when the host sent the lines to a file — open it with your own file tool for the whole log). Also the way to learn a run has finished: a completed run's outcome stops being 'Unknown'. A payload over maxDataChars is split: data becomes {status:'truncated', dataOffset, maxChars, totalLength, hash, chunk, nextOffset} and you pass nextOffset back as dataOffset until nextOffset is null; concatenate the chunks in order to rebuild the canonical JSON, and compare hash if you suspect it changed. A finished run is retired only after its final data chunk has been delivered (or its data already fits); a run abandoned half-read stays listed until ClearFinishedRuns.")]
    private string GetCompiledRunStatus(
        [Description("The handle returned when the run was started.")] string handle,
        [Description("Maximum characters of the final data payload per reply. 0 = no cap.")] int maxDataChars = 16384,
        [Description("UTF-16 character offset into the canonical data payload. Default 0; pass the reply's nextOffset to continue.")] int dataOffset = 0)
    {
        if (dataOffset < 0) return Error("dataOffset must be 0 or greater.");
        if (maxDataChars < 0) return Error("maxDataChars must be 0 or greater (0 = no cap).");

        if (!TryGetRun(handle, out var run, out var error)) return error;

        var context = run.Context!;

        // 只读一次：这一次调用回答的是「结束了吗」，退休的也是同一件事。分两次读会给出自相矛盾的答案
        // —— 「还在跑」的回答配上一具已经被退休的句柄，再问就成了未知句柄。
        // 读任务而不是 context.IsRunning：后者是引擎在后台线程里才置起来的，抢在同一瞬会读到「没在跑」。
        var finished = run.Task.IsCompleted;
        var (data, dataComplete) = PagedRunData(context.Result, maxDataChars, dataOffset);
        var status = new VeloxJsonObject
        {
            ["status"] = "ok",
            ["handle"] = run.Handle,
            ["isRunning"] = !finished,
            ["runStatus"] = context.Status,
            ["outcome"] = context.Outcome.ToString(),
            ["isPaused"] = run.Gate.IsPaused,
            ["attempts"] = context.Attempt,
            ["endedWithError"] = context.EndedWithError,
            ["data"] = data,
            ["failureCount"] = run.FailureCount,
            ["failures"] = VeloxJsonValue.From(run.SnapshotFailures().Select(FailureJson)),
            ["logCount"] = context.Logs.Count,
            ["logs"] = LogTail(context.SnapshotLogs()),
            ["logFile"] = (context.LogWriter as TextWriterLogWriter)?.Path is { } path ? path : VeloxJsonValue.Null,
        };
        if (run.Escaped is { } escaped)
            status["escaped"] = escaped.Message;

        // 只有「结束且数据已完整交付」才退休：大载荷可能还差几块，先退休会让后面的块永远读不到。
        // 模型读了一半就放弃时，ClearFinishedRuns 仍然可以释放句柄。
        if (finished && dataComplete)
        {
            lock (_runsGate) _runs.Remove(run.Handle);
            run.Dispose();
        }
        return status.ToJson();
    }

    [Description("Holds a running compiled workflow at its next node boundary: the node being driven finishes, nothing new starts, and runStatus becomes 'Paused'. The same gate the host may have configured itself — this only fills in when the host left it unset. Idempotent. Nothing else about the run changes.")]
    private string PauseCompiledRun(
        [Description("The handle returned when the run was started.")] string handle)
    {
        if (!TryGetRun(handle, out var run, out var error)) return error;
        if (!RunsOnOurGate(run)) return GateNotOurs(run);

        run.Gate.Pause();
        return Ok($"Run '{run.Handle}' is held at its next node boundary (currently {run.Context!.Status}). Release it with ResumeCompiledRun.");
    }

    [Description("Lets a held compiled workflow go again from where it stopped. A no-op when it was not held.")]
    private string ResumeCompiledRun(
        [Description("The handle returned when the run was started.")] string handle)
    {
        if (!TryGetRun(handle, out var run, out var error)) return error;
        if (!RunsOnOurGate(run)) return GateNotOurs(run);

        run.Gate.Resume();
        return Ok($"Run '{run.Handle}' is going again (currently {run.Context!.Status}).");
    }

    [Description("Stops a running compiled workflow: the node being driven finishes, the run ends at that boundary with outcome Cancelled, and the checkpoint it left stays in the store the run wrote to — ContinueCompiledWorkflow can carry on from it. Different from PauseCompiledRun, which holds the run without ending it.")]
    private string StopCompiledRun(
        [Description("The handle returned when the run was started.")] string handle)
    {
        if (!TryGetRun(handle, out var run, out var error)) return error;

        run.Cts.Cancel();
        return Ok($"Run '{run.Handle}' was asked to stop; it ends at the current node boundary.");
    }

    /// <summary>Shared chain-run body for the two compile roles (RunCompiledWorkflow = Root, GetNodeResult = Terminal).</summary>
    private async Task<string> RunCompiledRoleAsync(
        int nodeIndex, CompileRole role, string toolName, string? seed, int? timeoutMs, CancellationToken ct)
    {
        if (!_scope.AllowNodeExecution)
            return Error($"{toolName} is disabled by host policy. The host must enable node execution via WithAllowNodeExecution(true).");
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;

        try
        {
            var graphs = await WorkflowEngine.CompileAsync(node, role);
            if (graphs.Count == 0)
                return Error(role == CompileRole.Terminal
                    ? "Compile produced no graph for this terminal node."
                    : "Compile produced no graphs from this start node.");
            _lastCompiledGraph = graphs[0];

            // The same session a background run gets — the scope's log writer, the host's configuration, the
            // checkpoint place, the failure records — apart from a gate, which this entry has no use for: it waits
            // for the end, so there is nothing to hold.
            using var run = new CompiledRun(NextHandle(), new ManualExecutionGate());
            var context = NewSession(seed, role == CompileRole.Terminal ? node : null, run);
            using var timeoutCts = timeoutMs is int ms && ms > 0
                ? CancellationTokenSource.CreateLinkedTokenSource(ct)
                : null;
            timeoutCts?.CancelAfter(timeoutMs!.Value);
            try
            {
                await new RuntimeEngine().RunAsync(graphs[0], context, timeoutCts?.Token ?? ct);
            }
            catch (OperationCanceledException) when (timeoutCts is { IsCancellationRequested: true } && !ct.IsCancellationRequested)
            {
                return Error($"{toolName} timed out after {timeoutMs} ms.");
            }

            // The engine reports a cancelled run as a normal outcome rather than throwing, so the timeout has
            // to be recognised here too — otherwise a timed-out run answers "ok, Cancelled", which reads as a
            // finished run the caller chose to stop.
            if (timeoutCts is { IsCancellationRequested: true } && !ct.IsCancellationRequested)
                return Error($"{toolName} timed out after {timeoutMs} ms.");

            // Forward-consistent semantics: a Terminal run only reports a result when the target node was
            // actually driven. If a router on its cone decided on a sibling branch, the target is simply not
            // reached and no value is fabricated.
            if (role == CompileRole.Terminal && !context.TargetReached)
            {
                return Error(
                    $"Target node '{node.GetType().Name}' (id {GetComponentId(node)}) was NOT reached in this run: " +
                    "the router selected a branch that does not lead to it, so its condition was not satisfied. " +
                    "No result was produced.");
            }

            var outcome = new VeloxJsonObject
            {
                ["status"] = "ok",
                ["role"] = role.ToString(),
                ["runStatus"] = context.Status,
                // How it ended, precisely: Status has to share "Stopped" between a failure and a cancellation.
                ["outcome"] = context.Outcome.ToString(),
                ["endedWithError"] = context.EndedWithError,
                ["attempts"] = context.Attempt,
                ["data"] = DataJson(context.Result),
                // The same failures the log carries, as records: phase / level / message / attempt / order.
                ["failures"] = VeloxJsonValue.From(run.SnapshotFailures().Select(FailureJson)),
                ["logCount"] = context.Logs.Count,
                ["logs"] = LogTail(context.Logs),
                // Present only when the host sent the lines to a file; an absolute path the model can open itself.
                ["logFile"] = (context.LogWriter as TextWriterLogWriter)?.Path is { } path ? path : VeloxJsonValue.Null,
            };
            // targetReached is meaningful only for Terminal (result) runs; a Root chain run has no target.
            if (role == CompileRole.Terminal)
                outcome["targetReached"] = context.TargetReached;
            return outcome.ToJson();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return Error("Run was cancelled.");
        }
        catch (Exception ex)
        {
            return Error($"Run failed: {ex.Message}");
        }
    }

    // ────────────────────────── Layout Functions ──────────────────────────

    [Description("Describes the layout solution registered on this tree: the solver type, whether the tree helper hosts a custom solver, and the default layout options. Use PreviewLayout to inspect a solution or ArrangeLayout to apply it.")]
    private string GetLayoutInfo()
    {
        var helper = Tree.GetHelper();
        var host = helper as IWorkflowLayoutHost;
        var solver = host?.LayoutSolver;
        var defaults = new WorkflowLayoutOptions();

        return new VeloxJsonObject
        {
            ["solver"] = solver is null ? "DefaultWorkflowLayoutSolver (fallback)" : solver.GetType().Name,
            ["host"] = host is not null,
            ["custom"] = solver is not null && solver.GetType() != typeof(DefaultWorkflowLayoutSolver),
            ["nodes"] = Tree.Nodes.Count,
            ["defaults"] = new VeloxJsonObject
            {
                ["tileSize"] = defaults.TileSize,
                ["columnGap"] = defaults.ColumnGap,
                ["rowGap"] = defaults.RowGap,
                ["maxSweeps"] = defaults.MaxSweeps,
                ["positionTolerance"] = defaults.PositionTolerance,
                ["traversal"] = defaults.Traversal.ToString(),
                ["maxDepth"] = defaults.MaxDepth,
                ["pinStartNode"] = defaults.PinStartNode,
                ["measureCost"] = defaults.MeasureCost,
            },
        }.ToJson();
    }

    [Description("Solves the tree's registered layout without writing anchors. Returns every placement, the cost breakdown and diagnostics. Use nodeIndex to scope the run to the subgraph reachable from that node.")]
    private string PreviewLayout(
        [Description("Optional zero-based start node. Omit for the whole tree; when set, only the reachable subgraph moves and the start node is pinned by default.")] int? nodeIndex = null,
        [Description("Downstream (default), Upstream, or Both. Ignored when nodeIndex is omitted.")] string? traversal = null,
        [Description("Maximum link hops from the start node; 0 = unlimited.")] int maxDepth = 0,
        [Description("Keep the start node fixed (default true).")] bool pinStartNode = true,
        [Description("Per-axis distance within which the existing placement is kept; 0 = strict canonical.")] double? positionTolerance = null,
        [Description("Minimum horizontal gap in world units.")] double? columnGap = null,
        [Description("Minimum vertical gap in world units.")] double? rowGap = null,
        [Description("Maximum separation sweeps.")] int? maxSweeps = null,
        [Description("Separation grid tile size in world units.")] double? tileSize = null,
        [Description("Measure overlaps and crossings (default true).")] bool measureCost = true,
        [Description("JSON array of node indices that must not move, e.g. [0,2].")] string? pinnedNodeIndicesJson = null,
        [Description("Return only counts, cost and bounds; omit placements. Default false.")] bool summaryOnly = false,
        [Description("Return only placements whose position changed. Default false.")] bool changedOnly = false,
        [Description("Maximum placements to return after filtering; 0 = all.")] int maxPlacements = 0)
        => RunLayout(true, nodeIndex, traversal, maxDepth, pinStartNode, positionTolerance,
            columnGap, rowGap, maxSweeps, tileSize, measureCost, pinnedNodeIndicesJson,
            summaryOnly, changedOnly, maxPlacements);

    [Description("Runs the tree's registered layout and writes the anchors in one undoable action. Same parameters as PreviewLayout. Returns every placement, the applied/skipped counts, cost and diagnostics.")]
    private string ArrangeLayout(
        [Description("Optional zero-based start node. Omit for the whole tree; when set, only the reachable subgraph moves and the start node is pinned by default.")] int? nodeIndex = null,
        [Description("Downstream (default), Upstream, or Both. Ignored when nodeIndex is omitted.")] string? traversal = null,
        [Description("Maximum link hops from the start node; 0 = unlimited.")] int maxDepth = 0,
        [Description("Keep the start node fixed (default true).")] bool pinStartNode = true,
        [Description("Per-axis distance within which the existing placement is kept; 0 = strict canonical.")] double? positionTolerance = null,
        [Description("Minimum horizontal gap in world units.")] double? columnGap = null,
        [Description("Minimum vertical gap in world units.")] double? rowGap = null,
        [Description("Maximum separation sweeps.")] int? maxSweeps = null,
        [Description("Separation grid tile size in world units.")] double? tileSize = null,
        [Description("Measure overlaps and crossings (default true).")] bool measureCost = true,
        [Description("JSON array of node indices that must not move, e.g. [0,2].")] string? pinnedNodeIndicesJson = null,
        [Description("Return only counts, cost and bounds; omit placements. Default false.")] bool summaryOnly = false,
        [Description("Return only placements whose position changed. Default false.")] bool changedOnly = false,
        [Description("Maximum placements to return after filtering; 0 = all.")] int maxPlacements = 0)
        => RunLayout(false, nodeIndex, traversal, maxDepth, pinStartNode, positionTolerance,
            columnGap, rowGap, maxSweeps, tileSize, measureCost, pinnedNodeIndicesJson,
            summaryOnly, changedOnly, maxPlacements);

    private string RunLayout(
        bool preview,
        int? nodeIndex,
        string? traversal,
        int maxDepth,
        bool pinStartNode,
        double? positionTolerance,
        double? columnGap,
        double? rowGap,
        int? maxSweeps,
        double? tileSize,
        bool measureCost,
        string? pinnedNodeIndicesJson,
        bool summaryOnly,
        bool changedOnly,
        int maxPlacements)
    {
        var options = new WorkflowLayoutOptions
        {
            MaxDepth = maxDepth,
            PinStartNode = pinStartNode,
            MeasureCost = measureCost,
            DryRun = preview,
        };

        if (nodeIndex is { } index)
        {
            if (!TryGetNode(index, out var node, out var error)) return error;
            options.StartNode = node;
        }

        if (!string.IsNullOrWhiteSpace(traversal))
        {
            if (!TryParseDefinedEnum(traversal, out WorkflowLayoutTraversal parsed))
                return Error("traversal must be Downstream, Upstream or Both.");
            options.Traversal = parsed;
        }

        if (positionTolerance is { } tolerance) options.PositionTolerance = tolerance;
        if (columnGap is { } column) options.ColumnGap = column;
        if (rowGap is { } row) options.RowGap = row;
        if (maxSweeps is { } sweeps) options.MaxSweeps = sweeps;
        if (tileSize is { } tile) options.TileSize = tile;

        if (!string.IsNullOrWhiteSpace(pinnedNodeIndicesJson))
        {
            int[] indices;
            try
            {
                indices = [.. ((VeloxJsonArray)VeloxJsonValue.Parse(pinnedNodeIndicesJson!))
                    .Select(value => ((VeloxJsonScalar)value).AsInt32())];
            }
            catch (Exception ex)
            {
                return Error($"Invalid pinnedNodeIndicesJson: {ex.Message}");
            }

            var pinned = new HashSet<INodeComponent>();
            foreach (var pinnedIndex in indices)
            {
                if (!TryGetNode(pinnedIndex, out var node, out var error)) return error;
                pinned.Add(node);
            }

            options.Pinned = pinned.Contains;
        }

        try
        {
            // 走 Tree.Arrange，落到 helper 上注册的 IWorkflowLayoutSolver：Agent 看到的就是宿主那套解，
            // 不是 toolkit 里另开的第二份管道。
            var result = Tree.Arrange(options);
            return BuildLayoutResultJson(result, preview, summaryOnly, changedOnly, maxPlacements);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Error($"Layout failed: {ex.Message}");
        }
    }

    private string BuildLayoutResultJson(
        WorkflowLayoutResult result,
        bool preview,
        bool summaryOnly,
        bool changedOnly,
        int maxPlacements)
    {
        var solution = result.Solution;
        var sources = solution.Problem.Sources;
        var changedCount = solution.Placements.Count(placement => placement.Moved);
        var selected = changedOnly
            ? solution.Placements.Where(placement => placement.Moved).ToList()
            : solution.Placements.ToList();
        var totalPlacements = selected.Count;
        if (maxPlacements > 0 && selected.Count > maxPlacements)
            selected = selected.Take(maxPlacements).ToList();

        var placements = new VeloxJsonArray();
        if (!summaryOnly)
        {
            foreach (var placement in selected)
            {
                var node = placement.Index >= 0 && placement.Index < sources.Count
                    ? sources[placement.Index]
                    : null;
                placements.Add(new VeloxJsonObject
                {
                    ["i"] = placement.Index,
                    ["id"] = node is null ? null : GetComponentId(node),
                    ["x"] = placement.X,
                    ["y"] = placement.Y,
                    ["ox"] = placement.OriginalX,
                    ["oy"] = placement.OriginalY,
                    ["dx"] = placement.DeltaX,
                    ["dy"] = placement.DeltaY,
                    ["w"] = placement.Width,
                    ["h"] = placement.Height,
                    ["pinned"] = placement.IsPinned,
                    ["moved"] = placement.Moved,
                });
            }
        }

        var cost = solution.Cost;
        var bounds = cost.Bounds;
        var diagnostics = new VeloxJsonArray();
        foreach (var message in solution.Diagnostics) diagnostics.Add(message);

        var json = new VeloxJsonObject
        {
            ["status"] = "ok",
            ["mode"] = preview ? "preview" : "apply",
            ["applied"] = result.Applied,
            ["dryRun"] = result.DryRun,
            ["appliedCount"] = result.AppliedCount,
            ["skipped"] = result.SkippedCount,
            ["changedCount"] = changedCount,
            ["totalPlacements"] = totalPlacements,
            ["placementsReturned"] = placements.Count,
            ["placementsTruncated"] = !summaryOnly && selected.Count < totalPlacements,
            ["cost"] = new VeloxJsonObject
            {
                ["measured"] = cost.CostMeasured,
                ["overlaps"] = cost.Overlaps,
                ["overlapArea"] = cost.OverlapArea,
                ["crossings"] = cost.Crossings,
                ["crossingsApproximate"] = cost.CrossingsApproximate,
                ["displacement"] = cost.Displacement,
                ["maxDisplacement"] = cost.MaxDisplacement,
            },
            ["bounds"] = new VeloxJsonObject
            {
                ["l"] = bounds.Left,
                ["t"] = bounds.Top,
                ["w"] = bounds.Width,
                ["h"] = bounds.Height,
            },
            ["diagnostics"] = diagnostics,
        };

        if (!summaryOnly)
            json["placements"] = placements;

        return json.ToJson();
    }

    // ────────────────────────── Analytics Functions ──────────────────────────

    [Description("Gets statistics for a node: in-degree, out-degree, total connections, connected node IDs, slot utilization. Useful for understanding node importance and connectivity.")]
    private string GetNodeStatistics(
        [Description("Node index.")] int nodeIndex)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error) || node is null) return error;

        int inDegree = 0;
        int outDegree = 0;
        var connectedNodeIds = new HashSet<string>();

        foreach (var slot in node.Slots)
        {
            foreach (var target in slot.Targets)
            {
                outDegree++;
                if (target.Parent != null)
                    connectedNodeIds.Add(GetComponentId(target.Parent));
            }
            foreach (var source in slot.Sources)
            {
                inDegree++;
                if (source.Parent != null)
                    connectedNodeIds.Add(GetComponentId(source.Parent));
            }
        }

        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["nodeIndex"] = nodeIndex,
            ["id"] = GetComponentId(node),
            ["type"] = node.GetType().Name,
            ["inDegree"] = inDegree,
            ["outDegree"] = outDegree,
            ["totalConnections"] = inDegree + outDegree,
            ["connectedNodes"] = connectedNodeIds.Count,
            ["slotCount"] = node.Slots.Count,
            ["connectedNodeIds"] = VeloxJsonValue.From(connectedNodeIds.ToArray()),
        }.ToJson();
    }

    [Description("Lists all node and slot types that can be created: the concrete workflow component types the context tree carries that have a parameterless constructor.")]
    private string ListCreatableTypes()
    {
        var nodeTypes = new VeloxJsonArray();
        var slotTypes = new VeloxJsonArray();

        // 目录已经按四个组件接口分好了类，这里只要再问一句「能不能无参构造」。
        AppendCreatable("Nodes", nodeTypes);
        AppendCreatable("Slots", slotTypes);

        return new VeloxJsonObject
        {
            ["nodeTypes"] = nodeTypes,
            ["slotTypes"] = slotTypes,
        }.ToJson();

        void AppendCreatable(string kind, VeloxJsonArray into)
        {
            foreach (var root in new[] { AIContextTreeRegistry.FrameworkRoot, AIContextTreeRegistry.CustomerRoot })
            {
                foreach (var name in WorkflowAgentScope.TreeTypeNames($"{root}/Components/{kind}"))
                {
                    var accessor = AIContextTreeRegistry.FindAccessor(name);
                    if (accessor is null || !accessor.HasPublicParameterlessConstructor) continue;

                    into.Add(new VeloxJsonObject
                    {
                        ["fullName"] = name,
                        ["name"] = AgentTypeNames.Simple(name),
                    });
                }
            }
        }
    }

    [Description("Structural lint for the workflow: zero-size nodes, nodes with no slots, duplicate links, cycles (one error per back edge — compiled execution needs an acyclic graph), and SlotEnumerators with no selector (their ports cannot exist yet). Returns records with level / node / id / msg; cycles are errors, the rest are warnings or info.")]
    private string ValidateWorkflow()
    {
        var warnings = new VeloxJsonArray();

        for (int i = 0; i < Tree.Nodes.Count; i++)
        {
            var node = Tree.Nodes[i];
            var nodeId = GetComponentId(node);

            // Check zero size
            if (node.Size.Width <= 0 || node.Size.Height <= 0)
                warnings.Add(new VeloxJsonObject { ["level"] = "error", ["node"] = i, ["id"] = nodeId, ["msg"] = $"Node has zero/negative size ({node.Size.Width}×{node.Size.Height})." });

            // Check isolated node (no connections at all)
            bool hasAnyConnection = false;
            foreach (var slot in node.Slots)
            {
                if (slot.Targets.Count > 0 || slot.Sources.Count > 0)
                {
                    hasAnyConnection = true;
                    break;
                }
            }
            if (!hasAnyConnection && node.Slots.Count > 0)
                warnings.Add(new VeloxJsonObject { ["level"] = "warn", ["node"] = i, ["id"] = nodeId, ["msg"] = "Node is isolated (has slots but no connections)." });

            // Check node with no slots
            if (node.Slots.Count == 0)
                warnings.Add(new VeloxJsonObject { ["level"] = "info", ["node"] = i, ["id"] = nodeId, ["msg"] = "Node has no slots." });

            // A slot that has a visual port but no connection is not an error; a SlotEnumerator that has
            // no selector at all is: its ports cannot exist until SetEnumSlotCollection runs.
            foreach (var prop in PropertiesOf(node))
            {
                if (!prop.IsSlotEnumerator) continue;
                if (prop.Get(node) is IConditionalSlotProvider provider && provider.SelectorType is null)
                    warnings.Add(new VeloxJsonObject
                    {
                        ["level"] = "warn",
                        ["node"] = i,
                        ["id"] = nodeId,
                        ["msg"] = $"SlotEnumerator '{prop.Name}' has no selector; configure it with SetEnumSlotCollection.",
                    });
            }
        }

        // A cycle cannot compile. Report each back edge once, with the node that closes it.
        var visibleLinks = Tree.Links.Where(l => l.IsVisible && l.Sender?.Parent is not null && l.Receiver?.Parent is not null).ToList();
        var adjacency = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var link in visibleLinks)
        {
            var from = GetComponentId(link.Sender!.Parent!);
            var to = GetComponentId(link.Receiver!.Parent!);
            if (!adjacency.TryGetValue(from, out var targets)) adjacency[from] = targets = [];
            targets.Add(to);
        }

        var state = new Dictionary<string, int>(StringComparer.Ordinal); // 0 unvisited, 1 in stack, 2 done
        var reported = new HashSet<string>(StringComparer.Ordinal);
        void Walk(string id)
        {
            state[id] = 1;
            if (adjacency.TryGetValue(id, out var targets))
            {
                foreach (var next in targets)
                {
                    state.TryGetValue(next, out var colour);
                    if (colour == 1)
                    {
                        var key = $"{id}→{next}";
                        if (reported.Add(key))
                            warnings.Add(new VeloxJsonObject { ["level"] = "error", ["msg"] = $"Cycle detected on connection {key}; compiled execution requires an acyclic graph." });
                        continue;
                    }
                    if (colour == 0) Walk(next);
                }
            }
            state[id] = 2;
        }
        foreach (var id in adjacency.Keys)
            if (!state.ContainsKey(id)) Walk(id);

        // Check for duplicate connections
        var seenLinks = new HashSet<string>();
        foreach (var link in Tree.Links)
        {
            if (!link.IsVisible) continue;
            var key = $"{GetComponentId(link.Sender)}→{GetComponentId(link.Receiver)}";
            if (!seenLinks.Add(key))
                warnings.Add(new VeloxJsonObject { ["level"] = "warn", ["id"] = GetComponentId(link), ["msg"] = $"Duplicate connection: {key}." });
        }

        // 宿主程序集注册的领域校验器排在结构检查之后，共用同一份记录形状；一个校验器抛错不能带走整次检查。
        // 进程级注册表与树 graph scope 里的校验器取并集：前者兼容模块初始化器，后者按树隔离。
        var validators = new List<IWorkflowTreeValidator>(WorkflowValidation.Snapshot());
        foreach (var scoped in AgentServiceLookup.All<IWorkflowTreeValidator>(Tree))
        {
            if (!validators.Contains(scoped)) validators.Add(scoped);
        }

        foreach (var validator in validators)
        {
            try
            {
                var issues = validator.Validate(Tree);
                if (issues is null) continue;

                foreach (var issue in issues)
                {
                    var record = new VeloxJsonObject
                    {
                        ["level"] = issue.Level,
                        ["node"] = issue.NodeIndex,
                        ["msg"] = issue.Message,
                        ["validator"] = validator.Name,
                    };
                    if (!string.IsNullOrWhiteSpace(issue.ComponentId)) record["id"] = issue.ComponentId;
                    if (!string.IsNullOrWhiteSpace(issue.Code)) record["code"] = issue.Code;
                    warnings.Add(record);
                }
            }
            catch (Exception ex)
            {
                warnings.Add(new VeloxJsonObject
                {
                    ["level"] = "warn",
                    ["msg"] = $"Validator '{validator.Name}' failed: {ex.Message}",
                    ["validator"] = validator.Name,
                });
            }
        }

        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["nodeCount"] = Tree.Nodes.Count,
            ["linkCount"] = Tree.Links.Count(l => l.IsVisible),
            ["warningCount"] = warnings.Count,
            ["warnings"] = warnings,
        }.ToJson();
    }

    // ────────────────────────── Compiler Functions ──────────────────────────

    [Description("Compiles the workflow sub-graph from a node and returns the compiled plan: mode, capabilities, plan nodes in drive order, edges (condition/back-edge flags, route keys), loop regions, and every node's plan (order, join policy, loop placement). role=Root (default) compiles downstream from the start node; role=Terminal compiles the ancestor cone that computes that node as the result. mode=Auto (default) analyzes the shape; pass Pnfj, SeriesParallel, Dag or Cyclic to request one. maxLoopIterations caps loop regions that declare no own limit (default 8). Compiling sends the NodeCompiled observation; the engine reads identity from the plan.")]
    private Task<string> CompileWorkflow(
        [Description("Node index of the compile entry point (usually the controller/entry node).")] int startNodeIndex,
        [Description("Root (default) compiles downstream from the node; Terminal compiles the ancestor cone that computes this node.")] string role = "Root",
        [Description("Auto (default), Pnfj, SeriesParallel, Dag or Cyclic.")] string mode = "Auto",
        [Description("Iteration cap for loop regions that declare none. Default 8.")] int maxLoopIterations = 8,
        [Description("When true, a cycle with no finite bound compiles instead of failing.")] bool allowUnboundedCycles = false,
        CancellationToken cancellationToken = default)
        => CompileRoleAsync(startNodeIndex, role, mode, maxLoopIterations, allowUnboundedCycles, cancellationToken);

    [Description("Reverse-compiles a node's ancestor cone (Terminal role, read-only): the upstream producers feeding the node, traced backward from its input slots; returns the plan that computes just that node's result — mode, capabilities, nodes, edges, loop regions and every compiled node's plan. No controller/start node is needed: the cone's entry frontier is derived automatically. Sibling branches that cannot reach the node are absent. A cyclic ancestor cone is rejected (no finite forward decomposition ends at the target).")]
    private Task<string> CompileNodeResult(
        [Description("Node index whose ancestor cone to compile (its output is what a terminal run would compute).")] int nodeIndex,
        [Description("Auto (default), Pnfj, SeriesParallel, Dag or Cyclic.")] string mode = "Auto",
        [Description("Iteration cap for loop regions that declare none. Default 8.")] int maxLoopIterations = 8,
        [Description("When true, a cycle with no finite bound compiles instead of failing.")] bool allowUnboundedCycles = false,
        CancellationToken cancellationToken = default)
        => CompileRoleAsync(nodeIndex, "Terminal", mode, maxLoopIterations, allowUnboundedCycles, cancellationToken);

    /// <summary>Shared compile-plan body for both compile roles.</summary>
    private async Task<string> CompileRoleAsync(
        int nodeIndex, string roleText, string modeText, int maxLoopIterations, bool allowUnboundedCycles,
        CancellationToken ct)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;

        CompileRole? role;
        if (string.IsNullOrWhiteSpace(roleText) || string.Equals(roleText, "Root", StringComparison.OrdinalIgnoreCase))
            role = CompileRole.Root;
        else if (string.Equals(roleText, "Terminal", StringComparison.OrdinalIgnoreCase))
            role = CompileRole.Terminal;
        else
            return Error($"Unknown compile role '{roleText}'. Use Root or Terminal.");

        GraphMode? mode = null;
        if (!string.IsNullOrWhiteSpace(modeText) &&
            !string.Equals(modeText, "Auto", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryParseDefinedEnum(modeText.Trim(), out GraphMode parsed))
                return Error($"Unknown graph mode '{modeText}'. Use Auto, Pnfj, SeriesParallel, Dag or Cyclic.");
            mode = parsed;
        }

        var options = new WorkflowCompileOptions
        {
            RequestedMode = mode,
            MaxLoopIterations = maxLoopIterations > 0 ? maxLoopIterations : 8,
            AllowUnboundedCycles = allowUnboundedCycles,
        };

        try
        {
            var graphs = await WorkflowEngine.CompileAsync(
                new WorkflowCompileRequest
                {
                    Node = node,
                    Role = role.Value,
                    Options = options,
                },
                ct);
            if (graphs.Count > 0) _lastCompiledGraph = graphs[0];

            var entries = new VeloxJsonArray();
            foreach (var g in graphs)
                AppendGraphEntries(entries, g, 0);

            return new VeloxJsonObject
            {
                ["status"] = "ok",
                ["role"] = role.Value.ToString(),
                ["requestedMode"] = mode?.ToString() ?? "Auto",
                ["graphCount"] = graphs.Count,
                ["entries"] = entries,
                ["nodeOrders"] = BuildCompileOrders(),
            }.ToJson();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Error($"Compile failed: {ex.Message}");
        }
    }

    [Description("Returns the plan of the most recent CompileWorkflow / CompileNodeResult compile WITHOUT recompiling: mode, capabilities, every node's plan (order, join policy, activation mask, SCC, loop path / region ids), edges (keys, condition and back-edge flags, route keys) and loop regions (body, back edges, entries, policy). Use InspectEngineGraph for the executor-facing dense engine ids.")]
    private string InspectPlan()
    {
        if (_lastCompiledGraph?.Plan is not { } plan)
            return Error("No compiled plan yet. Call CompileWorkflow / CompileNodeResult first.");

        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["mode"] = plan.Mode.ToString(),
            ["capabilities"] = plan.Capabilities.ToString(),
            ["nodeCount"] = plan.Nodes.Count,
            ["edgeCount"] = plan.Edges.Count,
            ["loopCount"] = plan.Loops.Count,
            ["nodePlans"] = BuildNodePlansJson(plan),
            ["edges"] = BuildPlanEdgesJson(plan),
            ["loops"] = BuildPlanLoopsJson(plan),
        }.ToJson();
    }

    [Description("Returns the immutable engine graph the executor schedules from: engine nodes (id, order, join policy, incoming/outgoing edge ids, input nodes, slots, loop path, region ids), engine slots (owner node, role, channel, edges), engine edges (sender/receiver engine node ids and slots, conditional/back-edge/validation flags, owning region) and loop regions. Engine ids are dense indexes (node id = index in plan nodes); use them when a run's observations or a plan need mapping to engine ids. Requires a prior CompileWorkflow / CompileNodeResult.")]
    private string InspectEngineGraph()
    {
        if (_lastCompiledGraph?.Plan is not { } plan)
            return Error("No compiled plan yet. Call CompileWorkflow / CompileNodeResult first.");

        var engine = ((IEngineGraphPlan)plan).EngineGraph;

        var nodes = new VeloxJsonArray();
        foreach (var node in engine.Nodes)
        {
            nodes.Add(new VeloxJsonObject
            {
                ["id"] = node.Id,
                ["t"] = plan.Nodes[node.Id].GetType().Name,
                ["order"] = node.Order,
                ["join"] = node.JoinPolicy.ToString(),
                ["in"] = VeloxJsonValue.From(node.Incoming),
                ["out"] = VeloxJsonValue.From(node.Outgoing),
                ["inputs"] = VeloxJsonValue.From(node.InputNodes),
                ["slots"] = VeloxJsonValue.From(node.Slots),
                ["loopPath"] = VeloxJsonValue.From(node.LoopPath),
                ["innerRegion"] = node.InnermostRegionId,
                ["headerRegion"] = node.HeaderRegionId,
                ["sink"] = node.IsSink,
            });
        }

        var slots = new VeloxJsonArray();
        foreach (var slot in engine.Slots)
        {
            slots.Add(new VeloxJsonObject
            {
                ["id"] = slot.Id,
                ["node"] = slot.NodeId,
                ["role"] = slot.Role.ToString(),
                ["channel"] = slot.Channel.ToString(),
                ["in"] = VeloxJsonValue.From(slot.IncomingEdges),
                ["out"] = VeloxJsonValue.From(slot.OutgoingEdges),
            });
        }

        var edges = new VeloxJsonArray();
        foreach (var edge in engine.Edges)
        {
            edges.Add(new VeloxJsonObject
            {
                ["id"] = edge.Id,
                ["key"] = edge.Key,
                ["from"] = edge.SenderNodeId,
                ["to"] = edge.ReceiverNodeId,
                ["fromSlot"] = edge.SenderSlotId,
                ["toSlot"] = edge.ReceiverSlotId,
                ["conditional"] = edge.IsConditional,
                ["backEdge"] = edge.IsBackEdge,
                ["validation"] = edge.RequiresRuntimeValidation,
                ["region"] = edge.LoopRegionId,
            });
        }

        var regions = new VeloxJsonArray();
        foreach (var region in engine.Regions)
        {
            regions.Add(new VeloxJsonObject
            {
                ["id"] = region.Id,
                ["header"] = region.HeaderNodeId,
                ["parent"] = region.ParentId,
                ["depth"] = region.Depth,
                ["kind"] = region.Kind.ToString(),
                ["policy"] = region.Policy.ToString(),
                ["maxIterations"] = region.MaxIterations,
                ["body"] = VeloxJsonValue.From(region.Body),
                ["backEdges"] = VeloxJsonValue.From(region.BackEdges),
                ["children"] = VeloxJsonValue.From(region.ChildRegions),
                ["entries"] = region.Entries.Count,
            });
        }

        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["mode"] = engine.Mode.ToString(),
            ["capabilities"] = engine.Capabilities.ToString(),
            ["nodeCount"] = engine.NodeCount,
            ["slotCount"] = engine.SlotCount,
            ["edgeCount"] = engine.EdgeCount,
            ["regionCount"] = engine.RegionCount,
            ["nodes"] = nodes,
            ["slots"] = slots,
            ["edges"] = edges,
            ["regions"] = regions,
        }.ToJson();
    }

    [Description("Returns the current compile identity (Order) of every compiled node WITHOUT recompiling. Call CompileWorkflow / CompileNodeResult first to populate it.")]
    private string GetCompileStatus()
    {
        if (_lastCompiledGraph is null)
            return Error("No compiled plan yet. Call CompileWorkflow / CompileNodeResult first.");
        var orders = BuildCompileOrders();
        return new VeloxJsonObject { ["status"] = "ok", ["compiledNodes"] = orders.Count, ["nodes"] = orders }.ToJson();
    }

    [Description("Returns the tree's aggregate execution log — the chronological record of direct (non-compiler) executions appended by nodes (e.g. '01. EXEC Load Seed'). For the compiler run-session log, use a compiled run's 'logs' field instead. Pure query. maxEntries keeps the most recent N entries; 0 returns all.")]
    private string GetExecutionLog(
        [Description("Maximum entries to return, keeping the most recent. 0 = all.")] int maxEntries = 0)
    {
        var logs = new VeloxJsonArray();
        var total = 0;

        // The tree's execution log is a convention-named public property on the concrete tree view
        // model (e.g. TreeViewModel.ExecutionLog). The context tree is what says whether it is there.
        if (FindProperty(Tree, "ExecutionLog") is { } prop && prop.Get(Tree) is System.Collections.IEnumerable entries)
        {
            var all = entries.Cast<object?>().Where(e => e is not null).Select(e => e!.ToString()!).ToList();
            total = all.Count;
            var start = maxEntries > 0 ? Math.Max(0, total - maxEntries) : 0;
            for (var i = start; i < total; i++) logs.Add(all[i]);
        }

        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["entryCount"] = total,
            ["returnedCount"] = logs.Count,
            ["truncated"] = logs.Count < total,
            ["entries"] = logs,
        }.ToJson();
    }

    [Description("Serializes the current workflow tree. mode=full returns the library document unchanged when it fits the scope's result cap; over the cap it returns a truncation envelope and points at SaveWorkflowToFile. skeleton returns node positions/types and links without custom properties; summary returns counts and the type distribution. maxChars caps skeleton/summary; it is ignored for full.")]
    private string SerializeWorkflow(
        [Description("full | skeleton | summary. Default full.")] string mode = "full",
        [Description("Maximum characters for skeleton/summary; 0 = no cap. Ignored for full.")] int maxChars = 0)
    {
        var normalized = (mode ?? "full").Trim().ToLowerInvariant();
        switch (normalized)
        {
            case "full":
            {
                var document = Tree.Serialize();
                var cap = _scope.MaxToolResultChars;
                if (cap <= 0 || document.Length <= cap) return document;

                return new VeloxJsonObject
                {
                    ["status"] = "truncated",
                    ["message"] = $"The workflow document was {document.Length} characters, over the {cap}-character result limit. " +
                                  "Write it with the host's file save tool (SaveWorkflowToFile when a workflow directory is configured), " +
                                  "or use skeleton/summary for inspection.",
                    ["originalLength"] = document.Length,
                    ["limit"] = cap,
                    ["suggestedTool"] = _scope.WorkflowDirectory is not null ? "SaveWorkflowToFile" : null,
                }.ToJson();
            }

            case "skeleton":
            {
                var nodes = new VeloxJsonArray();
                for (var i = 0; i < Tree.Nodes.Count; i++)
                {
                    var node = Tree.Nodes[i];
                    var world = node.GetWorldAnchor();
                    var size = node.GetWorldSize();
                    nodes.Add(new VeloxJsonObject
                    {
                        ["i"] = i,
                        ["id"] = GetComponentId(node),
                        ["t"] = node.GetType().Name,
                        ["x"] = world.Horizontal,
                        ["y"] = world.Vertical,
                        ["l"] = world.Layer,
                        ["w"] = size.Width,
                        ["h"] = size.Height,
                        ["slots"] = node.Slots.Count,
                    });
                }

                var links = new VeloxJsonArray();
                foreach (var link in Tree.Links)
                {
                    if (!link.IsVisible) continue;
                    links.Add(new VeloxJsonObject
                    {
                        ["id"] = GetComponentId(link),
                        ["sid"] = link.Sender != null ? GetComponentId(link.Sender) : null,
                        ["rid"] = link.Receiver != null ? GetComponentId(link.Receiver) : null,
                    });
                }

                var skeleton = new VeloxJsonObject
                {
                    ["status"] = "ok",
                    ["mode"] = "skeleton",
                    ["treeType"] = Tree.GetType().Name,
                    ["nodeCount"] = Tree.Nodes.Count,
                    ["linkCount"] = links.Count,
                    ["nodes"] = nodes,
                    ["links"] = links,
                };
                return CapText(skeleton.ToJson(), maxChars, "workflow skeleton");
            }

            case "summary":
            {
                var typeCounts = new VeloxJsonObject();
                foreach (var group in Tree.Nodes
                             .GroupBy(node => node.GetType().Name)
                             .OrderBy(group => group.Key, StringComparer.Ordinal))
                {
                    typeCounts[group.Key] = group.Count();
                }

                var slotCount = Tree.Nodes.Sum(node => node.Slots.Count);
                var connectedSlotCount = Tree.Nodes.Sum(node =>
                    node.Slots.Count(slot => slot.Targets.Count > 0 || slot.Sources.Count > 0));
                var summary = new VeloxJsonObject
                {
                    ["status"] = "ok",
                    ["mode"] = "summary",
                    ["treeType"] = Tree.GetType().Name,
                    ["treeId"] = GetComponentId(Tree),
                    ["nodeCount"] = Tree.Nodes.Count,
                    ["linkCount"] = Tree.Links.Count(link => link.IsVisible),
                    ["slotCount"] = slotCount,
                    ["connectedSlotCount"] = connectedSlotCount,
                    ["nodeTypes"] = typeCounts,
                };
                return CapText(summary.ToJson(), maxChars, "workflow summary");
            }

            default:
                return Error("mode must be 'full', 'skeleton' or 'summary'.");
        }
    }

    [Description("Replaces the current workflow tree with a graph restored from a document produced by SerializeWorkflow. The host must rebind its surface to the restored tree; this scope's tools follow it immediately. Uses the host's registered workflow loader, or TreeDefaultViewModel when none was registered.")]
    private string LoadWorkflow(
        [Description("The graph document produced by SerializeWorkflow.")] string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return Error("A graph document is required.");
        var maxBytes = _scope.WorkflowFileMaxBytes;
        if (maxBytes > 0)
        {
            var byteCount = Encoding.UTF8.GetByteCount(json);
            if (byteCount > maxBytes)
                return Error($"The workflow document is {byteCount} bytes, over the {maxBytes}-byte limit (WorkflowFileMaxBytes). Raise it with WithWorkflowFileMaxBytes or use a smaller document.");
        }

        try
        {
            var restored = _scope.LoadWorkflow(json);
            return new VeloxJsonObject
            {
                ["status"] = "ok",
                ["nodeCount"] = restored.Nodes.Count,
                ["linkCount"] = restored.Links.Count,
                ["requiresHostRebind"] = true,
                ["message"] = "The graph was restored. The host must bind its surface to the new tree.",
            }.ToJson();
        }
        catch (Exception ex)
        {
            return Error($"Failed to load the workflow: {ex.Message}");
        }
    }

    [Description("Writes the current workflow to a file under the host-configured workflow directory. The host must call WithWorkflowDirectory, otherwise this tool is absent. The path is relative, the write is atomic, a per-file .lock stops two processes writing the same file at once, and an existing file is kept as <path>.bak by default. Use this for documents larger than the result cap.")]
    private async Task<string> SaveWorkflowToFile(
        [Description("Relative path under the workflow directory, e.g. 'graph.json'.")] string path,
        [Description("compact | indented. Default compact.")] string format = "compact",
        [Description("Keep the previous file as <path>.bak before replacing it. Default true.")] bool backup = true)
    {
        if (!TryResolveWorkflowPath(path, out var full, out var pathError)) return pathError;

        var compact = string.Equals(format, "compact", StringComparison.OrdinalIgnoreCase);
        if (!compact && !string.Equals(format, "indented", StringComparison.OrdinalIgnoreCase))
            return Error("format must be 'compact' or 'indented'.");

        // 树是 UI 线程的：序列化与计数都先在这里做完，Task.Run 里只碰文件。
        var root = _scope.WorkflowDirectory!;
        var document = compact
            ? Tree.Serialize(SerializationOptions.Create().WithCompact())
            : Tree.Serialize(SerializationOptions.Create().WithIndented());
        var nodeCount = Tree.Nodes.Count;
        var linkCount = Tree.Links.Count;

        var written = await Task.Run(() => WriteWorkflowDocument(root, full, document, backup));
        if (written.Error is not null) return Error(written.Error);

        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["path"] = full,
            ["bytes"] = written.Bytes,
            ["format"] = compact ? "compact" : "indented",
            ["nodeCount"] = nodeCount,
            ["linkCount"] = linkCount,
            ["backupPath"] = written.BackupPath,
        }.ToJson();
    }

    [Description("Restores the workflow from a file under the host-configured workflow directory. Replaces the current tree; the host must rebind on TreeChanged. Uses the host's registered workflow loader, or TreeDefaultViewModel when none was registered. A file larger than the scope's WorkflowFileMaxBytes is refused without being read.")]
    private async Task<string> LoadWorkflowFromFile(
        [Description("Relative path under the workflow directory.")] string path)
    {
        if (!TryResolveWorkflowPath(path, out var full, out var pathError)) return pathError;

        // 读文件放到线程池；大小上限在真正读之前查，超限的文件一个字节都不读。
        var maxBytes = _scope.WorkflowFileMaxBytes;
        var read = await Task.Run(() => ReadWorkflowDocument(full, maxBytes));
        if (read.Error is not null) return Error(read.Error);

        // 不能改成 ConfigureAwait(false)：换树是 UI 线程的事，续体必须回到调用线程。
        try
        {
            var restored = _scope.LoadWorkflow(read.Json!);
            return new VeloxJsonObject
            {
                ["status"] = "ok",
                ["path"] = full,
                ["nodeCount"] = restored.Nodes.Count,
                ["linkCount"] = restored.Links.Count,
                ["requiresHostRebind"] = true,
                ["message"] = "The graph was restored. The host must bind its surface to the new tree.",
            }.ToJson();
        }
        catch (Exception ex)
        {
            return Error($"Failed to load the workflow: {ex.Message}");
        }
    }

    // 同一条路径上的并发写者用一个 .lock 文件互斥：先到者以 FileShare.None 打开它，后来者最多等 5 秒。
    // 只有真正打开它的那一方在 finally 里删除——后来者删掉别人的锁会让互斥形同虚设。
    private static readonly TimeSpan WorkflowFileLockWait = TimeSpan.FromSeconds(5);

    private static (string? Error, long Bytes, string? BackupPath) WriteWorkflowDocument(
        string root, string full, string document, bool backup)
    {
        FileStream? lockStream = null;
        string temp;
        string backupPath;
        string lockPath;
        try
        {
            // 兄弟路径也过沙箱：目录里一个同名链接不能让 .tmp/.bak/.lock 写到外面。
            temp = WorkflowFileSandbox.ResolveWithinRoot(root, full + ".tmp");
            backupPath = WorkflowFileSandbox.ResolveWithinRoot(root, full + ".bak");
            lockPath = WorkflowFileSandbox.ResolveWithinRoot(root, full + ".lock");
        }
        catch (Exception ex)
        {
            return ($"The workflow path could not be resolved safely: {ex.Message}", 0, null);
        }

        try
        {
            var directory = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            var wait = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                try
                {
                    lockStream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                    break;
                }
                catch (IOException) when (wait.Elapsed < WorkflowFileLockWait)
                {
                    Thread.Sleep(100);
                }
                catch (IOException)
                {
                    return (
                        "The workflow file is being written by another process. If no writer is active, "
                        + $"delete the stale lock file and retry: {lockPath}",
                        0,
                        null);
                }
            }

            if (backup && File.Exists(full)) File.Copy(full, backupPath, overwrite: true);

            File.WriteAllText(temp, document);
            if (File.Exists(full)) File.Replace(temp, full, null);
            else File.Move(temp, full);

            return (null, Encoding.UTF8.GetByteCount(document),
                backup && File.Exists(backupPath) ? backupPath : null);
        }
        catch (Exception ex)
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* best-effort cleanup */ }
            return ($"The workflow could not be written: {ex.Message}", 0, null);
        }
        finally
        {
            lockStream?.Dispose();
            if (lockStream is not null)
            {
                try { File.Delete(lockPath); } catch { /* best-effort cleanup */ }
            }
        }
    }

    private static (string? Json, string? Error) ReadWorkflowDocument(string full, int maxBytes)
    {
        try
        {
            if (!File.Exists(full)) return (null, $"The workflow file was not found: {full}");

            if (maxBytes > 0)
            {
                var length = new FileInfo(full).Length;
                if (length > maxBytes)
                    return (null,
                        $"The workflow file is {length} bytes, over the {maxBytes}-byte limit "
                        + "(WorkflowFileMaxBytes). Raise it with WithWorkflowFileMaxBytes or use a smaller file.");
            }

            return (File.ReadAllText(full), null);
        }
        catch (Exception ex)
        {
            return (null, $"The workflow file could not be read: {ex.Message}");
        }
    }

    private bool TryResolveWorkflowPath(string path, out string full, out string error)
    {
        full = "";
        if (_scope.WorkflowDirectory is not { } root)
        {
            error = Error(
                "No workflow directory is configured on the scope. The host must call WithWorkflowDirectory.");
            return false;
        }

        try
        {
            full = WorkflowFileSandbox.Resolve(root, path);
            error = "";
            return true;
        }
        catch (Exception ex)
        {
            error = Error(ex.Message);
            return false;
        }
    }

    private VeloxJsonArray BuildCompileOrders()
    {
        var arr = new VeloxJsonArray();
        if (_lastCompiledGraph is not { } graph) return arr;

        // 编译身份归编译产物：不要按节点是否记录通知来筛选。
        for (int i = 0; i < Tree.Nodes.Count; i++)
        {
            var n = Tree.Nodes[i];
            if (graph.TryGetCompileInfo(n, out var info) && info is not null)
            {
                arr.Add(new VeloxJsonObject
                {
                    ["i"] = i,
                    ["id"] = GetComponentId(n),
                    ["t"] = n.GetType().Name,
                    ["order"] = info.Order,
                });
            }
        }
        return arr;
    }

    // 计划是编译产物的唯一内容：一行给出模式、能力、节点、边、循环区域与节点计划。
    private static void AppendGraphEntries(VeloxJsonArray entries, CompiledGraph graph, int depth)
    {
        if (graph.Plan is not { } plan) return;

        var obj = new VeloxJsonObject
        {
            ["depth"] = depth,
            ["type"] = "Plan",
            ["mode"] = plan.Mode.ToString(),
            ["capabilities"] = plan.Capabilities.ToString(),
            ["nodes"] = VeloxJsonValue.From(plan.Nodes.Select(n => n.GetType().Name)),
            ["nodePlans"] = BuildNodePlansJson(plan),
            ["edges"] = BuildPlanEdgesJson(plan),
            ["loops"] = BuildPlanLoopsJson(plan),
        };
        entries.Add(obj);
    }

    private static VeloxJsonArray BuildNodePlansJson(GraphPlan plan)
    {
        var result = new VeloxJsonArray();
        for (var i = 0; i < plan.Nodes.Count; i++)
        {
            var node = plan.Nodes[i];
            var item = new VeloxJsonObject
            {
                ["i"] = i,
                ["t"] = node.GetType().Name,
            };
            if (plan.TryGetNodePlan(node, out var nodePlan) && nodePlan is not null)
            {
                item["order"] = nodePlan.Order;
                item["join"] = nodePlan.JoinPolicy.ToString();
                item["scc"] = nodePlan.SccId;
                item["loopDepth"] = nodePlan.LoopDepth;
                item["loopHeader"] = nodePlan.IsLoopHeader;
                item["loopPath"] = VeloxJsonValue.From(nodePlan.LoopPath);
                item["innerRegion"] = nodePlan.InnermostLoopRegionId;
                item["headerRegion"] = nodePlan.LoopHeaderRegionId;
                item["sink"] = nodePlan.IsSink;
                item["in"] = VeloxJsonValue.From(nodePlan.Incoming.Select(edge => edge.Id));
                item["out"] = VeloxJsonValue.From(nodePlan.Outgoing.Select(edge => edge.Id));
                item["inputs"] = VeloxJsonValue.From(nodePlan.InputNodes.Select(n => n.GetType().Name));
                if (nodePlan.Activation.Any)
                    item["activation"] = VeloxJsonValue.From(Enumerable.Range(0, nodePlan.Activation.Capacity)
                        .Where(nodePlan.Activation.IsSet));
            }
            result.Add(item);
        }

        return result;
    }

    private static VeloxJsonArray BuildPlanEdgesJson(GraphPlan plan)
    {
        var result = new VeloxJsonArray();
        foreach (var edge in plan.Edges)
        {
            var item = new VeloxJsonObject
            {
                ["id"] = edge.Id,
                ["key"] = edge.Key,
                ["from"] = edge.Sender.GetType().Name,
                ["to"] = edge.Receiver.GetType().Name,
                ["conditional"] = edge.IsConditional,
                ["backEdge"] = edge.IsBackEdge,
                ["validation"] = edge.RequiresRuntimeValidation,
                ["region"] = edge.LoopRegionId,
            };
            if (edge.RouteKey is not null) item["routeKey"] = edge.RouteKey.ToString();
            result.Add(item);
        }

        return result;
    }

    private static VeloxJsonArray BuildPlanLoopsJson(GraphPlan plan)
    {
        var result = new VeloxJsonArray();
        foreach (var loop in plan.Loops)
        {
            result.Add(new VeloxJsonObject
            {
                ["id"] = loop.Id,
                ["header"] = loop.Header.GetType().Name,
                ["parent"] = loop.ParentId,
                ["depth"] = loop.Depth,
                ["kind"] = loop.Kind.ToString(),
                ["policy"] = loop.Policy.ToString(),
                ["maxIterations"] = loop.MaxIterations,
                ["body"] = VeloxJsonValue.From(loop.Body.Select(n => n.GetType().Name)),
                ["backEdges"] = VeloxJsonValue.From(loop.BackEdges.Select(edge => edge.Id)),
                ["entries"] = loop.Entries.Count,
            });
        }

        return result;
    }

    // ────────────────────────── Interaction Tools ──────────────────────────

    [Description("Presents a selection to the user and waits for their answer. Supports single-choice (default) and multi-choice mode. A free-text input field is always shown below the options so the user can type a custom response. Returns a JSON object with status, and depending on mode: 'chosen' (single) or 'chosenList' (multi), plus 'freeText'.")]
    private async Task<string> RequestSelection(
        [Description("A clear, concise prompt describing what the user needs to choose.")] string prompt,
        [Description("JSON array of option strings the user can pick from, e.g. [\"Option A\",\"Option B\"].")] string optionsJson,
        [Description("Label shown above the free-text input field. Provide this in the user's configured output language.")] string freeTextPrompt,
        [Description("When true, the user may select MULTIPLE options (checkboxes). When false (default), the user selects exactly one option (radio-buttons).")] bool allowMultiSelect = false)
    {
        string[] options;
        try { options = [.. ((VeloxJsonArray)VeloxJsonValue.Parse(optionsJson)).Select(t => ((VeloxJsonScalar)t).AsString()!)]; }
        catch (Exception ex) { return Error($"Invalid options JSON: {ex.Message}"); }

        if (options.Length == 0) return Error("No options provided.");
        var handler = _scope.EffectiveSelectionHandler;
        if (handler is null) return Error("No SelectionHandler registered on WorkflowAgentScope.");

        var result = await handler(prompt, options, freeTextPrompt, allowMultiSelect);
        if (result == null)
            return Error("User rejected the selection.");

        if (allowMultiSelect)
        {
            var selected = result.SelectedOptions?.Where(s => !string.IsNullOrWhiteSpace(s)).ToList() ?? [];
            var freeText = result.FreeTextResponse;
            return new VeloxJsonObject
            {
                ["status"] = selected.Count > 0 || !string.IsNullOrWhiteSpace(freeText) ? "ok" : "cancelled",
                ["chosenList"] = VeloxJsonValue.From(selected),
                ["freeText"] = freeText,
            }.ToJson();
        }
        else
        {
            var chosen = result.SelectedOption;
            if (chosen == null && string.IsNullOrWhiteSpace(result.FreeTextResponse))
                return Error("User rejected the selection.");

            return new VeloxJsonObject
            {
                ["status"] = "ok",
                ["chosen"] = chosen ?? result.FreeTextResponse,
                ["freeText"] = result.FreeTextResponse,
            }.ToJson();
        }
    }

    [Description("Requests explicit user confirmation before performing a dangerous or sensitive operation (e.g. deleting nodes, bulk mutations). The user can allow once, allow always for this session, or deny. Do NOT proceed with the operation if this tool returns denied.")]
    private async Task<string> RequestConfirmation(
        [Description("A stable, unique key identifying this operation type, e.g. 'delete-all-nodes'. Used to remember session-wide approvals.")] string operationKey,
        [Description("A human-readable description of what will happen if confirmed.")] string description)
    {
        if (!_scope.HasConfirmationHandler) return Error("No ConfirmationHandler registered on WorkflowAgentScope.");

        // 与权限闸门的 key 命名空间隔离：模型选的 key 不能预批准某个工具或模式切换。
        var allowed = await _scope.ResolveRequestConfirmationAsync(operationKey, description);
        if (!allowed)
            return new VeloxJsonObject { ["status"] = "denied", ["message"] = "User denied the operation. Do NOT proceed." }.ToJson();

        return new VeloxJsonObject { ["status"] = "ok", ["message"] = "User confirmed. Proceed." }.ToJson();
    }

    // ────────────────────────── Helpers ──────────────────────────

    // [NotNullWhen] 是这套索引工具的地基：调用点清一色写 `if (!TryGetNode(...)) return ...;`，
    // 标了它之后 node 在那条守卫之后就是非空，25 处 `node` 才退得掉。netstandard2.0 没有这个
    // 特性，所以本程序集自带一份 —— 见 Compat/NotNullWhenAttribute.cs。
    private bool TryGetNode(int index, [NotNullWhen(true)] out INodeComponent? node, out string error)
    {
        node = null;
        error = string.Empty;
        if (index < 0 || index >= Tree.Nodes.Count)
        {
            error = Error($"Node index {index} out of range [0,{Tree.Nodes.Count}).");
            return false;
        }
        node = Tree.Nodes[index];
        return true;
    }

    private bool TryGetSlot(int nodeIndex, int slotIndex, [NotNullWhen(true)] out ISlotComponent? slot, out string error)
    {
        slot = null;
        if (!TryGetNode(nodeIndex, out var node, out error)) return false;
        if (slotIndex < 0 || slotIndex >= node.Slots.Count)
        {
            error = Error($"Slot index {slotIndex} out of range [0,{node.Slots.Count}) on node {nodeIndex}.");
            return false;
        }
        slot = node.Slots[slotIndex];
        return true;
    }

    private int IndexOfNode(INodeComponent node)
    {
        for (int i = 0; i < Tree.Nodes.Count; i++)
            if (ReferenceEquals(Tree.Nodes[i], node)) return i;
        return -1;
    }

    private (INodeComponent? node, int index) FindNodeById(string runtimeId)
    {
        // Resolve IDs the same way every other tool does (GetComponentId: the component's RuntimeId,
        // provided by its Helper) so an ID returned by ListNodes/GetNodeDetail always round-trips
        // through the by-id tools.
        for (int i = 0; i < Tree.Nodes.Count; i++)
        {
            if (string.Equals(GetComponentId(Tree.Nodes[i]), runtimeId, StringComparison.Ordinal))
                return (Tree.Nodes[i], i);
        }
        return (null, -1);
    }

    private object? FindComponentById(string runtimeId)
    {
        foreach (var node in Tree.Nodes)
        {
            if (GetComponentId(node) == runtimeId)
                return node;

            var propertySlots = BuildSlotPropertyMap(node).Keys;
            foreach (var slot in node.Slots.Concat(propertySlots).Distinct())
            {
                if (GetComponentId(slot) == runtimeId)
                    return slot;
            }
        }
        foreach (var link in Tree.Links)
        {
            if (GetComponentId(link) == runtimeId)
                return link;
        }
        if (GetComponentId(Tree) == runtimeId)
            return Tree;
        return null;
    }

    private static string GetComponentId(object component)
    {
        // Convention: every workflow component's Helper provides a stable RuntimeId (all default
        // templates implement IRuntimeIdentifiable). Falling back to GetHashCode would yield a value
        // that is neither stable across runs nor meaningful to the Agent — so a missing RuntimeId is
        // an error, not something to paper over.
        if (component is IRuntimeIdentifiable identifiable)
            return identifiable.RuntimeId;
        throw new InvalidOperationException(
            $"'{component.GetType().Name}' does not implement IRuntimeIdentifiable — a stable RuntimeId (declared on every workflow component; the generator emits it) is required.");
    }

    /// <summary>
    /// One property of a live component, as the context tree describes it.
    /// </summary>
    /// <remarks>
    /// The accessor is the one belonging to the type that <i>declares</i> the member, not the target's own: the
    /// tree lists a derived type's inherited members through its base link, and only the declaring type's
    /// generated switch has a case for them.
    /// </remarks>
    private readonly struct TreeProperty(string name, AIContextNode node, IAIContextAccessor accessor)
    {
        internal string Name => name;
        internal AIContextNode Node => node;
        internal IAIContextAccessor Accessor => accessor;

        internal bool CanRead => node.Has(AIContextFlags.CanRead);
        internal bool CanWrite => node.Has(AIContextFlags.CanWrite);
        internal bool IsSlotEnumerator => node.Has(AIContextFlags.IsSlotEnumerator);
        internal bool IsSingleSlot => node.Has(AIContextFlags.IsSingleSlot);
        internal bool IsSlotCollection => node.Has(AIContextFlags.IsSlotCollection);

        /// <summary>
        /// Whether this property holds one slot — by the compiled flag, or failing that by what it currently holds.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The flag is computed by the context-tree generator, which cannot see the interface another generator
        /// injects — so a type declared <c>[WorkflowBuilder.Slot&lt;T&gt;]</c> is only recognised as a slot once
        /// that generator knows the rule. A consumer built against an older one gets a property that is plainly a
        /// slot and is not flagged as one, and every name-based path here (listing, the property-to-slot map, the
        /// connect tools) silently skips it.
        /// </para>
        /// <para>
        /// The value cannot lie about this: a property holding an <see cref="ISlotComponent"/> holds a
        /// slot. Reading it costs one cast, and it is what keeps the tools working for a consumer whose generator
        /// predates the flag.
        /// </para>
        /// </remarks>
        internal bool HoldsASingleSlot(object target) => IsSingleSlot || Get(target) is ISlotComponent;

        /// <summary>The declared type, from the accessor's <c>typeof</c> literal.</summary>
        internal Type? Type => accessor.MemberType(name);

        /// <summary>
        /// Reads the member, treating a throwing getter the way the reflective walk did: as nothing to report.
        /// </summary>
        internal object? Get(object target)
        {
            try { return accessor.TryGet(target, name, out var value) ? value : null; }
            catch { return null; }
        }
    }

    /// <summary>Every property the tree records for an object, including the ones it inherits.</summary>
    private static IEnumerable<TreeProperty> PropertiesOf(object target)
    {
        var accessor = AIContextTreeRegistry.FindAccessor(target);
        if (accessor is null) yield break;

        foreach (var node in AIContextDirectory.Shared.MembersAcross(accessor.TypeName, "Properties"))
        {
            var declaring = node.OwnerTypeName is { Length: > 0 } owner
                ? AIContextTreeRegistry.FindAccessor(owner) ?? accessor
                : accessor;

            yield return new TreeProperty(node.Name, node, declaring);
        }
    }

    /// <summary>One property by name, or <see langword="null"/> when the tree records none.</summary>
    private static TreeProperty? FindProperty(object target, string name)
    {
        foreach (var property in PropertiesOf(target))
        {
            if (string.Equals(property.Name, name, StringComparison.Ordinal)) return property;
        }

        return null;
    }

    /// <summary>Renders a compiled run's payload for the model.</summary>
    /// <remarks>
    /// <c>context.Result</c> is whatever the host's own business code put there — an arbitrary object that need
    /// not take part in the archive format. <see cref="VeloxJsonValue.From"/> throws for exactly those, and
    /// letting that escape would turn the whole status call into an error envelope — hiding the status the
    /// Agent asked for, over a payload it only wanted to look at. A payload the format cannot carry is
    /// reported as its text instead, the same fallback <c>AgentObjectToolkit</c> uses for a property value.
    /// </remarks>
    private static VeloxJsonValue DataJson(object? data)
    {
        if (data is null) return VeloxJsonValue.Null;

        try
        {
            return VeloxJsonValue.From(data);
        }
        catch
        {
            return data.ToString();
        }
    }

    // 文本型结果的同一条规矩：超限时留下预览与原始长度，而不是让全局兜底把整段换成一句提示。
    private static string CapText(string text, int maxChars, string what)
    {
        if (maxChars <= 0 || text.Length <= maxChars) return text;

        return new VeloxJsonObject
        {
            ["status"] = "truncated",
            ["message"] = $"The {what} was {text.Length} characters, over the {maxChars}-character limit. Narrow the request, or inspect it in pieces.",
            ["originalLength"] = text.Length,
            ["limit"] = maxChars,
            ["preview"] = text.Substring(0, maxChars),
        }.ToJson();
    }

    // 载荷分块与 ReadComponentProperty 同一套偏移语义：UTF-16 字符、nextOffset 为 null 表示最后一块。
    // 未分页且不超限时保留原载荷的形状，模型不必为一个完整的小值额外解包。
    private static (VeloxJsonValue Data, bool Complete) PagedRunData(
        object? data, int maxDataChars, int dataOffset)
    {
        var value = DataJson(data);
        var canonical = value.ToJson();

        if (dataOffset == 0 && (maxDataChars <= 0 || canonical.Length <= maxDataChars))
            return (value, true);

        var totalLength = canonical.Length;
        string chunk;
        int? nextOffset;
        if (dataOffset >= totalLength)
        {
            // 越过末尾是合法的：空块且没有下一块，调用方据此确认自己已经读完了。
            chunk = string.Empty;
            nextOffset = null;
        }
        else
        {
            var take = maxDataChars <= 0
                ? totalLength - dataOffset
                : Math.Min(maxDataChars, totalLength - dataOffset);
            chunk = canonical.Substring(dataOffset, take);
            var end = dataOffset + take;
            nextOffset = end < totalLength ? end : null;
        }

        var paged = new VeloxJsonObject
        {
            ["status"] = "truncated",
            ["dataOffset"] = dataOffset,
            ["maxChars"] = maxDataChars,
            ["totalLength"] = totalLength,
            // 与 ReadComponentProperty 共用的 FNV-1a 指纹，用来确认各块拼自同一份载荷。
            ["hash"] = WorkflowValueHash.Of(canonical),
            ["chunk"] = chunk,
            ["nextOffset"] = nextOffset.HasValue ? VeloxJsonValue.From(nextOffset.Value) : VeloxJsonValue.Null,
        };
        return (paged, nextOffset is null);
    }

    /// <summary>A node's position in the <b>world</b> frame — the one the placement tools take.</summary>
    /// <remarks>
    /// <para>
    /// A node's <c>Anchor</c> getter is <b>collapsed by the canvas scale</b> (<c>Anchor.Collapse</c>, so it
    /// renders correctly on a zoomed canvas); the field behind it keeps the world value, and that is the value
    /// <c>CreateNode</c> / <c>SetNodePosition</c> write and the archive stores.
    /// </para>
    /// <para>
    /// Reading the getter therefore answered in a different frame from the one the write side speaks: a node
    /// placed at (3120, 940) read back as (2836.36, 854.55), and the ratio moved whenever the user zoomed —
    /// so an agent could not round-trip a position, and could not compare two readings taken at different zooms.
    /// Multiplying back by the live scale answers in the frame the caller is already working in.
    /// </para>
    /// </remarks>
    private static void AppendScalarProperties(VeloxJsonObject obj, object target, int maxValueChars = 0)
    {
        foreach (var prop in PropertiesOf(target))
        {
            if (!prop.CanRead) continue;

            var pt = prop.Type;
            if (pt is null) continue;

            if (pt == typeof(string) || pt == typeof(int) || pt == typeof(double) || pt == typeof(bool) ||
                pt == typeof(long) || pt == typeof(float) || pt == typeof(decimal))
            {
                var val = prop.Get(target);
                obj[prop.Name] = CappedScalar(
                    val, val != null ? VeloxJsonValue.From(val) : VeloxJsonValue.Null, maxValueChars);
            }
            else if (pt == typeof(Type))
            {
                obj[prop.Name] = (prop.Get(target) as Type)?.FullName;
            }
            else if (pt.IsEnum)
            {
                var val = prop.Get(target);
                // 枚举的旧行为是 null 就不出现这个成员，这里保持不变。
                obj[prop.Name] = val is null
                    ? null
                    : CappedScalar(val, VeloxJsonValue.From(val.ToString()), maxValueChars);
            }
        }
    }

    // 超过上限的标量只留指纹与原长度，正文由 ReadComponentProperty 按 id + 属性名分块取回。
    private static VeloxJsonValue CappedScalar(object? raw, VeloxJsonValue inline, int maxValueChars)
    {
        if (maxValueChars <= 0 || raw is null) return inline;

        var compact = CompactValue.Of(raw);
        if (compact.Length <= maxValueChars) return inline;

        return new VeloxJsonObject
        {
            ["length"] = compact.Length,
            ["hash"] = compact.Hash,
            ["readWith"] = WorkflowValueHash.ReadWithTool,
        };
    }

    /// <summary>
    /// Checks whether a selector type is allowed by a member's <c>[SlotSelectors]</c> whitelist.
    /// </summary>
    /// <param name="member">The enumerator property, as the tree records it.</param>
    /// <param name="selectorType">The selector type being proposed.</param>
    /// <returns><see langword="true"/> when the member declares no whitelist, or the type is on it.</returns>
    private static bool IsEnumTypeAllowed(AIContextNode member, Type selectorType)
    {
        var fullName = selectorType.FullName ?? selectorType.Name;
        var constrained = false;

        foreach (var reference in member.References)
        {
            if (reference.Kind != AIContextRefKind.SlotSelectorType) continue;

            constrained = true;
            if (string.Equals(reference.DeclaredName, fullName, StringComparison.Ordinal)) return true;
        }

        // 一条白名单都没有 = 不设限。
        return !constrained;
    }

    // Enum.TryParse 接受未定义数字（"999" 也能通过）；工具面只接受已定义的枚举成员名或值。
    private static bool TryParseDefinedEnum<TEnum>(string? text, out TEnum value) where TEnum : struct, Enum
    {
        if (!string.IsNullOrWhiteSpace(text)
            && Enum.TryParse(text, ignoreCase: true, out value)
            && Enum.IsDefined(typeof(TEnum), value))
            return true;

        value = default;
        return false;
    }

    /// <summary>The labels a selector type's slots carry, in the order the slots are created.</summary>
    private static string[] SelectorLabels(Type selectorType)
    {
        if (selectorType == typeof(bool)) return ["False", "True"];

        var path = AIContextDirectory.Shared.PathFor(selectorType.FullName ?? selectorType.Name);
        if (path is null) return [];

        return [.. AIContextDirectory.Shared.List(path + "/Members").Select(static m => m.Name)];
    }

    /// <summary>All allowed selector type names a member declares, comma-separated.</summary>
    private static string GetAllowedEnumTypeDisplayNames(AIContextNode member)
        => string.Join(", ", member.References
            .Where(static r => r.Kind == AIContextRefKind.SlotSelectorType)
            .Select(static r => r.DeclaredName)
            .Distinct(StringComparer.Ordinal));

    [Description("Finds nodes by type name (substring match) or property value. Returns compact list like ListNodes but filtered. Saves tokens vs. ListNodes + manual filtering. maxMatches keeps the first N matches; with a cap the reply becomes {status,matchCount,returnedCount,truncated,nodes} — check 'truncated' before treating it as every match.")]
    private string FindNodes(
        [Description("Substring of the node type name to match (case-insensitive). Pass empty string to skip type filter.")] string typeName = "",
        [Description("Optional property name to filter by.")] string? propertyName = null,
        [Description("Optional property value (string) to match.")] string? propertyValue = null,
        [Description("Maximum matches to return. 0 = all (the reply is then a bare array).")] int maxMatches = 0)
    {
        var nodes = Tree.Nodes;
        var result = new VeloxJsonArray();
        var matched = 0;
        for (int i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            var nodeTypeName = node.GetType().Name;
            if (!string.IsNullOrEmpty(typeName) &&
                nodeTypeName.IndexOf(typeName, StringComparison.OrdinalIgnoreCase) < 0)
                continue;

            if (!string.IsNullOrEmpty(propertyName))
            {
                var prop = FindProperty(node, propertyName!);
                if (prop is null || !prop.Value.CanRead) continue;
                var valStr = prop.Value.Get(node)?.ToString() ?? "";
                if (propertyValue != null && !string.Equals(valStr, propertyValue, StringComparison.OrdinalIgnoreCase))
                    continue;
            }

            matched++;
            if (maxMatches > 0 && result.Count >= maxMatches) continue;

            var obj = new VeloxJsonObject
            {
                ["i"] = i,
                ["id"] = GetComponentId(node),
                ["t"] = nodeTypeName,
            };
            AppendScalarProperties(obj, node);
            result.Add(obj);
        }

        if (maxMatches <= 0) return result.ToJson();

        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["matchCount"] = matched,
            ["returnedCount"] = result.Count,
            ["truncated"] = result.Count < matched,
            ["nodes"] = result,
        }.ToJson();
    }

    [Description("Resolves a slot's runtime ID from its owning property name on a node. For collections, specify the index. Avoids needing GetNodeDetail just to get a slot ID.")]
    private string ResolveSlotId(
        [Description("Node index.")] int nodeIndex,
        [Description("Property name of the slot, e.g. 'InputSlot', 'OutputSlots'.")] string propertyName,
        [Description("For collection properties, the zero-based index within the collection. Ignored for single-slot properties.")] int collectionIndex = 0)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        var prop = FindProperty(node, propertyName);
        if (prop is null) return Error($"Property '{propertyName}' not found on {AgentTypeNames.SimpleOf(node)}.");

        if (prop.Value.HoldsASingleSlot(node))
        {
            if (prop.Value.Get(node) is not ISlotComponent slot) return Error($"Slot property '{propertyName}' is null.");
            return new VeloxJsonObject { ["status"] = "ok", ["id"] = GetComponentId(slot), ["prop"] = propertyName }.ToJson();
        }
        else if (prop.Value.IsSlotEnumerator)
        {
            // 枚举器是**另一**种集合：它装的是 ConditionalSlot，本身不是 IList，所以下面那条通用集合分支
            // 读不到它（以前这里没有这条分支，于是它对枚举器一律答「不是槽也不是槽集合」——
            // 而枚举器明明就是槽集合，只是形状不同）。按条件取第 collectionIndex 个。
            if (prop.Value.Get(node) is not IConditionalSlotProvider enumerator)
                return Error($"SlotEnumerator '{propertyName}' is null.");
            if (collectionIndex < 0 || collectionIndex >= enumerator.Slots.Count)
                return Error($"SlotEnumerator '{propertyName}' index {collectionIndex} out of range (count={enumerator.Slots.Count}).");
            return new VeloxJsonObject
            {
                ["status"] = "ok",
                ["id"] = GetComponentId(enumerator.Slots[collectionIndex].Slot),
                ["prop"] = $"{propertyName}[{collectionIndex}]",
                ["index"] = collectionIndex,
                ["label"] = enumerator.Slots[collectionIndex].Name,
            }.ToJson();
        }
        else if (prop.Value.IsSlotCollection)
        {
            if (prop.Value.Get(node) is not IList col || collectionIndex < 0 || collectionIndex >= col.Count)
                return Error($"Collection property '{propertyName}' index {collectionIndex} out of range or null.");
            if (col[collectionIndex] is not ISlotComponent slot2)
                return Error($"Element at [{collectionIndex}] is not a slot.");
            return new VeloxJsonObject { ["status"] = "ok", ["id"] = GetComponentId(slot2), ["prop"] = propertyName, ["index"] = collectionIndex }.ToJson();
        }
        return Error($"Property '{propertyName}' is not a slot or slot collection.");
    }

    // ────────────────────────── Composite Functions (reduce round-trips) ──────────────────────────

    [Description("Connects two slots by property names on their owning nodes. No need to resolve slot IDs first. For collection properties, specify the index. Example: ConnectByProperty(senderNodeIndex: 0, senderProperty: \"OutputSlot\", receiverNodeIndex: 1, receiverProperty: \"InputSlot\").")]
    private async Task<string> ConnectByProperty(
        [Description("Sender node index.")] int senderNodeIndex,
        [Description("Sender slot property name, e.g. 'OutputSlot', 'OutputSlots'.")] string senderProperty,
        [Description("Receiver node index.")] int receiverNodeIndex,
        [Description("Receiver slot property name, e.g. 'InputSlot'.")] string receiverProperty,
        [Description("For sender collection properties, the zero-based index. Default 0.")] int senderCollectionIndex = 0,
        [Description("For receiver collection properties, the zero-based index. Default 0.")] int receiverCollectionIndex = 0,
        CancellationToken cancellationToken = default)
    {
        var senderSlot = ResolveSlotFromProperty(senderNodeIndex, senderProperty, senderCollectionIndex);
        if (senderSlot == null) return Error($"Cannot resolve sender slot: node={senderNodeIndex}, prop={senderProperty}[{senderCollectionIndex}].");
        var receiverSlot = ResolveSlotFromProperty(receiverNodeIndex, receiverProperty, receiverCollectionIndex);
        if (receiverSlot == null) return Error($"Cannot resolve receiver slot: node={receiverNodeIndex}, prop={receiverProperty}[{receiverCollectionIndex}].");

        await SendReceiveAsync(senderSlot, receiverSlot, cancellationToken);

        bool connected = VerifyConnection(senderSlot, receiverSlot);
        if (!connected)
            return ConnectionRejected(senderSlot, receiverSlot,
                $"[{senderNodeIndex}].{senderProperty}", $"[{receiverNodeIndex}].{receiverProperty}");
        return Ok($"Connected [{senderNodeIndex}].{senderProperty}→[{receiverNodeIndex}].{receiverProperty}.");
    }




    [Description("Returns the whole graph — nodes, slots and visible links — in one call. maxNodes limits the node list; links are kept only when both endpoints are included. 0 = all. Check 'truncated' and 'totalNodes' before assuming the graph is complete.")]
    private string GetFullTopology(
        [Description("Maximum nodes to return, from the start of the node list. 0 = all.")] int maxNodes = 0)
    {
        var nodeCount = maxNodes > 0 ? Math.Min(maxNodes, Tree.Nodes.Count) : Tree.Nodes.Count;
        var included = new HashSet<string>(StringComparer.Ordinal);
        var nodesArr = new VeloxJsonArray();
        for (int i = 0; i < nodeCount; i++)
        {
            var node = Tree.Nodes[i];
            included.Add(GetComponentId(node));
            var slotPropertyMap = BuildSlotPropertyMap(node);
            var nodeObj = new VeloxJsonObject
            {
                ["i"] = i,
                ["id"] = GetComponentId(node),
                ["t"] = node.GetType().Name,
            };
            AppendScalarProperties(nodeObj, node);

            var slotsArr = new VeloxJsonArray();
            for (int s = 0; s < node.Slots.Count; s++)
            {
                var slot = node.Slots[s];
                var slotObj = new VeloxJsonObject
                {
                    ["si"] = s,
                    ["id"] = GetComponentId(slot),
                    ["ch"] = slot.Channel.ToString(),
                };
                if (slotPropertyMap.TryGetValue(slot, out var propName))
                    slotObj["prop"] = propName;
                slotsArr.Add(slotObj);
            }
            nodeObj["slots"] = slotsArr;
            nodesArr.Add(nodeObj);
        }

        var linksArr = new VeloxJsonArray();
        foreach (var link in Tree.Links)
        {
            if (!link.IsVisible) continue;
            var senderId = link.Sender != null ? GetComponentId(link.Sender) : null;
            var receiverId = link.Receiver != null ? GetComponentId(link.Receiver) : null;
            if (nodeCount < Tree.Nodes.Count &&
                (senderId is null || receiverId is null || !included.Contains(senderId) || !included.Contains(receiverId)))
                continue;
            linksArr.Add(new VeloxJsonObject
            {
                ["id"] = GetComponentId(link),
                ["sid"] = senderId,
                ["rid"] = receiverId,
            });
        }

        return new VeloxJsonObject
        {
            ["totalNodes"] = Tree.Nodes.Count,
            ["returnedNodes"] = nodesArr.Count,
            ["truncated"] = nodesArr.Count < Tree.Nodes.Count,
            ["nodes"] = nodesArr,
            ["links"] = linksArr,
        }.ToJson();
    }

    /// <summary>
    /// Resolves a slot instance from node index + property name + optional collection index.
    /// Supports direct slot properties, plain slot collections, and SlotEnumerator (IConditionalSlotProvider) properties.
    /// For SlotEnumerator properties <paramref name="collectionIndex"/> selects the slot by Items[i].Slot.
    /// Returns null if not found.
    /// </summary>
    private ISlotComponent? ResolveSlotFromProperty(int nodeIndex, string propertyName, int collectionIndex = 0)
    {
        if (!TryGetNode(nodeIndex, out var node, out _) || node == null) return null;
        var prop = FindProperty(node, propertyName);
        if (prop is null || !prop.Value.CanRead) return null;

        if (prop.Value.HoldsASingleSlot(node))
            return prop.Value.Get(node) as ISlotComponent;

        if (prop.Value.IsSlotEnumerator)
        {
            if (prop.Value.Get(node) is not IConditionalSlotProvider enumerator) return null;
            if (collectionIndex < 0 || collectionIndex >= enumerator.Slots.Count) return null;

            return enumerator.Slots[collectionIndex].Slot;
        }

        if (prop.Value.IsSlotCollection)
        {
            if (prop.Value.Get(node) is not IList col || collectionIndex < 0 || collectionIndex >= col.Count)
                return null;
            return col[collectionIndex] as ISlotComponent;
        }
        return null;
    }

    /// <summary>
    /// Raises <c>Anchor</c>/<c>Size</c> PropertyChanged so the platform's slot layout behavior
    /// re-syncs slot anchor positions after slots changed on a node with
    /// <see cref="SlotEnumerator{TSlot}"/> properties. Unlike the old ±0.5px move nudge, this is
    /// non-mutating: it produces NO undo entries and leaves the node geometry untouched.
    /// </summary>
    private static void RefreshSlotAnchors(INodeComponent node)
    {
        node.OnPropertyChanged(nameof(node.Anchor));
        node.OnPropertyChanged(nameof(node.Size));
    }

    private static bool HasSlotEnumerator(INodeComponent node)
        => PropertiesOf(node).Any(static p => p.IsSlotEnumerator);

    /// <summary>
    /// Verifies a SlotEnumerator is actually installed on the given node before mutating it.
    /// Uninstalled enumerators make <c>SetSelector</c> a silent no-op, so we surface it as an
    /// explicit error instead (matching the framework's no-silent-failures contract).
    /// </summary>
    private static bool IsEnumeratorInstalled(object enumerator, INodeComponent node)
        => enumerator is IConditionalSlotProvider provider && ReferenceEquals(provider.Parent, node);

    /// <summary>
    /// Switches a SlotEnumerator's selector through Core's non-generic <c>IConditionalSlotProvider</c> view.
    /// </summary>
    /// <remarks>
    /// The enumerator is generic, so a caller holding one as an object cannot name its slot type — the
    /// non-generic interface is what makes this an ordinary call instead of a reflective lookup of
    /// <c>SetSelector</c> on whichever <c>IConditionalSlotProvider&lt;T&gt;</c> the concrete type implements.
    /// </remarks>
    private static void InvokeSetSelector(object enumerator, object? selector)
    {
        if (enumerator is not IConditionalSlotProvider provider)
            throw new InvalidOperationException($"'{AgentTypeNames.SimpleOf(enumerator)}' does not implement IConditionalSlotProvider<T>.");

        provider.SetSelector(selector);
    }

    private static void RefreshSlotAnchorsIfEnumSlotNode(INodeComponent node)
    {
        if (HasSlotEnumerator(node))
            RefreshSlotAnchors(node);
    }

    /// <summary>
    /// Checks whether a connection was actually established between two slots
    /// by verifying the link exists in <see cref="ITreeComponent.LinksMap"/>.
    /// The framework may silently reject connections due to channel incompatibility,
    /// same-node constraint, or developer-overridden <c>ValidateConnection</c>.
    /// </summary>
    private bool VerifyConnection(ISlotComponent sender, ISlotComponent receiver)
    {
        return Tree.LinksMap.TryGetValue(sender, out var dic) && dic.ContainsKey(receiver);
    }

    /// <summary>
    /// Builds a structured error response when a connection is rejected by the framework,
    /// including diagnostic hints about the likely rejection reason.
    /// </summary>
    private string ConnectionRejected(
        ISlotComponent sender, ISlotComponent receiver,
        string senderLabel, string receiverLabel)
    {
        var reasons = new List<string>();
        if (sender.Parent != null && receiver.Parent != null && sender.Parent == receiver.Parent)
            reasons.Add("same-node connection is not allowed");
        if (!sender.Channel.HasFlag(SlotChannel.OneTarget) &&
            !sender.Channel.HasFlag(SlotChannel.MultipleTargets) &&
            !sender.Channel.HasFlag(SlotChannel.OneBoth) &&
            !sender.Channel.HasFlag(SlotChannel.MultipleBoth))
            reasons.Add($"sender channel '{sender.Channel}' cannot send");
        if (!receiver.Channel.HasFlag(SlotChannel.OneSource) &&
            !receiver.Channel.HasFlag(SlotChannel.MultipleSources) &&
            !receiver.Channel.HasFlag(SlotChannel.OneBoth) &&
            !receiver.Channel.HasFlag(SlotChannel.MultipleBoth))
            reasons.Add($"receiver channel '{receiver.Channel}' cannot receive");
        if (reasons.Count == 0)
            reasons.Add("developer ValidateConnection rule or channel capacity limit");

        return new VeloxJsonObject
        {
            ["status"] = "rejected",
            ["message"] = $"Connection {senderLabel}→{receiverLabel} was rejected by the framework.",
            ["reasons"] = VeloxJsonValue.From(reasons),
            ["hint"] = "Do NOT retry the same connection. Check slot channels and ValidateConnection rules, or choose different slots."
        }.ToJson();
    }

    /// <summary>
    /// Dispatches a command and waits until it actually completes. <c>ExecuteAsync</c> is fire-and-forget, so
    /// without this the Agent could never observe when node work really finished.
    /// Throws on failure so the caller can return a structured error.
    /// </summary>
    private static async Task WaitForCommandAsync(IVeloxCommand command, object? parameter, CancellationToken ct, int? timeoutMs = null)
    {
        if (timeoutMs is not int ms || ms <= 0)
        {
            var plain = await command.ExecuteAndWaitAsync(parameter, ct).ConfigureAwait(false);
            ThrowIfBad(plain);
            return;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(ms);
        try
        {
            var completion = await command.ExecuteAndWaitAsync(parameter, timeoutCts.Token).ConfigureAwait(false);

            if (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
                throw new TimeoutException($"The command did not finish within {ms} ms.");

            ThrowIfBad(completion);
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            // The command may surface its cancellation as an exception instead of a Canceled completion. Without
            // this translation the timeout reads as "the node cancelled" and the caller cannot tell the two apart.
            throw new TimeoutException($"The command did not finish within {ms} ms.");
        }
    }

    private static void ThrowIfBad(CommandCompletion completion)
    {
        if (completion.Exception is not null)
        {
            throw completion.Exception;
        }

        if (completion.Outcome == CommandOutcome.Refused)
        {
            // 以前这一支会永久挂起：被 Lock 挡下的调用不发 Exited，等待者永远等不到。
            // 抛出去是把「永远等不到」换成一句能返回给 Agent 的话。
            throw new OperationCanceledException("The command was refused because it is locked.");
        }

        // Canceled 照常返回：被中断的运行是「跑过了，结果是被取消」，不是失败 ——
        // Agent 要能从一次自己停掉的运行里接着往下走。这与旧的 Exited 语义一致。
    }

    /// <summary>
    /// Dispatches the tree's Send then Receive connection commands and awaits both completions, so a
    /// connection tool returns only after the connection is actually created.
    /// </summary>
    private async Task SendReceiveAsync(ISlotComponent sender, ISlotComponent receiver, CancellationToken ct)
        => await Task.WhenAll(
            Tree.SendConnectionCommand.ExecuteAndWaitAsync(sender, ct),
            Tree.ReceiveConnectionCommand.ExecuteAndWaitAsync(receiver, ct)).ConfigureAwait(false);

    /// <summary>
    /// Applies a set of anchor changes as a SINGLE undoable action and waits until the anchors are
    /// actually applied. A human performs a layout gesture once, so the Agent tool must produce exactly
    /// one undo entry for the whole layout. Nodes whose anchor already equals the target are excluded,
    /// so an alignment/layout that doesn't actually move anything does not create a no-op undo entry.
    /// </summary>
    private static string Ok(string message) => new VeloxJsonObject { ["status"] = "ok", ["message"] = message }.ToJson();
    private static string Error(string message) => new VeloxJsonObject { ["status"] = "error", ["message"] = message }.ToJson();
}
