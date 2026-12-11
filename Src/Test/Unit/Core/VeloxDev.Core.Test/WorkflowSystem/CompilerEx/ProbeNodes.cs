using System.Collections.ObjectModel;
using System.ComponentModel;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;

#pragma warning disable VELOX_JSON_CTOR003 // 探针节点由测试构造，不经过归档

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx;

// ─────────────────────────────────────────────────────────────────────────────
// 探针基建:CompilerEx(编译器 → 运行时引擎)契约测试用。节点不挂树、不走 undo/Link,
// 只实现 Compiler/Engine 真正消费的东西 —— 槽连接拓扑 + Helper 的
// RuntimeValidateEdge/ReceiveAsync。信号处理器挂在 ProbeNodeBase 上；ProbeNode 只记录
// 编译身份通知的副本,PlainNode 不记录,用来钉住「引擎不依赖节点提供编译状态」。
// 每个节点记录自己每次被驱动的调用(ProbeCall),供断言"驱动顺序/每 pass 数据/重定向跳段"。
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>Record of one ReceiveAsync drive: the driven node, the runtime pass attempt, the node input received, and the phase.</summary>
internal readonly record struct ProbeCall(ProbeNodeBase Node, int Attempt, NodeInput Input, bool Compiled);

/// <summary>No-op IVeloxCommand: countable, with an optional Execute hook (models ReceiveCommand dispatch).</summary>
internal sealed class TestCommand : IVeloxCommand
{
    public event EventHandler? CanExecuteChanged;
    public event CommandEventHandler? Created;
    public event CommandEventHandler? Started;
    public event CommandEventHandler? Completed;
    public event CommandEventHandler? Canceled;
    public event CommandEventHandler? Failed;
    public event CommandEventHandler? Exited;
    public event CommandEventHandler? Enqueued;
    public event CommandEventHandler? Dequeued;

    private readonly Action<object?>? _onExecute;
    public int ExecuteCount { get; private set; }

    public TestCommand(Action<object?>? onExecute = null) => _onExecute = onExecute;

    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter)
    {
        ExecuteCount++;
        _onExecute?.Invoke(parameter);
    }
    public void Lock() { }
    public void Unlock() { }
    public void Notify() { }
    public void Clear() { }
    public void Interrupt() { }
    public void Continue() { }
    public void ChangeSemaphore(int semaphore) { }
    public Task ExecuteAsync(object? parameter) => Task.CompletedTask;
    public Task LockAsync() => Task.CompletedTask;
    public Task UnlockAsync() => Task.CompletedTask;
    public Task ClearAsync() => Task.CompletedTask;
    public Task InterruptAsync() => Task.CompletedTask;
    public Task ContinueAsync() => Task.CompletedTask;
    public Task ChangeSemaphoreAsync(int semaphore) => Task.CompletedTask;
}

/// <summary>Minimal ISlotComponent: a data carrier whose Targets/Sources/Parent can be wired directly.</summary>
internal sealed class TestSlot : ISlotComponent
{
    public ObservableCollection<ISlotComponent> Targets { get; set; } = [];
    public ObservableCollection<ISlotComponent> Sources { get; set; } = [];
    public INodeComponent? Parent { get; set; }
    public SlotChannel Channel { get; set; } = SlotChannel.OneBoth;
    public SlotState State { get; set; } = SlotState.StandBy;
    public Anchor Anchor { get; set; } = new(double.NaN, double.NaN, 0);

    public IVeloxCommand SetChannelCommand { get; } = new TestCommand();
    public IVeloxCommand SendConnectionCommand { get; } = new TestCommand();
    public IVeloxCommand ReceiveConnectionCommand { get; } = new TestCommand();
    public IVeloxCommand DeleteCommand { get; } = new TestCommand();
    public IVeloxCommand CloseCommand { get; } = new TestCommand();

    public event PropertyChangingEventHandler? PropertyChanging;
    public event PropertyChangedEventHandler? PropertyChanged;
    public void InitializeWorkflow() { }
    public void OnPropertyChanging(string p) => PropertyChanging?.Invoke(this, new PropertyChangingEventArgs(p));
    public void OnPropertyChanged(string p) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
    public ISlotHelper GetHelper() => throw new NotSupportedException();
    public void SetHelper(ISlotHelper helper) { }
}

