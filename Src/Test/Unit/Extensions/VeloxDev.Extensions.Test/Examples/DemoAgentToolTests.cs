using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Demo.ViewModels.Workflow.Helper;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace VeloxDev.Extensions.Test.Examples;

/// <summary>
/// The demo's scope must offer the file-backed workflow tools: a full <c>SerializeWorkflow</c> of the sample graph
/// is larger than the tool result cap, and without <c>SaveWorkflowToFile</c> the tail is simply lost.
/// </summary>
[TestClass]
public sealed class DemoAgentToolTests
{
    [TestMethod]
    public async Task TheDemoScope_OffersTheFileWorkflowTools()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("API_KEY_DEEPSEEK")))
            Assert.Inconclusive("API_KEY_DEEPSEEK is not configured; the demo cannot build its agent.");

        var session = HeadlessDemo.Create();
        var helper = (AgentHelper)session.Tree.GetHelper();

        await AgentHelper.ProvideAgent(session.Tree, helper);
        var scope = helper.Scope!;

        Assert.IsNotNull(scope.WorkflowDirectory);
        Assert.IsTrue(Directory.Exists(scope.WorkflowDirectory), scope.WorkflowDirectory);

        var tools = scope.ProvideTools().Select(tool => tool.Name).ToList();
        CollectionAssert.Contains(tools, "SaveWorkflowToFile");
        CollectionAssert.Contains(tools, "LoadWorkflowFromFile");
    }

    /// <summary>
    /// The demo allowlists one standard command as the generic-command example; every other name stays refused.
    /// </summary>
    [TestMethod]
    public async Task TheDemoScope_AllowlistsOneGenericCommand()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("API_KEY_DEEPSEEK")))
            Assert.Inconclusive("API_KEY_DEEPSEEK is not configured; the demo cannot build its agent.");

        var session = HeadlessDemo.Create();
        var helper = (AgentHelper)session.Tree.GetHelper();

        await AgentHelper.ProvideAgent(session.Tree, helper);
        var scope = helper.Scope!;

        Assert.IsTrue(scope.IsGenericCommandAllowed("ReceiveCommand"));
        Assert.IsFalse(scope.IsGenericCommandAllowed("Delete"),
            "a command not named on the allowlist must stay refused");
    }
}
