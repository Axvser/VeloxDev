using System.Text.Json;
using Microsoft.Extensions.AI;
using VeloxDev.AI.Workflow.Functions;
using VeloxDev.Cli.Test.Plugin;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Cli.Test;

[TestClass]
[DoNotParallelize]
public sealed class CliPluginTests
{
    [TestCleanup]
    public void Cleanup()
    {
        if (WorkflowServices.Detach() is IDisposable disposable) disposable.Dispose();
        LocatorPlugin.Reset();
    }

    [TestMethod]
    public async Task APluginLocatorReplacesTheDefaultHelperBeforeDeserialization()
    {
        using var fixture = new TestArchive();
        var tree = new TreeDefaultViewModel();
        tree.GetHelper().CreateNode(new LocatorNodeViewModel());
        var path = fixture.WriteTree(tree);

        LocatorPlugin.Reset();

        await using var session = WorkflowSession.Create(
            Options(path, "--assembly", typeof(LocatorNodeViewModel).Assembly.Location, "--allow-execution"),
            forceExecution: true);

        using var result = await InvokeAsync(session, "RunCompiledWorkflow", ("startNodeIndex", 0));

        Assert.AreEqual("ok", result.RootElement.GetProperty("status").GetString(), result.RootElement.ToString());
        Assert.AreEqual("Completed", result.RootElement.GetProperty("outcome").GetString(),
            result.RootElement.ToString());
        Assert.AreEqual("locator", result.RootElement.GetProperty("data").GetProperty("source").GetString(),
            result.RootElement.ToString());
        Assert.IsTrue(LocatorHelper.Calls > 0, "the locator-provided helper must have run");
        Assert.IsTrue(LocatorPlugin.Initialized > 0, "the plugin must have been initialized");
    }

    [TestMethod]
    public async Task HostDiagnosticsNameThePluginAndTheLocatedHelper()
    {
        using var fixture = new TestArchive();
        var tree = new TreeDefaultViewModel();
        tree.GetHelper().CreateNode(new LocatorNodeViewModel());
        var path = fixture.WriteTree(tree);

        await using var session = WorkflowSession.Create(
            Options(path, "--assembly", typeof(LocatorNodeViewModel).Assembly.Location));

        using var diagnostics = JsonDocument.Parse(session.DescribeHost());
        var root = diagnostics.RootElement;

        Assert.IsTrue(root.GetProperty("serviceRoot").GetBoolean());
        var plugin = root.GetProperty("plugins").EnumerateArray().Single();
        Assert.AreEqual("TestLocator", plugin.GetProperty("name").GetString());
        StringAssert.Contains(
            plugin.GetProperty("services").EnumerateArray().Single().GetProperty("serviceType").GetString(),
            nameof(IHelperLocator));

        var node = root.GetProperty("nodes").EnumerateArray().Single();
        StringAssert.Contains(node.GetProperty("helper").GetString(), nameof(LocatorHelper));
    }

    [TestMethod]
    public async Task DemoAndThirdPartyLocatorsCompose()
    {
        using var fixture = new TestArchive();
        var tree = new Demo.ViewModels.TreeViewModel();
        tree.GetHelper().CreateNode(new Demo.ViewModels.TimerNodeViewModel());
        var path = fixture.WriteTree(tree);

        await using var session = WorkflowSession.Create(
            Options(
                path,
                "--root-type", typeof(Demo.ViewModels.TreeViewModel).FullName!,
                "--assembly", typeof(Demo.ViewModels.TreeViewModel).Assembly.Location,
                "--assembly", typeof(LocatorNodeViewModel).Assembly.Location,
                "--allow-execution"),
            forceExecution: true);

        using var result = await InvokeAsync(session, "RunCompiledWorkflow", ("startNodeIndex", 0));

        Assert.AreEqual("ok", result.RootElement.GetProperty("status").GetString(), result.RootElement.ToString());
        Assert.AreEqual("Completed", result.RootElement.GetProperty("outcome").GetString(),
            result.RootElement.ToString());
        Assert.IsFalse(string.IsNullOrWhiteSpace(
            result.RootElement.GetProperty("data").GetProperty("time").GetString()),
            result.RootElement.ToString());
    }