/// <summary>
/// Node helper used by the engine/compiler: logs each ReceiveAsync into the node's Calls, then hands over to the
/// injected Handler. ValidateEdge passes by default; the node's AccessGate can reject individual edges (pruned at
/// compile time).
/// </summary>
internal class ProbeHelper : NodeHelper<ProbeNodeBase>
{
    public override Task<object?> ReceiveAsync(ITaskContext context, CancellationToken ct)
    {
        var owner = Component;
        if (owner is null) return Task.FromResult<object?>(null);

        // 记录发生在任何 await 之前：载荷是「驱动那一刻」的值，这也是并行下断言分支各自载荷的依据。
        var call = new ProbeCall(
            owner,
            Attempt: context is IRuntimeContext rc ? rc.Attempt : 0,
            Input: context.Input,
            Compiled: context is IRuntimeContext);
        owner.Calls.Add(call);
        owner.ReceivedContexts.Add(context);

        // AsyncHandler 用于需要「真的挂起」的测试(证明扇出分支重叠);没有它就是原来的同步 Handler。
        if (owner.AsyncHandler is { } asyncHandler) return asyncHandler(context, ct);

        // 节点的业务逻辑;抛出异常由引擎按重定向语义接管(DriveAsync 先记 Error 再抛)。
        return Task.FromResult(owner.Handler?.Invoke(context, ct));
    }

}

/// <summary>
/// The part of a probe node the compiler and engine actually consume: slots, a helper, and call recording. It
/// implements none of the optional notification contracts — <see cref="ProbeNode"/> adds those, and
/// <see cref="PlainNode"/> deliberately does not.
/// </summary>
internal abstract class ProbeNodeBase : INodeComponent, IEngineSignalHandler
{
    private readonly ProbeHelper _helper;

    /// <summary>Task contexts received through ReceiveAsync, in drive order.</summary>
    public List<ITaskContext> ReceivedContexts { get; } = new(1);

    /// <summary>Drive records (runtime ReceiveAsync only; compile-time ValidateEdge is not recorded).</summary>
    public List<ProbeCall> Calls { get; } = new(1);

    /// <summary>Node business logic: input context → return value (the engine threads it to the next drive).</summary>
    public Func<ITaskContext, CancellationToken, object?>? Handler { get; set; }

    /// <summary>
    /// Awaitable variant of <see cref="Handler"/>, for tests that need the drive to actually suspend — proving a
    /// fan-out's branches are in flight at the same time needs a node that yields. Takes precedence when set.
    /// </summary>
    public Func<ITaskContext, CancellationToken, Task<object?>>? AsyncHandler { get; set; }

    /// <summary>Edge validation gate; returning false treats the edge as unconnected.</summary>
    public Func<IAccessContext, bool>? AccessGate { get; set; }

    /// <summary>Deliveries received via ReceiveCommand (edge broadcast / manual Run); the chain-level engine must not trigger these.</summary>
    public List<ITaskContext> ReceivedDeliveries { get; } = [];

    public INodeHelper HelperInstance => _helper;

    public string Name { get; }

    public ITreeComponent? Parent { get; set; }
    public Anchor Anchor { get; set; } = new();
    public Size Size { get; set; } = new();
    public ObservableCollection<ISlotComponent> Slots { get; set; } = [];

    /// <summary>Input slot (receiver side).</summary>
    public TestSlot Input { get; }

    /// <summary>Output slot (sender side).</summary>
    public TestSlot Output { get; }

    public IVeloxCommand MoveCommand { get; } = new TestCommand();
    public IVeloxCommand SetAnchorCommand { get; } = new TestCommand();
    public IVeloxCommand SetSizeCommand { get; } = new TestCommand();
    public IVeloxCommand CreateSlotCommand { get; } = new TestCommand();
    public IVeloxCommand DeleteCommand { get; } = new TestCommand();
    public IVeloxCommand ReceiveCommand { get; }
    public IVeloxCommand BroadcastCommand { get; } = new TestCommand();
    public IVeloxCommand ReverseBroadcastCommand { get; } = new TestCommand();
    public IVeloxCommand CloseCommand { get; } = new TestCommand();

