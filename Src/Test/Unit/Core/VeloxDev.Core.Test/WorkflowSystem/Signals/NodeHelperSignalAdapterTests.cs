using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.Signals;

/// <summary>
/// The framework adapter contract: the component handler wins, then <see cref="NodeHelperSignalAdapter"/> forwards
/// the same signal to the helper's free-mode entry. A helper never implements <see cref="IEngineSignalHandler"/>.
/// </summary>
[TestClass]
public class NodeHelperSignalAdapterTests
{
    // ── 夹具 ─────────────────────────────────────────────────────────────

    private class NodeShell : INodeComponent
    {
        private readonly INodeHelper? _helper;

        public NodeShell(INodeHelper? helper) => _helper = helper;

        public ITreeComponent? Parent { get; set; }
        public Anchor Anchor { get; set; } = new();
        public Size Size { get; set; } = new();
        public ObservableCollection<ISlotComponent> Slots { get; set; } = [];

        public IVeloxCommand MoveCommand { get; } = new StubCommand();
        public IVeloxCommand SetAnchorCommand { get; } = new StubCommand();
        public IVeloxCommand SetSizeCommand { get; } = new StubCommand();
        public IVeloxCommand CreateSlotCommand { get; } = new StubCommand();
        public IVeloxCommand DeleteCommand { get; } = new StubCommand();
        public IVeloxCommand ReceiveCommand { get; } = new StubCommand();
        public IVeloxCommand BroadcastCommand { get; } = new StubCommand();
        public IVeloxCommand ReverseBroadcastCommand { get; } = new StubCommand();
        public IVeloxCommand CloseCommand { get; } = new StubCommand();

        public event PropertyChangingEventHandler? PropertyChanging;
        public event PropertyChangedEventHandler? PropertyChanged;
        public void InitializeWorkflow() { }
        public void OnPropertyChanging(string p) => PropertyChanging?.Invoke(this, new PropertyChangingEventArgs(p));
        public void OnPropertyChanged(string p) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
        public INodeHelper GetHelper() => _helper!;
        public void SetHelper(INodeHelper helper) { }
    }

    private sealed class HelperOnlyNode(INodeHelper helper) : NodeShell(helper);

    private sealed class HandlerNode(INodeHelper? helper) : NodeShell(helper), IEngineSignalHandler
    {
        public Func<EngineSignalContext, EngineSignalResult>? OnSignal { get; set; }
        public int SignalCalls { get; private set; }

        public Task<EngineSignalResult> HandleEngineSignalAsync(
            EngineSignalContext context, CancellationToken cancellationToken)
        {
            SignalCalls++;
            return Task.FromResult(OnSignal?.Invoke(context) ?? EngineSignalResult.NotHandled);
        }
    }

    // 只实现 INodeHelper：没有 free-mode 接口，适配器只能转发 Receive。
    private class PlainHelper : INodeHelper
    {
        public Func<ITaskContext, CancellationToken, Task<object?>>? OnReceive { get; set; }
        public object? ReceiveResult { get; set; }
        public int ReceiveAsyncCalls { get; private set; }

        public event EventHandler<ISlotComponent>? SlotAdded;
        public event EventHandler<ISlotComponent>? SlotRemoved;

        public void Install(INodeComponent node) { }
        public void Uninstall(INodeComponent node) { }
        public void CreateSlot(ISlotComponent slot) { }
        public void Move(Offset offset) { }
        public void SetAnchor(Anchor newValue) { }
        public void SetSize(Size newValue) { }
        public void Delete() { }
        public void Closing() { }
        public Task CloseAsync() => Task.CompletedTask;
        public void Closed() { }
        public Task BroadcastAsync(object? parameter, CancellationToken ct) => Task.CompletedTask;
        public Task ReverseBroadcastAsync(object? parameter, CancellationToken ct) => Task.CompletedTask;

        public Task<object?> ReceiveAsync(ITaskContext context, CancellationToken ct)
        {
            ReceiveAsyncCalls++;
            return OnReceive is { } receive ? receive(context, ct) : Task.FromResult(ReceiveResult);
        }
    }

