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
using VeloxDev.AI.Tools;
using VeloxDev.AI.Skills;
using VeloxDev.AI.SubAgents;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.AI.Workflow.Functions;

public sealed partial class WorkflowAgentToolkit : IDisposable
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
    /// Tools switched off via <c>WorkflowAgentScope.Config.SetToolEnabled</c> are omitted, whichever
    /// category is asked for — this method is the single point that decides what reaches the model, so a
    /// switch cannot be honoured in one path and ignored in another.
    /// </para>
    /// </summary>
    public IList<AITool> CreateTools(WorkflowToolCategory categories = WorkflowToolCategory.All)
    {
        var registry = new AgentToolRegistry(BuildToolRegistrations());
        return [.. registry.SelectTools(categories, _scope.IsToolEnabled, Tools, _scope.Pipeline)];
    }

    /// <summary>
    /// Every tool this toolkit can offer — the built-ins for <paramref name="categories"/>, the custom
    /// ones, and no per-tool filtering. This is what a host UI enumerates to show the switchable surface.
    /// </summary>
    internal IList<AITool> CreateAllTools(WorkflowToolCategory categories = WorkflowToolCategory.All)
    {
        var registry = new AgentToolRegistry(BuildToolRegistrations());
        return [.. registry.SelectTools(categories, _ => true, Tools, _scope.Pipeline)];
    }

    /// <summary>All registrations this toolkit contributes to the scope's tool registry.</summary>
    internal IReadOnlyList<AgentToolRegistration> BuildToolRegistrations()
    {
        _scope.EnsureScopedTools();

        var registrations = new List<AgentToolRegistration>();

        AgentToolRegistration R(
            Delegate method, string name, AgentPermissions permissions, AgentToolBudgetBucket? bucket = null)
        {
            var budget = bucket ?? ((permissions == AgentPermissions.Observe || permissions == AgentPermissions.Interact)
                ? AgentToolBudgetBucket.Read
                : AgentToolBudgetBucket.Write);
            return new AgentToolRegistration(
                new AgentToolDescriptor
                {
                    Name = name,
                    Source = new AgentToolSource(AgentToolSourceKind.Workflow),
                    RequiredPermissions = permissions,
                    BudgetBucket = budget,
                },
                AIFunctionFactory.Create(method, name));
        }

        void Add(WorkflowToolCategory category, params AgentToolRegistration[] items)
        {
            foreach (var item in items)
                registrations.Add(item with
                {
                    Descriptor = item.Descriptor with { WorkflowCategory = category },
                });
        }

        Add(WorkflowToolCategory.Query,
            R(ListNodes, nameof(ListNodes), AgentPermissions.Observe),
            R(GetAgentSelection, nameof(GetAgentSelection), AgentPermissions.Observe),
            R(GetNodeDetail, nameof(GetNodeDetail), AgentPermissions.Observe),
            R(GetNodeDetailById, nameof(GetNodeDetailById), AgentPermissions.Observe),
            R(ReadComponentProperty, nameof(ReadComponentProperty), AgentPermissions.Observe),
            R(ListConnections, nameof(ListConnections), AgentPermissions.Observe),
            R(GetTypeSchema, nameof(GetTypeSchema), AgentPermissions.Observe),
            R(GetWorkflowSummary, nameof(GetWorkflowSummary), AgentPermissions.Observe),
            R(GetComponentContext, nameof(GetComponentContext), AgentPermissions.Observe),
            R(ListComponentCommands, nameof(ListComponentCommands), AgentPermissions.Observe),
            R(FindNodes, nameof(FindNodes), AgentPermissions.Observe),
            R(ResolveSlotId, nameof(ResolveSlotId), AgentPermissions.Observe),
            R(ListSlotProperties, nameof(ListSlotProperties), AgentPermissions.Observe),
            R(GetEnumSlotByValue, nameof(GetEnumSlotByValue), AgentPermissions.Observe),
            R(GetLinkDetail, nameof(GetLinkDetail), AgentPermissions.Observe),
            R(ListCreatableTypes, nameof(ListCreatableTypes), AgentPermissions.Observe),
            R(ValidateWorkflow, nameof(ValidateWorkflow), AgentPermissions.Observe),
            R(GetFullTopology, nameof(GetFullTopology), AgentPermissions.Observe),
            R(GetWorkflowState, nameof(GetWorkflowState), AgentPermissions.Observe),
            R(CompileWorkflow, nameof(CompileWorkflow), AgentPermissions.Observe),
            R(CompileNodeResult, nameof(CompileNodeResult), AgentPermissions.Observe),
            R(InspectPlan, nameof(InspectPlan), AgentPermissions.Observe),
            R(InspectEngineGraph, nameof(InspectEngineGraph), AgentPermissions.Observe),
            R(GetCompileStatus, nameof(GetCompileStatus), AgentPermissions.Observe),
            R(GetExecutionLog, nameof(GetExecutionLog), AgentPermissions.Observe),
            R(SerializeWorkflow, nameof(SerializeWorkflow), AgentPermissions.Observe),
            R(LocateNode, nameof(LocateNode), AgentPermissions.Observe),
            R(LocateSlot, nameof(LocateSlot), AgentPermissions.Observe),
            R(LocateLink, nameof(LocateLink), AgentPermissions.Observe),
            R(ListCompiledRuns, nameof(ListCompiledRuns), AgentPermissions.Observe));

        Add(WorkflowToolCategory.State,
            R(MarkDirty, nameof(MarkDirty), AgentPermissions.Modify));

        Add(WorkflowToolCategory.Mutation,
            R(MoveNode, nameof(MoveNode), AgentPermissions.Modify),
            R(SetNodePosition, nameof(SetNodePosition), AgentPermissions.Modify),
            R(ResizeNode, nameof(ResizeNode), AgentPermissions.Modify),
            R(DeleteNode, nameof(DeleteNode), AgentPermissions.Modify),
            R(DeleteSlot, nameof(DeleteSlot), AgentPermissions.Modify),
            R(ConnectSlots, nameof(ConnectSlots), AgentPermissions.Modify),
            R(ConnectSlotsById, nameof(ConnectSlotsById), AgentPermissions.Modify),
            R(ConnectByProperty, nameof(ConnectByProperty), AgentPermissions.Modify),
            R(DisconnectSlots, nameof(DisconnectSlots), AgentPermissions.Modify),
            R(DisconnectSlotsById, nameof(DisconnectSlotsById), AgentPermissions.Modify),
            R(SetSlotChannel, nameof(SetSlotChannel), AgentPermissions.Modify),
            R(SetEnumSlotChannel, nameof(SetEnumSlotChannel), AgentPermissions.Modify),
            R(ConnectEnumSlot, nameof(ConnectEnumSlot), AgentPermissions.Modify),
            R(PatchNodeProperties, nameof(PatchNodeProperties), AgentPermissions.Modify),
            R(PatchComponentById, nameof(PatchComponentById), AgentPermissions.Modify),
            R(CreateNode, nameof(CreateNode), AgentPermissions.Modify),
            R(CreateSlotOnNode, nameof(CreateSlotOnNode), AgentPermissions.Modify),
            R(AddSlotToCollection, nameof(AddSlotToCollection), AgentPermissions.Modify),
            R(RemoveSlotFromCollection, nameof(RemoveSlotFromCollection), AgentPermissions.Modify),
            R(SetEnumSlotCollection, nameof(SetEnumSlotCollection), AgentPermissions.Modify),
            R(Undo, nameof(Undo), AgentPermissions.Modify),
            R(Redo, nameof(Redo), AgentPermissions.Modify),
            R(ClearHistory, nameof(ClearHistory), AgentPermissions.Modify),
            R(LoadWorkflow, nameof(LoadWorkflow), AgentPermissions.Modify),
            R(ClearFinishedRuns, nameof(ClearFinishedRuns), AgentPermissions.Execute));

        if (_scope.WorkflowDirectory is not null)
        {
            Add(WorkflowToolCategory.Mutation,
                R(SaveWorkflowToFile, nameof(SaveWorkflowToFile), AgentPermissions.Modify),
                R(LoadWorkflowFromFile, nameof(LoadWorkflowFromFile), AgentPermissions.Modify));
        }

        Add(WorkflowToolCategory.Execution,
            R(ExecuteNode, nameof(ExecuteNode), AgentPermissions.Execute),
            R(ExecuteNodes, nameof(ExecuteNodes), AgentPermissions.Execute),
            R(BroadcastNode, nameof(BroadcastNode), AgentPermissions.Execute),
            R(ReverseBroadcastNode, nameof(ReverseBroadcastNode), AgentPermissions.Execute),
            R(RunCompiledWorkflow, nameof(RunCompiledWorkflow), AgentPermissions.Execute),
            R(GetNodeResult, nameof(GetNodeResult), AgentPermissions.Execute),
            R(StartCompiledWorkflow, nameof(StartCompiledWorkflow), AgentPermissions.Execute),
            R(ContinueCompiledWorkflow, nameof(ContinueCompiledWorkflow), AgentPermissions.Execute),
            R(GetCompiledRunStatus, nameof(GetCompiledRunStatus), AgentPermissions.Observe),
            R(PauseCompiledRun, nameof(PauseCompiledRun), AgentPermissions.Execute),
            R(ResumeCompiledRun, nameof(ResumeCompiledRun), AgentPermissions.Execute),
            R(StopCompiledRun, nameof(StopCompiledRun), AgentPermissions.Execute));

        Add(WorkflowToolCategory.Command,
            R(ExecuteCommandOnNode, nameof(ExecuteCommandOnNode), AgentPermissions.Execute),
            R(ExecuteCommandById, nameof(ExecuteCommandById), AgentPermissions.Execute));

        Add(WorkflowToolCategory.Graph,
            R(SearchForward, nameof(SearchForward), AgentPermissions.Observe),
            R(SearchReverse, nameof(SearchReverse), AgentPermissions.Observe),
            R(SearchAllRelative, nameof(SearchAllRelative), AgentPermissions.Observe),
            R(IsConnected, nameof(IsConnected), AgentPermissions.Observe),
            R(FindPath, nameof(FindPath), AgentPermissions.Observe));

        Add(WorkflowToolCategory.Layout,
            R(ArrangeLayout, nameof(ArrangeLayout), AgentPermissions.Modify));

        Add(WorkflowToolCategory.Analytics,
            R(GetNodeStatistics, nameof(GetNodeStatistics), AgentPermissions.Observe));

        if (_scope.HasSelectionHandler)
            Add(WorkflowToolCategory.Interaction,
                R(RequestSelection, nameof(RequestSelection), AgentPermissions.Interact));
        if (_scope.HasConfirmationHandler)
            Add(WorkflowToolCategory.Interaction,
                R(RequestConfirmation, nameof(RequestConfirmation), AgentPermissions.Interact));

        if (_scope.HasConfirmationHandler)
        {
            registrations.Add(R(RestrictPermissions, nameof(RestrictPermissions), AgentPermissions.Configure));
            registrations.Add(R(RestorePermissions, nameof(RestorePermissions), AgentPermissions.Configure));
        }

        registrations.Add(R(GetPermissions, nameof(GetPermissions), AgentPermissions.Observe));

        if (_scope.EffectiveArtifactSink is not null)
            registrations.Add(R(SaveArtifact, nameof(SaveArtifact), AgentPermissions.Execute));

        var reset = R(ResetToolCallLimit, ResetBudgetToolName, AgentPermissions.Configure, AgentToolBudgetBucket.None);
        registrations.Add(reset with
        {
            Descriptor = reset.Descriptor with
            {
                IgnoreToolSwitch = true,
                IgnoreCategoryFilter = true,
            },
        });

        foreach (var tool in _scope.CustomTools)
            registrations.Add(CustomRegistration(tool, queryOnly: false));
        foreach (var tool in _scope.QueryOnlyCustomTools)
            registrations.Add(CustomRegistration(tool, queryOnly: true));

        return registrations;
    }

    private static AgentToolRegistration CustomRegistration(AITool tool, bool queryOnly)
    {
        if (tool is not AIFunction function)
            throw new AgentToolRegistrationException(
                $"Custom tool '{tool.Name}' is not an AIFunction. Wrap it with the AI SDK's ToAIFunction/AsAIFunction first.",
                tool.Name, []);
        var descriptor = new AgentToolDescriptor
        {
            Name = function.Name,
            Source = new AgentToolSource(AgentToolSourceKind.Custom),
            RequiredPermissions = queryOnly ? AgentPermissions.Observe : AgentPermissions.Execute,
            BudgetBucket = queryOnly ? AgentToolBudgetBucket.Read : AgentToolBudgetBucket.Write,
        };
        return new AgentToolRegistration(descriptor, function);
    }

    private ToolPipeline? _tools;

    /// <summary>
    /// This toolkit's tool seam: marshal onto the scope's UI context, and enforce the three call budgets
    /// before a call runs.
    /// <para>
    /// <b>One instance per scope, shared with everything the scope composes.</b> The subsystem context
    /// providers are handed this same reference, so a tool sourced from MCP or a skill is gated by the same
    /// budgets as a built-in one. Its hooks read the scope live, so <c>Set*</c> calls made <i>after</i>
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

    private async ValueTask<AgentToolError?> ConfirmMutationAsync(ToolInvocation invocation, CancellationToken cancellationToken)
    {
        var decision = EvaluateOnce(invocation);
        _decisions.Remove(invocation);

        if (decision == PermissionDecision.Deny)
            return new AgentToolError(AgentToolErrorCodes.NotAllowed, _scope.DescribePermissionRefusal(invocation));
        if (decision == PermissionDecision.Allow) return null;

        var toolName = invocation.Name;
        var description = $"The Agent wants to call the tool '{toolName}'. "
                        + $"Required permission: {invocation.RequiredPermissions}.";
        if (await _scope.ResolveConfirmationAsync(toolName, description))
            return null;

        return new AgentToolError(
            AgentToolErrorCodes.NotApproved,
            $"'{toolName}' was not approved by the user. The call did not run. "
            + "Do not retry it, and do not look for another tool that makes the same change — "
            + "ask the user what they want instead.");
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


    /// <summary>
    /// The pre-flight gate: returns the refusal message when a configured call limit is already reached,
    /// or <c>null</c> to let the call through. Runs inside the marshalled block, before the tool body.
    /// </summary>
    private AgentToolError? CheckInvocation(ToolInvocation invocation)
    {
        var toolName = invocation.Name;
        var descriptor = invocation.Descriptor;

        // Budget tools are never refused by budgets; permission still runs in the confirm hook.
        if (descriptor.BudgetBucket == AgentToolBudgetBucket.None)
            return null;

        // A tool the host switched off is refused here, not merely filtered out of the workflow tool list:
        // this hook is shared by every slice the scope composes — MCP's and the skills' providers are given
        // this same policy — so one switch reaches all of them. Filtering alone would only reach the
        // workflow built-ins, and a switch on, say, "ListSkills" would silently do nothing.
        if (!descriptor.IgnoreToolSwitch && !_scope.IsToolEnabled(toolName))
            return new AgentToolError(
                AgentToolErrorCodes.PolicyDisabled,
                $"'{toolName}' is disabled by host policy. Do not try to work around it — use another tool or report it to the user.");

        // ── What the session's mode allows at all ──
        // Before the budget, deliberately: a call the mode refuses must not be described as a budget problem,
        // or the model asks for a larger budget and retries something no budget would have allowed.
        if (EvaluateOnce(invocation) == PermissionDecision.Deny)
            return new AgentToolError(AgentToolErrorCodes.NotAllowed, _scope.DescribePermissionRefusal(invocation));

        // ── The call-count budgets ──
        {
            // ── The session's shared allowance, when this scope is spending somebody else's ──
            var root = _ledger.Root;
            bool isQueryTool = descriptor.BudgetBucket == AgentToolBudgetBucket.Read;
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
    /// Counts a completed call, raises the scope's callback, and marks the tree dirty.
    /// </summary>
    /// <remarks>
    /// Marking is unconditional — every call, every category. The workflow's frame driver coalesces repeated marks
    /// into one layout/virtualization pass, so the cost of marking after a query is a flag exchange, and the cost of
    /// <i>not</i> marking after an edit is a canvas that silently shows the old graph.
    /// </remarks>
    internal async Task AccountAsync(string toolName, string result, AgentToolOutcome outcome)
    {
        var budget = AgentToolBudgetBucket.Write;
        if (_scope.TryGetToolDescriptor(toolName, out var descriptor))
            budget = descriptor.BudgetBucket;

        if (budget != AgentToolBudgetBucket.None)
            _ledger.Spend(budget == AgentToolBudgetBucket.Read);

        await _scope.RaiseToolCalledAsync(toolName, result, _ledger.Usage.ToolCalls, outcome).ConfigureAwait(false);
        MarkTreeDirty();
    }

    /// <summary>Marks the scope's tree dirty so the host's frame driver recomputes the canvas.</summary>
    internal void MarkTreeDirty() => Tree.GetHelper().MarkDirty();

    /// <summary>The tool that can reopen a spent tool-call budget.</summary>
    internal const string ResetBudgetToolName = "ResetToolCallLimit";

    /// <summary>
    /// The operation key the reset asks its confirmation under, so a host UI can present it as one decision
    /// and the user's "always" covers the rest of the session.
    /// </summary>
    internal const string ResetBudgetOperationKey = "extend-tool-call-budget";

    [Description("Asks the user to extend the session's tool-call budget. Returns whether the budget was reopened.")]
    private async Task<string> ResetToolCallLimit(CancellationToken cancellationToken = default)
    {
        var exhausted = DescribeExhaustedLimit();
        if (exhausted is null)
            return Ok("No tool-call limit is currently reached; there is nothing to extend.");

        // Asking is the whole safety property: the Agent cannot widen its own budget, it can only put the
        // question to the user. With no confirmation handler registered the answer is no.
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
    /// Deliberately local even though a tree-wide count exists: a spawned scope reporting the session's
    /// total would describe itself as exhausted the moment its parent had spent the cap that governs the
    /// two of them differently. Read without a lock — the counters are only ever moved by
    /// <see cref="Interlocked"/>, so a torn read is not possible and a stale one is harmless.
    /// </para>
    /// <para>
    /// A tuple rather than three properties so a reader gets one consistent-enough picture;
    /// <see cref="DescribeExhaustedLimit"/> reads it.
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
    private AgentToolError BudgetRefusal(string cause)
    {
        var text = LimitRefusal(cause);
        var message = ReferenceEquals(_ledger.Root, _ledger)
            ? text
            : text + " You were dispatched by another agent that is waiting on this run: if the task cannot "
                   + "be finished, report what you have done and what remains.";
        return new AgentToolError(AgentToolErrorCodes.BudgetExhausted, message);
    }

    /// <summary>
    /// A budget refusal. It names <see cref="ResetBudgetToolName"/> because the model cannot see the limit
    /// itself — only this message — and a refusal with no way out is where a run used to simply stop.
    /// </summary>
    private static string LimitRefusal(string cause)
        => $"{cause} No further tool calls are accepted until the budget is extended. "
         + $"If the task is unfinished, call {ResetBudgetToolName} — it asks the user, and only their agreement reopens the budget. "
         + "Do not retry this call, and do not tell the user you can continue without it.";
}
