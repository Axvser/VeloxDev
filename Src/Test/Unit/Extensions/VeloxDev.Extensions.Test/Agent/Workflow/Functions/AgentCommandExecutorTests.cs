using VeloxDev.WorkflowSystem;

using System.Linq;
using VeloxDev.AI;

namespace VeloxDev.Extensions.Test.Agent.Workflow.Functions;

/// <summary>
/// The Core command engine — the single path used by both generic objects and workflow components: what it
/// lists, and how it reports a miss.
/// </summary>
/// <remarks>
/// It reads the compiled context tree, so interface-declared command annotations have to survive the hop from
/// the interface onto the implementing type's entry.
/// </remarks>
[TestClass]
public class AgentCommandExecutorTests
{
    [TestMethod]
    public void DiscoveryCarriesTheParameterTypeTheInterfaceDeclared()
    {
        var commands = AgentCommandDiscoverer.DiscoverCommands(new TreeDefaultViewModel());

        var create = commands.First(c => c.Name == nameof(TreeDefaultViewModel.CreateNodeCommand));
        Assert.AreEqual(typeof(INodeComponent), create.ParameterClrType);

        Assert.IsTrue(
            create.AgentDescriptions.Any(d => d.Contains("Create node command")),
            "interface-declared descriptions must reach the implementing type's command entry");
    }

    [TestMethod]
    public void ACommandWithoutAParameterTypeReportsNone()
    {
        var commands = AgentCommandDiscoverer.DiscoverCommands(new TreeDefaultViewModel());

        // [AgentCommandParameter] 不带参数 = 「不吃参数」，与「没标注」在这一列上同样是 null。
        var redo = commands.First(c => c.Name == "RedoCommand");
        Assert.IsNull(redo.ParameterType);
    }

    [TestMethod]
    public void ATargetOutsideTheTreeListsNothing()
    {
        Assert.AreEqual(0, AgentCommandDiscoverer.DiscoverCommands(new object()).Count);
    }

    [TestMethod]
    public void AnUnknownCommandIsReportedRatherThanThrown()
    {
        var thrown = Assert.ThrowsExactly<AgentToolException>(
            () => AgentCommandExecutor.ExecuteAsync(new TreeDefaultViewModel(), "NoSuchCommand").GetAwaiter().GetResult());

        Assert.AreEqual(AgentToolErrorCodes.NotFound, thrown.Error.Code);
        StringAssert.Contains(thrown.Message, "not found");
    }
}
