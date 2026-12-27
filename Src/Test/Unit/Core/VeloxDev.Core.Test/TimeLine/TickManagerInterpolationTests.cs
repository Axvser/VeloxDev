using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using VeloxDev.TimeLine;
using VeloxDev.Timing;

namespace VeloxDev.Core.Test.TimeLine;

[TestClass]
[DoNotParallelize]
public class TickManagerInterpolationTests
{
    [TestMethod]
    public async Task FixedInterpolationAlphaRisesBetweenStepsAndIsZeroOnFixedFrames()
    {
        var channel = $"alpha-{Guid.NewGuid():N}";
        var samples = new ConcurrentQueue<(int FixedSteps, double Alpha)>();
        var fixedStepCounter = 0;
        var fixedAlphaNonZero = 0;

        TickManager.SetFixedUpdateInterval(50, channel);
        TickManager.SetTargetFPS(200, channel);

        var probe = new TickProbe
        {
            UpdateCallback = e => samples.Enqueue((Volatile.Read(ref fixedStepCounter), e.FixedInterpolationAlpha)),
            FixedUpdateCallback = e =>
            {
                if (e.FixedInterpolationAlpha != 0d) Interlocked.Increment(ref fixedAlphaNonZero);
                Interlocked.Increment(ref fixedStepCounter);
            }
        };
        TickManager.RegisterBehaviour(probe, channel);
        TickManager.Start(channel);
        try
        {
            await Task.Delay(350);
        }
        finally
        {
            await TickManager.StopAsync(channel);
        }

        Assert.AreEqual(0, fixedAlphaNonZero, "a FixedUpdate frame sits on the boundary and must report alpha 0");

        var recorded = samples.ToArray();
        Assert.IsGreaterThanOrEqualTo(10, recorded.Length, "the update stage must have produced samples");
        Assert.IsTrue(
            recorded.All(sample => sample.Alpha >= 0d && sample.Alpha < 1d),
            "alpha must stay within [0, 1)");

        var increasingGroups = 0;
        foreach (var group in recorded.GroupBy(sample => sample.FixedSteps))
        {
            var alphas = group.Select(sample => sample.Alpha).ToArray();
            for (var i = 1; i < alphas.Length; i++)
            {
                Assert.IsTrue(
                    alphas[i] >= alphas[i - 1] - 1e-12,
                    $"alpha must not decrease within one fixed step interval: {alphas[i - 1]} -> {alphas[i]}");
            }

            if (alphas.Length >= 2 && alphas[^1] > alphas[0]) increasingGroups++;
        }

        Assert.IsGreaterThanOrEqualTo(1, increasingGroups, "alpha must advance between two fixed steps");
    }

    [TestMethod]
    public async Task FixedMaxStepsIsHandedToTheSamplerAndOutOfRangeValuesAreIgnored()
    {
        var channel = $"caps-{Guid.NewGuid():N}";
        TickManager.SetFixedUpdateMaxSteps(3, channel);

        TickManager.Start(channel);
        try
        {
            Assert.IsTrue(
                await WaitUntilAsync(() => ReadFixedSampler(channel).MaxStepsPerCall == 3, 3_000),
                "max steps set before start must reach the fixed sampler");

            TickManager.SetFixedUpdateMaxSteps(0, channel);
            await Task.Delay(50);

            var afterInvalid = ReadFixedSampler(channel);
            Assert.AreEqual(3, afterInvalid.MaxStepsPerCall, "out-of-range max steps must be ignored");
        }
        finally
        {
            await TickManager.StopAsync(channel);
        }
    }

    [TestMethod]
    public async Task PendingStepsAreRetainedAndRepaidAfterAHitch()
    {
        const int stepMs = 10;
        const int maxStepsPerCall = 4;

        var channel = $"retain-hitch-{Guid.NewGuid():N}";
        var blockDone = 0;
        var firstFixedUpdate = 1;

        TickManager.SetFixedUpdateInterval(stepMs, channel);
        TickManager.SetFixedUpdateMaxSteps(maxStepsPerCall, channel);

        var probe = new TickProbe
        {
            FixedUpdateCallback = _ =>
            {
                if (Interlocked.Exchange(ref firstFixedUpdate, 0) == 1)
                {
                    Thread.Sleep(300);
                    Volatile.Write(ref blockDone, 1);
                }
            }
        };
        TickManager.RegisterBehaviour(probe, channel);
        TickManager.Start(channel);
        try
        {
            Assert.IsTrue(await WaitUntilAsync(() => Volatile.Read(ref blockDone) == 1, 3_000), "the blocking fixed step must run");
            Assert.IsTrue(
                await WaitUntilAsync(
                    () =>
                    {
                        var s = ReadFixedSampler(channel);
                        return s.PendingSteps == 0 && s.DeliveredSteps >= 20 && probe.FixedUpdates >= 20;
                    },
                    3_000),
                "owed steps must be retained, repaid under MaxStepsPerCall slicing and delivered to the hook");
        }
        finally
        {
            await TickManager.StopAsync(channel);
        }

        var sampler = ReadFixedSampler(channel);
        var owed = 300.0 / stepMs;
        Assert.AreEqual(0L, sampler.PendingSteps, "the retained debt must eventually be repaid");
        Assert.AreEqual(0L, sampler.SkippedSteps, "the sampler must never drop owed steps on its own");
        Assert.AreEqual(sampler.EarnedSteps, sampler.DeliveredSteps, "no earned step is left behind");
        Assert.IsGreaterThanOrEqualTo(20, probe.FixedUpdates, $"about {owed:F0} steps accrued during the hitch must be repaid");
        Assert.IsGreaterThanOrEqualTo(20L, sampler.DeliveredSteps);
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMilliseconds)
    {
        var deadline = Stopwatch.StartNew();
        while (deadline.ElapsedMilliseconds < timeoutMilliseconds)
        {
            if (condition()) return true;
            await Task.Delay(10);
        }
        return condition();
    }

    private static ICompensatingTimeSampler ReadFixedSampler(string channel)
    {
        var channels = typeof(TickManager)
            .GetField("_channels", BindingFlags.Static | BindingFlags.NonPublic)!
            .GetValue(null)!;

        var tryGetValue = channels.GetType().GetMethod("TryGetValue")!;
        var arguments = new object?[] { channel, null };
        Assert.IsTrue(tryGetValue.Invoke(channels, arguments) is true);

        var loop = arguments[1]!;
        return (ICompensatingTimeSampler)loop
            .GetType()
            .GetField("_fixedSampler", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(loop)!;
    }
}