    protected ProbeNodeBase(string? name = null, ProbeHelper? helper = null)
    {
        Name = name ?? $"n{NextId()}";
        _helper = helper ?? new ProbeHelper();

        Input = new TestSlot { Parent = this };
        Output = new TestSlot { Parent = this };
        Slots.Add(Input);
        Slots.Add(Output);

        ReceiveCommand = new TestCommand(p =>
        {
            if (p is ITaskContext ctx) ReceivedDeliveries.Add(ctx);
        });

        _helper.Install(this);
    }

    // ── IWorkflowComponent 基础设施 ──
    public event PropertyChangingEventHandler? PropertyChanging;
    public event PropertyChangedEventHandler? PropertyChanged;
    public void InitializeWorkflow() { }
    public void OnPropertyChanging(string p) => PropertyChanging?.Invoke(this, new PropertyChangingEventArgs(p));
    public void OnPropertyChanged(string p) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
    public INodeHelper GetHelper() => _helper;
    public void SetHelper(INodeHelper helper) { }

    // ── IEngineSignalHandler / 编译通知 ──

    /// <summary>设置后在 NodeCompiled 观察到达时抛出，钉住「观察失败不影响编译」。</summary>
    public Action<ICompileContext>? CompileAttachGate { get; set; }

    /// <summary>编译身份通知的副本；引擎从不回读它。</summary>
    public ICompileContext? CompileContext { get; private set; }

    /// <summary>模拟旧的通知入口，测试用它改写节点上的副本。</summary>
    public void AttachCompileTimeContext(ICompileContext context)
    {
        CompileAttachGate?.Invoke(context);
        CompileContext = context;
    }

    public virtual async Task<EngineSignalResult> HandleEngineSignalAsync(
        EngineSignalContext context, CancellationToken ct)
    {
        switch (context.Signal)
        {
            case PipelineObservedSignal observed
                when observed.Observation.Kind == PipelineObservationKind.NodeCompiled:
                AttachCompileTimeContext(observed.Observation.Compile!);
                return EngineSignalResult.Ok();

            case ReceiveSignal receive:
                return EngineSignalResult.Ok(
                    await _helper.ReceiveAsync(receive.Context, ct).ConfigureAwait(false));

            case CompileValidateEdgeSignal:
            case RuntimeValidateEdgeSignal:
                return EngineSignalResult.Ok(
                    context.Access is { } access && AccessGate is { } gate ? gate(access) : true);

            default:
                return EngineSignalResult.NotHandled;
        }
    }

    public override string ToString() => Name;

    private static int _id;
    private static int NextId() => Interlocked.Increment(ref _id);
}

/// <summary>
/// Probe node that records the compile-identity notification copy. Handler defaults to null (ReceiveAsync
/// returns null); tests inject per-node behavior through Handler/AccessGate.
/// </summary>
internal class ProbeNode : ProbeNodeBase
{
    public ProbeNode(string? name = null, ProbeHelper? helper = null) : base(name, helper) { }
}

/// <summary>
/// Probe node that does not record the compile-identity notification. Used to pin that compile identity,
/// join aggregation and redirect skipping work without the node carrying any compiler state.
/// </summary>
internal sealed class PlainNode : ProbeNodeBase
{
    public PlainNode(string? name = null, ProbeHelper? helper = null) : base(name, helper) { }
}

// 自己实现 ICompensator 并记录每次调用的节点。
internal class CompensableNode : ProbeNode, ICompensator
{
    public CompensableNode(string? name = null, ProbeHelper? helper = null) : base(name, helper) { }

    // 按调用顺序记录的每次补偿。
    public List<CompensationContext> Compensations { get; } = [];

    // 可选行为；抛异常就是调用方看到的补偿失败。
    public Func<CompensationContext, CancellationToken, Task>? OnCompensate { get; set; }

    public async Task CompensateAsync(CompensationContext context, CancellationToken cancellationToken)
    {
        Compensations.Add(context);
        if (OnCompensate is { } handler) await handler(context, cancellationToken).ConfigureAwait(false);
    }
}

