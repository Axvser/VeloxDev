using System.Reflection;
using VeloxDev.Threading;
using VeloxDev.TransitionSystem;

namespace VeloxDev.Razor.Headless.Tests.Tests;

// Post 到已死/拒绝的 SynchronizationContext 时必须报告失败；否则 PostAsync 会拿着一个永不完成的 TCS 等下去。
[TestClass]
public sealed class UIThreadInspectorHeadlessTests
{
    [TestMethod]
    public async Task PostAsync_ReturnsFalseWhenTheContextThrows()
    {
        var type = typeof(UIThreadInspector);
        var contextField = type.GetField("_uiSyncContext", BindingFlags.NonPublic | BindingFlags.Static)!;
        var threadField = type.GetField("_uiThreadId", BindingFlags.NonPublic | BindingFlags.Static)!;
        var runningField = type.GetField("_isAppRunning", BindingFlags.NonPublic | BindingFlags.Static)!;

        var savedContext = contextField.GetValue(null);
        var savedThread = threadField.GetValue(null);
        var savedRunning = runningField.GetValue(null);

        try
        {
            // 让 ThreadFor 解析到一个不是调用线程的上下文；调用线程（线程池）没有 SynchronizationContext，
            // 因此 PostAsync 会走 PostCore 而不是内联执行。
            contextField.SetValue(null, new ThrowingContext());
            threadField.SetValue(null, -4200);
            runningField.SetValue(null, true);

            var inspector = new UIThreadInspector();
            var pending = Task.Run(() => inspector.PostAsync(new object(), () => { }, default));

            var finished = await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(5)));
            Assert.AreSame(pending, finished, "PostAsync must not hang when the context refuses the post");
            Assert.IsFalse(await pending, "a throwing Post must be reported as not accepted");
        }
        finally
        {
            contextField.SetValue(null, savedContext);
            threadField.SetValue(null, savedThread);
            runningField.SetValue(null, savedRunning);
        }
    }

    private sealed class ThrowingContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
            => throw new InvalidOperationException("the context is shut down");
    }
}
