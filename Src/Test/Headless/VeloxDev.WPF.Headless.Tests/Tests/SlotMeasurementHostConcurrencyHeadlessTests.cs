using System.Reflection;
using System.Windows.Controls;
using System.Windows.Threading;
using VeloxDev.WorkflowSystem.AttachedBehaviors;

namespace VeloxDev.WPF.Headless.Tests.Tests;

// 平台投递失败时 Post 必须返回 false；否则 WorkflowLayoutBatch 的 scheduled 旗标会永久挂住。
[STATestClass]
public sealed class SlotMeasurementHostConcurrencyHeadlessTests
{
    [TestMethod]
    public void MeasurementHost_PostReturnsFalseWhenTheDispatcherIsShutDown()
    {
        UserControl? owner = null;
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
            "WpfSlotMeasurementHost", BindingFlags.NonPublic);
        Assert.IsNotNull(hostType, "WpfSlotMeasurementHost exists");

        var constructor = hostType.GetConstructor(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            [typeof(UserControl)],
            modifiers: null);
        Assert.IsNotNull(constructor, "WpfSlotMeasurementHost(UserControl) exists");

        var host = constructor.Invoke([owner]);
        var post = hostType.GetMethod("Post", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.IsNotNull(post, "WpfSlotMeasurementHost.Post exists");

        // 基线里 BeginInvoke 在已关闭的 Dispatcher 上抛 InvalidOperationException；修复后应报告 false。
        var accepted = (bool)post.Invoke(host, [(Action)(() => { })])!;
        Assert.IsFalse(accepted, "a shutdown dispatcher must not be reported as accepting the post");
    }
}
