using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using VeloxDev.AI.Safety;
using VeloxDev.MVVM;

namespace VeloxDev.AI.Configuration;

/// <summary>
/// The durable configuration of the Agent surface: permission groups/rules, language, budgets and tool
/// switches. Registered in the tree's graph scope so DI services can receive this same context object and UI
/// surfaces can mutate it; every mutation is persisted through <see cref="IAgentConfigStore"/>.
/// </summary>
public sealed partial class AgentConfigViewModel
{
    [VeloxProperty] private AgentPermissions permissions = AgentPermissionPolicy.DefaultPermissions;

    /// <summary>Rules matched before the permission groups decide a call.</summary>
    public ObservableCollection<AgentPermissionRule> PermissionRules { get; } = [];

    private AgentLanguages _promptLanguage = AgentLanguages.English;
    private AgentLanguages? _outputLanguage;
    private int? _maxToolCalls;
    private int _maxToolIterationsPerRequest = 128;
    private int? _maxReadToolCalls;
    private int? _maxWriteToolCalls;
    private int _maxToolResultChars = 64 * 1024;
    private int? _maxTokens;
    private bool _allowNodeExecution;

    private readonly object _collectionLock = new();
    private readonly HashSet<string> _allowedGenericCommands = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _disabledTools = new(StringComparer.OrdinalIgnoreCase);

    private readonly object _sync = new();
    private IAgentConfigStore? _store;
    private bool _suppressNotify;
    private int _loadState;

    /// <summary>Raised after a configuration value changes.</summary>
    public event EventHandler? Changed;

    public AgentConfigViewModel()
    {
        PermissionRules.CollectionChanged += OnPermissionRulesChanged;
    }

    /// <summary>Language used for framework/customer context and skill rendering.</summary>
    public AgentLanguages PromptLanguage
    {
        get => _promptLanguage;
        set => SetField(ref _promptLanguage, value, nameof(PromptLanguage));
    }

    /// <summary>Language the model should answer in; <see langword="null"/> leaves it unconstrained.</summary>
    public AgentLanguages? OutputLanguage
    {
        get => _outputLanguage;
        set => SetField(ref _outputLanguage, value, nameof(OutputLanguage));
    }

    /// <summary>Cap on total tool calls, or <see langword="null"/> for no cap.</summary>
    public int? MaxToolCalls
    {
        get => _maxToolCalls;
        set
        {
            if (value is < 0) throw new ArgumentOutOfRangeException(nameof(value));
            SetField(ref _maxToolCalls, value, nameof(MaxToolCalls));
        }
    }

    /// <summary>Maximum model-to-tool round trips inside one model request.</summary>
    public int MaxToolIterationsPerRequest
    {
        get => _maxToolIterationsPerRequest;
        set
        {
            if (value < 1) throw new ArgumentOutOfRangeException(nameof(value));
            SetField(ref _maxToolIterationsPerRequest, value, nameof(MaxToolIterationsPerRequest));
        }
    }

    /// <summary>Separate cap on read-only tool calls.</summary>
    public int? MaxReadToolCalls
    {
        get => _maxReadToolCalls;
        set
        {
            if (value is < 0) throw new ArgumentOutOfRangeException(nameof(value));
            SetField(ref _maxReadToolCalls, value, nameof(MaxReadToolCalls));
        }
    }

    /// <summary>Separate cap on mutation tool calls.</summary>
    public int? MaxWriteToolCalls
    {
        get => _maxWriteToolCalls;
        set
        {
            if (value is < 0) throw new ArgumentOutOfRangeException(nameof(value));
            SetField(ref _maxWriteToolCalls, value, nameof(MaxWriteToolCalls));
        }
    }

    /// <summary>Cap on one tool result's text; <c>0</c> disables the cap.</summary>
    public int MaxToolResultChars
    {
        get => _maxToolResultChars;
        set => SetField(ref _maxToolResultChars, Math.Max(0, value), nameof(MaxToolResultChars));
    }

    /// <summary>Cap on reported token spend, or <see langword="null"/> for no cap.</summary>
    public int? MaxTokens
    {
        get => _maxTokens;
        set => SetField(ref _maxTokens, value.HasValue ? Math.Max(1, value.Value) : null, nameof(MaxTokens));
    }

    /// <summary>Whether node business code may run.</summary>
    public bool AllowNodeExecution
    {
        get => _allowNodeExecution;
        set => SetField(ref _allowNodeExecution, value, nameof(AllowNodeExecution));
    }

    /// <summary>Normalized allowlisted generic command names.</summary>
    public IReadOnlyList<string> AllowedGenericCommands
    {
        get { lock (_collectionLock) return [.. _allowedGenericCommands]; }
    }

    /// <summary>Normalized names of tools switched off for this Agent.</summary>
    public IReadOnlyList<string> DisabledTools
    {
        get { lock (_collectionLock) return [.. _disabledTools]; }
    }

