using Microsoft.CodeAnalysis;
using VeloxDev.MVVM;

namespace VeloxDev.Core.Test.MVVM;

/// <summary>Volatile-backed generated properties with transition hooks for concurrency tests.</summary>
public sealed partial class VolatilePropertyFixture
{
    [VeloxProperty] private volatile int _counter;
    [VeloxProperty] private volatile string? _payload;

    /// <summary>Gets the recorded counter change transitions.</summary>
    public List<(int Old, int New)> CounterTransitions { get; } = [];

    /// <summary>Gets the recorded payload change transitions.</summary>
    public List<(string? Old, string? New)> PayloadTransitions { get; } = [];

    /// <summary>Gets the number of counter changing hooks.</summary>
    public int CounterChangingCount { get; private set; }

    /// <summary>Gets the number of counter changed hooks.</summary>
    public int CounterChangedCount { get; private set; }

    /// <summary>Gets the number of payload changing hooks.</summary>
    public int PayloadChangingCount { get; private set; }

    /// <summary>Gets the number of payload changed hooks.</summary>
    public int PayloadChangedCount { get; private set; }

    partial void OnCounterChanging(int oldValue, int newValue) => CounterChangingCount++;

    partial void OnCounterChanged(int oldValue, int newValue)
    {
        CounterChangedCount++;
        CounterTransitions.Add((oldValue, newValue));
    }

    partial void OnPayloadChanging(string? oldValue, string? newValue) => PayloadChangingCount++;

    partial void OnPayloadChanged(string? oldValue, string? newValue)
    {
        PayloadChangedCount++;
        PayloadTransitions.Add((oldValue, newValue));
    }
}

/// <summary>Partial property reusing a user-declared volatile backing field.</summary>
public sealed partial class VolatileBackingFieldFixture
{
    private volatile int _value;

    /// <summary>Gets the generated partial property backed by the volatile field.</summary>
    [VeloxProperty]
    public partial int Value { get; set; }

    /// <summary>Gets the recorded value change transitions.</summary>
    public List<(int Old, int New)> Transitions { get; } = [];

    /// <summary>Gets the number of changing hooks.</summary>
    public int ChangingCount { get; private set; }

    /// <summary>Gets the number of changed hooks.</summary>
    public int ChangedCount { get; private set; }

    partial void OnValueChanging(int oldValue, int newValue) => ChangingCount++;

    partial void OnValueChanged(int oldValue, int newValue)
    {
        ChangedCount++;
        Transitions.Add((oldValue, newValue));
    }
}

[TestClass]
public class GeneratedNativeVolatilePropertyTests
{
    [TestMethod]
    public void Generator_WrapsVolatileFieldSetterInSharedLockAndKeepsGetterDirect()
    {
        var (diagnostics, generated) = RunProbe(
            """
            using VeloxDev.MVVM;
            namespace Probe;
            public sealed partial class Vm
            {
                [VeloxProperty] private volatile int _count;
            }
            """);

        Assert.IsEmpty(diagnostics, GeneratorProbe.Describe(diagnostics));
        StringAssert.Contains(generated, "private readonly object __veloxGeneratedPropertySyncGate = new object();");
        StringAssert.Contains(generated, "get => this._count;");
        Assert.AreEqual(1, CountOf(generated, "lock (this.__veloxGeneratedPropertySyncGate)"));
        var lockIndex = generated.IndexOf("lock (this.__veloxGeneratedPropertySyncGate)", StringComparison.Ordinal);
        var equalityIndex = generated.IndexOf("if(this._count == value) return;", StringComparison.Ordinal);
        var assignmentIndex = generated.IndexOf("this._count = value;", StringComparison.Ordinal);
        var changedIndex = generated.IndexOf("OnCountChanged(old, value);", StringComparison.Ordinal);
        Assert.IsTrue(
            lockIndex >= 0 && lockIndex < equalityIndex && equalityIndex < assignmentIndex && assignmentIndex < changedIndex,
            "the generated setter must wrap the whole body, from equality check through notifications");
    }

