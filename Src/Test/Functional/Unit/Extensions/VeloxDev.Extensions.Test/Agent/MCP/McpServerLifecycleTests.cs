using Microsoft.Extensions.AI;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Tools;
using VeloxDev.AI.Workflow;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Test.Agent.MCP;

/// <summary>
/// The MCP server lifecycle contract: unload reports every known server, removal forgets everything,
/// and a failed <c>AddMcpServer</c> stays retryable until removed.
/// </summary>
[TestClass]
public class McpServerLifecycleTests
{
    private const string Server = "filesystem";
    private const string Package = "@modelcontextprotocol/server-filesystem";

    private static string Invoke(AITool tool, params (string Name, object? Value)[] args)
    {
        try
        {
            var callArgs = new AIFunctionArguments();
            foreach (var (name, value) in args)
                if (value is not null)
                    callArgs[name] = value;
            var result = ((AIFunction)tool)
                .InvokeAsync(callArgs, CancellationToken.None).AsTask().GetAwaiter().GetResult();
            return result?.ToString() ?? string.Empty;
        }
        catch (AgentToolException ex)
        {
            return TestToolCalls.Envelope(ex);
        }
    }

    private static AITool Tool(McpScope scope, string toolName)
        => new McpAgentToolkit(scope, []).CreateTools().Single(t => t.Name == toolName);

    private static McpScope Gated(FakeConnector connector)
        => new McpScope { ConnectOverride = connector.ConnectAsync }
            .SetConfirmationHandler((_, _) => Task.FromResult(true));

    private static McpServerConfiguration Config(string argument) => new()
    {
        Name = Server,
        RunMode = McpServerRunMode.Npx,
        Package = Package,
        Arguments = [argument],
    };

    [TestMethod]
    public async Task UnloadMcpServer_OnAKnownErrorServer_ReportsOkAndKeepsRegistration()
    {
        var connector = new FakeConnector();
        connector.Refuse.Add("C:/broken");
        var scope = Gated(connector);

        var failed = JObject.Parse(Invoke(Tool(scope, McpAgentToolkit.AddToolName),
            ("name", Server), ("runMode", "Npx"), ("package", Package), ("argumentsJson", "[\"C:/broken\"]")));
        Assert.AreEqual("error", failed["status"]?.Value<string>(), failed.ToString());
        Assert.AreEqual(McpServerStatus.Error, scope.Status.Servers.Single().State);
        Assert.IsTrue(scope.RegisteredServers.Any(c => c.Name == Server));

        var before = scope.Version;
        var unloaded = JObject.Parse(Invoke(Tool(scope, McpAgentToolkit.UnloadName), ("serverName", Server)));

        Assert.AreEqual("ok", unloaded["status"]?.Value<string>(),
            "a known Error server must not be reported as not-found: " + unloaded);
        Assert.IsGreaterThan(before, scope.Version);
        Assert.AreEqual(McpServerStatus.NotStarted, scope.Status.Servers.Single().State);
        Assert.IsTrue(scope.RegisteredServers.Any(c => c.Name == Server),
            "unloading tears the connection down but keeps the configuration");
    }

    [TestMethod]
    public void UnloadMcpServer_OnAnUnknownServer_ReportsNotFoundWithoutMutation()
    {
        var scope = new McpScope();
        var before = scope.Version;

        var result = JObject.Parse(Invoke(Tool(scope, McpAgentToolkit.UnloadName), ("serverName", "ghost")));

        Assert.AreEqual("not-found", result["status"]?.Value<string>(), result.ToString());
        Assert.AreEqual(before, scope.Version);
        Assert.IsEmpty(scope.Status.Servers);
        Assert.IsEmpty(scope.RegisteredServers);
    }

    [TestMethod]
    public async Task UnloadServer_OnARegisteredButUnloadedServer_ReportsKnownAndKeepsRegistration()
    {
        var scope = new McpScope();
        scope.SetServers(new McpServerConfiguration
        {
            Name = "registered",
            RunMode = McpServerRunMode.Http,
            Endpoint = "https://mcp.example.invalid/mcp",
        });

        Assert.IsTrue(await scope.UnloadServerAsync("registered"),
            "a registered server is known even when nothing was loaded");
        Assert.HasCount(1, scope.RegisteredServers);
        Assert.IsEmpty(scope.Status.Servers);
        Assert.IsEmpty(scope.LoadedTools);
    }

