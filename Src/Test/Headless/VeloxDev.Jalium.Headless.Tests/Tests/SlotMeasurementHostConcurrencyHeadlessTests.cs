using System.Reflection;
using global::Jalium.UI;
using global::Jalium.UI.Controls;
using global::Jalium.UI.Threading;
using VeloxDev.WorkflowSystem.AttachedBehaviors;

namespace VeloxDev.Jalium.Headless.Tests.Tests;

// 平台投递失败时 Post 必须返回 false；否则 WorkflowLayoutBatch 的 scheduled 旗标会永久挂住。
[TestClass]
public sealed class SlotMeasurementHostConcurrencyHeadlessTests
{
    [TestMethod]
    public void MeasurementHost_PostReturnsFalseWhenTheDispatcherIsShutDown()
    {
        FrameworkElement? owner = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            owner = new UserControl();
            dispatcher.InvokeShutdown();
        })
        {
            IsBackground = true,
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.IsNotNull(owner, "the helper thread must publish its UserControl");

        var hostType = typeof(WorkflowSlotLayoutBehavior).GetNestedType(
            "JaliumSlotMeasurementHost", BindingFlags.NonPublic);
        Assert.IsNotNull(hostType, "JaliumSlotMeasurementHost exists");

        var constructor = hostType.GetConstructor(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            [typeof(FrameworkElement)],
            modifiers: null);
        Assert.IsNotNull(constructor, "JaliumSlotMeasurementHost(FrameworkElement) exists");

        var host = constructor.Invoke([owner]);
        var post = hostType.GetMethod("Post", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.IsNotNull(post, "JaliumSlotMeasurementHost.Post exists");

        // 基线里 BeginInvoke 在已关闭的 Dispatcher 上静默丢弃并返回 true；修复后应报告 false。
        var accepted = (bool)post.Invoke(host, [(Action)(() => { })])!;
        Assert.IsFalse(accepted, "a shutdown dispatcher must not be reported as accepting the post");
    }
}
