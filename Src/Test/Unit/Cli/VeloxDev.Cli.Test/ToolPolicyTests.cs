using System.Text.Json;
using Microsoft.Extensions.AI;

namespace VeloxDev.Cli.Test;

/// <summary>The operator-side allow/deny/read-only profile, both in the advertised list and at invocation.</summary>
[TestClass]
public class ToolPolicyTests
{
    private static CliOptions Options(string archive, params string[] extra)
        => CliOptions.Parse(["mcp", "--archive", archive, .. extra]);

    private static string[] CapabilityTools(WorkflowSession session, WorkflowSessionHost host)
    {
        using var document = JsonDocument.Parse(session.DescribeCapabilities(host));
        return document.RootElement.GetProperty("tools").EnumerateArray()
            .Select(item => item.GetString()!)
            .ToArray();
    }

    [TestMethod]
    public async Task ReadOnlyKeepsOnlyReadTools()
    {
        using var fixture = new TestArchive();
        var path = fixture.WriteTree(TestArchive.TreeWithOneNode(out _));

        await using var host = WorkflowSessionHost.Create(Options(path, "--allow-execution", "--read-only"));
        var session = host.Current;

        var native = session.CreateMcpTools(host).Select(tool => tool.ProtocolTool.Name).ToHashSet(StringComparer.Ordinal);
        Assert.IsTrue(native.Contains("ListNodes"));
        Assert.IsTrue(native.Contains("InspectPlan"), "the last compiled plan is a read-only inspection");
        Assert.IsTrue(native.Contains("InspectEngineGraph"), "the dense engine graph is a read-only inspection");
        Assert.IsFalse(native.Contains("CreateNode"), "mutation is not read-only");
        Assert.IsFalse(native.Contains("ArrangeLayout"), "the layout category mixes preview and apply");

        var tools = CapabilityTools(session, host);
        CollectionAssert.Contains(tools, "ArchiveInfo");
        CollectionAssert.Contains(tools, "GetCapabilities");
        CollectionAssert.Contains(tools, "GetAuditLog");
        CollectionAssert.Contains(tools, "InspectPlan");
        CollectionAssert.Contains(tools, "InspectEngineGraph");

        foreach (var denied in new[]
                 {
                     "SaveArchive", "ApplyBatch",
                     "SetRedirectOnError", "ClearRedirectOnError",
                     "RunCompiledWorkflow", "GetNodeResult", "StartCompiledWorkflow",
                     "ContinueCompiledWorkflow", "PauseCompiledRun", "ListCompiledRuns",
                 })
        {
            Assert.IsFalse(tools.Contains(denied, StringComparer.Ordinal), denied);
        }

        using var capabilities = JsonDocument.Parse(session.DescribeCapabilities(host));
        Assert.IsTrue(capabilities.RootElement.GetProperty("toolPolicy").GetProperty("readOnly").GetBoolean());
        await Task.CompletedTask;
    }

    [TestMethod]
    public async Task DenyToolRemovesItFromTheSurfaceAndFromInvocation()
    {
        using var fixture = new TestArchive();
        var path = fixture.WriteTree(TestArchive.TreeWithOneNode(out _));

        await using var host = WorkflowSessionHost.Create(Options(path, "--deny-tool", "ListNodes"));
        var session = host.Current;

        Assert.IsFalse(session.CreateMcpTools(host).Any(tool => tool.ProtocolTool.Name == "ListNodes"));
        Assert.IsFalse(CapabilityTools(session, host).Contains("ListNodes", StringComparer.Ordinal));

        // The native wrapper re-checks the policy; a cached schema cannot invoke the removed tool.
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await host.InvokeToolAsync("ListNodes", new AIFunctionArguments(), false, CancellationToken.None));
    }

    [TestMethod]
    public async Task AllowToolIsAnAllowlist()
    {
        using var fixture = new TestArchive();
        var path = fixture.WriteTree(TestArchive.TreeWithOneNode(out _));

        await using var host = WorkflowSessionHost.Create(
            Options(path, "--allow-tool", "ListNodes", "--allow-tool", "ArchiveInfo"));
        var session = host.Current;

        var tools = CapabilityTools(session, host);
        CollectionAssert.AreEquivalent(new[] { "ListNodes", "ArchiveInfo" }, tools);
        await Task.CompletedTask;
    }
}
