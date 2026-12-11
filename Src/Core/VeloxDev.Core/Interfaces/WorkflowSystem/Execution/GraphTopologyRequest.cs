using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Everything one topology build needs: where to start, how far to walk, how to resolve routes and which services to
/// expose while validating edges.
/// </summary>
/// <param name="Starts">The discovery roots. Multiple starts produce a multi-entry topology.</param>
/// <param name="Options">Build tuning values; <see langword="null"/> uses the defaults.</param>
/// <param name="RestrictTo">When set, nodes outside the set are neither discovered nor traversed.</param>
/// <param name="RouteKeyResolver">Overrides the compile-time route key query for this build.</param>
/// <param name="ConfigureContext">Called on every <see cref="CompileContext"/> before edge validation uses it.</param>
/// <param name="SignalPort">The signal port; <see langword="null"/> uses <see cref="DefaultEngineSignalPort.Instance"/>.</param>
/// <param name="Services">The compile-scoped services exposed through <see cref="CompileContext.Services"/>.</param>
public readonly record struct GraphTopologyRequest(
    IReadOnlyList<INodeComponent> Starts,
    GraphTopologyOptions Options,
    ISet<INodeComponent>? RestrictTo = null,
    Func<INodeComponent, Task<object?>>? RouteKeyResolver = null,
    Action<CompileContext>? ConfigureContext = null,
    IEngineSignalPort? SignalPort = null,
    IWorkflowServiceProvider? Services = null);
