using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VeloxDev.Core.Test.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.Signals;

[TestClass]
public class EngineSignalContractTests
{
    private sealed class SignalProbeNode : ProbeNode, IEngineSignalHandler
    {
        public SignalProbeNode() : base("signal-probe")
        {
        }

        public Func<EngineSignalContext, EngineSignalResult>? OnSignal { get; set; }

        public override Task<EngineSignalResult> HandleEngineSignalAsync(
            EngineSignalContext context, CancellationToken cancellationToken)
            => Task.FromResult(OnSignal?.Invoke(context) ?? EngineSignalResult.NotHandled);
    }

    private sealed record TestObservation()
        : PipelineObservation(
            PipelineObservationKind.NodeStarted,
            EngineSignalPhase.Runtime,
            1,
            DateTimeOffset.UnixEpoch);

    private static EngineSignalContext Context(IEngineSignal signal, INodeComponent node)
        => new(signal, node, null, null, null, null, NoOpEngineSignalPublisher.Instance);

    [TestMethod]
    public async Task AsyncSignalResult_SyncValue_CompletesWithoutTask()
    {
        var result = await AsyncSignalResult<int>.From(7).CompleteAsync();

        Assert.IsTrue(result.Handled);
        Assert.AreEqual(7, result.Value);
    }

    [TestMethod]
    public async Task AsyncSignalResult_Task_IsAwaitedOnce()
    {
        var result = await AsyncSignalResult<int>.From(Task.FromResult(9)).CompleteAsync();

        Assert.IsTrue(result.Handled);
        Assert.AreEqual(9, result.Value);
    }

    [TestMethod]
    public async Task AsyncSignalResult_NotHandled_ReportsNotHandled()
    {
        var result = await AsyncSignalResult<int>.NotHandled.CompleteAsync();

        Assert.IsFalse(result.Handled);
        Assert.IsNull(result.Value);
    }

    [TestMethod]
    public async Task Port_DispatchesTypedResponse()
    {
        var node = new SignalProbeNode();
        var table = new RouteTable();
        node.OnSignal = _ => EngineSignalResult.Ok(table);
        var signal = new ProvideRouterContextSignal();

        var response = await DefaultEngineSignalPort.Instance.SendAsync(
            node, signal, Context(signal, node), CancellationToken.None);

        Assert.IsTrue(response.Handled);
        Assert.AreSame(table, response.Value);
    }

    [TestMethod]
    public async Task Port_NotHandled_IsNotAnError()
    {
        var node = new SignalProbeNode();
        var signal = new ProvideRouterContextSignal();

        var response = await DefaultEngineSignalPort.Instance.SendAsync(
            node, signal, Context(signal, node), CancellationToken.None);

        Assert.IsFalse(response.Handled);
        Assert.IsNull(response.Diagnostic);
    }

    [TestMethod]
    public async Task Port_WrongResponseType_ReportsProtocolViolation()
    {
        var node = new SignalProbeNode { OnSignal = _ => EngineSignalResult.Ok("wrong") };
        var signal = new ProvideRouterContextSignal();

        var response = await DefaultEngineSignalPort.Instance.SendAsync(
            node, signal, Context(signal, node), CancellationToken.None);

        Assert.IsFalse(response.Handled);
        Assert.IsNotNull(response.Diagnostic);
        Assert.AreEqual("SignalProtocolViolation", response.Diagnostic!.Code);
    }

    [TestMethod]
    public async Task Port_Observation_ReachesAddressedComponent()
    {
        PipelineObservation? seen = null;
        var node = new SignalProbeNode
        {
            OnSignal = context =>
            {
                seen = ((PipelineObservedSignal)context.Signal).Observation;
                return EngineSignalResult.Ok();
            },
        };
        var signal = new ProvideRouterContextSignal();
        var observation = new TestObservation();

        await DefaultEngineSignalPort.Instance.SendObservationAsync(
            node, observation, Context(signal, node), CancellationToken.None);

        Assert.AreSame(observation, seen);
    }
}