    // 直接实现 INodeHelper + INodeFreeMode：DI / 自定义 helper 的形态，不经过 NodeHelper。
    private class FreeModeHelper : PlainHelper, INodeFreeMode
    {
        public Func<ISlotComponent, ISlotComponent, object?, Task<bool?>>? OnValidateEdge { get; set; }
        public Func<IRuntimeContext, Task<INodeComponent?>>? OnResolveRedirect { get; set; }
        public Func<Task<RouteTable?>>? OnGetRouteTable { get; set; }
        public Func<object?, Task<object?>>? OnResolveRouteKey { get; set; }
        public Func<PipelineObservation, Task>? OnObserved { get; set; }
        public JoinPolicyKind? JoinPolicy { get; set; }
        public LoopPolicyOptions? LoopPolicy { get; set; }

        public int ValidateEdgeCalls { get; private set; }
        public int ResolveRedirectCalls { get; private set; }
        public int RouteTableCalls { get; private set; }
        public int RouteKeyCalls { get; private set; }
        public int JoinPolicyCalls { get; private set; }
        public int LoopPolicyCalls { get; private set; }
        public int ObservedCalls { get; private set; }
        public object? LastRouteKeyPayload { get; private set; }

        public Task<bool?> ValidateEdgeAsync(
            ISlotComponent sender, ISlotComponent receiver, object? value, CancellationToken ct)
        {
            ValidateEdgeCalls++;
            return OnValidateEdge is { } validate
                ? validate(sender, receiver, value)
                : Task.FromResult<bool?>(null);
        }

        public Task<INodeComponent?> ResolveRedirectAsync(IRuntimeContext context, CancellationToken ct)
        {
            ResolveRedirectCalls++;
            return OnResolveRedirect is { } redirect
                ? redirect(context)
                : Task.FromResult<INodeComponent?>(null);
        }

        public Task<RouteTable?> GetRouteTableAsync(CancellationToken ct)
        {
            RouteTableCalls++;
            return OnGetRouteTable is { } table ? table() : Task.FromResult<RouteTable?>(null);
        }

        public Task<object?> ResolveRouteKeyAsync(object? payload, CancellationToken ct)
        {
            RouteKeyCalls++;
            LastRouteKeyPayload = payload;
            return OnResolveRouteKey is { } key ? key(payload) : Task.FromResult<object?>(null);
        }

        public JoinPolicyKind? GetJoinPolicy()
        {
            JoinPolicyCalls++;
            return JoinPolicy;
        }

        public LoopPolicyOptions? GetLoopPolicy()
        {
            LoopPolicyCalls++;
            return LoopPolicy;
        }

        public Task OnPipelineObservedAsync(PipelineObservation observation, CancellationToken ct)
        {
            ObservedCalls++;
            return OnObserved is { } observed ? observed(observation) : Task.CompletedTask;
        }
    }

    // 同时实现了 IEngineSignalHandler 的 helper：框架适配器是唯一入口，这个实现不得被调用。
    private sealed class LegacyHandlerHelper : FreeModeHelper, IEngineSignalHandler
    {
        public int HandlerCalls { get; private set; }

        public Task<EngineSignalResult> HandleEngineSignalAsync(
            EngineSignalContext context, CancellationToken cancellationToken)
        {
            HandlerCalls++;
            return Task.FromResult(EngineSignalResult.Ok<object?>("legacy"));
        }
    }

    // 直接回一个带诊断的 Receive 响应，模拟类型违约；正常 handler 产生不了这个组合。
    private sealed class ViolatingReceivePort : IEngineSignalPort
    {
        public Task<EngineSignalResponse<TResult>> SendAsync<TResult>(
            INodeComponent node,
            IEngineSignal<TResult> signal,
            EngineSignalContext context,
            CancellationToken cancellationToken)
            => Task.FromResult(new EngineSignalResponse<TResult>(
                false,
                default,
                new WorkflowDiagnostic(
                    WorkflowDiagnosticLevel.Error,
                    "SignalProtocolViolation",
                    "the Receive handler claimed the signal with the wrong type",
                    node,
                    signal.Kind)));

