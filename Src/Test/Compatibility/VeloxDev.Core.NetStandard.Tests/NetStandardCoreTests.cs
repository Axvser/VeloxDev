using System.Numerics;
using System.Reflection;
using System.Runtime.Versioning;
using VeloxDev.Core.Test.WorkflowSystem.CompilerEx;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.MVVM;
using VeloxDev.Serialization;
using VeloxDev.TransitionSystem.Abstractions;

namespace VeloxDev.Core.NetStandard.Tests;

/// <summary>
/// What the netstandard2.0 build of VeloxDev.Core actually does when loaded on a modern runtime.
/// </summary>
/// <remarks>
/// The rest of the suite runs the net10.0 asset even from a net10.0 test project. This project binds the
/// netstandard2.0 asset explicitly, so the <c>#if NETSTANDARD2_0</c> branches are the ones under test.
/// </remarks>
[TestClass]
public sealed class NetStandardCoreTests
{
    /// <summary>Gets the per-test output sink.</summary>
    public TestContext TestContext { get; set; } = null!;

    /// <summary>The loaded Core assembly must be the netstandard2.0 asset, not the net10.0 one.</summary>
    [TestMethod]
    public void TheTestHost_LoadsTheNetStandardAsset()
    {
        var assembly = typeof(VeloxCommand).Assembly;
        var framework = assembly.GetCustomAttribute<TargetFrameworkAttribute>()?.FrameworkName;

        StringAssert.Contains(framework ?? string.Empty, "NETStandard", $"Core was loaded as {framework}");
        StringAssert.Contains(framework ?? string.Empty, "v2.0", $"Core was loaded as {framework}");
        TestContext.WriteLine($"{assembly.Location} [{framework}]");
    }

    /// <summary>The command runs and reports its exit on the netstandard2.0 asset.</summary>
    [TestMethod]
    public async Task VeloxCommand_ExecutesAndRaisesExit()
    {
        var exited = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var command = new VeloxCommand(() => { });
        command.Exited += _ => exited.TrySetResult(true);

        await command.ExecuteAsync(null);
        await exited.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.IsTrue(command.CanExecute(null));
    }

    /// <summary>The ValueTask command factory is compiled out on netstandard2.0.</summary>
    [TestMethod]
    public void NetStandard_OmitsTheValueTaskCommandFactory()
    {
        var method = typeof(VeloxCommand).GetMethod(
            "CreateTaskOnlyWithValueTaskParameter", BindingFlags.Public | BindingFlags.Static);

        Assert.IsNull(method, "netstandard2.0 does not expose the ValueTask command factory");
    }

    /// <summary>A two-node probe graph compiles against the netstandard2.0 asset.</summary>
    [TestMethod]
    public void WorkflowChain_Compiles()
    {
        var first = new ProbeNode("first") { Handler = (_, _) => "A" };
        var second = new ProbeNode("second") { Handler = (_, _) => "B" };
        ProbeGraph.Wire(first, second);

        var graph = ProbeGraph.Compile(first);

        Assert.IsNotNull(graph);
        Assert.IsTrue(graph.Plan is { Nodes.Count: > 0 });
    }

    /// <summary>The archive serializer and the checkpoint reader/writer work on netstandard2.0.</summary>
    [TestMethod]
    public void ExecutionCheckpoint_RoundTrips()
    {
        var checkpoint = new ExecutionCheckpoint
        {
            Attempt = 2,
            Outputs = new Dictionary<string, object?> { ["n1"] = "A" },
            Shape = ["n1"],
        };

        var json = VeloxJsonSerializer.Serialize(checkpoint);
        var restored = VeloxJsonSerializer.Deserialize<ExecutionCheckpoint>(json);

        Assert.IsNotNull(restored);
        Assert.AreEqual(2, restored.Attempt);
        Assert.AreEqual("A", restored.Outputs["n1"]);
    }

    /// <summary>The numerics samplers are compiled out on netstandard2.0, while the primitive ones remain.</summary>
    [TestMethod]
    public void NetStandard_OmitsTheNumericsSamplers()
    {
        Assert.IsTrue(InterpolatorCore.TryGetInterpolator(typeof(double), out _));
        Assert.IsFalse(
            InterpolatorCore.TryGetInterpolator(typeof(Vector2), out _),
            "Vector2Sampler is compiled only for the modern targets");
    }
}
