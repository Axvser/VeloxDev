using System.Runtime.CompilerServices;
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
        Assert.IsTrue(root.GetProperty("pluginRootAttached").GetBoolean(),
            "the plugin's own root, not just the process facade, must be reported");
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
                await worker.StatusAsync(handle, 4096, dataOffset: 0, CancellationToken.None));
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

    // 连续热重载：每个旧会话都必须在没有租约时立即退场，且旧树、旧插件宿主、旧 root 与旧插件实例都可回收。
    [TestMethod]
    public async Task RepeatedLoadArchiveReleasesRetiredSessionsAndTheirPlugins()
    {
        using var fixture = new TestArchive();
        var pluginAssembly = typeof(LocatorNodeViewModel).Assembly.Location;
        var path = fixture.WriteTree(LocatorTree());

        LocatorPlugin.Reset();

        await using var host = WorkflowSessionHost.Create(Options(path, "--assembly", pluginAssembly));
        var tools = new ArchiveTools(host);

        var retired = new List<SessionProbe>();
        for (var index = 0; index < ReloadCount; index++)
        {
            retired.Add(await ReloadAndProbeRetiredAsync(host, tools, path, pluginAssembly));
            Assert.AreEqual(index + 2, LocatorPlugin.Initialized, "each load creates exactly one plugin instance");
            Assert.AreEqual(index + 1, LocatorPlugin.Disposed,
                "a retired session's plugin must be disposed as soon as its last lease ends");
        }

        var latest = Capture(host.Current);
        CollectGarbage();

        foreach (var probe in retired)
        {
            AssertCollected(probe.Session, "a retired session");
            AssertCollected(probe.Tree, "a retired tree");
            AssertCollected(probe.PluginHost!, "a retired plugin host");
            AssertCollected(probe.Root!, "a retired service root");
            AssertCollected(probe.Plugin!, "a retired plugin instance");
        }

        Assert.IsTrue(latest.Session.IsAlive, "the current session must stay alive");
        Assert.IsTrue(latest.Tree.IsAlive, "the current tree must stay alive");
        Assert.IsTrue(latest.PluginHost!.IsAlive, "the current plugin host must stay alive");
        Assert.IsTrue(latest.Plugin!.IsAlive, "the current plugin instance must stay alive");
        Assert.IsTrue(latest.Root!.IsAlive);
        Assert.AreSame(WorkflowServices.Root, latest.Root.Target, "WorkflowServices.Root must point at the latest root");

        Assert.IsTrue(LocatorPluginHelperLocator.TreeHelpersCreated > 0,
            "the locator's virtualizing tree helper must have been installed (the TickManager path)");
    }

    // 有租约时换归档不能销毁仍在使用的会话；租约释放后它才退场并释放插件。
    [TestMethod]
    public async Task ARetiredSessionSurvivesUntilItsLeaseIsReleased()
    {
        using var fixture = new TestArchive();
        var pluginAssembly = typeof(LocatorNodeViewModel).Assembly.Location;
        var path = fixture.WriteTree(LocatorTree());

        LocatorPlugin.Reset();

        await using var host = WorkflowSessionHost.Create(Options(path, "--assembly", pluginAssembly));
        var tools = new ArchiveTools(host);
        var disposedBefore = LocatorPlugin.Disposed;

        var probe = await ReloadWhileLeasedAsync(host, tools, path, pluginAssembly, disposedBefore);

        Assert.AreEqual(disposedBefore + 1, LocatorPlugin.Disposed,
            "releasing the last lease must dispose the retired session and its plugin");

        CollectGarbage();
        AssertCollected(probe.Session, "a retired session after its lease was released");
        AssertCollected(probe.Tree, "a retired tree after its lease was released");
        AssertCollected(probe.PluginHost!, "a retired plugin host after its lease was released");
        AssertCollected(probe.Plugin!, "a retired plugin instance after its lease was released");

        var latest = Capture(host.Current);
        Assert.IsTrue(latest.Session.IsAlive);
        Assert.IsTrue(latest.Plugin!.IsAlive);
    }

    // 同一份租约跨过两次换档：两个旧会话都要留到租约结束，不能互相覆盖。
    [TestMethod]
    public async Task TwoReloadsUnderOneLeaseRetireBothSessions()
    {
        using var fixture = new TestArchive();
        var pluginAssembly = typeof(LocatorNodeViewModel).Assembly.Location;
        var path = fixture.WriteTree(LocatorTree());

        LocatorPlugin.Reset();

        await using var host = WorkflowSessionHost.Create(Options(path, "--assembly", pluginAssembly));
        var tools = new ArchiveTools(host);

        var (first, second) = await ReloadTwiceWhileLeasedAsync(host, tools, path, pluginAssembly);

        Assert.AreEqual(2, LocatorPlugin.Disposed,
            "both retired sessions must be disposed exactly once when the last lease ends");

        CollectGarbage();
        foreach (var (probe, what) in new[] { (first, "the first"), (second, "the second") })
        {
            AssertCollected(probe.Session, $"{what} retired session");
            AssertCollected(probe.Tree, $"{what} retired tree");
            AssertCollected(probe.PluginHost!, $"{what} retired plugin host");
            AssertCollected(probe.Root!, $"{what} retired service root");
            AssertCollected(probe.Plugin!, $"{what} retired plugin instance");
        }

        var latest = Capture(host.Current);
        Assert.IsTrue(latest.Session.IsAlive, "the current session must stay alive");
        Assert.IsTrue(latest.Plugin!.IsAlive, "the current plugin instance must stay alive");
    }

    // 启动后才通过 LoadAssemblies 引入的插件不可静默生效：只报告重启要求。
    [TestMethod]
    public async Task APluginLoadedAfterStartupWarnsAndDoesNotActivate()
    {
        using var fixture = new TestArchive();
        var path = fixture.WriteTree(LocatorTree());
        LocatorPlugin.Reset();

        await using var session = WorkflowSession.Create(Options(path));
        Assert.AreEqual(0, LocatorPlugin.Initialized);
        Assert.IsFalse(session.PluginHost!.RootAttached, "no assembly was loaded at startup");

        var loaded = session.LoadAssemblies([typeof(LocatorNodeViewModel).Assembly.Location]);

        Assert.AreEqual(1, loaded.Count);
        Assert.AreEqual(0, LocatorPlugin.Initialized, "a late assembly must not instantiate plugins");
        Assert.AreEqual(0, session.PluginHost!.Plugins.Count, "a late plugin must not silently become active");
        Assert.IsFalse(session.PluginHost!.RootAttached, "a late plugin must not attach a service root");

        var warnings = session.PluginHost!.Warnings;
        Assert.IsTrue(warnings.Any(warning => warning.Contains("restart", StringComparison.OrdinalIgnoreCase)),
            string.Join(" | ", warnings));

        using var diagnostics = JsonDocument.Parse(session.DescribeHost());
        Assert.IsFalse(diagnostics.RootElement.GetProperty("pluginRootAttached").GetBoolean());
        var reported = diagnostics.RootElement.GetProperty("pluginWarnings").EnumerateArray()
            .Select(warning => warning.GetString()!)
            .ToList();
        Assert.IsTrue(reported.Any(warning => warning.Contains("restart", StringComparison.OrdinalIgnoreCase)),
            string.Join(" | ", reported));
    }

    [TestMethod]
    public async Task HostDiagnosticsReportsTheStateDirectoryWithoutCreatingIt()
    {
        using var fixture = new TestArchive();
        var path = fixture.WriteTree(TestArchive.TreeWithOneNode(out _));
        var expected = Path.Combine(fixture.Directory, ".veloxdev", "worker");

        await using var session = WorkflowSession.Create(Options(path, "--workspace", fixture.Directory));

        using var diagnostics = JsonDocument.Parse(session.DescribeHost());
        Assert.AreEqual(expected, diagnostics.RootElement.GetProperty("stateDirectory").GetString());
        Assert.AreEqual(WorkerStatePaths.RetainedStateFiles,
            diagnostics.RootElement.GetProperty("stateRetention").GetInt32());
        Assert.IsFalse(diagnostics.RootElement.GetProperty("pluginRootAttached").GetBoolean());
        Assert.IsFalse(Directory.Exists(expected), "reporting the state directory must not create it");
    }

    private const int ReloadCount = 4;

    private static TreeDefaultViewModel LocatorTree()
    {
        var tree = new TreeDefaultViewModel();
        tree.GetHelper().CreateNode(new LocatorNodeViewModel());
        return tree;
    }

    // 只把弱引用带出方法：强引用留在本方法里，GC 断言才有意义。
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static SessionProbe Capture(WorkflowSession session)
    {
        var pluginHost = session.PluginHost;
        var root = WorkflowServices.Root;
        return new SessionProbe(
            new WeakReference(session),
            new WeakReference(session.Scope.Tree),
            root is null ? null : new WeakReference(root),
            pluginHost is null ? null : new WeakReference(pluginHost),
            LocatorPlugin.LastInstance);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<SessionProbe> ReloadAndProbeRetiredAsync(
        WorkflowSessionHost host, ArchiveTools tools, string path, string pluginAssembly)
    {
        var probe = Capture(host.Current);
        var answer = await tools.LoadArchive(path, assemblies: [pluginAssembly]);
        using var document = JsonDocument.Parse(answer);
        Assert.AreEqual("ok", document.RootElement.GetProperty("status").GetString(), answer);
        return probe;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<SessionProbe> ReloadWhileLeasedAsync(
        WorkflowSessionHost host, ArchiveTools tools, string path, string pluginAssembly, int disposedBefore)
    {
        var lease = host.Acquire();
        try
        {
            var probe = Capture(host.Current);
            var answer = await tools.LoadArchive(path, assemblies: [pluginAssembly]);
            using var document = JsonDocument.Parse(answer);
            Assert.AreEqual("ok", document.RootElement.GetProperty("status").GetString(), answer);
            Assert.AreEqual(disposedBefore, LocatorPlugin.Disposed,
                "a session with an outstanding lease must not be disposed by the swap");

            CollectGarbage();
            Assert.IsTrue(probe.Session.IsAlive, "a leased session must survive the swap");
            return probe;
        }
        finally
        {
            lease.Dispose();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<(SessionProbe First, SessionProbe Second)> ReloadTwiceWhileLeasedAsync(
        WorkflowSessionHost host, ArchiveTools tools, string path, string pluginAssembly)
    {
        var lease = host.Acquire();
        try
        {
            var first = Capture(host.Current);
            await LoadArchiveOnceAsync(tools, path, pluginAssembly);
            var second = Capture(host.Current);
            await LoadArchiveOnceAsync(tools, path, pluginAssembly);

            Assert.AreEqual(0, LocatorPlugin.Disposed,
                "no retired session may be disposed while the lease is still held");
            CollectGarbage();
            Assert.IsTrue(first.Session.IsAlive, "the first retired session must survive while leased");
            Assert.IsTrue(second.Session.IsAlive, "the second retired session must survive while leased");
            return (first, second);
        }
        finally
        {
            lease.Dispose();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task LoadArchiveOnceAsync(ArchiveTools tools, string path, string pluginAssembly)
    {
        var answer = await tools.LoadArchive(path, assemblies: [pluginAssembly]);
        using var document = JsonDocument.Parse(answer);
        Assert.AreEqual("ok", document.RootElement.GetProperty("status").GetString(), answer);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CollectGarbage()
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
    }

    // 回收需要重试：JIT 可能短暂地把栈上的临时值当成仍在使用。失败信息保留现场，而不是放宽断言。
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void AssertCollected(WeakReference reference, string what)
    {
        for (var attempt = 0; attempt < 8 && reference.IsAlive; attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Thread.Sleep(25);
        }

        Assert.IsFalse(reference.IsAlive, $"{what} is still alive after collection");
    }

    private sealed record SessionProbe(
        WeakReference Session,
        WeakReference Tree,
        WeakReference? Root,
        WeakReference? PluginHost,
        WeakReference? Plugin);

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