        public Task SendObservationAsync(
            INodeComponent node,
            PipelineObservation observation,
            EngineSignalContext context,
            CancellationToken cancellationToken)
            => Task.CompletedTask;
    }

    private sealed record TestObservation()
        : PipelineObservation(
            PipelineObservationKind.NodeStarted,
            EngineSignalPhase.Runtime,
            1,
            DateTimeOffset.UnixEpoch);

    private static EngineSignalContext Context(IEngineSignal signal, INodeComponent node)
        => new(signal, node, null, null, null, null, NoOpEngineSignalPublisher.Instance);

    private static RuntimeContext Runtime() => new();

    private static Task<EngineSignalResponse<TResult>> Send<TResult>(
        INodeComponent node, IEngineSignal<TResult> signal)
        => DefaultEngineSignalPort.Instance.SendAsync(
            node, signal, Context(signal, node), CancellationToken.None);

    // ── 优先级：组件 > 适配器 ────────────────────────────────────────────

    [TestMethod]
    public async Task SignalPort_ComponentWins_OverHelperAdapter()
    {
        var table = new RouteTable();
        var helper = new FreeModeHelper
        {
            OnGetRouteTable = () => Task.FromResult<RouteTable?>(new RouteTable()),
        };
        var node = new HandlerNode(helper) { OnSignal = _ => EngineSignalResult.Ok(table) };

        var response = await Send(node, new ProvideRouterContextSignal());

        Assert.IsTrue(response.Handled);
        Assert.AreSame(table, response.Value);
        Assert.AreEqual(0, helper.RouteTableCalls, "a handled component signal never reaches the adapter");
    }

    [TestMethod]
    public async Task SignalPort_ComponentHandledNull_StopsFallback()
    {
        var helper = new FreeModeHelper
        {
            OnGetRouteTable = () => Task.FromResult<RouteTable?>(new RouteTable()),
        };
        var node = new HandlerNode(helper) { OnSignal = _ => EngineSignalResult.Ok<RouteTable?>(null) };

        var response = await Send(node, new ProvideRouterContextSignal());

        Assert.IsTrue(response.Handled, "a handled null is still an answer");
        Assert.IsNull(response.Value);
        Assert.AreEqual(0, helper.RouteTableCalls);
    }

    [TestMethod]
    public async Task SignalPort_ComponentDeclines_FallsThroughToAdapter()
    {
        var table = new RouteTable();
        var helper = new FreeModeHelper { OnGetRouteTable = () => Task.FromResult<RouteTable?>(table) };
        var node = new HandlerNode(helper) { OnSignal = _ => EngineSignalResult.NotHandled };

        var response = await Send(node, new ProvideRouterContextSignal());

        Assert.IsTrue(response.Handled);
        Assert.AreSame(table, response.Value);
        Assert.AreEqual(1, node.SignalCalls);
        Assert.AreEqual(1, helper.RouteTableCalls);
    }

    [TestMethod]
    public async Task SignalPort_NonHandlerComponent_UsesAdapter()
    {
        var table = new RouteTable();
        var helper = new FreeModeHelper { OnGetRouteTable = () => Task.FromResult<RouteTable?>(table) };
        var node = new HelperOnlyNode(helper);

        var response = await Send(node, new ProvideRouterContextSignal());

        Assert.IsTrue(response.Handled);
        Assert.AreSame(table, response.Value);
        Assert.AreEqual(1, helper.RouteTableCalls);
    }

    [TestMethod]
    public async Task SignalPort_NeitherHandles_ReturnsNotHandled()
    {
        var node = new HelperOnlyNode(new PlainHelper());

        var response = await Send(node, new ProvideRouterContextSignal());

        Assert.IsFalse(response.Handled);
        Assert.IsNull(response.Diagnostic, "a decline is not a protocol violation");
    }