    /// <summary>Replaces the generic-command allowlist; names are normalized with the Command suffix.</summary>
    public void SetAllowedGenericCommands(IEnumerable<string>? commandNames)
    {
        var normalized = NormalizeCommands(commandNames);
        lock (_collectionLock)
        {
            if (_allowedGenericCommands.SetEquals(normalized)) return;
            _allowedGenericCommands.Clear();
            foreach (var name in normalized) _allowedGenericCommands.Add(name);
        }
        OnPropertyChanged(nameof(AllowedGenericCommands));
        OnMutated();
    }

    /// <summary>Adds names to the generic-command allowlist; names are normalized with the Command suffix.</summary>
    public void AddAllowedGenericCommands(IEnumerable<string>? commandNames)
    {
        var normalized = NormalizeCommands(commandNames);
        bool changed = false;
        lock (_collectionLock)
        {
            foreach (var name in normalized)
                if (_allowedGenericCommands.Add(name)) changed = true;
        }
        if (!changed) return;
        OnPropertyChanged(nameof(AllowedGenericCommands));
        OnMutated();
    }

    /// <summary>Whether <paramref name="commandName"/> is on the generic-command allowlist.</summary>
    public bool AllowsGenericCommand(string commandName)
    {
        var name = NormalizeCommand(commandName);
        lock (_collectionLock) return _allowedGenericCommands.Contains(name);
    }

    /// <summary>Whether the named tool is currently offered.</summary>
    public bool IsToolEnabled(string toolName)
    {
        if (string.IsNullOrWhiteSpace(toolName)) return true;
        lock (_collectionLock) return !_disabledTools.Contains(toolName);
    }

    /// <summary>Switches one tool on or off; returns whether the switch actually moved.</summary>
    public bool SetToolEnabled(string toolName, bool enabled = true)
    {
        if (string.IsNullOrWhiteSpace(toolName)) return false;
        bool changed;
        lock (_collectionLock)
            changed = enabled ? _disabledTools.Remove(toolName) : _disabledTools.Add(toolName);
        if (!changed) return false;
        OnPropertyChanged(nameof(DisabledTools));
        OnMutated();
        return true;
    }

    partial void OnPermissionsChanged(AgentPermissions oldValue, AgentPermissions newValue) => OnMutated();

    private void OnPermissionRulesChanged(object? sender, NotifyCollectionChangedEventArgs e) => OnMutated();

    private void SetField<T>(ref T field, T value, string name)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        OnPropertyChanged(name);
        OnMutated();
    }

    internal void AttachStore(IAgentConfigStore? store)
    {
        if (store is not null && _store is null) _store = store;
    }

    internal void EnsureLoaded(IAgentConfigStore? store)
    {
        if (Volatile.Read(ref _loadState) == 2) return;

        lock (_sync)
        {
            if (_loadState == 2) return;
            _loadState = 1;
            var effective = _store ?? store;
            _store ??= effective;
            if (effective is not null)
            {
                try
                {
                    var loaded = effective.Load();
                    if (loaded is not null) CopyFrom(loaded);
                }
                catch
                {
                    // A missing or malformed store is not a reason to refuse to load the Agent; keep defaults.
                }
            }

            Volatile.Write(ref _loadState, 2);
        }
    }

    internal AgentConfigViewModel Clone()
    {
        var clone = new AgentConfigViewModel();
        clone.CopyFrom(this);
        return clone;
    }

    private void CopyFrom(AgentConfigViewModel source)
    {
        _suppressNotify = true;
        try
        {
            permissions = source.permissions;
            PermissionRules.Clear();
            foreach (var rule in source.PermissionRules) PermissionRules.Add(rule);
            _promptLanguage = source._promptLanguage;
            _outputLanguage = source._outputLanguage;
            _maxToolCalls = source._maxToolCalls;
            _maxToolIterationsPerRequest = source._maxToolIterationsPerRequest;
            _maxReadToolCalls = source._maxReadToolCalls;
            _maxWriteToolCalls = source._maxWriteToolCalls;
            _maxToolResultChars = source._maxToolResultChars;
            _maxTokens = source._maxTokens;
            _allowNodeExecution = source._allowNodeExecution;
            lock (_collectionLock)
            {
                _allowedGenericCommands.Clear();
                foreach (var name in source.AllowedGenericCommands) _allowedGenericCommands.Add(name);
                _disabledTools.Clear();
                foreach (var name in source.DisabledTools) _disabledTools.Add(name);
            }
        }
        finally
        {
            _suppressNotify = false;
        }

        OnPropertyChanged(string.Empty);
    }

    private void OnMutated()
    {
        if (_suppressNotify) return;

        var store = _store;
        if (store is not null)
        {
            lock (_sync)
            {
                try { store.Save(this); }
                catch
                {
                    // Persistence is best-effort; an unwritable config path must not break a tool call.
                }
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static HashSet<string> NormalizeCommands(IEnumerable<string>? names)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (names is null) return result;
        foreach (var name in names)
        {
            if (string.IsNullOrWhiteSpace(name)) continue;
            result.Add(NormalizeCommand(name));
        }
        return result;
    }

    private static string NormalizeCommand(string commandName)
        => commandName.EndsWith("Command", StringComparison.OrdinalIgnoreCase)
            ? commandName
            : commandName + "Command";
}
