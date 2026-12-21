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
    // ── UI-thread marshalling ───────────────────────────────────────────────

    private readonly SynchronizationContext? _constructionContext = SynchronizationContext.Current;
    private SynchronizationContext? _uiContext;
    private bool _uiContextResolved;

    internal SynchronizationContext? UIContext
    {
        get
        {
            if (!_uiContextResolved)
            {
                _uiContextResolved = true;
                var provider = AgentServiceLookup.Get<IAgentSynchronizationContextProvider>(Tree);
                _uiContext = provider is not null
                    ? provider.GetContext()
                    : (Tree.GetHelper() as IWorkflowHostContext)?.HostContext ?? _constructionContext;
            }

            return _uiContext;
        }
        private set
        {
            _uiContext = value;
            _uiContextResolved = true;
        }
    }

    /// <summary>
    /// Overrides the context every tool call is marshalled onto. When this method is not called, the scope
    /// resolves it lazily: an <see cref="IAgentSynchronizationContextProvider"/> registered in the tree's graph
    /// scope wins; otherwise it uses the context the tree helper captured on installation, then the
    /// <see cref="SynchronizationContext.Current"/> captured when the scope was constructed. Workflow components
    /// are UI-bound (<c>ObservableCollection</c> + <c>INotifyPropertyChanged</c>), so mutations must run on the
    /// thread that owns the binding. Pass <see langword="null"/> to disable automatic capture explicitly and let
    /// tools run on whichever thread invokes them.
    /// </summary>
    public WorkflowAgentScope SetSynchronizationContext(SynchronizationContext? context)
    {
        UIContext = context;
        // Propagate to anything already attached: the order of SetSkills / SetMcps and this call is
        // the host's business, and a skill list left unbound would throw when a UI binds it.
        Skills?.SetSynchronizationContext(context);
        Mcp?.SetSynchronizationContext(context);
        SubAgents?.SetSynchronizationContext(context);
        return this;
    }

    // ── Compiled-run logging ────────────────────────────────────────────────

    /// <summary>
    /// Where a compiled run's log lines are diverted to, in addition to the session's own
    /// <see cref="VeloxDev.Core.WorkflowSystem.CompilerEx.IRuntimeContext.Logs"/>; <c>null</c> (the default) keeps
    /// them in memory only.
    /// </summary>
    /// <remarks>
    /// Carried on the scope because the session a chain run creates is a local inside the toolkit and never
    /// surfaces to the host — without this, only a host that drives <c>RuntimeEngine</c> itself could set a
    /// writer.
    /// </remarks>
    internal VeloxDev.Core.WorkflowSystem.CompilerEx.ILogWriter? LogWriter { get; private set; }

    /// <summary>
    /// Sends the compiled run's log lines to <paramref name="writer"/> as well as to the in-memory session log.
    /// </summary>
    /// <param name="writer">
    /// The sink, or <c>null</c> to go back to keeping lines in memory only. See
    /// <see cref="VeloxDev.Core.WorkflowSystem.CompilerEx.ILogWriter"/> for the threading contract — writes happen
    /// on the thread driving the run.
    /// </param>
    /// <remarks>
    /// This is the file-backed story: pair it with
    /// <see cref="VeloxDev.Core.WorkflowSystem.CompilerEx.TextWriterLogWriter.For"/> so a long session stops
    /// trading memory for history. Lines arrive in the order they happened, interleaved branches included.
    /// </remarks>
    public WorkflowAgentScope SetLogWriter(VeloxDev.Core.WorkflowSystem.CompilerEx.ILogWriter? writer)
    {
        LogWriter = writer;
        return this;
    }

    /// <summary>
    /// The file <see cref="LogWriter"/> appends to, when it was opened from one — <c>null</c> when the lines are
    /// memory-only or the writer was wrapped around a stream the host already owned.
    /// </summary>
    /// <remarks>
    /// The Agent reports this path back with a run's result. That is the whole of the file-log story from the
    /// model's side: with a path it can open the file with whatever file tool the host gave it, and without one
    /// the run's own <c>logs</c> are the record.
    /// </remarks>
    internal string? LogFilePath => (LogWriter as VeloxDev.Core.WorkflowSystem.CompilerEx.TextWriterLogWriter)?.Path;

    /// <summary>
    /// Where compiled runs write their place down, so one can be carried on from instead of started over.
    /// </summary>
    /// <remarks>
    /// <c>null</c> (the default) means the scope keeps its own in-memory store: a run still leaves a place, and
    /// <c>ContinueCompiledWorkflow</c> still works, but it dies with the process. Pair it with
    /// <c>FileCheckpointStore</c> when the place must outlive the session.
    /// </remarks>
    public VeloxDev.Core.WorkflowSystem.CompilerEx.IExecutionCheckpointStore? CheckpointStore { get; private set; }

    /// <summary>Sets where compiled runs write their place down.</summary>
    /// <param name="store">The store, or <c>null</c> to go back to this scope's own in-memory one.</param>
    public WorkflowAgentScope SetCheckpointStore(VeloxDev.Core.WorkflowSystem.CompilerEx.IExecutionCheckpointStore? store)
    {
        CheckpointStore = store;
        return this;
    }

    /// <summary>The store compiled runs use — the host's, or this scope's own.</summary>
    internal VeloxDev.Core.WorkflowSystem.CompilerEx.IExecutionCheckpointStore EffectiveCheckpointStore
        => CheckpointStore ??= new VeloxDev.Core.WorkflowSystem.CompilerEx.InMemoryCheckpointStore();

    /// <summary>
    /// A hook that configures the session a compiled run is about to use — the retry policy, the observer, the
    /// error sink, the compensator, the pause gate, the checkpoint store, the log writer.
    /// </summary>
    /// <remarks>
    /// The Agent's own runs build their session inside the toolkit, so without this a host could only configure
    /// the capabilities by driving <c>RuntimeEngine</c> itself. It runs <b>after</b> the scope's own settings and
    /// <b>before</b> the ones the tools need to work: a capability the host set is left alone (the Agent's pause
    /// gate and checkpoint store only fill in what is still <c>null</c>), and the failure records the Agent
    /// reports are collected alongside whatever sink the host installed.
    /// </remarks>
    public WorkflowAgentScope SetSessionConfiguration(Action<VeloxDev.Core.WorkflowSystem.CompilerEx.RuntimeContext> configure)
    {
        SessionConfiguration = configure;
        return this;
    }

    /// <summary>What <see cref="SetSessionConfiguration"/> registered, if anything.</summary>
    internal Action<VeloxDev.Core.WorkflowSystem.CompilerEx.RuntimeContext>? SessionConfiguration { get; private set; }

    private Func<AgentToolCallEventArgs, Task>? _toolCallHandler;

    /// <summary>
    /// Registers an asynchronous handler invoked after every Agent tool call.
    /// The handler receives an <see cref="AgentToolCallEventArgs"/> with the tool name,
    /// result, and cumulative call count. Replaces any previously registered handler.
    /// </summary>
    public WorkflowAgentScope SetToolCallCallback(Func<AgentToolCallEventArgs, Task> handler)
    {
        _toolCallHandler = handler;
        return this;
    }
}
