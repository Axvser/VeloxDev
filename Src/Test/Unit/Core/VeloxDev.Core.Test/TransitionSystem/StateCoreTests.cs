using VeloxDev.TransitionSystem;
using VeloxDev.TransitionSystem.Abstractions;
using VeloxDev.TransitionSystem.NativeSamplers;

namespace VeloxDev.Core.Test.TransitionSystem;

[TestClass]
public class StateCoreTests
{
    private sealed class Target
    {
        public double Value { get; set; }
        public string? Name { get; set; }
    }

    [TestMethod]
    public void SetValue_Expression_CanRetrieve()
    {
        var state = new StateCore();
        state.SetValue<Target, double>(t => t.Value, 42.0);

        Assert.IsTrue(state.TryGetValue<Target, double>(t => t.Value, out var val));
        Assert.AreEqual(42.0, val);
    }

    [TestMethod]
    public void SetValue_PropertyInfo_CanRetrieve()
    {
        var state = new StateCore();
        var prop = TransitionProperty.FromProperty(typeof(Target).GetProperty(nameof(Target.Value))!);
        state.SetValue(prop, 99.0);

        Assert.IsTrue(state.TryGetValue(prop, out var val));
        Assert.AreEqual(99.0, val);
    }

    [TestMethod]
    public void TryGetValue_Missing_ReturnsFalse()
    {
        var state = new StateCore();
        Assert.IsFalse(state.TryGetValue<Target, double>(t => t.Value, out _));
    }

    [TestMethod]
    public void SetInterpolator_Expression_CanRetrieve()
    {
        var state = new StateCore();
        var interp = new DoubleSampler();
        state.SetInterpolator<Target, double>(t => t.Value, interp);

        Assert.IsTrue(state.TryGetInterpolator<Target, double>(t => t.Value, out var result));
        Assert.AreSame(interp, result);
    }

    [TestMethod]
    public void TryGetInterpolator_Missing_ReturnsFalse()
    {
        var state = new StateCore();
        Assert.IsFalse(state.TryGetInterpolator<Target, double>(t => t.Value, out _));
    }

    [TestMethod]
    public void SetValue_Overwrite_UpdatesValue()
    {
        var state = new StateCore();
        var prop = TransitionProperty.FromProperty(typeof(Target).GetProperty(nameof(Target.Value))!);
        state.SetValue(prop, 1.0);
        state.SetValue(prop, 2.0);

        Assert.IsTrue(state.TryGetValue(prop, out var val));
        Assert.AreEqual(2.0, val);
    }

    [TestMethod]
    public void Clone_ReturnsIndependentCopy()
    {
        var state = new StateCore();
        var prop = TransitionProperty.FromProperty(typeof(Target).GetProperty(nameof(Target.Value))!);
        state.SetValue(prop, 10.0);

        var clone = state.Clone();
        Assert.IsTrue(clone.TryGetValue(prop, out var val));
        Assert.AreEqual(10.0, val);

        // Mutating clone doesn't affect original
        clone.SetValue(prop, 99.0);
        Assert.IsTrue(state.TryGetValue(prop, out var origVal));
        Assert.AreEqual(10.0, origVal);
    }

    [TestMethod]
    public void AConcurrentSetValueIsNotLostWhenItsAddLosesTheRace()
    {
        var state = new StateCore();
        var key = new GatedProperty { BlockOnCall = 2 };

        Exception? failure = null;
        var writer = new Thread(() =>
        {
            try
            {
                state.SetValue(key, "A");
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        })
        {
            IsBackground = true,
        };

        writer.Start();

        try
        {
            Assert.IsTrue(
                key.Entered.Wait(TimeSpan.FromSeconds(10)),
                "the first writer must reach the dictionary write before the second one runs");

            // 主线程的写入先落地，A 的写入在其后——所以 A 是后写者，它的值必须留下。
            state.SetValue(key, "B");
        }
        finally
        {
            key.Release.Set();
        }

        Assert.IsTrue(writer.Join(TimeSpan.FromSeconds(10)), "the first writer must finish");
        if (failure is not null) throw failure;

        Assert.IsTrue(state.TryGetValue(key, out var value));
        Assert.AreEqual("A", value, "the writer that writes last must win; a failed add must not drop it");
    }

    /// <summary>An identity-only key whose hash read can be paused, to place a writer inside the write window.</summary>
    private sealed class GatedProperty : ITransitionProperty
    {
        private readonly object _identity = new();
        private int _hashCalls;

        // 脚本只停第 N 次哈希：前一次是读，后一次是写，两段 SetValue 在那一次写入口上才对得齐。
        public int BlockOnCall { get; init; } = int.MaxValue;

        public ManualResetEventSlim Entered { get; } = new(false);
        public ManualResetEventSlim Release { get; } = new(false);

        public string Path => "Gated";

        public Type PropertyType => typeof(object);

        public bool CanRead => true;

        public bool CanWrite => true;

        public object? GetValue(object? target) => null;

        public bool SetValue(object target, object? value) => true;

        public override int GetHashCode()
        {
            if (Interlocked.Increment(ref _hashCalls) == BlockOnCall)
            {
                Entered.Set();
                Release.Wait();
            }

            return _identity.GetHashCode();
        }

        public override bool Equals(object? obj) => ReferenceEquals(this, obj);
    }
}