    [TestMethod]
    public void Generator_EmitsOneSharedGateForMultipleVolatileProperties()
    {
        var (diagnostics, generated) = RunProbe(
            """
            using VeloxDev.MVVM;
            namespace Probe;
            public sealed partial class Vm
            {
                [VeloxProperty] private volatile int _a;
                [VeloxProperty] private volatile string? _b;
                [VeloxProperty] private int _plain;
            }
            """);

        Assert.IsEmpty(diagnostics, GeneratorProbe.Describe(diagnostics));
        Assert.AreEqual(1, CountOf(generated, "private readonly object __veloxGeneratedPropertySyncGate = new object();"));
        Assert.AreEqual(2, CountOf(generated, "lock (this.__veloxGeneratedPropertySyncGate)"));
        StringAssert.Contains(generated, "if(this._plain == value) return;");
    }

    [TestMethod]
    public void Generator_LeavesNonVolatilePropertiesUnchanged()
    {
        var (diagnostics, generated) = RunProbe(
            """
            using VeloxDev.MVVM;
            namespace Probe;
            public sealed partial class Vm
            {
                [VeloxProperty] private int _count;
                [VeloxProperty] private string? _name;
            }
            """);

        Assert.IsEmpty(diagnostics, GeneratorProbe.Describe(diagnostics));
        Assert.DoesNotContain("__veloxGeneratedPropertySyncGate", generated);
        Assert.DoesNotContain("lock (", generated);
        StringAssert.Contains(generated, "get => this._count;");
        StringAssert.Contains(generated, "if(this._count == value) return;");
    }

    [TestMethod]
    public void Generator_AvoidsCollidingWithAnExistingMemberName()
    {
        var (diagnostics, generated) = RunProbe(
            """
            using VeloxDev.MVVM;
            namespace Probe;
            public sealed partial class Vm
            {
                private int __veloxGeneratedPropertySyncGate;
                [VeloxProperty] private volatile int _count;
            }
            """);

        Assert.IsEmpty(diagnostics, GeneratorProbe.Describe(diagnostics));
        StringAssert.Contains(generated, "private readonly object __veloxGeneratedPropertySyncGate_1 = new object();");
        StringAssert.Contains(generated, "lock (this.__veloxGeneratedPropertySyncGate_1)");
        Assert.DoesNotContain("private readonly object __veloxGeneratedPropertySyncGate =", generated);
    }

    [TestMethod]
    public void Generator_DoesNotEmitGateForGetOnlyVolatileBackingField()
    {
        var (diagnostics, generated) = RunProbe(
            """
            using VeloxDev.MVVM;
            namespace Probe;
            public sealed partial class Vm
            {
                private volatile int _value;
                [VeloxProperty] public partial int Value { get; }
            }
            """);

        Assert.IsEmpty(diagnostics, GeneratorProbe.Describe(diagnostics));
        Assert.DoesNotContain("__veloxGeneratedPropertySyncGate", generated);
        Assert.DoesNotContain("lock (", generated);
        StringAssert.Contains(generated, "get => _value;");
    }

    [TestMethod]
    public void Generator_PartialPropertyReusingVolatileFieldGetsLock()
    {
        var (diagnostics, generated) = RunProbe(
            """
            using VeloxDev.MVVM;
            namespace Probe;
            public sealed partial class Vm
            {
                private volatile int _value;
                [VeloxProperty] public partial int Value { get; set; }
            }
            """);

        Assert.IsEmpty(diagnostics, GeneratorProbe.Describe(diagnostics));
        StringAssert.Contains(generated, "private readonly object __veloxGeneratedPropertySyncGate = new object();");
        StringAssert.Contains(generated, "lock (this.__veloxGeneratedPropertySyncGate)");
        StringAssert.Contains(generated, "get => _value;");
        Assert.DoesNotContain("private System.Int32 _value =", generated);
    }

    [TestMethod]
    public void Generator_PartialPropertyReusingNonVolatileFieldHasNoLock()
    {
        var (diagnostics, generated) = RunProbe(
            """
            using VeloxDev.MVVM;
            namespace Probe;
            public sealed partial class Vm
            {
                private int _value;
                [VeloxProperty] public partial int Value { get; set; }
            }
            """);

        Assert.IsEmpty(diagnostics, GeneratorProbe.Describe(diagnostics));
        Assert.DoesNotContain("__veloxGeneratedPropertySyncGate", generated);
        Assert.DoesNotContain("lock (", generated);
        StringAssert.Contains(generated, "get => _value;");
    }