// helper 实现 ICompensator、组件不实现。
internal class CompensableHelper : ProbeHelper, ICompensator
{
    public List<CompensationContext> Compensations { get; } = [];

    public Func<CompensationContext, CancellationToken, Task>? OnCompensate { get; set; }

    public async Task CompensateAsync(CompensationContext context, CancellationToken cancellationToken)
    {
        Compensations.Add(context);
        if (OnCompensate is { } handler) await handler(context, cancellationToken).ConfigureAwait(false);
    }
}

// helper 是补偿器的节点：组件优先的解析必须落到 helper 上。
internal sealed class HelperCompensableNode : ProbeNodeBase
{
    public HelperCompensableNode(string? name, CompensableHelper helper) : base(name, helper) { }
}

// 测试可覆盖每个自由模式入口、并统计调用次数的 helper。
internal class FreeModeProbeHelper : ProbeHelper
{
    public Func<ISlotComponent, ISlotComponent, object?, CancellationToken, Task<bool?>>? OnValidateEdge { get; set; }
    public Func<IRuntimeContext, CancellationToken, Task<INodeComponent?>>? OnResolveRedirect { get; set; }
    public Func<CancellationToken, Task<RouteTable?>>? OnRouteTable { get; set; }
    public Func<object?, CancellationToken, Task<object?>>? OnRouteKey { get; set; }
    public JoinPolicyKind? JoinPolicy { get; set; }
    public LoopPolicyOptions? LoopPolicy { get; set; }

    public int ValidateEdgeCalls { get; set; }
    public int ResolveRedirectCalls { get; set; }
    public int RouteTableCalls { get; set; }
    public int RouteKeyCalls { get; set; }
    public int JoinPolicyCalls { get; set; }
    public int LoopPolicyCalls { get; set; }
    public int ObservationCalls { get; set; }

    public override Task<bool?> ValidateEdgeAsync(
        ISlotComponent sender, ISlotComponent receiver, object? value, CancellationToken ct)
    {
        ValidateEdgeCalls++;
        return OnValidateEdge is { } handler ? handler(sender, receiver, value, ct) : base.ValidateEdgeAsync(sender, receiver, value, ct);
    }

    public override Task<INodeComponent?> ResolveRedirectAsync(IRuntimeContext context, CancellationToken ct)
    {
        ResolveRedirectCalls++;
        return OnResolveRedirect is { } handler ? handler(context, ct) : base.ResolveRedirectAsync(context, ct);
    }

    public override Task<RouteTable?> GetRouteTableAsync(CancellationToken ct)
    {
        RouteTableCalls++;
        return OnRouteTable is { } handler ? handler(ct) : base.GetRouteTableAsync(ct);
    }

    public override Task<object?> ResolveRouteKeyAsync(object? payload, CancellationToken ct)
    {
        RouteKeyCalls++;
        return OnRouteKey is { } handler ? handler(payload, ct) : base.ResolveRouteKeyAsync(payload, ct);
    }

    public override JoinPolicyKind? GetJoinPolicy()
    {
        JoinPolicyCalls++;
        return JoinPolicy;
    }

    public override LoopPolicyOptions? GetLoopPolicy()
    {
        LoopPolicyCalls++;
        return LoopPolicy;
    }

    public override Task OnPipelineObservedAsync(PipelineObservation observation, CancellationToken ct)
    {
        ObservationCalls++;
        return Task.CompletedTask;
    }
}

// 组件 handler 全部拒绝的探针节点，于是答案只能来自 helper 的自由模式入口。
internal sealed class FreeModeNode : ProbeNode
{
    public FreeModeNode(string? name, FreeModeProbeHelper helper) : base(name, helper) { }

    public override Task<EngineSignalResult> HandleEngineSignalAsync(
        EngineSignalContext context, CancellationToken ct)
        => Task.FromResult(EngineSignalResult.NotHandled);
}

/// <summary>
/// Router node: answers the router signals. Static mode exposes only the currently selected branch at compile time;
/// Dynamic exposes all branches, ResolveRouteKey(null) returns null (undecidable at compile time) and the key is
/// decided at runtime by Selection.
/// </summary>
internal sealed class RouterNode : ProbeNode
{
    public RouterCompileMode CompileMode { get; set; } = RouterCompileMode.Dynamic;

