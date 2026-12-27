using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using VeloxDev.TransitionSystem;

namespace VeloxDev.Avalonia.Headless.Tests.Tests;

// 无头会话没有 ApplicationLifetime 与窗口；驱动测试自己开无头窗口，结束后关掉。
[TestClass]
public sealed class AvaloniaHostFrameDriverHeadlessTests
{
    private static HeadlessUnitTestSession _session = null!;

    [ClassInitialize]
    public static void ClassInitialize(TestContext _)
        => _session = HeadlessUnitTestSession.StartNew(typeof(TestApp));

    [ClassCleanup]
    public static void ClassCleanup() => _session.Dispose();

    [TestMethod]
    public void TryCreate_WithoutTopLevel_ReturnsFalse()
        => _session.Dispatch(() =>
        {
            Assert.IsFalse(AvaloniaHostFrameDriver.TryCreate(null, out var driver));
            Assert.IsNull(driver);

            Assert.IsFalse(AvaloniaHostFrameDriver.TryCreate(new object(), out driver));
            Assert.IsNull(driver);

            Assert.IsFalse(AvaloniaHostFrameDriver.TryCreate(new Border(), out driver));
            Assert.IsNull(driver);
        }, CancellationToken.None).GetAwaiter().GetResult();

    [TestMethod]
    public void HostFrameDriver_OnShownWindow_DeliversFramesAndStopsAfterDetach()
        => _session.Dispatch(() =>
        {
            Window? window = null;
            AvaloniaHostFrameDriver? driver = null;
            try
            {
                window = new Window { Width = 80d, Height = 60d };
                var child = new Border();
                window.Content = child;
                window.Show();
                Dispatcher.UIThread.RunJobs();

                Assert.IsTrue(AvaloniaHostFrameDriver.TryCreate(child, out driver));
                Assert.IsNotNull(driver);

                var frame = new DispatcherFrame();
                var frames = 0;
                var timeout = new DispatcherTimer(
                    TimeSpan.FromSeconds(2d),
                    DispatcherPriority.Background,
                    (_, _) => frame.Continue = false);
                driver!.Attach(() =>
                {
                    frames++;
                    if (frames >= 3) frame.Continue = false;
                });
                Dispatcher.UIThread.PushFrame(frame);
                timeout.Stop();

                Assert.AreEqual(3, frames, "the driver must keep requesting animation frames");

                driver.Detach();
                var afterDetach = frames;
                var quietFrame = new DispatcherFrame();
                var quietTimer = new DispatcherTimer(
                    TimeSpan.FromMilliseconds(120d),
                    DispatcherPriority.Background,
                    (_, _) => quietFrame.Continue = false);
                Dispatcher.UIThread.PushFrame(quietFrame);
                quietTimer.Stop();

                Assert.AreEqual(afterDetach, frames, "no frame may be delivered after Detach");
                driver.Detach();
            }
            finally
            {
                driver?.Detach();
                window?.Close();
                Dispatcher.UIThread.RunJobs();
            }
        }, CancellationToken.None).GetAwaiter().GetResult();
}
