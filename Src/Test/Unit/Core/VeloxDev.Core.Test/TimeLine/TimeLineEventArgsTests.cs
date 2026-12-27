using System;
using VeloxDev.TimeLine;
using VeloxDev.TransitionSystem;

namespace VeloxDev.Core.Test.TimeLine;

[TestClass]
public class TimeLineEventArgsTests
{
    // ───────── TransitionEventArgs ─────────

    [TestMethod]
    public void TransitionEventArgs_Handled_DefaultFalse()
    {
        var args = new TransitionEventArgs();
        Assert.IsFalse(args.Handled);
    }

    [TestMethod]
    public void TransitionEventArgs_Handled_SetTrue()
    {
        var args = new TransitionEventArgs { Handled = true };
        Assert.IsTrue(args.Handled);
    }

    // ───────── FrameEventArgs ─────────

    [TestMethod]
    public void FrameEventArgs_DefaultValues()
    {
        var args = new FrameEventArgs();
        Assert.AreEqual(TimeSpan.Zero, args.DeltaTime);
        Assert.AreEqual(TimeSpan.Zero, args.TotalTime);
        Assert.AreEqual(0, args.CurrentFPS);
        Assert.AreEqual(0, args.TargetFPS);
        Assert.AreEqual(0d, args.FixedInterpolationAlpha);
        Assert.AreEqual(0L, args.FixedStepIndex);
        Assert.AreEqual(0L, args.FixedEarnedSteps);
        Assert.AreEqual(0L, args.FixedPendingSteps);
        Assert.AreEqual(TimeSpan.Zero, args.FixedStep);
        Assert.AreEqual(0d, args.FixedAccumulatorFraction);
        Assert.AreEqual(0L, args.FixedEpoch);
        Assert.AreEqual(0L, args.FixedSkippedSteps);
        Assert.IsFalse(args.Handled);
    }

    [TestMethod]
    public void FixedBatchEventArgs_DefaultValues()
    {
        var args = new FixedBatchEventArgs();
        Assert.IsInstanceOfType<FrameEventArgs>(args);
        Assert.AreEqual(0L, args.FirstStepIndex);
        Assert.AreEqual(0L, args.Steps);
        Assert.AreEqual(TimeSpan.Zero, args.DeltaTime);
        Assert.AreEqual(TimeSpan.Zero, args.TotalTime);
        Assert.AreEqual(TimeSpan.Zero, args.FixedStep);
        Assert.IsFalse(args.Handled);
    }

}
