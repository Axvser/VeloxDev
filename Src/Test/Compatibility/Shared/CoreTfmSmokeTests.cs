using System.Numerics;
using System.Reflection;
using System.Runtime.Versioning;
using VeloxDev.Core.Test.WorkflowSystem.CompilerEx;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.MVVM;
using VeloxDev.Serialization;
using VeloxDev.TransitionSystem.Abstractions;

namespace VeloxDev.Core.Tfm.Tests;

#if NET5_ASSET
internal static class Expected
{
    public const string Framework = ".NETCoreApp,Version=v5.0";
}
#elif NETCOREAPP30_ASSET
internal static class Expected
{
    public const string Framework = ".NETCoreApp,Version=v3.0";
}
#else
#error The project must define NET5_ASSET or NETCOREAPP30_ASSET.
#endif

/// <summary>What a legacy Core asset actually does when its matching assembly is loaded on a modern runtime.</summary>
[TestClass]
public sealed class CoreTfmSmokeTests
{
    /// <summary>Gets the per-test output sink.</summary>
    public TestContext TestContext { get; set; } = null!;

    /// <summary>The loaded Core assembly must be the asset this project was created for.</summary>
    [TestMethod]
    public void TheTestHost_LoadsTheExpectedAsset()
    {
        var assembly = typeof(VeloxCommand).Assembly;
        var framework = assembly.GetCustomAttribute<TargetFrameworkAttribute>()?.FrameworkName;

        Assert.AreEqual(Expected.Framework, framework, $"Core was loaded as {framework}");
        TestContext.WriteLine($"{assembly.Location} [{framework}]");
    }

    /// <summary>The command runs and raises its exit event on this asset.</summary>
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

    /// <summary>Both modern Core assets keep the ValueTask command factory; netstandard and net461 do not.</summary>
    [TestMethod]
    public void ModernAsset_KeepsTheValueTaskCommandFactory()
    {
        var method = typeof(VeloxCommand).GetMethod(
            "CreateTaskOnlyWithValueTaskParameter", BindingFlags.Public | BindingFlags.Static);

        Assert.IsNotNull(method, "net5.0/netcoreapp3.0 must keep the ValueTask command factory");
    }

    /// <summary>A two-node probe graph compiles against this asset.</summary>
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

    /// <summary>The archive serializer and the checkpoint reader/writer work on this asset.</summary>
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

    /// <summary>Every non-netstandard asset keeps the numerics samplers.</summary>
    [TestMethod]
    public void Asset_KeepsTheNumericsSamplers()
    {
        Assert.IsTrue(InterpolatorCore.TryGetInterpolator(typeof(double), out _));
        Assert.IsTrue(
            InterpolatorCore.TryGetInterpolator(typeof(Vector2), out _),
            "Vector2Sampler is compiled for every non-netstandard target");
    }
}
