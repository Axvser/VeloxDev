using VeloxDev.AI;

namespace VeloxDev.Core.Test.AI;

[TestClass]
public class AgentToolCallEventArgsTests
{
    [TestMethod]
    public void Constructor_SetsProperties()
    {
        var args = new AgentToolCallEventArgs("MyTool", "result", 5, AgentToolOutcome.Succeeded);
        Assert.AreEqual("MyTool", args.ToolName);
        Assert.AreEqual("result", args.Result);
        Assert.AreEqual(5, args.CallCount);
        Assert.AreEqual(AgentToolOutcome.Succeeded, args.Outcome);
    }

    [TestMethod]
    public void Constructor_NullToolName_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => new AgentToolCallEventArgs(null!, "result", 1, AgentToolOutcome.Succeeded));
    }

    [TestMethod]
    public void Constructor_NullResult_DefaultsToEmpty()
    {
        var args = new AgentToolCallEventArgs("Tool", null!, 0, AgentToolOutcome.Succeeded);
        Assert.AreEqual(string.Empty, args.Result);
    }

    [TestMethod]
    public void InheritsFromEventArgs()
    {
        var args = new AgentToolCallEventArgs("Tool", "r", 1, AgentToolOutcome.Failed);
        Assert.IsInstanceOfType<EventArgs>(args);
        Assert.AreEqual(AgentToolOutcome.Failed, args.Outcome);
    }
}
