using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem;

[TestClass]
public class TreeVirtualLinkTests
{
    [TestMethod]
    public void DefaultHelper_CreatesTheDefaultVirtualLink()
    {
        using var tree = new TreeDefaultViewModel();

        var link = tree.VirtualLink;
        Assert.IsInstanceOfType<LinkDefaultViewModel>(link);
        Assert.IsInstanceOfType<SlotDefaultViewModel>(link.Sender);
        Assert.IsInstanceOfType<SlotDefaultViewModel>(link.Receiver);
        Assert.IsNull(link.Sender.Parent);
        Assert.IsNull(link.Receiver.Parent);
    }

    [TestMethod]
    public void CustomHelper_OverridesTheVirtualLink()
    {
        var created = new LinkDefaultViewModel();
        var helper = new VirtualLinkHelper(created);
        using var tree = new TreeDefaultViewModel();
        var initial = tree.VirtualLink;

        tree.SetHelper(helper);

        Assert.AreNotSame(initial, tree.VirtualLink);
        Assert.AreSame(created, tree.VirtualLink);
        Assert.AreEqual(1, helper.Calls);
    }

    private sealed class VirtualLinkHelper(ILinkComponent link) : TreeHelper
    {
        public int Calls { get; private set; }

        public override ILinkComponent CreateVirtualLink()
        {
            Calls++;
            return link;
        }
    }
}
