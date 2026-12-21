using System;
using System.IO;
using System.Linq;
using Microsoft.Extensions.DependencyInjection;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using VeloxDev.AI.Configuration;
using VeloxDev.AI.Workflow;
using VeloxDev.Extensions.DependencyInjection;
using VeloxDev.Extensions.Test.Agent;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Test.Agent.Workflow.Functions;

[TestClass]
public class ArtifactToolTests
{
    [TestMethod]
    public void SaveArtifact_IsAbsentUntilTheHostConfiguresASink()
    {
        var scope = new WorkflowAgentScope(new TreeDefaultViewModel());

        Assert.IsFalse(scope.ProvideTools().Any(tool => tool.Name == "SaveArtifact"));
    }

    [TestMethod]
    public void SaveArtifact_WritesUnderTheHostDirectoryAndRefusesEscapesAndOverwrite()
    {
        var directory = Path.Combine(Path.GetTempPath(), "veloxdev-artifact-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var scope = new WorkflowAgentScope(new TreeDefaultViewModel()).SetArtifactDirectory(directory);

            var saved = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "SaveArtifact",
                ("path", "reports/result.txt"), ("content", "hello")));
            Assert.AreEqual("ok", saved["status"]?.Value<string>(), saved.ToString());
            var full = Path.Combine(directory, "reports", "result.txt");
            Assert.AreEqual("hello", File.ReadAllText(full));

            var refused = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "SaveArtifact",
                ("path", "reports/result.txt"), ("content", "changed")));
            Assert.AreEqual("error", refused["status"]?.Value<string>(), refused.ToString());
            Assert.AreEqual("hello", File.ReadAllText(full));

            var replaced = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "SaveArtifact",
                ("path", "reports/result.txt"), ("content", "changed"), ("overwrite", true)));
            Assert.AreEqual("ok", replaced["status"]?.Value<string>(), replaced.ToString());
            Assert.AreEqual("changed", File.ReadAllText(full));

            var escaped = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "SaveArtifact",
                ("path", "../escaped.txt"), ("content", "bad")));
            Assert.AreEqual("error", escaped["status"]?.Value<string>(), escaped.ToString());
            Assert.IsFalse(File.Exists(Path.Combine(directory, "..", "escaped.txt")));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void SaveArtifact_DelegatesToTheHostSink()
    {
        var sink = new RecordingSink();
        var scope = new WorkflowAgentScope(new TreeDefaultViewModel()).SetArtifactSink(sink);

        var result = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "SaveArtifact",
            ("path", "deliverable.md"), ("content", "body"), ("overwrite", true)));

        Assert.AreEqual("ok", result["status"]?.Value<string>(), result.ToString());
        Assert.AreEqual("artifact://deliverable.md", result["path"]?.Value<string>());
        Assert.AreEqual("deliverable.md", sink.Path);
        Assert.AreEqual("body", sink.Content);
        Assert.IsTrue(sink.Overwrite);
    }

    [TestMethod]
    public void SaveArtifact_UsesTheGraphScopeSinkWhenNoExplicitSinkIsSet()
    {
        var sink = new RecordingSink();
        var services = new ServiceCollection();
        services.AddVeloxDev(workflow =>
        {
            workflow.GraphServices.AddSingleton<IAgentArtifactSink>(sink);
            workflow.GraphServices.AddSingleton<IAgentConfigStore>(new InMemoryAgentConfigStore());
        });
        using var provider = services.BuildServiceProvider();
        var tree = new TreeDefaultViewModel();
        tree.Services(provider);
        var scope = new WorkflowAgentScope(tree);

        var result = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "SaveArtifact",
            ("path", "from-di.md"), ("content", "body")));

        Assert.AreEqual("ok", result["status"]?.Value<string>(), result.ToString());
        Assert.AreEqual("from-di.md", sink.Path);
        Assert.AreEqual("body", sink.Content);
    }

    private sealed class RecordingSink : IAgentArtifactSink
    {
        public string? Path { get; private set; }
        public string? Content { get; private set; }
        public bool Overwrite { get; private set; }

        public Task<string> WriteAsync(
            string relativePath, string content, bool overwrite, CancellationToken cancellationToken = default)
        {
            Path = relativePath;
            Content = content;
            Overwrite = overwrite;
            return Task.FromResult("artifact://" + relativePath);
        }
    }
}