    /// <summary>Currently selected route key (locked at compile time under Static; effective at runtime under Dynamic).</summary>
    public object? Selection { get; set; }

    /// <summary>Full branch table: key → downstream node list (empty list = terminal).</summary>
    public Dictionary<object, IReadOnlyList<ProbeNodeBase>> RouteTable { get; } = new();

    public RouterNode(string? name = null) : base(name) { }

    // 整个替换掉解析，用于 Selection 表达不了的情形：运行期抛异常的宿主钩子。
    // 要在编译之后再设 —— 编译期也会解析一次（payload 为 null）。
    public Func<object?, Task<object?>>? ResolveOverride { get; set; }

    public Task<object?> ResolveRouteKey(object? payload)
    {
        if (ResolveOverride is { } resolve) return resolve(payload);
        // Dynamic + 编译期 payload(null) → 不可编译判定;Static 恒返回当前选中。
        if (CompileMode == RouterCompileMode.Dynamic && payload is null)
            return Task.FromResult<object?>(null);
        return Task.FromResult(Selection);
    }

    public Task<IReadOnlyDictionary<object, IReadOnlyList<INodeComponent>>> GetRouteTable()
    {
        IReadOnlyDictionary<object, IReadOnlyList<INodeComponent>> result;
        if (CompileMode == RouterCompileMode.Static && Selection is not null && RouteTable.ContainsKey(Selection))
        {
            // Static:编译产物只有当前选中分支一条路。
            result = new Dictionary<object, IReadOnlyList<INodeComponent>>
            {
                [Selection] = RouteTable[Selection].Cast<INodeComponent>().ToList(),
            };
        }
        else
        {
            // Dynamic:全部分支存活。
            result = RouteTable.ToDictionary(
                kv => kv.Key,
                kv => (IReadOnlyList<INodeComponent>)kv.Value.Cast<INodeComponent>().ToList());
        }
        return Task.FromResult(result);
    }

    public override async Task<EngineSignalResult> HandleEngineSignalAsync(
        EngineSignalContext context, CancellationToken ct)
    {
        switch (context.Signal)
        {
            case ProvideRouterContextSignal:
            {
                var source = await GetRouteTable().ConfigureAwait(false);
                var table = new RouteTable();
                foreach (var entry in source) table[entry.Key] = entry.Value;
                return EngineSignalResult.Ok(table);
            }

            case CompileResolveRouteKeySignal compile:
                return EngineSignalResult.Ok(
                    await ResolveRouteKey(compile.Payload).ConfigureAwait(false));

            case RuntimeResolveRouteKeySignal runtime:
                // 运行期键由 Selection 决定；payload(null) 是节点输出为空，不代表「编译期不可判定」。
                if (ResolveOverride is { } runtimeOverride)
                    return EngineSignalResult.Ok(await runtimeOverride(runtime.Payload).ConfigureAwait(false));
                return EngineSignalResult.Ok<object?>(Selection);

            default:
                return await base.HandleEngineSignalAsync(context, ct).ConfigureAwait(false);
        }
    }
}

/// <summary>
/// Redirectable node: answers the ResolveRedirect signal. Returning an upstream node re-runs the whole graph from
/// it, returning null continues.
/// </summary>
internal class RedirectableNode : ProbeNode
{
    /// <summary>Redirect decision: given the runtime context, returns the upstream target node (null = continue).</summary>
    public Func<IRuntimeContext, INodeComponent?>? Resolve { get; set; }

    // 设了就抛这个异常，而不是给出任何决定。
    public Exception? ResolveThrows { get; set; }

    public RedirectableNode(string? name = null) : base(name) { }

    public override Task<EngineSignalResult> HandleEngineSignalAsync(
        EngineSignalContext context, CancellationToken ct)
    {
        if (context.Signal is not ResolveRedirectSignal)
            return base.HandleEngineSignalAsync(context, ct);

        if (ResolveThrows is { } error) throw error;
        var target = Resolve?.Invoke((IRuntimeContext)context.Runtime!);
        return Task.FromResult(EngineSignalResult.Ok(target));
    }
}
