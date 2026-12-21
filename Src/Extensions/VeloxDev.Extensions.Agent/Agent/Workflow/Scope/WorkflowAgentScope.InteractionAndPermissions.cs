using VeloxDev.AI.Configuration;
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
    /// The scope's permission policy: granted permission set, rules and an optional judge.
    /// Immutable and swapped as a whole; read per call.
    /// </summary>
    private volatile AgentPermissionPolicy _permission = AgentPermissionPolicy.For(AgentPermissionPolicy.DefaultPermissions);
    private AgentPermissions _grantedPermissions = AgentPermissionPolicy.DefaultPermissions;
    private AgentPermissions? _restrictedPermissions;
    private readonly object _configLock = new();
    private AgentConfigViewModel? _config;
    private bool _scopedPermissionJudgeResolved;
    private IAgentPermissionJudge? _scopedPermissionJudge;

    /// <summary>The durable permission configuration shared through the tree's graph scope.</summary>
    public AgentConfigViewModel Config => EnsureConfig();

    /// <summary>Resolves the DI configuration VM and store for a tree, loading existing config once.</summary>
    public static AgentConfigViewModel ResolveConfiguration(ITreeComponent tree)
        => AgentConfigResolver.Resolve(tree);

    internal AgentConfigViewModel EnsureConfig()
    {
        var existing = _config;
        if (existing is not null) return existing;

        lock (_configLock)
        {
            if (_config is not null) return _config;
            var config = AgentConfigResolver.Resolve(Tree);
            ApplyConfig(config, clearRestriction: false);
            config.Changed += OnConfigChanged;
            _config = config;
            return config;
        }
    }

    internal void InheritConfigurationFrom(WorkflowAgentScope parent)
    {
        var clone = parent.EnsureConfig().Clone();
        lock (_configLock)
        {
            if (_config is not null) _config.Changed -= OnConfigChanged;
            _config = clone;
            clone.Changed += OnConfigChanged;
            ApplyConfig(clone, clearRestriction: false);
        }
    }

    private void ApplyConfig(AgentConfigViewModel config, bool clearRestriction)
    {
        if (clearRestriction) _restrictedPermissions = null;
        _grantedPermissions = config.Permissions;
        var effective = _restrictedPermissions ?? _grantedPermissions;
        _permission = AgentPermissionPolicy.For(effective).SetRules(config.PermissionRules);
        Skills?.SetPromptLanguage(config.PromptLanguage);
    }

    private void OnConfigChanged(object? sender, EventArgs e)
    {
        lock (_configLock)
        {
            if (_config is null) return;
            ApplyConfig(_config, clearRestriction: true);
        }
        BumpVersion();
    }

    internal void ResetConfiguration()
    {
        lock (_configLock)
        {
            if (_config is not null)
                _config.Changed -= OnConfigChanged;
            _config = null;
            _scopedPermissionJudgeResolved = false;
            _scopedPermissionJudge = null;
        }
    }

    /// <summary>The host-granted permission set, before any Agent self-restriction.</summary>
    public AgentPermissions GrantedPermissions => _grantedPermissions;

    /// <summary>The permission set currently in force (host grant narrowed by any active restriction).</summary>
    public AgentPermissions Permissions => EffectivePermission.Permissions;

    /// <summary>Whether the Agent currently runs under a self-imposed restriction.</summary>
    public bool IsPermissionRestricted => _restrictedPermissions.HasValue;

    /// <summary>Snapshot of host grant, effective permissions and restriction state.</summary>
    internal (AgentPermissions Granted, AgentPermissions Effective, bool Restricted) PermissionSnapshot
        => (_grantedPermissions, EffectivePermission.Permissions, _restrictedPermissions.HasValue);

    /// <summary>The policy in force. Never null.</summary>
    public AgentPermissionPolicy PermissionPolicy => EffectivePermission;

    private AgentPermissionPolicy EffectivePermission
    {
        get
        {
            EnsureConfig();

            var policy = _permission;
            if (policy.Judge is not null) return policy;
            if (!_scopedPermissionJudgeResolved)
            {
                _scopedPermissionJudge = AgentServiceLookup.Get<IAgentPermissionJudge>(Tree);
                _scopedPermissionJudgeResolved = true;
            }

            return _scopedPermissionJudge is null ? policy : policy.SetJudge(_scopedPermissionJudge.Judge);
        }
    }

    /// <summary>Whether all bits of <paramref name="required"/> are currently granted.</summary>
    public bool HasPermission(AgentPermissions required) => EffectivePermission.HasPermission(required);

    /// <summary>
    /// Narrows the effective permissions to a subset of the current set. The target must keep
    /// <see cref="AgentPermissions.Configure"/> so the Agent can restore itself, and must not add bits.
    /// </summary>
    internal bool TryRestrictPermissions(AgentPermissions target, out string error)
    {
        error = string.Empty;
        var current = EffectivePermission.Permissions;
        if (target == AgentPermissions.None)
        {
            error = "RestrictPermissions requires at least one permission bit; None is reserved for hidden policy.";
            return false;
        }
        if ((target & ~current) != 0)
        {
            error = $"Cannot widen permissions: '{target & ~current}' is not granted by the current set '{current}'.";
            return false;
        }
        if ((target & AgentPermissions.Configure) == 0)
        {
            error = "RestrictPermissions must keep 'Configure' so the Agent can restore its permissions.";
            return false;
        }

        _restrictedPermissions = target;
        _permission = _permission.SetPermissions(target);
        BumpVersion();
        return true;
    }

    /// <summary>Restores the host-granted permission set after <see cref="TryRestrictPermissions"/>.</summary>
    internal bool TryRestorePermissions(out string error)
    {
        error = string.Empty;
        if (_restrictedPermissions is null)
        {
            error = "This session is not restricted; there is nothing to restore.";
            return false;
        }

        _restrictedPermissions = null;
        _permission = _permission.SetPermissions(_grantedPermissions);
        BumpVersion();
        return true;
    }

    /// <summary>
    /// The refusal a call gets when the policy denies it. It names the rule or missing permission bit so the
    /// model and user can act on it.
    /// </summary>
    internal string DescribePermissionRefusal(ToolInvocation invocation)
    {
        var policy = EffectivePermission;
        var rule = policy.Rules.FirstOrDefault(
            r => r.Decision == PermissionDecision.Deny && r.Matches(invocation));
        if (rule is not null)
            return $"'{invocation.Name}' was refused by a host deny rule ('{rule.Pattern}'). "
                + "The call did not run. Tell the user which rule blocked it — the host can remove it.";

        return $"'{invocation.Name}' requires permission '{invocation.RequiredPermissions}', "
            + $"which the current permission set ('{policy.Permissions}') does not grant. "
            + "The call did not run. Do not retry it and do not look for another tool that makes the same change. "
            + $"If the user wants this done, tell them to grant '{invocation.RequiredPermissions}' to the session.";
    }

    /// <summary>
    /// Evaluates one framework-native tool call against the same policy and returns the permission error, if any.
    /// </summary>
    internal async ValueTask<AgentToolError?> CheckPermissionAsync(
        ToolInvocation invocation, CancellationToken cancellationToken)
    {
        var policy = EffectivePermission;
        var decision = policy.Evaluate(invocation);
        if (decision == PermissionDecision.Deny)
            return new AgentToolError(AgentToolErrorCodes.NotAllowed, DescribePermissionRefusal(invocation));
        if (decision == PermissionDecision.Allow) return null;

        var description = $"The Agent wants to call the tool '{invocation.Name}'. Required permission: {invocation.RequiredPermissions}.";
        var allowed = await ResolveConfirmationAsync(invocation.Name, description).ConfigureAwait(false);
        return allowed
            ? null
            : new AgentToolError(
                AgentToolErrorCodes.NotApproved,
                $"'{invocation.Name}' was not approved by the user. The call did not run.");
    }

    /// <summary>
    /// Registers an asynchronous handler for the <c>RequestSelection</c> tool.
    /// The handler receives an <see cref="AgentSelectionEventArgs"/> describing the prompt and options,
    /// and must set <see cref="AgentSelectionEventArgs.SelectedOption"/> (single-select),
    /// <see cref="AgentSelectionEventArgs.SelectedOptions"/> (multi-select), and/or
    /// <see cref="AgentSelectionEventArgs.FreeTextResponse"/> before completing.
    /// When <c>null</c>, the <c>RequestSelection</c> tool is not registered.
    /// </summary>
    public WorkflowAgentScope SetSelectionHandler(Func<AgentSelectionEventArgs, Task> handler)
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
    public WorkflowAgentScope SetSelectionHandler(IAgentSelectionHandler handler)
        => SetSelectionHandler((handler ?? throw new ArgumentNullException(nameof(handler))).HandleAsync);

    /// <summary>
    /// Registers an asynchronous handler for the <c>RequestConfirmation</c> tool.
    /// The handler receives an <see cref="AgentConfirmationEventArgs"/> describing the operation,
    /// and must set <see cref="AgentConfirmationEventArgs.Result"/> before completing.
    /// When <c>null</c>, the <c>RequestConfirmation</c> tool is not registered.
    /// </summary>
    public WorkflowAgentScope SetConfirmationHandler(Func<AgentConfirmationEventArgs, Task> handler)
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
    public WorkflowAgentScope SetConfirmationHandler(IAgentConfirmationHandler handler)
        => SetConfirmationHandler((handler ?? throw new ArgumentNullException(nameof(handler))).HandleAsync);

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

    internal Task<bool> ResolveConfirmationAsync(string operationKey, string description)
        => ResolveConfirmationCoreAsync(operationKey, description);

    internal Task<bool> ResolveRequestConfirmationAsync(string operationKey, string description)
        => ResolveConfirmationCoreAsync(operationKey, description);

    private async Task<bool> ResolveConfirmationCoreAsync(string operationKey, string description)
    {
        var handler = EffectiveConfirmationHandler;
        if (handler is null)
            return false;

        var result = await AsyncTasks.EnqueueInteractionAsync(
            _ => handler(operationKey, description), CancellationToken.None).ConfigureAwait(false);
        return result == AgentConfirmationResult.AllowOnce;
    }

    internal Task<AgentSelectionResult?> InvokeSelectionAsync(
        Func<string, string[], string, bool, Task<AgentSelectionResult?>> handler,
        string prompt, string[] options, string freeTextPrompt, bool allowMultiSelect)
        => AsyncTasks.EnqueueInteractionAsync(
            _ => handler(prompt, options, freeTextPrompt, allowMultiSelect), CancellationToken.None);

    internal async Task RaiseToolCalledAsync(string toolName, string result, int callCount, AgentToolOutcome outcome)
    {
        var args = new AgentToolCallEventArgs(toolName, result, callCount, outcome);
        ToolCalled?.Invoke(this, args);
        if (_toolCallHandler is not null)
            await _toolCallHandler(args);
    }
}
