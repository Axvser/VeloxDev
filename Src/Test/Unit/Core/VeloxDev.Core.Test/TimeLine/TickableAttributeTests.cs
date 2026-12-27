using VeloxDev.TimeLine;

namespace VeloxDev.Core.Test.TimeLine;

[TestClass]
public class TickableAttributeTests
{
    [TestMethod]
    public void AttributeUsage_ClassOnly()
    {
        var usage = (AttributeUsageAttribute?)Attribute.GetCustomAttribute(
            typeof(TickableAttribute), typeof(AttributeUsageAttribute));
        Assert.IsNotNull(usage);
        Assert.AreEqual(AttributeTargets.Class, usage.ValidOn);
        Assert.IsFalse(usage.AllowMultiple);
        Assert.IsFalse(usage.Inherited);
    }

    [TestMethod]
    public void CanInstantiate()
    {
        var attr = new TickableAttribute();
        Assert.IsNotNull(attr);
        Assert.AreEqual(0, attr.Order);
    }

    [TestMethod]
    public void OrderIsSettableWhileConstructorArgumentsStayCompatible()
    {
        var attr = new TickableAttribute("channel", 30) { Order = -3 };
        Assert.AreEqual("channel", attr.Channel);
        Assert.AreEqual(30, attr.TargetFPS);
        Assert.AreEqual(-3, attr.Order);
    }

    [TestMethod]
    public void ThreadModeDefaultsToOwnerAndIsSettable()
    {
        var attr = new TickableAttribute();
        Assert.AreEqual(TickThreadMode.Owner, attr.ThreadMode);
        Assert.AreEqual(0, (int)TickThreadMode.Owner);
        Assert.AreEqual(1, (int)TickThreadMode.Background);

        attr.ThreadMode = TickThreadMode.Background;
        Assert.AreEqual(TickThreadMode.Background, attr.ThreadMode);
    }

    [TestMethod]
    public void FixedModeDefaultsToStepAndIsSettable()
    {
        var attr = new TickableAttribute();
        Assert.AreEqual(TickFixedMode.Step, attr.FixedMode);
        Assert.AreEqual(0, (int)TickFixedMode.Step);
        Assert.AreEqual(1, (int)TickFixedMode.Batch);

        attr.FixedMode = TickFixedMode.Batch;
        Assert.AreEqual(TickFixedMode.Batch, attr.FixedMode);
    }
}
