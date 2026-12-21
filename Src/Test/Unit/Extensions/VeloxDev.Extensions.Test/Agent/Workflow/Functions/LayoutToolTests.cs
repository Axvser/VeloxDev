using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using VeloxDev.AI.Workflow;
using VeloxDev.AI.Workflow.Functions;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Test.Agent.Workflow.Functions;

/// <summary>
/// The Agent's access to automatic layout is one thin tool over the tree's registered Core solver.
/// </summary>
[TestClass]
public class LayoutToolTests
{
    private static (TreeDefaultViewModel Tree, NodeDefaultViewModel Parent, NodeDefaultViewModel Child)
        ParentAndChild()
    {
        var tree = new TreeDefaultViewModel();
        var parent = new NodeDefaultViewModel
        {
            Parent = tree,
            Anchor = new Anchor(0, 0, 0),
            Size = new Size(100, 40),
        };
        var child = new NodeDefaultViewModel
        {
            Parent = tree,
            Anchor = new Anchor(300, 200, 0),
            Size = new Size(100, 20),
        };
        tree.Nodes.Add(parent);
        tree.Nodes.Add(child);
        tree.Links.Add(new LinkDefaultViewModel
        {
            Sender = new SlotDefaultViewModel { Parent = parent },
            Receiver = new SlotDefaultViewModel { Parent = child },
        });
        return (tree, parent, child);
    }

    [TestMethod]
    public void ArrangeLayout_AppliesTheRegisteredSolution()
    {
        var (tree, _, child) = ParentAndChild();
        var scope = new WorkflowAgentScope(tree);

        var result = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "ArrangeLayout"));

        Assert.AreEqual("ok", result["status"]?.Value<string>(), result.ToString());
        Assert.IsTrue(result["applied"]!.Value<bool>());
        Assert.IsTrue(result["appliedCount"]!.Value<int>() >= 1);
        Assert.IsNotNull(result["cost"]);
        Assert.IsNotNull(result["bounds"]);
        Assert.IsTrue(result["diagnostics"] is JArray);
        Assert.AreNotEqual(300d, child.Anchor.Horizontal, 1e-9);
    }

    [TestMethod]
    public void ArrangeLayout_UsesTheSolverRegisteredOnTheTreeWithDefaultOptions()
    {
        var (tree, _, _) = ParentAndChild();
        var scope = new WorkflowAgentScope(tree);
        var host = (IWorkflowLayoutHost)tree.GetHelper();
        var solver = new RecordingSolver();
        host.LayoutSolver = solver;

        var result = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "ArrangeLayout"));

        Assert.AreEqual("ok", result["status"]?.Value<string>(), result.ToString());
        Assert.IsTrue(solver.Called, "the tool must reach the tree's registered solver");
        Assert.IsNotNull(solver.Options);
        Assert.IsNull(solver.Options!.StartNode);
        Assert.IsFalse(solver.Options.DryRun);
    }

    [TestMethod]
    public void LayoutCategory_HasOnlyArrangeLayout()
    {
        var (tree, _, _) = ParentAndChild();
        var scope = new WorkflowAgentScope(tree);

        var names = scope.ProvideTools(WorkflowToolCategory.Layout)
            .Select(tool => tool.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.IsTrue(names.Contains("ArrangeLayout"));
        Assert.IsFalse(names.Contains("GetLayoutInfo"));
        Assert.IsFalse(names.Contains("PreviewLayout"));
    }

    private sealed class RecordingSolver : IWorkflowLayoutSolver
    {
        private readonly DefaultWorkflowLayoutSolver _inner = new();

        public bool Called { get; private set; }
        public WorkflowLayoutOptions? Options { get; private set; }

        public WorkflowLayoutResult Arrange(ITreeComponent tree, WorkflowLayoutOptions options)
        {
            Called = true;
            Options = options;
            return _inner.Arrange(tree, options);
        }
    }
}