    [TestMethod]
    public async Task SignalPort_ComponentProtocolViolation_IsTerminal_AndAdapterNotConsulted()
    {
        var helper = new FreeModeHelper { OnGetRouteTable = () => Task.FromResult<RouteTable?>(new RouteTable()) };
        var node = new HandlerNode(helper) { OnSignal = _ => EngineSignalResult.Ok("wrong") };

        var response = await Send(node, new ProvideRouterContextSignal());

        Assert.IsFalse(response.Handled);
        Assert.IsNotNull(response.Diagnostic);
        Assert.AreEqual("SignalProtocolViolation", response.Diagnostic!.Code);
        Assert.AreSame(node, response.Diagnostic.Node);
        Assert.AreEqual(0, helper.RouteTableCalls, "a protocol violation never falls through");
    }

    [TestMethod]
    public async Task SignalPort_ResolutionIsOneLookup_AdapterCalledOnce()
    {
        var helper = new FreeModeHelper { OnGetRouteTable = () => Task.FromResult<RouteTable?>(null) };
        var node = new HandlerNode(helper) { OnSignal = _ => EngineSignalResult.NotHandled };

        await Send(node, new ProvideRouterContextSignal());

        Assert.AreEqual(1, node.SignalCalls, "resolution is one ordered lookup, not a retry loop");
        Assert.AreEqual(1, helper.RouteTableCalls);
    }

    // ── base helper：默认空值 = NotHandled，Receive 仍转发 ────────────────

    [TestMethod]
    public async Task Adapter_BaseHelper_ReceiveForwardsToReceiveAsync()
    {
        var helper = new NodeHelper();
        var node = new HelperOnlyNode(helper);

        var response = await Send(node, new ReceiveSignal(Runtime()));

        Assert.IsTrue(response.Handled, "a Receive is a completed drive even when the helper returns null");
        Assert.IsNull(response.Value);
    }

    [TestMethod]
    public async Task Adapter_BaseHelper_DefaultFreeModeEntriesAreNotHandled()
    {
        var node = new HelperOnlyNode(new NodeHelper());
        var slot = new StubSlot();

        Assert.IsFalse((await Send(node, new CompileValidateEdgeSignal(slot, slot))).Handled);
        Assert.IsFalse((await Send(node, new RuntimeValidateEdgeSignal(slot, slot))).Handled);
        Assert.IsFalse((await Send(node, new ResolveRedirectSignal(Runtime()))).Handled);
        Assert.IsFalse((await Send(node, new ProvideRouterContextSignal())).Handled);
        Assert.IsFalse((await Send(node, new CompileResolveRouteKeySignal(null))).Handled);
        Assert.IsFalse((await Send(node, new RuntimeResolveRouteKeySignal("payload"))).Handled);
        Assert.IsFalse((await Send(node, new ProvideJoinPolicySignal())).Handled);
        Assert.IsFalse((await Send(node, new ProvideLoopPolicySignal())).Handled);
    }

    // ── 只实现 INodeHelper 的自定义 helper ──────────────────────────────

    [TestMethod]
    public async Task Adapter_PlainCustomHelper_ForwardsReceive()
    {
        var helper = new PlainHelper { ReceiveResult = "from-plain" };
        var node = new HelperOnlyNode(helper);

        var response = await Send(node, new ReceiveSignal(Runtime()));

        Assert.IsTrue(response.Handled);
        Assert.AreEqual("from-plain", response.Value);
        Assert.AreEqual(1, helper.ReceiveAsyncCalls);
    }

    [TestMethod]
    public async Task Adapter_PlainCustomHelper_OtherSignalsUseEngineDefaults()
    {
        var helper = new PlainHelper();
        var node = new HelperOnlyNode(helper);
        var slot = new StubSlot();

        Assert.IsFalse((await Send(node, new CompileValidateEdgeSignal(slot, slot))).Handled);
        Assert.IsFalse((await Send(node, new RuntimeValidateEdgeSignal(slot, slot))).Handled);
        Assert.IsFalse((await Send(node, new ResolveRedirectSignal(Runtime()))).Handled);
        Assert.IsFalse((await Send(node, new ProvideRouterContextSignal())).Handled);
        Assert.IsFalse((await Send(node, new ProvideJoinPolicySignal())).Handled);
        Assert.IsFalse((await Send(node, new ProvideLoopPolicySignal())).Handled);
        Assert.AreEqual(0, helper.ReceiveAsyncCalls, "no other signal may drive the node");
    }