    [TestMethod]
    public async Task RemoveMcpServer_RemovesRegistrationStatusToolsSwitchesAndHost()
    {
        var connector = new FakeConnector();
        var scope = Gated(connector);
        await scope.AddAsync(Config("C:/first"));
        scope.SetServerEnabled(Server, false);
        scope.SetToolEnabled(Server, "read_file", false);
        var before = scope.Version;

        var result = JObject.Parse(Invoke(Tool(scope, McpAgentToolkit.RemoveToolName), ("serverName", Server)));

        Assert.AreEqual("ok", result["status"]?.Value<string>(), result.ToString());
        Assert.IsEmpty(scope.RegisteredServers);
        Assert.IsEmpty(scope.Status.Servers);
        Assert.IsEmpty(scope.LoadedTools);
        Assert.IsEmpty(scope.GetServerTools(Server));
        Assert.IsEmpty(scope.DisabledServerNames);
        Assert.IsTrue(scope.IsServerEnabled(Server), "the server switch must be cleared");
        Assert.IsTrue(scope.IsToolEnabled(Server, "read_file"), "the per-tool switch must be cleared");
        Assert.AreEqual(1, connector.Clients[0].Disposals, "the hosted connection must be disposed");
        Assert.IsGreaterThan(before, scope.Version);

        var again = JObject.Parse(Invoke(Tool(scope, McpAgentToolkit.RemoveToolName), ("serverName", Server)));
        Assert.AreEqual("not-found", again["status"]?.Value<string>(), again.ToString());
    }

    [TestMethod]
    public async Task RemoveMcpServer_AfterFailedAdd_CleansUpAndRefreshesTheProvider()
    {
        var connector = new FakeConnector();
        connector.Refuse.Add("C:/broken");
        var scope = Gated(connector);

        var failed = JObject.Parse(Invoke(Tool(scope, McpAgentToolkit.AddToolName),
            ("name", Server), ("runMode", "Npx"), ("package", Package), ("argumentsJson", "[\"C:/broken\"]")));
        Assert.AreEqual("error", failed["status"]?.Value<string>(), failed.ToString());
        Assert.AreEqual(McpServerStatus.Error, scope.Status.Servers.Single().State);
        Assert.IsTrue(scope.RegisteredServers.Any(c => c.Name == Server),
            "a failed add stays registered so it can be retried");

        var provider = new McpAgentContextProvider(scope);
        var before = provider.BuildContext();
        CollectionAssert.Contains(before.Tools!.Select(t => t.Name).ToArray(), McpAgentToolkit.RemoveToolName);
        StringAssert.Contains(before.Instructions ?? string.Empty, Server);

        var versionBeforeRemove = scope.Version;
        var removed = JObject.Parse(Invoke(Tool(scope, McpAgentToolkit.RemoveToolName), ("serverName", Server)));

        Assert.AreEqual("ok", removed["status"]?.Value<string>(), removed.ToString());
        Assert.IsEmpty(scope.RegisteredServers);
        Assert.IsEmpty(scope.Status.Servers);
        Assert.IsGreaterThan(versionBeforeRemove, scope.Version);

        var after = provider.BuildContext();
        Assert.IsNull(after.Instructions, "the inventory block must disappear once no server is tracked");
    }

    [TestMethod]
    public void RemoveMcpServer_OnAPreRegisteredServer_DropsConfiguration()
    {
        var scope = new McpScope();
        scope.SetServers(new McpServerConfiguration
        {
            Name = "pre",
            RunMode = McpServerRunMode.Http,
            Endpoint = "https://mcp.example.invalid/mcp",
        });
        var before = scope.Version;

        var result = JObject.Parse(Invoke(Tool(scope, McpAgentToolkit.RemoveToolName), ("serverName", "pre")));

        Assert.AreEqual("ok", result["status"]?.Value<string>(), result.ToString());
        Assert.IsEmpty(scope.RegisteredServers);
        Assert.IsGreaterThan(before, scope.Version);
    }

    [TestMethod]
    public async Task RemoveServer_IsComposedIntoTheWorkflowScopeRegistry()
    {
        var connector = new FakeConnector();
        var mcp = new McpScope { ConnectOverride = connector.ConnectAsync };
        await using var scope = new WorkflowAgentScope(new TreeDefaultViewModel()).SetMcps(mcp);
        await mcp.AddAsync(Config("C:/first"));
        var canonical = AgentToolNameEncoding.ForMcp(Server, "read_file");

        Assert.IsTrue(scope.BuildDynamicTools().Any(t => t.Name == canonical));
        Assert.IsTrue(scope.BuildDynamicTools().Any(t => t.Name == McpAgentToolkit.RemoveToolName));

        Assert.IsTrue(await mcp.RemoveServerAsync(Server));

        Assert.IsFalse(scope.BuildDynamicTools().Any(t => t.Name == canonical),
            "the removed server's tools must leave the composed tool set");
        Assert.IsTrue(scope.BuildDynamicTools().Any(t => t.Name == McpAgentToolkit.RemoveToolName));
        Assert.IsEmpty(mcp.RegisteredServers);
        Assert.IsEmpty(mcp.Status.Servers);
    }

    [TestMethod]
    public void McpStatusViewModel_Remove_DropsRowAndRefreshesAggregates()
    {
        var status = new McpStatusViewModel();
        status.Track(new McpServerStatusViewModel { Name = "a", State = McpServerStatus.Connected });

        Assert.AreEqual(1, status.ConnectedCount);
        Assert.IsTrue(status.Remove("A"));
        Assert.IsEmpty(status.Servers);
        Assert.IsEmpty(status.Snapshot);
        Assert.AreEqual(0, status.ConnectedCount);
        Assert.IsFalse(status.Remove("a"));
    }
}
