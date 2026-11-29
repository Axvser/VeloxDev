using VeloxDev.TransitionSystem;
using VeloxDev.TransitionSystem.Abstractions;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem;

/// <summary>
/// Struct ISampleable assembly: a value type like <see cref="Viewport"/> is captured as a whole value and
/// interpolated by reconstructing it through its constructor from the interpolated members (member paths cannot be
/// written back through a value type).
/// </summary>
[TestClass]
public class StructAssemblerTests
{
    private sealed class Target
    {
        public Viewport Viewport { get; set; }
    }

    // 全 double 成员、实现 typed lane：通用路径的行为与 Viewport 一致。
    private readonly struct DoublePair : ISampleable, IDoubleSampleable
    {
        public DoublePair(double a, double b) { A = a; B = b; }
        public double A { get; }
        public double B { get; }

        public IReadOnlyList<ITransitionProperty> GetAnimatableMembers() =>
            TransitionProperty.ReadableMembers<DoublePair>(v => v.A, v => v.B);

        public object? CreateFrameValue(IReadOnlyList<object?> memberValues) =>
            new DoublePair((double?)memberValues[0] ?? 0d, (double?)memberValues[1] ?? 0d);

        public int DoubleMemberCount => 2;

        public void WriteDoubleFrame(object target, ITransitionProperty property, ref object? working, double[] memberValues) =>
            property.WriteTyped(ref working, target, new DoublePair(memberValues[0], memberValues[1]));
    }

    private sealed class DoublePairTarget { public DoublePair Value { get; set; } }

    // 只把 A / B 声明为可动画成员，C 保持默认值——partial members。
    private readonly struct PartialDouble : ISampleable, IDoubleSampleable
    {
        public PartialDouble(double a, double b, double c) { A = a; B = b; C = c; }
        public double A { get; }
        public double B { get; }
        public double C { get; }

        public IReadOnlyList<ITransitionProperty> GetAnimatableMembers() =>
            TransitionProperty.ReadableMembers<PartialDouble>(v => v.A, v => v.B);

        public object? CreateFrameValue(IReadOnlyList<object?> memberValues) =>
            new PartialDouble((double?)memberValues[0] ?? 0d, (double?)memberValues[1] ?? 0d, 0d);

        public int DoubleMemberCount => 2;

        public void WriteDoubleFrame(object target, ITransitionProperty property, ref object? working, double[] memberValues) =>
            property.WriteTyped(ref working, target, new PartialDouble(memberValues[0], memberValues[1], 0d));
    }

    private sealed class PartialDoubleTarget { public PartialDouble Value { get; set; } }

    // 接口声明了 DoubleMemberCount=2，但成员含 Color：assembler 必须退回装箱路径而不是误读 typed lane。
    private readonly struct WarpedTyped : ISampleable, IDoubleSampleable
    {
        public WarpedTyped(double a, System.Drawing.Color b) { A = a; B = b; }
        public double A { get; }
        public System.Drawing.Color B { get; }

        public IReadOnlyList<ITransitionProperty> GetAnimatableMembers() =>
            TransitionProperty.ReadableMembers<WarpedTyped>(v => v.A, v => v.B);

        public object? CreateFrameValue(IReadOnlyList<object?> memberValues) =>
            new WarpedTyped((double?)memberValues[0] ?? 0d, (System.Drawing.Color?)memberValues[1] ?? System.Drawing.Color.Empty);

        public int DoubleMemberCount => 2;

        public void WriteDoubleFrame(object target, ITransitionProperty property, ref object? working, double[] memberValues) =>
            throw new InvalidOperationException("非全 double 成员不得进入 typed lane");
    }

    private sealed class WarpedTypedTarget { public WarpedTyped Value { get; set; } }

    // 成员类型没有注册 sampler：assembler 返回 null，属性应被跳过且目标不变。
    private readonly struct Unsamplable : ISampleable
    {
        public Unsamplable(string? name) => Name = name;
        public string? Name { get; }

        public IReadOnlyList<ITransitionProperty> GetAnimatableMembers() =>
            TransitionProperty.ReadableMembers<Unsamplable>(v => v.Name);

        public object? CreateFrameValue(IReadOnlyList<object?> memberValues) => new Unsamplable(memberValues[0] as string);
    }

    private sealed class UnsamplableTarget { public Unsamplable Value { get; set; } }

    private sealed class TestInterpolator : InterpolatorCore { }

    private sealed class ImmediateInspector : ImmediateHost
    {
    }

    private static readonly Func<Type, bool> CanAnimate = static type => type == typeof(double);

    private static SamplerSet<VeloxDev.Threading.NonPriority> Prepare<TTarget>(
        TTarget target, StateCore state)
        => new TestInterpolator().Prepare(target!, state, new TransitionEffectCore(), new ImmediateInspector());

    [TestMethod]
    public void PrepareAndApply_InterpolatesWholeStruct()
    {
        var target = new Target { Viewport = new Viewport(0, 0, 0, 0) };
        var state = new StateCore();
        state.SetValue<Target, Viewport>(t => t.Viewport, new Viewport(10, 20, 30, 40));

        var frameSet = Prepare(target, state);
        frameSet.Apply(target, 0.5);

        Assert.AreEqual(5d, target.Viewport.Horizontal);
        Assert.AreEqual(10d, target.Viewport.Vertical);
        Assert.AreEqual(15d, target.Viewport.Width);
        Assert.AreEqual(20d, target.Viewport.Height);
    }

