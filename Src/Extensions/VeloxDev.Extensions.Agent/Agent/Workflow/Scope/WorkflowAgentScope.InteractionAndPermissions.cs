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
    // ── Interactive handlers ────────────────────────────────────────────────


    // Low-level Func delegates consumed by WorkflowAgentToolkit.
    // null means the tool is not available (tool won't be registered).
    // Args: prompt, options, freeTextPrompt, allowMultiSelect → result
    internal Func<string, string[], string, bool, Task<AgentSelectionResult?>>? SelectionHandler { get; private set; }
    internal Func<string, string, Task<AgentConfirmationResult>>? ConfirmationHandler { get; private set; }

    /// <summary>
    /// Backing set for "always allow in this session" confirmations.
    /// Keyed by the <c>operationKey</c> the Agent supplies.
    /// </summary>
    private readonly HashSet<string> _sessionAllowedOperations = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _sessionAllowedOperationsLock = new();

    /// <summary>
    /// The session's permission policy: one mode, the host's rules, and an optional judge for
    /// <see cref="AgentPermissionMode.Auto"/>.
    /// <para>
    /// Immutable, and swapped as a whole, so a call being evaluated reads one consistent policy and needs no
    /// lock. Read it per call rather than caching it: the mode and the rules are both runtime settings.
    /// </para>
    /// </summary>
    private volatile AgentPermissionPolicy _permission = AgentPermissionPolicy.For(AgentPermissionPolicy.DefaultMode);

    /// <summary>Custom prompt text per mode. Every mode can carry one — unlike the level-keyed dictionary this replaces.</summary>
    private readonly Dictionary<AgentPermissionMode, string> _modePromptOverrides = [];

    /// <summary>
    /// Advances whenever the policy changes in any way the prompt states — the mode, a rule, the judge, or a
    /// mode's text. The skeleton receipt records it so the envelope can tell that a frozen policy has moved on.
    /// </summary>
    internal long PermissionRevision => Interlocked.Read(ref _permissionRevision);

    private long _permissionRevision;

    /// <summary>The mode the Agent was in before it entered <see cref="AgentPermissionMode.Plan"/>.</summary>
    /// <remarks>
    /// Leaving Plan restores this rather than picking a mode: the Agent restricted itself to plan something,
    /// and when the user agrees to the plan the session should be where it was, not somewhere chosen for it.
    /// </remarks>
    private AgentPermissionMode? _modeBeforePlan;

    /// <summary>Moves the session to <see cref="AgentPermissionMode.Plan"/>, remembering where to come back to.</summary>
    /// <remarks>The Agent's own transition, and a narrowing one. The host is free to use it too.</remarks>
    internal void EnterPlan()
    {
        if (_permission.Mode == AgentPermissionMode.Plan) return;

        _modeBeforePlan = _permission.Mode;
        _permission = _permission.WithMode(AgentPermissionMode.Plan);
        Interlocked.Increment(ref _permissionRevision);
        BumpVersion();
    }

    /// <summary>Leaves <see cref="AgentPermissionMode.Plan"/>, restoring the mode the session was in before.</summary>
    internal void ExitPlan()
    {
        if (_permission.Mode != AgentPermissionMode.Plan) return;

        _permission = _permission.WithMode(_modeBeforePlan ?? AgentPermissionMode.Manual);
        _modeBeforePlan = null;
        Interlocked.Increment(ref _permissionRevision);
        BumpVersion();
    }

    /// <summary>The policy in force. Never null.</summary>
    public AgentPermissionPolicy PermissionPolicy => EffectivePermission;

    /// <summary>The mode in force.</summary>
    public AgentPermissionMode PermissionMode => EffectivePermission.Mode;

    /// <summary>
    /// The policy with the graph scope's judge filled in when the host set none. An explicit
    /// <c>WithPermissionJudge</c> call — including one that removed the judge — wins.
    /// </summary>
    private AgentPermissionPolicy EffectivePermission
    {
        get
        {
            if (!permissionRulesExplicitlySet) ApplyScopedPermissionRules();

            var policy = _permission;
            if (policy.Judge is not null || permissionJudgeExplicitlySet) return policy;

            if (!scopedPermissionJudgeResolved)
            {
                scopedPermissionJudge = AgentServiceLookup.Get<IAgentPermissionJudge>(Tree);
                // 未绑定时留一个重试机会：宿主可能先建 scope 再绑树。
                scopedPermissionJudgeResolved = scopedPermissionJudge is not null;
            }

            return scopedPermissionJudge is null ? policy : policy.WithJudge(scopedPermissionJudge.Judge);
        }
    }

    // 宿主没显式配置模式/规则时，图作用域的 provider 只应用一次；未绑定时留重试机会。
    private void ApplyScopedPermissionRules()
    {
        if (scopedPermissionRulesResolved) return;

        var changed = false;
        if (AgentServiceLookup.Get<IAgentPermissionModeProvider>(Tree)?.GetMode() is { } mode
            && mode != _permission.Mode)
        {
            _permission = _permission.WithMode(mode);
            changed = true;
        }

        var rules = new List<AgentPermissionRule>();
        foreach (var provider in AgentServiceLookup.All<IAgentPermissionRuleProvider>(Tree))
            rules.AddRange(provider.GetRules());
        if (rules.Count > 0)
        {
            _permission = _permission.WithRules(rules);
            changed = true;
        }

        scopedPermissionRulesResolved = changed;
        if (!changed) return;

        Interlocked.Increment(ref _permissionRevision);
        BumpVersion();
    }

    /// <summary>Adds host rules for a mode, after the text the library ships for it.</summary>
    /// <param name="mode">The mode.</param>
    /// <param name="promptBody">The rules to append, or <see langword="null"/> to remove this mode's addition.</param>
    /// <returns>This scope.</returns>
    /// <remarks>
    /// The shipped text is not replaced. The prompt renders the shared corpus and the mode's own corpus first,
    /// then appends this text under a heading that tells the model it takes priority.
    /// </remarks>
    public WorkflowAgentScope WithModePrompt(AgentPermissionMode mode, string? promptBody)
    {
        if (string.IsNullOrWhiteSpace(promptBody)) _modePromptOverrides.Remove(mode);
        else _modePromptOverrides[mode] = promptBody!;

        Interlocked.Increment(ref _permissionRevision);
        BumpVersion();
        return this;
    }

    /// <summary>
    /// Moves the session to another mode. The coarse half of the permission system; see
    /// <see cref="WithPermissionRule"/> for the fine half.
    /// </summary>
    /// <param name="mode">The mode to move to.</param>
    /// <returns>This scope.</returns>
    public WorkflowAgentScope WithPermissionMode(AgentPermissionMode mode)
    {
        permissionRulesExplicitlySet = true;
        if (_permission.Mode == mode) return this;

        _permission = _permission.WithMode(mode);
        Interlocked.Increment(ref _permissionRevision);
        BumpVersion();
        return this;
    }

    /// <summary>Moves the session to another mode, for a host driving it from a binding.</summary>
    /// <param name="mode">The mode to move to.</param>
    /// <returns>Whether the mode actually moved.</returns>
    public bool SetPermissionMode(AgentPermissionMode mode)
    {
        if (_permission.Mode == mode) return false;

        WithPermissionMode(mode);
        return true;
    }

    /// <summary>
    /// Adds a rule beneath the mode. A <see cref="PermissionDecision.Deny"/> rule holds in every mode,
    /// including <see cref="AgentPermissionMode.Bypass"/>.
    /// </summary>
    /// <param name="decision">What to do with a call the pattern matches.</param>
    /// <param name="patterns">Which calls it is about; see <see cref="AgentPermissionRule"/> for the shapes.</param>
    /// <returns>This scope.</returns>
    public WorkflowAgentScope WithPermissionRule(PermissionDecision decision, params string[] patterns)
    {
        permissionRulesExplicitlySet = true;
        if (patterns is null || patterns.Length == 0) return this;

        _permission = _permission.WithRules([.. patterns.Select(p => new AgentPermissionRule(decision, p))]);
        Interlocked.Increment(ref _permissionRevision);
        BumpVersion();
        return this;
    }

    /// <summary>Removes every rule. The mode is untouched.</summary>
    /// <returns>This scope.</returns>
    public WorkflowAgentScope WithoutPermissionRules()
    {
        permissionRulesExplicitlySet = true;
        _permission = _permission.WithoutRules();
        Interlocked.Increment(ref _permissionRevision);
        BumpVersion();
        return this;
    }

    /// <summary>
    /// Supplies the judge that decides calls in <see cref="AgentPermissionMode.Auto"/> that no rule settled.
    /// Without one, the mode's own answer stands.
    /// </summary>
    /// <param name="judge">The judge, or <see langword="null"/> to remove it.</param>
    /// <returns>This scope.</returns>
    public WorkflowAgentScope WithPermissionJudge(Func<ToolInvocation, PermissionDecision>? judge)
    {
        permissionJudgeExplicitlySet = true;
        _permission = _permission.WithJudge(judge);
        Interlocked.Increment(ref _permissionRevision);
        BumpVersion();
        return this;
    }

    /// <summary>
    /// Supplies the judge through its contract. An explicitly registered delegate — including
    /// <see cref="WithPermissionJudge(Func{ToolInvocation, PermissionDecision}?)"/> with <c>null</c> — wins
    /// over this and over one resolved from the tree's graph scope.
    /// </summary>
    /// <param name="judge">The judge.</param>
    /// <returns>This scope.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="judge"/> is <see langword="null"/>.</exception>
    public WorkflowAgentScope WithPermissionJudge(IAgentPermissionJudge judge)
        => WithPermissionJudge((judge ?? throw new ArgumentNullException(nameof(judge))).Judge);

    /// <summary>
    /// The refusal a call gets when the policy denies it. It names the mode and what to change, because a
    /// model that can only say "the host must change a setting" leaves the user with nothing to press.
    /// </summary>
    /// <param name="invocation">The call that was denied.</param>
    /// <returns>The message, in English.</returns>
    internal string DescribePermissionRefusal(ToolInvocation invocation)
    {
        var mode = _permission.Mode;
        var rule = _permission.Rules.FirstOrDefault(
            r => r.Decision == PermissionDecision.Deny && r.Matches(invocation));

        return rule is not null
            ? $"'{invocation.Name}' was refused by a host deny rule ('{rule.Pattern}'), which holds in every mode. "
              + "The call did not run. Tell the user which rule blocked it — the host can remove it."
            : $"'{invocation.Name}' was refused by permission mode '{mode}': {invocation.Category} actions are not "
              + "allowed in it. The call did not run. Do not retry it and do not look for another tool that makes "
              + "the same change. If the user wants this done, tell them to switch the session to Manual or "
              + $"AutoEdit — either permits {invocation.Category} actions.";
    }

    /// <summary>
    /// Whether a call of this category is put to the user before it runs, under the current mode.
    /// </summary>
    /// <param name="category">What the tool does.</param>
    /// <returns>Whether the mode asks about it.</returns>
    internal bool RequiresApproval(AgentActionCategory category)
        => AgentPermissionPolicy.ModeDefault(_permission.Mode, category) == PermissionDecision.Ask;

    /// <summary>
    /// Registers an asynchronous handler for the <c>RequestSelection</c> tool.
    /// The handler receives an <see cref="AgentSelectionEventArgs"/> describing the prompt and options,
    /// and must set <see cref="AgentSelectionEventArgs.SelectedOption"/> (single-select),
    /// <see cref="AgentSelectionEventArgs.SelectedOptions"/> (multi-select), and/or
    /// <see cref="AgentSelectionEventArgs.FreeTextResponse"/> before completing.
    /// When <c>null</c>, the <c>RequestSelection</c> tool is not registered.
    /// </summary>
    public WorkflowAgentScope WithSelectionHandler(Func<AgentSelectionEventArgs, Task> handler)
    {
        selectionHandlerExplicitlySet = true;
        SelectionHandler = handler is null ? null : async (prompt, options, freeTextPrompt, allowMultiSelect) =>
        {
            var args = new AgentSelectionEventArgs(prompt, options)
            {
                AllowMultiSelect = allowMultiSelect,
                FreeTextPrompt = freeTextPrompt,
            };
            await handler(args);
            return new AgentSelectionResult
            {
                SelectedOption = args.SelectedOption,
                SelectedOptions = args.SelectedOptions ?? [],
                FreeTextResponse = args.FreeTextResponse,
            };
        };
        BumpVersion();
        return this;
    }

    /// <summary>
    /// Registers a handler for the <c>RequestSelection</c> tool through its contract. An explicitly registered
    /// delegate wins over this and over one resolved from the tree's graph scope.
    /// </summary>
    /// <param name="handler">The handler.</param>
    /// <returns>This scope.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="handler"/> is <see langword="null"/>.</exception>
    public WorkflowAgentScope WithSelectionHandler(IAgentSelectionHandler handler)
        => WithSelectionHandler((handler ?? throw new ArgumentNullException(nameof(handler))).HandleAsync);

    /// <summary>
    /// Registers an asynchronous handler for the <c>RequestConfirmation</c> tool.
    /// The handler receives an <see cref="AgentConfirmationEventArgs"/> describing the operation,
    /// and must set <see cref="AgentConfirmationEventArgs.Result"/> before completing.
    /// When <c>null</c>, the <c>RequestConfirmation</c> tool is not registered.
    /// </summary>
    public WorkflowAgentScope WithConfirmationHandler(Func<AgentConfirmationEventArgs, Task> handler)
    {
        confirmationHandlerExplicitlySet = true;
        ConfirmationHandler = handler is null ? null : async (key, desc) =>
        {
            var args = new AgentConfirmationEventArgs(key, desc);
            await handler(args);
            return args.Result;
        };
        BumpVersion();
        return this;
    }

    /// <summary>
    /// Registers a handler for the <c>RequestConfirmation</c> tool through its contract. An explicitly
    /// registered delegate wins over this and over one resolved from the tree's graph scope.
    /// </summary>
    /// <param name="handler">The handler.</param>
    /// <returns>This scope.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="handler"/> is <see langword="null"/>.</exception>
    public WorkflowAgentScope WithConfirmationHandler(IAgentConfirmationHandler handler)
        => WithConfirmationHandler((handler ?? throw new ArgumentNullException(nameof(handler))).HandleAsync);

    /// <summary>The selection handler in force: the explicit one, then the graph scope's, or <c>null</c>.</summary>
    internal Func<string, string[], string, bool, Task<AgentSelectionResult?>>? EffectiveSelectionHandler
    {
        get
        {
            if (SelectionHandler is not null || selectionHandlerExplicitlySet) return SelectionHandler;
            var handler = ResolveScopedInteraction().Selection;
            return handler is null ? null : (prompt, options, freeTextPrompt, allowMultiSelect)
                => SelectWith(handler, prompt, options, freeTextPrompt, allowMultiSelect);
        }
    }

    /// <summary>The confirmation handler in force: the explicit one, then the graph scope's, or <c>null</c>.</summary>
    internal Func<string, string, Task<AgentConfirmationResult>>? EffectiveConfirmationHandler
    {
        get
        {
            if (ConfirmationHandler is not null || confirmationHandlerExplicitlySet) return ConfirmationHandler;
            var handler = ResolveScopedInteraction().Confirmation;
            return handler is null ? null : (key, description) => ConfirmWith(handler, key, description);
        }
    }

    internal bool HasSelectionHandler => EffectiveSelectionHandler is not null;

    internal bool HasConfirmationHandler => EffectiveConfirmationHandler is not null;

    private static async Task<AgentSelectionResult?> SelectWith(
        IAgentSelectionHandler handler,
        string prompt,
        string[] options,
        string freeTextPrompt,
        bool allowMultiSelect)
    {
        var args = new AgentSelectionEventArgs(prompt, options)
        {
            AllowMultiSelect = allowMultiSelect,
            FreeTextPrompt = freeTextPrompt,
        };
        await handler.HandleAsync(args);
        return new AgentSelectionResult
        {
            SelectedOption = args.SelectedOption,
            SelectedOptions = args.SelectedOptions ?? [],
            FreeTextResponse = args.FreeTextResponse,
        };
    }

    private static async Task<AgentConfirmationResult> ConfirmWith(
        IAgentConfirmationHandler handler, string operationKey, string description)
    {
        var args = new AgentConfirmationEventArgs(operationKey, description);
        await handler.HandleAsync(args);
        return args.Result;
    }

    private (IAgentSelectionHandler? Selection, IAgentConfirmationHandler? Confirmation) ResolveScopedInteraction()
    {
        if (scopedInteractionResolved) return (scopedSelectionHandler, scopedConfirmationHandler);

        scopedInteractionResolved = true;
        scopedSelectionHandler = AgentServiceLookup.Get<IAgentSelectionHandler>(Tree);
        scopedConfirmationHandler = AgentServiceLookup.Get<IAgentConfirmationHandler>(Tree);
        return (scopedSelectionHandler, scopedConfirmationHandler);
    }

    // 权限闸门的确认缓存用 gate: 前缀隔离，模型在 RequestConfirmation 里选的 key 不能预批准任何闸门。
    internal Task<bool> ResolveConfirmationAsync(string operationKey, string description)
        => ResolveConfirmationCoreAsync("gate:" + operationKey, operationKey, description);

    // RequestConfirmation 工具自己的会话级缓存；与权限闸门互不相通。
    internal Task<bool> ResolveRequestConfirmationAsync(string operationKey, string description)
        => ResolveConfirmationCoreAsync("request:" + operationKey, operationKey, description);

    private async Task<bool> ResolveConfirmationCoreAsync(
        string cacheKey, string operationKey, string description)
    {
        lock (_sessionAllowedOperationsLock)
        {
            if (_sessionAllowedOperations.Contains(cacheKey))
                return true;
        }

        var handler = EffectiveConfirmationHandler;
        if (handler is null)
            return false;

        var result = await handler(operationKey, description);
        if (result == AgentConfirmationResult.AllowAlways)
        {
            lock (_sessionAllowedOperationsLock)
                _sessionAllowedOperations.Add(cacheKey);
        }

        return result is AgentConfirmationResult.AllowOnce or AgentConfirmationResult.AllowAlways;
    }

    internal async Task RaiseToolCalledAsync(string toolName, string result, int callCount, AgentToolOutcome outcome)
    {
        var args = new AgentToolCallEventArgs(toolName, result, callCount, outcome);
        ToolCalled?.Invoke(this, args);
        if (_toolCallHandler is not null)
            await _toolCallHandler(args);
    }
}
