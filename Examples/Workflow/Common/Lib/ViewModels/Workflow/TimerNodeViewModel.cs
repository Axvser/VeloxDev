using Demo.ViewModels.Workflow.Helper;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;

namespace Demo.ViewModels;

/// <summary>
/// Timer node: acts as a data source that emits the current timestamp each run, and fans out to every
/// downstream target through a single route key ("tick") — the plan compiler emits the conditional
/// fan-out edges, and the executor drives the ready branches concurrently, joining their outputs downstream.
/// </summary>
[WorkflowBuilder.Node(workSemaphore: 1)]
[DefaultSize(200, 140)]
public partial class TimerNodeViewModel : ICompileContextSnapshot
{
    public TimerNodeViewModel() => InitializeWorkflow();

    [VeloxProperty] public partial SlotViewModel InputSlot { get; set; }

    [VeloxProperty] public partial SlotViewModel OutputSlot { get; set; }

    [VeloxProperty] private string title = "Timer";

    [VeloxProperty] private int intervalMilliseconds = 1000;

    [VeloxProperty] private string lastTick = "-";

    public bool HasInputSlot => _inputSlot is not null;
    public bool HasOutputSlot => _outputSlot is not null;

    /// <summary>Compile-time identity injected by the compiler; null when the node is not in the plan.</summary>
    public ICompileContext? CompileContext { get; private set; }

    public bool IsCompileStopped => CompileContext is null;

    partial void OnNodeCompiled(PipelineObservation observation)
    {
        CompileContext = observation.Compile;
        var context = observation.Compile!;
        LastExecutionOrder = context.Order + 1;
        OnPropertyChanged(nameof(CompileContext));
        OnPropertyChanged(nameof(IsCompileStopped));
        OnPropertyChanged(nameof(HasExecutionOrder));
        OnPropertyChanged(nameof(ExecutionOrderText));
    }

    partial void OnProvideRouterContext(
        EngineSignalContext signalContext,
        CancellationToken cancellationToken,
        ref AsyncSignalResult<RouteTable?> result)
        => result = AsyncSignalResult<RouteTable?>.From(GetRouteTableSignalAsync());

    partial void OnCompileResolveRouteKey(
        EngineSignalContext signalContext,
        CancellationToken cancellationToken,
        ref AsyncSignalResult<object?> result)
        => result = AsyncSignalResult<object?>.From("tick");

    partial void OnRuntimeResolveRouteKey(
        EngineSignalContext signalContext,
        CancellationToken cancellationToken,
        ref AsyncSignalResult<object?> result)
        => result = AsyncSignalResult<object?>.From("tick");

    private async Task<RouteTable?> GetRouteTableSignalAsync()
    {
        var source = await GetRouteTable().ConfigureAwait(false);
        var table = new RouteTable();
        foreach (var entry in source) table[entry.Key] = entry.Value;
        return table;
    }

    // Execution sequence number (hand-written; the generator does not cover this yet)
    private int lastExecutionOrder;
    public int LastExecutionOrder
    {
        get => lastExecutionOrder;
        set
        {
            if (lastExecutionOrder == value) return;
            lastExecutionOrder = value;
            OnPropertyChanged(nameof(LastExecutionOrder));
            OnPropertyChanged(nameof(HasExecutionOrder));
            OnPropertyChanged(nameof(ExecutionOrderText));
        }
    }
    public bool HasExecutionOrder => LastExecutionOrder > 0 || IsCompileStopped;
    public string ExecutionOrderText => IsCompileStopped ? "⊘" : LastExecutionOrder > 0 ? $"#{LastExecutionOrder}" : "-";

    /// <summary>Single route key fan-out: the key is always "tick", so the compiler marks every downstream edge with the same route key and the executor drives the selected branches concurrently.</summary>
    /// <inheritdoc/>
    public Task<object?> ResolveRouteKey(object? payload) => Task.FromResult<object?>("tick");

    /// <summary>Route table: one branch "tick" carrying every downstream target of <see cref="OutputSlot"/> (empty list = terminal).</summary>
    /// <inheritdoc/>
    public Task<IReadOnlyDictionary<object, IReadOnlyList<INodeComponent>>> GetRouteTable()
    {
        var targets = OutputSlot?.Targets;
        var list = new List<INodeComponent>();
        if (targets is not null)
            foreach (var t in targets)
                if (t.Parent is INodeComponent parent && !list.Contains(parent))
                    list.Add(parent);
        return Task.FromResult<IReadOnlyDictionary<object, IReadOnlyList<INodeComponent>>>(
            new Dictionary<object, IReadOnlyList<INodeComponent>> { ["tick"] = list.AsReadOnly() });
    }
}
