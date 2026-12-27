using System.Collections.Concurrent;
using VeloxDev.TimeLine;

namespace VeloxDev.Core.Test.TimeLine;

[TestClass]
[DoNotParallelize]
public class TickManagerOrderTests
{
    [TestMethod]
    public async Task BehaviorsRunByOrderThenRegistrationSequence()
    {
        var channel = $"order-{Guid.NewGuid():N}";
        var seen = new ConcurrentQueue<string>();

        TickManager.RegisterBehaviour(new OrderProbe(10, "high-first", seen.Enqueue), channel);
        // 未实现 ITickableOrder 的手写行为按 0 排，同序时按注册先后。
        TickManager.RegisterBehaviour(new TickProbe { UpdateCallback = _ => seen.Enqueue("default-probe") }, channel);
        TickManager.RegisterBehaviour(new OrderProbe(-5, "low", seen.Enqueue), channel);
        TickManager.RegisterBehaviour(new OrderProbe(10, "high-second", seen.Enqueue), channel);
        TickManager.RegisterBehaviour(new OrderProbe(0, "zero", seen.Enqueue), channel);

        TickManager.Start(channel);
        try
        {
            Assert.IsTrue(await WaitUntilAsync(() => seen.Count >= 5, 3_000), "all five behaviors must tick");
            var firstFrame = seen.Take(5).ToArray();
            CollectionAssert.AreEqual(
                new[] { "low", "default-probe", "zero", "high-first", "high-second" },
                firstFrame);
        }
        finally
        {
            await TickManager.StopAsync(channel);
        }
    }

    [TestMethod]
    public async Task EqualOrderPreservesRegistrationOrder()
    {
        var channel = $"order-equal-{Guid.NewGuid():N}";
        var seen = new ConcurrentQueue<string>();

        TickManager.RegisterBehaviour(new OrderProbe(0, "first", seen.Enqueue), channel);
        TickManager.RegisterBehaviour(new OrderProbe(0, "second", seen.Enqueue), channel);
        TickManager.RegisterBehaviour(new OrderProbe(0, "third", seen.Enqueue), channel);

        TickManager.Start(channel);
        try
        {
            Assert.IsTrue(await WaitUntilAsync(() => seen.Count >= 3, 3_000));
            CollectionAssert.AreEqual(new[] { "first", "second", "third" }, seen.Take(3).ToArray());
        }
        finally
        {
            await TickManager.StopAsync(channel);
        }
    }

    [TestMethod]
    public async Task ManyBehaviorsAllTickOnceInOrder()
    {
        const int count = 512;
        var channel = $"order-many-{Guid.NewGuid():N}";
        var seen = new ConcurrentQueue<string>();

        // 非单调顺序（与 count 互素的乘数给出排列），确保排序不是只在递增输入上正确。
        for (var i = 0; i < count; i++)
        {
            var order = (i * 37) % count;
            TickManager.RegisterBehaviour(new OrderProbe(order, order.ToString(), seen.Enqueue), channel);
        }

        TickManager.Start(channel);
        try
        {
            Assert.IsTrue(await WaitUntilAsync(() => seen.Count >= count, 5_000), "all behaviors must tick");
            CollectionAssert.AreEqual(
                Enumerable.Range(0, count).Select(i => i.ToString()).ToArray(),
                seen.Take(count).ToArray());
        }
        finally
        {
            await TickManager.StopAsync(channel);
        }
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMilliseconds)
    {
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        while (deadline.ElapsedMilliseconds < timeoutMilliseconds)
        {
            if (condition()) return true;
            await Task.Delay(10);
        }
        return condition();
    }
}
