using VeloxDev.TransitionSystem;
using VeloxDev.TransitionSystem.Abstractions;

namespace VeloxDev.Core.Test.TransitionSystem;

/// <summary>
/// The optional typed setter: a struct value reaches the target without becoming a heap allocation, a property that
/// does not implement the interface keeps the boxed path, and the frozen-index wrapper gets its own typed setter.
/// </summary>
[TestClass]
public class TypedTransitionPropertyTests
{
    private struct Quad
    {
        public Quad(double a, double b, double c, double d)
        {
            A = a;
            B = b;
            C = c;
            D = d;
        }

        public double A;
        public double B;
        public double C;
        public double D;
    }

    private sealed class QuadTarget { public Quad Value { get; set; } }
    private sealed class PointTarget { public System.Drawing.Point Value { get; set; } }

    private static ITransitionProperty Property<TTarget>(string name)
        => TransitionProperty.FromProperty(typeof(TTarget).GetProperty(name)!);

    [TestMethod]
    public void TypedSetter_WritesTheValue()
    {
        var target = new QuadTarget();
        var setter = Property<QuadTarget>(nameof(QuadTarget.Value)).FindTypedSetter<Quad>();

        Assert.IsNotNull(setter);
        Assert.IsTrue(setter!(target, new Quad(1, 2, 3, 4)));
        Assert.AreEqual(4d, target.Value.D);
    }

    [TestMethod]
    public void TypedSetter_IsNotHandedOutForAnotherValueType()
        => Assert.IsNull(Property<PointTarget>(nameof(PointTarget.Value)).FindTypedSetter<Quad>());

    [TestMethod]
    public void FindTypedSetter_IsNullForAPropertyWithoutTheTypedInterface()
    {
        var plain = new PlainProperty(_ => { });
        Assert.IsNull(plain.FindTypedSetter<Quad>());
    }

    [TestMethod]
    public void WriteTyped_FallsBackToTheBoxedSetter()
    {
        object? landed = null;
        var plain = new PlainProperty(value => landed = value);
        object? working = null;

        plain.WriteTyped(ref working, new object(), new Quad(5, 6, 7, 8));

        Assert.IsTrue(landed is Quad written && written.A == 5d && written.D == 8d,
            "the fallback must hand the boxed value to SetValue");
        Assert.IsNull(working, "the fallback must not cache a setter");
    }

    [TestMethod]
    public void TypedSetter_DoesNotAllocatePerFrame()
    {
        var target = new QuadTarget();
        var setter = Property<QuadTarget>(nameof(QuadTarget.Value)).FindTypedSetter<Quad>();
        Assert.IsNotNull(setter);

        var value = new Quad(1, 2, 3, 4);
        for (var index = 0; index < 100; index++) setter!(target, value);

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var index = 0; index < 1000; index++) setter!(target, value);
        var after = GC.GetAllocatedBytesForCurrentThread();

        Assert.AreEqual(before, after, $"one typed write allocated {(after - before) / 1000.0:F1} bytes");
    }

    [TestMethod]
    public void WriteTyped_DoesNotAllocatePerFrame()
    {
        var target = new QuadTarget();
        var property = Property<QuadTarget>(nameof(QuadTarget.Value));
        object? working = null;
        var value = new Quad(1, 2, 3, 4);

        for (var index = 0; index < 100; index++) property.WriteTyped(ref working, target, value);

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var index = 0; index < 1000; index++) property.WriteTyped(ref working, target, value);
        var after = GC.GetAllocatedBytesForCurrentThread();

        Assert.AreEqual(before, after, $"one typed write allocated {(after - before) / 1000.0:F1} bytes");
    }

    private sealed class PlainProperty(Action<object> write) : ITransitionProperty
    {
        public string Path => "Plain";
        public Type PropertyType => typeof(Quad);
        public bool CanRead => true;
        public bool CanWrite => true;

        public object? GetValue(object? target) => null;

        public bool SetValue(object target, object? value)
        {
            write(value!);
            return true;
        }
    }
}