    // ── INodeFreeMode 自定义 helper：每个共享信号都转发 ──────────────────

    [TestMethod]
    public async Task Adapter_FreeModeHelper_CompileValidateEdgeForwards()
    {
        ISlotComponent? seenSender = null;
        ISlotComponent? seenReceiver = null;
        var helper = new FreeModeHelper
        {
            OnValidateEdge = (sender, receiver, _) =>
            {
                seenSender = sender;
                seenReceiver = receiver;
                return Task.FromResult<bool?>(false);
            },
        };
        var node = new HelperOnlyNode(helper);
        var sender = new StubSlot();
        var receiver = new StubSlot();

        var response = await Send(node, new CompileValidateEdgeSignal(sender, receiver));

        Assert.IsTrue(response.Handled);
        Assert.IsFalse(response.Value);
        Assert.AreSame(sender, seenSender);
        Assert.AreSame(receiver, seenReceiver);
        Assert.AreEqual(1, helper.ValidateEdgeCalls);
    }

    [TestMethod]
    public async Task Adapter_FreeModeHelper_RuntimeValidateEdgeForwards()
    {
        object? seenValue = null;
        var helper = new FreeModeHelper
        {
            OnValidateEdge = (_, _, value) =>
            {
                seenValue = value;
                return Task.FromResult<bool?>(true);
            },
        };
        var node = new HelperOnlyNode(helper);
        var slot = new StubSlot();

        var response = await Send(node, new RuntimeValidateEdgeSignal(slot, slot, "payload"));

        Assert.IsTrue(response.Handled);
        Assert.IsTrue(response.Value);
        Assert.AreEqual("payload", seenValue);
        Assert.AreEqual(1, helper.ValidateEdgeCalls);
    }

    [TestMethod]
    public async Task Adapter_FreeModeHelper_ResolveRedirectForwards()
    {
        var target = new HelperOnlyNode(new PlainHelper());
        var helper = new FreeModeHelper
        {
            OnResolveRedirect = _ => Task.FromResult<INodeComponent?>(target),
        };
        var node = new HelperOnlyNode(helper);
        var runtime = Runtime();

        var response = await Send(node, new ResolveRedirectSignal(runtime));

        Assert.IsTrue(response.Handled);
        Assert.AreSame(target, response.Value);
        Assert.AreEqual(1, helper.ResolveRedirectCalls);
    }

    [TestMethod]
    public async Task Adapter_FreeModeHelper_ProvideRouterContextForwards()
    {
        var table = new RouteTable();
        var helper = new FreeModeHelper { OnGetRouteTable = () => Task.FromResult<RouteTable?>(table) };
        var node = new HelperOnlyNode(helper);

        var response = await Send(node, new ProvideRouterContextSignal());

        Assert.IsTrue(response.Handled);
        Assert.AreSame(table, response.Value);
        Assert.AreEqual(1, helper.RouteTableCalls);
    }

    [TestMethod]
    public async Task Adapter_FreeModeHelper_CompileRouteKeyForwards()
    {
        var helper = new FreeModeHelper { OnResolveRouteKey = payload => Task.FromResult(payload) };
        var node = new HelperOnlyNode(helper);

        var response = await Send(node, new CompileResolveRouteKeySignal("compile"));

        Assert.IsTrue(response.Handled);
        Assert.AreEqual("compile", response.Value);
        Assert.AreEqual("compile", helper.LastRouteKeyPayload);
        Assert.AreEqual(1, helper.RouteKeyCalls);
    }

    [TestMethod]
    public async Task Adapter_FreeModeHelper_RuntimeRouteKeyForwards()
    {
        var helper = new FreeModeHelper { OnResolveRouteKey = _ => Task.FromResult<object?>("runtime-key") };
        var node = new HelperOnlyNode(helper);

        var response = await Send(node, new RuntimeResolveRouteKeySignal("runtime-payload"));

        Assert.IsTrue(response.Handled);
        Assert.AreEqual("runtime-key", response.Value);
        Assert.AreEqual("runtime-payload", helper.LastRouteKeyPayload);
        Assert.AreEqual(1, helper.RouteKeyCalls);
    }