    [TestMethod]
    public void PrepareAndApply_Endpoint_IsExactEnd()
    {
        var target = new Target { Viewport = new Viewport(0, 0, 0, 0) };
        var state = new StateCore();
        state.SetValue<Target, Viewport>(t => t.Viewport, new Viewport(10, 20, 30, 40));

        var frameSet = Prepare(target, state);
        frameSet.Apply(target, 1.0);

        Assert.AreEqual(10d, target.Viewport.Horizontal);
        Assert.AreEqual(20d, target.Viewport.Vertical);
        Assert.AreEqual(30d, target.Viewport.Width);
        Assert.AreEqual(40d, target.Viewport.Height);
    }

    [TestMethod]
    public void PrepareAndApply_Start_IsExactStart()
    {
        var target = new Target { Viewport = new Viewport(1, 2, 3, 4) };
        var state = new StateCore();
        state.SetValue<Target, Viewport>(t => t.Viewport, new Viewport(10, 20, 30, 40));

        var frameSet = Prepare(target, state);
        frameSet.Apply(target, 0.0);

        Assert.AreEqual(1d, target.Viewport.Horizontal);
        Assert.AreEqual(2d, target.Viewport.Vertical);
        Assert.AreEqual(3d, target.Viewport.Width);
        Assert.AreEqual(4d, target.Viewport.Height);
    }

    [TestMethod]
    public void TypedLane_InterpolatesAndDoesNotAllocatePerFrame()
    {
        var target = new Target { Viewport = new Viewport(0, 0, 0, 0) };
        var state = new StateCore();
        state.SetValue<Target, Viewport>(t => t.Viewport, new Viewport(10, 20, 30, 40));
        var frameSet = Prepare(target, state);

        for (var index = 0; index < 500; index++)
        {
            frameSet.Apply(target, 0.05 + 0.9 * ((index % 89) / 89.0));
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var index = 0; index < 1000; index++)
        {
            frameSet.Apply(target, 0.05 + 0.9 * ((index % 89) / 89.0));
        }
        var after = GC.GetAllocatedBytesForCurrentThread();

        frameSet.Apply(target, 0.5);
        Assert.AreEqual(5d, target.Viewport.Horizontal, "the frame must still have been written");
        Assert.AreEqual(before, after, $"one typed viewport frame allocated {(after - before) / 1000.0:F1} B");
    }

    [TestMethod]
    public void TypedLane_WorksForACustomAllDoubleStruct()
    {
        var target = new DoublePairTarget { Value = new DoublePair(0, 0) };
        var state = new StateCore();
        state.SetValue<DoublePairTarget, DoublePair>(t => t.Value, new DoublePair(10, 20));
        var frameSet = Prepare(target, state);

        frameSet.Apply(target, 0.25);

        Assert.AreEqual(2.5d, target.Value.A);
        Assert.AreEqual(5d, target.Value.B);
    }

    [TestMethod]
    public void TypedLane_PartialMembersLeaveTheRestAtTheirAssembledDefault()
    {
        var target = new PartialDoubleTarget { Value = new PartialDouble(0, 0, 7) };
        var state = new StateCore();
        state.SetValue<PartialDoubleTarget, PartialDouble>(t => t.Value, new PartialDouble(10, 20, 7));
        var frameSet = Prepare(target, state);

        frameSet.Apply(target, 0.5);

        Assert.AreEqual(5d, target.Value.A);
        Assert.AreEqual(10d, target.Value.B);
        Assert.AreEqual(0d, target.Value.C, "a member outside GetAnimatableMembers must not be interpolated");
    }

    [TestMethod]
    public void NonDoubleMember_FallsBackToTheBoxedPath()
    {
        var target = new WarpedTypedTarget { Value = new WarpedTyped(0, System.Drawing.Color.Empty) };
        var state = new StateCore();
        state.SetValue<WarpedTypedTarget, WarpedTyped>(
            t => t.Value, new WarpedTyped(10, System.Drawing.Color.FromArgb(255, 20, 40, 60)));
        var frameSet = Prepare(target, state);

        frameSet.Apply(target, 0.5);

        Assert.AreEqual(5d, target.Value.A);
        Assert.AreEqual(10, target.Value.B.R);
        Assert.AreEqual(20, target.Value.B.G);
        Assert.AreEqual(30, target.Value.B.B);
    }

    [TestMethod]
    public void UnsamplableMember_SkipsThePropertyWithoutWriting()
    {
        var target = new UnsamplableTarget { Value = new Unsamplable("before") };
        var state = new StateCore();
        state.SetValue<UnsamplableTarget, Unsamplable>(t => t.Value, new Unsamplable("after"));
        var frameSet = Prepare(target, state);

        frameSet.Apply(target, 0.5);

        Assert.AreEqual("before", target.Value.Name);
    }
}
