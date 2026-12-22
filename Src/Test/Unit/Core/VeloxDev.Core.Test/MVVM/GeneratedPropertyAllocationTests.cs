using VeloxDev.MVVM;

namespace VeloxDev.Core.Test.MVVM;

/// <summary>Enum fixture for generated property equality tests.</summary>
public enum GeneratedPropertyKind
{
    First,
    Second,
}

/// <summary>Value-type fixture implementing <see cref="IEquatable{T}"/> for generated property equality tests.</summary>
public readonly struct GeneratedPropertyPair : IEquatable<GeneratedPropertyPair>
{
    /// <summary>Creates a pair with the given components.</summary>
    public GeneratedPropertyPair(int left, int right)
    {
        Left = left;
        Right = right;
    }

    /// <summary>Gets the first component.</summary>
    public int Left { get; }

    /// <summary>Gets the second component.</summary>
    public int Right { get; }

    public bool Equals(GeneratedPropertyPair other) => Left == other.Left && Right == other.Right;

    public override bool Equals(object? obj) => obj is GeneratedPropertyPair other && Equals(other);

    public override int GetHashCode() => System.HashCode.Combine(Left, Right);
}

/// <summary>Self-bootstrapped generated property fixture for allocation and equality tests.</summary>
public sealed partial class GeneratedPropertyProbe
{
    [VeloxProperty] private int _number;
    [VeloxProperty] private int? _maybe;
    [VeloxProperty] private GeneratedPropertyKind _kind;
    [VeloxProperty] private GeneratedPropertyPair _pair;
    [VeloxProperty] private double _ratio;
    [VeloxProperty] private string? _text;
}

/// <summary>Allocation and equality guards for generated property setters and notifications.</summary>
[TestClass]
public class GeneratedPropertyAllocationTests
{
    private const int Iterations = 100_000;

    [TestMethod]
    public void GeneratedIntSetter_AllocatesNothingWithoutSubscriber()
    {
        var vm = new GeneratedPropertyProbe();
        var index = 0;

        var bytes = MeasurePerOperation(() =>
        {
            vm.Number = index++ & 1;
        });

        Assert.AreEqual(0L, bytes, "a value-typed setter must not box the equality check");
    }

    [TestMethod]
    public void GeneratedEveryValueTypeSetter_AllocatesNothingWithoutSubscriber()
    {
        var vm = new GeneratedPropertyProbe();
        var pair = new GeneratedPropertyPair(1, 2);
        var index = 0;

        var bytes = MeasurePerOperation(() =>
        {
            vm.Number = index++ & 1;
            vm.Maybe = (index & 1) == 0 ? null : index;
            vm.Kind = (GeneratedPropertyKind)(index++ & 1);
            vm.Pair = pair;
            vm.Ratio = (index & 1) == 0 ? 1.5 : 2.5;
        });

        Assert.AreEqual(0L, bytes, "neither primitives, enums, structs, nor floating-point values may box in the generated setter");
    }

    [TestMethod]
    public void GeneratedPropertyChange_WithSubscribers_ReusesEventArguments()
    {
        var vm = new GeneratedPropertyProbe();
        vm.PropertyChanged += static (_, _) => { };
        vm.PropertyChanging += static (_, _) => { };
        var index = 0;

        var bytes = MeasurePerOperation(() =>
        {
            vm.Number = index++ & 1;
        });

        Assert.AreEqual(0L, bytes, "known property names must not allocate fresh EventArgs on every notification");
    }

    [TestMethod]
    public void GeneratedPropertyNotifications_StillCarryTheCorrectName()
    {
        var vm = new GeneratedPropertyProbe();
        string? changed = null;
        string? changing = null;
        vm.PropertyChanged += (_, e) => changed = e.PropertyName;
        vm.PropertyChanging += (_, e) => changing = e.PropertyName;

        vm.Number = 1;

        Assert.AreEqual(nameof(GeneratedPropertyProbe.Number), changed);
        Assert.AreEqual(nameof(GeneratedPropertyProbe.Number), changing);

        changed = null;
        vm.OnPropertyChanged("Dynamic");
        Assert.AreEqual("Dynamic", changed, "unknown names still raise a fresh notification");
    }

    [TestMethod]
    public void GeneratedFloatingPointSetter_StillComparesBits()
    {
        var vm = new GeneratedPropertyProbe();
        var changes = 0;
        vm.PropertyChanged += (_, _) => changes++;

        vm.Ratio = 0.0;
        Assert.AreEqual(0, changes);

        vm.Ratio = -0.0;
        Assert.AreEqual(1, changes, "-0.0 and +0.0 are different bit patterns and must notify");

        vm.Ratio = double.NaN;
        Assert.AreEqual(2, changes);

        vm.Ratio = double.NaN;
        Assert.AreEqual(2, changes, "the same NaN bit pattern is unchanged");
    }

    [TestMethod]
    public void GeneratedValueTypeEquality_MatchesTheValueContract()
    {
        var vm = new GeneratedPropertyProbe();
        var changes = 0;
        vm.PropertyChanged += (_, _) => changes++;

        vm.Maybe = null;
        Assert.AreEqual(0, changes);
        vm.Maybe = 0;
        Assert.AreEqual(1, changes);
        vm.Maybe = 0;
        Assert.AreEqual(1, changes);
        vm.Maybe = null;
        Assert.AreEqual(2, changes);

        vm.Kind = GeneratedPropertyKind.First;
        Assert.AreEqual(2, changes);
        vm.Kind = GeneratedPropertyKind.Second;
        Assert.AreEqual(3, changes);

        vm.Pair = new GeneratedPropertyPair(1, 2);
        Assert.AreEqual(4, changes);
        vm.Pair = new GeneratedPropertyPair(1, 2);
        Assert.AreEqual(4, changes);
        vm.Pair = new GeneratedPropertyPair(2, 1);
        Assert.AreEqual(5, changes);
    }

    [TestMethod]
    public void Generator_EmitsUnboxedEqualityForValueTypes()
    {
        var (diagnostics, generated) = GeneratorProbe.Run(
            new VeloxDev.Generators.MVVM(),
            """
            using VeloxDev.MVVM;
            namespace Probe;
            public partial class Vm
            {
                [VeloxProperty] private int _number;
                [VeloxProperty] private double _ratio;
                [VeloxProperty] private System.DateTime _stamp;
            }
            """,
            "MvvmPropertyEqualityProbe");

        Assert.IsEmpty(diagnostics, GeneratorProbe.Describe(diagnostics));
        Assert.DoesNotContain("global::System.Object.Equals(", generated);
        Assert.Contains("this._number == value", generated);
        Assert.Contains("BitConverter.DoubleToInt64Bits", generated);
        Assert.Contains("EqualityComparer<System.DateTime>.Default.Equals(this._stamp, value)", generated);
    }

    private static long MeasurePerOperation(Action operation)
    {
        for (var i = 0; i < 1024; i++)
        {
            operation();
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < Iterations; i++)
        {
            operation();
        }

        var after = GC.GetAllocatedBytesForCurrentThread();
        return (after - before) / Iterations;
    }
}