    [TestMethod]
    public async Task Adapter_FreeModeHelper_JoinPolicyForwards()
    {
        var helper = new FreeModeHelper { JoinPolicy = JoinPolicyKind.WaitAny };
        var node = new HelperOnlyNode(helper);

        var response = await Send(node, new ProvideJoinPolicySignal());

        Assert.IsTrue(response.Handled);
        Assert.AreEqual(JoinPolicyKind.WaitAny, response.Value);
        Assert.AreEqual(1, helper.JoinPolicyCalls);
    }

    [TestMethod]
    public async Task Adapter_FreeModeHelper_LoopPolicyForwards()
    {
        var options = new LoopPolicyOptions(MaxIterations: 7);
        var helper = new FreeModeHelper { LoopPolicy = options };
        var node = new HelperOnlyNode(helper);

        var response = await Send(node, new ProvideLoopPolicySignal());

        Assert.IsTrue(response.Handled);
        Assert.AreSame(options, response.Value);
        Assert.AreEqual(1, helper.LoopPolicyCalls);
    }

    [TestMethod]
    public async Task Adapter_FreeModeHelper_NullAnswerRemainsNotHandled()
    {
        var helper = new FreeModeHelper { OnGetRouteTable = () => Task.FromResult<RouteTable?>(null) };
        var node = new HelperOnlyNode(helper);

        var response = await Send(node, new ProvideRouterContextSignal());

        Assert.IsFalse(response.Handled, "null means no opinion, not a handled empty answer");
        Assert.IsNull(response.Diagnostic);
    }

    [TestMethod]
    public async Task Adapter_FreeModeHelper_ObservationHookReceives()
    {
        PipelineObservation? seen = null;
        var helper = new FreeModeHelper
        {
            OnObserved = observation =>
            {
                seen = observation;
                return Task.CompletedTask;
            },
        };
        var node = new HelperOnlyNode(helper);
        var observation = new TestObservation();
        var signal = new ProvideRouterContextSignal();

        await DefaultEngineSignalPort.Instance.SendObservationAsync(
            node, observation, Context(signal, node), CancellationToken.None);

        Assert.AreSame(observation, seen);
        Assert.AreEqual(1, helper.ObservedCalls);
    }

    [TestMethod]
    public async Task Adapter_DiStyleHelper_IsSharedAcrossNodesWithoutReResolutionLoss()
    {
        var helper = new FreeModeHelper
        {
            ReceiveResult = "di-result",
            OnGetRouteTable = () => Task.FromResult<RouteTable?>(new RouteTable()),
        };
        var first = new HelperOnlyNode(helper);
        var second = new HelperOnlyNode(helper);

        var firstReceive = await Send(first, new ReceiveSignal(Runtime()));
        var secondReceive = await Send(second, new ReceiveSignal(Runtime()));
        var router = await Send(first, new ProvideRouterContextSignal());

        Assert.AreEqual("di-result", firstReceive.Value);
        Assert.AreEqual("di-result", secondReceive.Value);
        Assert.AreEqual(2, helper.ReceiveAsyncCalls);
        Assert.IsTrue(router.Handled);
        Assert.AreEqual(1, helper.RouteTableCalls);
    }

    [TestMethod]
    public async Task Adapter_LegacyHelperHandler_IsNotUsed()
    {
        var helper = new LegacyHandlerHelper
        {
            OnGetRouteTable = () => Task.FromResult<RouteTable?>(new RouteTable()),
        };
        var node = new HelperOnlyNode(helper);

        var response = await Send(node, new ProvideRouterContextSignal());

        Assert.IsTrue(response.Handled);
        Assert.AreEqual(0, helper.HandlerCalls, "the framework adapter is the only helper path");
        Assert.AreEqual(1, helper.RouteTableCalls);
    }

