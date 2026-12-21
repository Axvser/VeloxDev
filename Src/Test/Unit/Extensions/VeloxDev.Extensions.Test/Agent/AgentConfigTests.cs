using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using VeloxDev.AI;
using VeloxDev.AI.Configuration;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Workflow;
using VeloxDev.Extensions.DependencyInjection;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Test.Agent;

[TestClass]
public class AgentConfigTests
{
    [TestMethod]
    public void FileStore_DefaultPath_IsUnderTheApplicationBase()
    {
        var store = new FileAgentConfigStore();

        Assert.AreEqual(
            Path.Combine(AppContext.BaseDirectory, "veloxdev", "workflow", "config.agent.json"),
            store.FilePath);
    }

    [TestMethod]
    public void FileStore_RoundTripsPermissionsAndRules()
    {
        var path = Path.Combine(Path.GetTempPath(), "veloxdev-agent-config-" + Guid.NewGuid().ToString("N"), "config.agent.json");
        try
        {
            var store = new FileAgentConfigStore(path);
            Assert.IsNull(store.Load(), "a missing file means the caller keeps its defaults");

            var config = new AgentConfigViewModel
            {
                Permissions = AgentPermissions.Observe | AgentPermissions.Modify,
                PromptLanguage = AgentLanguages.Chinese,
                OutputLanguage = AgentLanguages.English,
                MaxToolCalls = 12,
                MaxToolIterationsPerRequest = 99,
                MaxReadToolCalls = 5,
                MaxWriteToolCalls = 3,
                MaxToolResultChars = 2048,
                MaxTokens = 900,
                AllowNodeExecution = true,
            };
            config.PermissionRules.Add(new AgentPermissionRule(PermissionDecision.Allow, "Get*"));
            config.PermissionRules.Add(new AgentPermissionRule(PermissionDecision.Deny, "Delete*"));
            config.SetAllowedGenericCommands(["Receive"]);
            config.SetToolEnabled("ListNodes", false);
            store.Save(config);

            var loaded = store.Load();
            Assert.IsNotNull(loaded);
            Assert.AreEqual(config.Permissions, loaded!.Permissions);
            Assert.AreEqual(AgentLanguages.Chinese, loaded.PromptLanguage);
            Assert.AreEqual(AgentLanguages.English, loaded.OutputLanguage);
            Assert.AreEqual(12, loaded.MaxToolCalls);
            Assert.AreEqual(99, loaded.MaxToolIterationsPerRequest);
            Assert.AreEqual(5, loaded.MaxReadToolCalls);
            Assert.AreEqual(3, loaded.MaxWriteToolCalls);
            Assert.AreEqual(2048, loaded.MaxToolResultChars);
            Assert.AreEqual(900, loaded.MaxTokens);
            Assert.IsTrue(loaded.AllowNodeExecution);
            CollectionAssert.AreEqual(new[] { "ReceiveCommand" }, loaded.AllowedGenericCommands.ToArray());
            CollectionAssert.Contains(loaded.DisabledTools.ToArray(), "ListNodes");
            CollectionAssert.AreEqual(
                new[] { (PermissionDecision.Allow, "Get*"), (PermissionDecision.Deny, "Delete*") },
                loaded.PermissionRules.Select(rule => (rule.Decision, rule.Pattern)).ToArray());
        }
        finally
        {
            var directory = Path.GetDirectoryName(path);
            if (directory is not null && Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public async Task Scope_LoadsFromDiStore_AndPersistsLaterChanges()
    {
        var saved = new AgentConfigViewModel
        {
            Permissions = AgentPermissions.Observe,
            PromptLanguage = AgentLanguages.Chinese,
            MaxToolCalls = 7,
            AllowNodeExecution = true,
        };
        saved.PermissionRules.Add(new AgentPermissionRule(PermissionDecision.Deny, "DeleteNode"));
        saved.SetToolEnabled("ListNodes", false);
        var store = new InMemoryAgentConfigStore { Value = saved };
        var config = new AgentConfigViewModel();
        var services = new ServiceCollection();
        services.AddVeloxDev(workflow =>
        {
            workflow.GraphServices.AddSingleton(config);
            workflow.GraphServices.AddSingleton<IAgentConfigStore>(store);
        });
        await using var provider = services.BuildServiceProvider();
        using var tree = new TreeDefaultViewModel().Services(provider);
        await using var scope = tree.AsAgentScope();

        Assert.AreSame(config, scope.Config);
        Assert.AreEqual(AgentPermissions.Observe, scope.Permissions);
        Assert.AreEqual(AgentLanguages.Chinese, scope.PromptLanguage);
        Assert.AreEqual(7, scope.MaxToolCalls);
        Assert.IsTrue(scope.AllowNodeExecution);
        Assert.IsFalse(scope.IsToolEnabled("ListNodes"));
        Assert.AreEqual(1, store.LoadCount);
        Assert.IsTrue(scope.Config.PermissionRules.Any(rule => rule.Pattern == "DeleteNode"));

        config.Permissions = AgentPermissions.Observe | AgentPermissions.Modify;

        Assert.AreEqual(AgentPermissions.Observe | AgentPermissions.Modify, scope.Permissions);
        Assert.AreEqual(1, store.SaveCount);
    }
}
