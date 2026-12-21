using Microsoft.Extensions.AI;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using VeloxDev.AI;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Workflow;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Test.Agent.Workflow;

/// <summary>
/// Coverage for the minimal progressive prompt and the per-turn selection instructions.
/// </summary>
[TestClass]
public class CapabilityEnvelopeTests
{
    private static string Envelope(WorkflowAgentScope scope)
        => new WorkflowAgentContextProvider(scope).BuildContext().Instructions ?? string.Empty;

    private static WorkflowAgentScope Scope() => new(new TreeDefaultViewModel());

    [TestMethod]
    public void Skeleton_ContainsOnlyArchitectureRulesAndConfiguredSections()
    {
        var skeleton = Scope().ProvideProgressiveContextPrompt();

        StringAssert.Contains(skeleton, "## Workflow Architecture");
        StringAssert.Contains(skeleton, "DeleteNode");
        StringAssert.Contains(skeleton, "DeleteSlot");
        StringAssert.Contains(skeleton, "connection", StringComparison.OrdinalIgnoreCase);
        StringAssert.Contains(skeleton, "SlotEnumerator");
        StringAssert.Contains(skeleton, "CreateNode");
        StringAssert.Contains(skeleton, "RuntimeId");
        Assert.IsFalse(skeleton.Contains("Permission Mode", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(skeleton.Contains("Failure Handling"));
        Assert.IsFalse(skeleton.Contains("RequestSelection"));
        Assert.IsFalse(skeleton.Contains("RequestConfirmation"));
        Assert.IsFalse(skeleton.Contains("Host Boundaries"));
    }

    [TestMethod]
    public void OutputLanguage_RendersWhenConfiguredWithoutInteractionToolText()
    {
        var instructions = Envelope(Scope().ConfigureOutputLanguage(AgentLanguages.Chinese));

        StringAssert.Contains(instructions, "## Output Language");
        StringAssert.Contains(instructions, "Chinese (Simplified)");
        Assert.IsFalse(instructions.Contains("RequestSelection"));
        Assert.IsFalse(instructions.Contains("RequestConfirmation"));
    }

    [TestMethod]
    public void CustomToolPrompt_IsIncluded()
    {
        var scope = Scope().SetTools("Use WidgetTool.", AIFunctionFactory.Create(() => "ok", "WidgetTool"));

        var instructions = Envelope(scope);

        StringAssert.Contains(instructions, "## Custom Tools");
        StringAssert.Contains(instructions, "Use WidgetTool.");
    }

    [TestMethod]
    public void PermissionChanges_DoNotChangePromptOrToolNames()
    {
        var scope = Scope();
        var beforePrompt = scope.ProvideProgressiveContextPrompt();
        var beforeTools = scope.ProvideTools().Select(t => t.Name).OrderBy(n => n).ToArray();

        scope.ConfigurePermissions(AgentPermissions.Observe);
        var afterPrompt = scope.ProvideProgressiveContextPrompt();
        var afterTools = scope.ProvideTools().Select(t => t.Name).OrderBy(n => n).ToArray();

        Assert.AreEqual(beforePrompt, afterPrompt);
        CollectionAssert.AreEqual(beforeTools, afterTools);
        Assert.IsFalse(afterPrompt.Contains("Observe", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void DynamicInstructions_CarryAuthorizedPermissionsWithoutSelection()
    {
        var text = Scope().BuildDynamicInstructions();

        StringAssert.Contains(text, "## Authorized Permissions");
        StringAssert.Contains(text, "**Configure**");
        StringAssert.Contains(text, "SetMcpServerArguments");
        Assert.IsFalse(text.Contains("Current Node Selection", StringComparison.Ordinal));
    }

    [TestMethod]
    public void DynamicInstructions_AuthorizationFollowsPermissionChanges()
    {
        var scope = Scope();

        scope.ConfigurePermissions(AgentPermissions.Observe | AgentPermissions.Modify | AgentPermissions.Execute | AgentPermissions.Configure);
        var restricted = scope.BuildDynamicInstructions();
        StringAssert.Contains(restricted, "**Configure**");
        Assert.IsFalse(restricted.Contains("**Interact**", StringComparison.Ordinal));

        scope.ConfigurePermissions(AgentPermissions.Observe);
        var observeOnly = scope.BuildDynamicInstructions();
        StringAssert.Contains(observeOnly, "**Observe**");
        Assert.IsFalse(observeOnly.Contains("**Configure**", StringComparison.Ordinal));
    }

    [TestMethod]
    public void DynamicInstructions_CarryTheCurrentSelection()
    {
        var tree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);
        node.SelectForAgent();

        var text = new WorkflowAgentScope(tree).BuildDynamicInstructions();

        StringAssert.Contains(text, "Current Node Selection");
        StringAssert.Contains(text, node.RuntimeId);
    }

    [TestMethod]
    public void IdleTurns_HandBackTheVerySameContext()
    {
        var provider = new WorkflowAgentContextProvider(Scope());

        Assert.AreSame(provider.BuildContext(), provider.BuildContext());
    }

    [TestMethod]
    public void IdleTurns_AddNothingToTheGC()
    {
        var provider = new WorkflowAgentContextProvider(Scope());
        provider.BuildContext();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) provider.BuildContext();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.AreEqual(0L, allocated, "an unchanged scope must allocate nothing on an idle turn");
    }
}