    // ── driver：唯一驱动与终态 ───────────────────────────────────────────

    [TestMethod]
    public async Task Receive_ComponentHandlerHandles_HelperReceiveAsyncIsNotCalled()
    {
        var helper = new PlainHelper { ReceiveResult = "from-helper" };
        var node = new HandlerNode(helper)
        {
            OnSignal = _ => EngineSignalResult.Ok<object?>("from-component"),
        };

        var result = await DefaultNodeDriver.Instance.DriveAsync(
            node, null, Runtime(), plan: null, CancellationToken.None);

        Assert.AreEqual("from-component", result.Value);
        Assert.IsNull(result.Error);
        Assert.AreEqual(0, helper.ReceiveAsyncCalls);
    }

    [TestMethod]
    public async Task Receive_PlainHelperForwardsThroughAdapterExactlyOnce()
    {
        var helper = new PlainHelper { ReceiveResult = "from-plain-helper" };
        var node = new HelperOnlyNode(helper);

        var result = await DefaultNodeDriver.Instance.DriveAsync(
            node, null, Runtime(), plan: null, CancellationToken.None);

        Assert.AreEqual("from-plain-helper", result.Value);
        Assert.IsNull(result.Error);
        Assert.AreEqual(1, helper.ReceiveAsyncCalls, "the port owns dispatch; the driver never calls the helper");
    }

    [TestMethod]
    public async Task Receive_NoHelper_ReturnsNull()
    {
        var node = new NodeShell(helper: null);

        var result = await DefaultNodeDriver.Instance.DriveAsync(
            node, null, Runtime(), plan: null, CancellationToken.None);

        Assert.IsNull(result.Value);
        Assert.IsNull(result.Error);
    }

    [TestMethod]
    public async Task Receive_ProtocolViolation_IsANodeFailure()
    {
        var helper = new PlainHelper { ReceiveResult = "from-helper" };
        var node = new HandlerNode(helper);
        var context = Runtime();
        context.SignalPort = new ViolatingReceivePort();

        var result = await DefaultNodeDriver.Instance.DriveAsync(
            node, null, context, plan: null, CancellationToken.None);

        Assert.IsNull(result.Value);
        Assert.IsInstanceOfType<InvalidOperationException>(result.Error);
        Assert.AreEqual(ExecutionReportLevel.Error, result.ReportedLevel);
        Assert.AreEqual(0, helper.ReceiveAsyncCalls, "a protocol violation is terminal, not a fallback trigger");
    }

    // ── 观察归属 ────────────────────────────────────────────────────────

    [TestMethod]
    public async Task Observation_ComponentClaimsIt_HelperHookDoesNotSeeIt()
    {
        PipelineObservation? seen = null;
        var helper = new FreeModeHelper();
        var node = new HandlerNode(helper)
        {
            OnSignal = signalContext =>
            {
                seen = ((PipelineObservedSignal)signalContext.Signal).Observation;
                return EngineSignalResult.Ok();
            },
        };
        var observation = new TestObservation();
        var signal = new ProvideRouterContextSignal();

        await DefaultEngineSignalPort.Instance.SendObservationAsync(
            node, observation, Context(signal, node), CancellationToken.None);

        Assert.AreSame(observation, seen);
        Assert.AreEqual(0, helper.ObservedCalls, "a component that claims the observation owns it");
    }

    [TestMethod]
    public async Task Observation_ComponentDeclines_HelperHookReceives()
    {
        PipelineObservation? seen = null;
        var helper = new FreeModeHelper
        {
            OnObserved = observation =>
            {
                seen = observation;
                return Task.CompletedTask;
            },
        };
        var node = new HandlerNode(helper) { OnSignal = _ => EngineSignalResult.NotHandled };
        var observation = new TestObservation();
        var signal = new ProvideRouterContextSignal();

        await DefaultEngineSignalPort.Instance.SendObservationAsync(
            node, observation, Context(signal, node), CancellationToken.None);

        Assert.AreSame(observation, seen);
        Assert.AreEqual(1, helper.ObservedCalls);
    }
}
