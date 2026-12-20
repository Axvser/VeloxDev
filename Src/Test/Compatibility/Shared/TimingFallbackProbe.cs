#nullable disable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.TransitionSystem.Abstractions;
using VeloxDev.Threading;

namespace VeloxDev.Core.Timing.Tests;

/// <summary>
/// Public-surface animation harness shared by the legacy-asset compatibility tests and the net461 smoke.
/// It exercises the default pacer path (no platform pacer) on whatever Core asset the project binds.
/// </summary>
internal static class TimingFallbackProbe
{
    internal sealed class Target
    {
        public double Value { get; set; }
    }

    internal sealed class ImmediateHost : TransitionHostBase<NonPriority>
    {
        public override ThreadRef ThreadFor(object target) => ThreadRef.None;

        protected override bool IsCurrentThread(ThreadRef thread) => true;

        protected override bool PostCore(object target, ThreadRef thread, Action action, NonPriority priority)
        {
            action();
            return true;
        }
    }

    internal sealed class TestInterpolator : InterpolatorCore
    {
    }

    internal sealed class TestInterpreter : TransitionInterpreterCore<TransitionEffectCore>
    {
    }

    internal sealed class TestTransition : TransitionCore<
        Target, StateCore, TransitionEffectCore, TestInterpolator, ImmediateHost, TestInterpreter, NonPriority>
    {
        public static TestTransition Create() => TransitionCore.Create<TestTransition>();

        public TestTransition Property<TValue>(Expression<Func<Target, TValue>> lambda, TValue value)
        {
            state.SetValue(lambda, value);
            return this;
        }

        public TestTransition Effect(TransitionEffectCore effect)
            => CoreEffect<TestTransition, TransitionEffectCore>(effect);
    }

    internal sealed class AnimationResult
    {
        public long[] Timestamps;
        public double ElapsedMs;
        public double FinalValue;
        public bool Completed;
        public int FrameCount;
    }

    internal sealed class ExitResult
    {
        public bool Completed;
        public int FramesBeforeExit;
        public int FramesAfterExit;
    }

    internal static async Task<AnimationResult> RunAsync(int fps, int durationMs, bool recordFrames)
    {
        // Warm up JIT/types once so their allocations and startup costs sit outside the measured run.
        await RunCoreAsync(120, 300, false).ConfigureAwait(false);
        return await RunCoreAsync(fps, durationMs, recordFrames).ConfigureAwait(false);
    }

    private static async Task<AnimationResult> RunCoreAsync(int fps, int durationMs, bool recordFrames)
    {
        var target = new Target();
        var effect = new TransitionEffectCore
        {
            Duration = TimeSpan.FromMilliseconds(durationMs),
            FPS = fps,
        };
        var timestamps = recordFrames ? new List<long>(fps * durationMs / 1000 + 8) : null;
        var frameCount = 0;
        var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        if (recordFrames)
        {
            effect.Update += (_, _) =>
            {
                lock (timestamps)
                {
                    timestamps.Add(Stopwatch.GetTimestamp());
                    frameCount++;
                }
            };
        }
        else
        {
            effect.Update += (_, _) => frameCount++;
        }

        effect.Completed += (_, _) => completed.TrySetResult(true);

        var watch = Stopwatch.StartNew();
        TestTransition.Create().Property(t => t.Value, 100d).Effect(effect).Execute(target);
        await Task.WhenAny(completed.Task, Task.Delay(15000)).ConfigureAwait(false);
        watch.Stop();

        var result = new AnimationResult
        {
            Completed = completed.Task.IsCompleted,
            ElapsedMs = watch.Elapsed.TotalMilliseconds,
            FinalValue = target.Value,
            Timestamps = recordFrames ? Snapshot(timestamps) : Array.Empty<long>(),
            FrameCount = frameCount,
        };

        TransitionCore.Exit(target, IncludeMutual: true, IncludeNoMutual: true);
        return result;
    }

    internal static async Task<ExitResult> RunAndExitAsync()
    {
        var target = new Target();
        var effect = new TransitionEffectCore
        {
            Duration = TimeSpan.FromSeconds(5),
            FPS = 60,
        };
        var completed = false;
        var frames = 0;
        effect.Update += (_, _) => Interlocked.Increment(ref frames);
        effect.Completed += (_, _) => completed = true;

        TestTransition.Create().Property(t => t.Value, 100d).Effect(effect).Execute(target);

        var startDeadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 2;
        while (Volatile.Read(ref frames) < 2 && Stopwatch.GetTimestamp() < startDeadline)
        {
            await Task.Delay(5).ConfigureAwait(false);
        }

        var before = Volatile.Read(ref frames);
        TransitionCore.Exit(target, IncludeMutual: true, IncludeNoMutual: true);
        await Task.Delay(200).ConfigureAwait(false);
        var after = Volatile.Read(ref frames);

        return new ExitResult
        {
            Completed = completed,
            FramesBeforeExit = before,
            FramesAfterExit = after,
        };
    }

    private static long[] Snapshot(List<long> values)
    {
        lock (values)
        {
            return values.ToArray();
        }
    }
}