    [TestMethod]
    public async Task AnIsolatedRunLoadsThePluginInsideTheWorker()
    {
        using var fixture = new TestArchive();
        var tree = new TreeDefaultViewModel();
        tree.GetHelper().CreateNode(new LocatorNodeViewModel());
        var path = fixture.WriteTree(tree);

        var options = Options(
            path, "--assembly", typeof(LocatorNodeViewModel).Assembly.Location, "--allow-execution");
        await using var host = WorkflowSessionHost.Create(options);
        await using var worker = new WorkerControlClient(options);

        // 先 list 不能把 worker 提前拉起；它必须在拿到当前会话的 assemblies 之后才启动。
        await worker.ListAsync(CancellationToken.None);

        using var started = JsonDocument.Parse(
            await worker.StartAsync(host, 0, seed: null, resume: false, CancellationToken.None));
        var handle = started.RootElement.GetProperty("handle").GetString()!;

        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            using var status = JsonDocument.Parse(
                await worker.StatusAsync(handle, 4096, CancellationToken.None));
            if (status.RootElement.TryGetProperty("isRunning", out var running) && !running.GetBoolean())
            {
                Assert.AreEqual("Completed", status.RootElement.GetProperty("outcome").GetString(),
                    status.RootElement.ToString());
                Assert.AreEqual("locator",
                    status.RootElement.GetProperty("data").GetProperty("source").GetString(),
                    status.RootElement.ToString());
                return;
            }

            await Task.Delay(50);
        }

        Assert.Fail("The isolated run did not finish.");
    }

    [TestMethod]
    public async Task ArchiveInfoReportsThePluginAndTheAllowlist()
    {
        using var fixture = new TestArchive();
        var tree = new TreeDefaultViewModel();
        tree.GetHelper().CreateNode(new LocatorNodeViewModel());
        var path = fixture.WriteTree(tree);

        var options = Options(
            path, "--assembly", typeof(LocatorNodeViewModel).Assembly.Location, "--allow-command", "Mark");
        await using var host = WorkflowSessionHost.Create(options);
        var archiveTools = new ArchiveTools(host);

        using var info = JsonDocument.Parse(archiveTools.ArchiveInfo());
        var root = info.RootElement;

        Assert.IsTrue(root.GetProperty("serviceRoot").GetBoolean());
        var plugin = root.GetProperty("plugins").EnumerateArray().Single();
        Assert.AreEqual("TestLocator", plugin.GetProperty("name").GetString());
        CollectionAssert.Contains(
            root.GetProperty("allowedCommands").EnumerateArray().Select(item => item.GetString()).ToList(),
            "MarkCommand");
    }

    [TestMethod]
    public async Task AnAllowlistedGenericCommandRunsOnTheLiveTree()
    {
        using var fixture = new TestArchive();
        var tree = new TreeDefaultViewModel();
        tree.GetHelper().CreateNode(new LocatorNodeViewModel());
        var path = fixture.WriteTree(tree);

        await using var session = WorkflowSession.Create(
            Options(path, "--assembly", typeof(LocatorNodeViewModel).Assembly.Location,
                "--allow-command", "Mark"));

        using var result = await InvokeAsync(session, "ExecuteCommandOnNode",
            ("nodeIndex", 0), ("commandName", "Mark"));

        Assert.AreEqual("ok", result.RootElement.GetProperty("status").GetString(), result.RootElement.ToString());
        Assert.AreEqual(1, LocatorNodeViewModel.MarkCalls);
        Assert.AreEqual("MarkCommand", session.AllowedCommands.Single());
    }

    private static CliOptions Options(string archive, params string[] extra)
        => CliOptions.Parse(["mcp", "--archive", archive, .. extra]);

    private static async Task<JsonDocument> InvokeAsync(
        WorkflowSession session, string name, params (string Name, object? Value)[] args)
    {
        var function = session.Toolkit.CreateTools(WorkflowToolCategory.All)
            .OfType<AIFunction>()
            .FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"Tool '{name}' is not registered.");

        var arguments = new AIFunctionArguments();
        foreach (var (key, value) in args) arguments[key] = value;

        var result = await function.InvokeAsync(arguments);
        return JsonDocument.Parse(result?.ToString() ?? "null");
    }
}