    [TestMethod]
    public void Generator_VolatilePropertyWrapsFrameworkMergeSetterInLock()
    {
        var (diagnostics, generated) = RunProbe(
            """
            using System;
            using VeloxDev.MVVM;
            namespace CommunityToolkit.Mvvm.ComponentModel
            {
                public class ObservableObjectAttribute : Attribute { }
            }
            namespace Probe
            {
                [CommunityToolkit.Mvvm.ComponentModel.ObservableObject]
                public sealed partial class Vm
                {
                    [VeloxProperty] private volatile int _count;
                }
            }
            """);

        Assert.IsEmpty(diagnostics, GeneratorProbe.Describe(diagnostics));
        StringAssert.Contains(generated, "lock (this.__veloxGeneratedPropertySyncGate)");
        StringAssert.Contains(generated, "SetProperty(ref this._count, value, nameof(Count))");
        Assert.IsTrue(
            generated.IndexOf("lock (this.__veloxGeneratedPropertySyncGate)", StringComparison.Ordinal)
            < generated.IndexOf("SetProperty(ref this._count", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Generator_VolatilePropertyWrapsReactiveRaiseAndSetInLock()
    {
        var (diagnostics, generated) = RunProbe(
            """
            using VeloxDev.MVVM;
            namespace ReactiveUI
            {
                public interface IReactiveObject { }
            }
            namespace Probe
            {
                public sealed partial class Vm : global::ReactiveUI.IReactiveObject
                {
                    [VeloxProperty] private volatile int _count;
                }
            }
            """);

        Assert.IsEmpty(diagnostics, GeneratorProbe.Describe(diagnostics));
        StringAssert.Contains(generated, "lock (this.__veloxGeneratedPropertySyncGate)");
        StringAssert.Contains(generated, "RaiseAndSetIfChanged(ref this._count, value, nameof(Count))");
        Assert.IsTrue(
            generated.IndexOf("lock (this.__veloxGeneratedPropertySyncGate)", StringComparison.Ordinal)
            < generated.IndexOf("RaiseAndSetIfChanged(ref this._count", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Generator_VolatilePropertyWrapsCaliburnNotifyInLock()
    {
        var (diagnostics, generated) = RunProbe(
            """
            using VeloxDev.MVVM;
            namespace Probe
            {
                public class Base
                {
                    protected void NotifyOfPropertyChange(string propertyName) { }
                }
                public sealed partial class Vm : Base
                {
                    [VeloxProperty] private volatile int _count;
                }
            }
            """);

        Assert.IsEmpty(diagnostics, GeneratorProbe.Describe(diagnostics));
        StringAssert.Contains(generated, "lock (this.__veloxGeneratedPropertySyncGate)");
        StringAssert.Contains(generated, "NotifyOfPropertyChange(nameof(Count));");
        Assert.IsTrue(
            generated.IndexOf("lock (this.__veloxGeneratedPropertySyncGate)", StringComparison.Ordinal)
            < generated.IndexOf("NotifyOfPropertyChange(nameof(Count))", StringComparison.Ordinal));
    }

    [TestMethod]
    public void ConcurrentWriters_OnVolatileProperties_ProduceChainedSerializedTransitions()
    {
        const int threadCount = 4;
        const int iterations = 500;
        const int total = threadCount * iterations;

        var fixture = new VolatilePropertyFixture();
        var activeChanging = 0;
        var activeChanged = 0;
        var changingOverlap = 0;
        var changedOverlap = 0;
        var changingNotifications = 0;
        var changedNotifications = 0;

        fixture.PropertyChanging += (_, _) =>
        {
            if (Interlocked.Increment(ref activeChanging) != 1)
                Interlocked.Increment(ref changingOverlap);
            Interlocked.Increment(ref changingNotifications);
            Interlocked.Decrement(ref activeChanging);
        };
        fixture.PropertyChanged += (_, _) =>
        {
            if (Interlocked.Increment(ref activeChanged) != 1)
                Interlocked.Increment(ref changedOverlap);
            Interlocked.Increment(ref changedNotifications);
            Interlocked.Decrement(ref activeChanged);
        };

        var issuedCounter = 0;
        var issuedPayload = 0;
        var writers = Enumerable.Range(0, threadCount)
            .Select(_ => Task.Run(() =>
            {
                for (var i = 0; i < iterations; i++)
                {
                    fixture.Counter = Interlocked.Increment(ref issuedCounter);
                    fixture.Payload = "payload-" + Interlocked.Increment(ref issuedPayload);
                }
            }))
            .ToArray();
        Task.WaitAll(writers);

        Assert.AreEqual(0, changingOverlap, "volatile setters on one owner must share a synchronization gate");
        Assert.AreEqual(0, changedOverlap, "notifications must not overlap between volatile properties");
        Assert.AreEqual(total * 2, changingNotifications);
        Assert.AreEqual(total * 2, changedNotifications);
        Assert.AreEqual(total, fixture.CounterChangingCount);
        Assert.AreEqual(total, fixture.CounterChangedCount);
        Assert.AreEqual(total, fixture.PayloadChangingCount);
        Assert.AreEqual(total, fixture.PayloadChangedCount);

        Assert.HasCount(total, fixture.CounterTransitions);
        var counterValues = new HashSet<int>();
        for (var i = 0; i < fixture.CounterTransitions.Count; i++)
        {
            var transition = fixture.CounterTransitions[i];
            Assert.IsTrue(counterValues.Add(transition.New), "each write must notify a distinct value once");
            if (i == 0)
            {
                Assert.AreEqual(0, transition.Old);
            }
            else
            {
                Assert.AreEqual(fixture.CounterTransitions[i - 1].New, transition.Old,
                    "each transition must chain from the previous value");
            }
        }
        Assert.AreEqual(total, counterValues.Count);
        Assert.AreEqual(fixture.Counter, fixture.CounterTransitions[^1].New);

        Assert.HasCount(total, fixture.PayloadTransitions);
        var payloadValues = new HashSet<string>();
        for (var i = 0; i < fixture.PayloadTransitions.Count; i++)
        {
            var transition = fixture.PayloadTransitions[i];
            Assert.IsNotNull(transition.New);
            Assert.IsTrue(payloadValues.Add(transition.New), "each write must notify a distinct payload once");
            if (i == 0)
            {
                Assert.IsNull(transition.Old);
            }
            else
            {
                Assert.AreSame(fixture.PayloadTransitions[i - 1].New, transition.Old,
                    "each transition must chain from the previous reference");
            }
        }
        Assert.AreEqual(total, payloadValues.Count);
        Assert.AreSame(fixture.PayloadTransitions[^1].New, fixture.Payload);
    }

    [TestMethod]
    public void ConcurrentWriters_OnPartialPropertyReusingVolatileField_AreSerialized()
    {
        const int threadCount = 4;
        const int iterations = 250;
        const int total = threadCount * iterations;

        var fixture = new VolatileBackingFieldFixture();
        var issued = 0;
        var writers = Enumerable.Range(0, threadCount)
            .Select(_ => Task.Run(() =>
            {
                for (var i = 0; i < iterations; i++)
                {
                    fixture.Value = Interlocked.Increment(ref issued);
                }
            }))
            .ToArray();
        Task.WaitAll(writers);

        Assert.AreEqual(total, fixture.ChangingCount);
        Assert.AreEqual(total, fixture.ChangedCount);
        Assert.HasCount(total, fixture.Transitions);
        var values = new HashSet<int>();
        for (var i = 0; i < fixture.Transitions.Count; i++)
        {
            var transition = fixture.Transitions[i];
            Assert.IsTrue(values.Add(transition.New));
            if (i == 0)
            {
                Assert.AreEqual(0, transition.Old);
            }
            else
            {
                Assert.AreEqual(fixture.Transitions[i - 1].New, transition.Old);
            }
        }
        Assert.AreEqual(total, values.Count);
        Assert.AreEqual(fixture.Value, fixture.Transitions[^1].New);
    }

    private static (IReadOnlyList<Diagnostic> Diagnostics, string Generated) RunProbe(string source)
        => GeneratorProbe.Run(new VeloxDev.Generators.MVVM(), source, "MvvmVolatileProbe");

    private static int CountOf(string text, string token)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(token, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += token.Length;
        }

        return count;
    }
}
