using System.Collections;
using System.Collections.Specialized;
using VeloxDev.MVVM;

namespace VeloxDev.Core.Test.MVVM;

/// <summary>Minimal <see cref="INotifyCollectionChanged"/> source that counts subscriptions.</summary>
public sealed class CountingNotifyCollection<T> : IEnumerable<T>, INotifyCollectionChanged
{
    private readonly List<T> _items = [];
    private NotifyCollectionChangedEventHandler? _collectionChanged;

    /// <summary>Gets the number of event handler subscriptions ever attached.</summary>
    public int SubscriptionCount { get; private set; }

    /// <inheritdoc />
    public event NotifyCollectionChangedEventHandler? CollectionChanged
    {
        add
        {
            _collectionChanged += value;
            SubscriptionCount++;
        }
        remove => _collectionChanged -= value;
    }

    /// <summary>Adds an item and raises a matching add notification.</summary>
    public void Add(T item)
    {
        _items.Add(item);
        _collectionChanged?.Invoke(
            this,
            new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, item, _items.Count - 1));
    }

    /// <summary>Clears the items and raises a reset notification.</summary>
    public void RaiseReset()
    {
        _items.Clear();
        _collectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    /// <inheritdoc />
    public IEnumerator<T> GetEnumerator() => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>Sealed fixture without collection hooks; tracking must be elided.</summary>
public sealed partial class SealedUnhookedCountingFixture
{
    [VeloxProperty] private CountingNotifyCollection<int> _items = new();

    /// <summary>Gets the backing collection instance.</summary>
    public CountingNotifyCollection<int> BackingCollection => _items;
}

/// <summary>Sealed fixture with an expression-bodied add hook; tracking must remain.</summary>
public sealed partial class SealedHookedExpressionCountingFixture
{
    [VeloxProperty] private CountingNotifyCollection<int> _items = new();

    /// <summary>Gets the backing collection instance.</summary>
    public CountingNotifyCollection<int> BackingCollection => _items;

    /// <summary>Gets the items delivered to the add hook.</summary>
    public List<int> Added { get; } = [];

    partial void OnItemAddedToItems(IEnumerable<int> items) => Added.AddRange(items);
}

/// <summary>Sealed fixture with a block-bodied reset hook; tracking must remain.</summary>
public sealed partial class SealedHookedBlockCountingFixture
{
    [VeloxProperty] private CountingNotifyCollection<int> _items = new();

    /// <summary>Gets the backing collection instance.</summary>
    public CountingNotifyCollection<int> BackingCollection => _items;

    /// <summary>Gets the number of reset hook calls.</summary>
    public int Resets { get; private set; }

    partial void OnItemsResetInItems()
    {
        Resets++;
    }
}

/// <summary>Non-sealed fixture without collection hooks; tracking must remain for derived overrides.</summary>
public partial class NonSealedUnhookedCountingFixture
{
    [VeloxProperty] private CountingNotifyCollection<int> _items = new();

    /// <summary>Gets the backing collection instance.</summary>
    public CountingNotifyCollection<int> BackingCollection => _items;
}

/// <summary>Derived fixture overriding the generated base observer.</summary>
public sealed class DerivedCountingOverrideFixture : NonSealedUnhookedCountingFixture
{
    /// <summary>Gets the notifications captured by the derived override.</summary>
    public List<(NotifyCollectionChangedAction Action, int[]? Old, int[]? New)> Observations { get; } = [];

    /// <inheritdoc />
    protected override void OnCollectionChanged<T>(
        string propertyName,
        NotifyCollectionChangedEventArgs e,
        IEnumerable<T>? oldItems,
        IEnumerable<T>? newItems)
        => Observations.Add((
            e.Action,
            oldItems is null ? null : oldItems.Cast<int>().ToArray(),
            newItems is null ? null : newItems.Cast<int>().ToArray()));
}

/// <summary>Sealed fixture whose base already supplies a real <c>OnCollectionChanged</c>.</summary>
public sealed partial class SealedBaseObservedCountingFixture : CollectionObservationBase
{
    [VeloxProperty] private CountingNotifyCollection<int> _items = new();

    /// <summary>Gets the backing collection instance.</summary>
    public CountingNotifyCollection<int> BackingCollection => _items;
}

[TestClass]
public class GeneratedNativeCollectionElisionTests
{
    [TestMethod]
    public void SealedUnhookedCollection_DoesNotSubscribeToTheCollection()
    {
        var fixture = new SealedUnhookedCountingFixture();
        var changes = 0;
        fixture.PropertyChanged += (_, _) => changes++;

        var items = fixture.Items;
        items.Add(1);

        Assert.AreEqual(0, items.SubscriptionCount, "no hook and no base observer means tracking is unobservable");
        Assert.AreEqual(0, changes);

        var replacement = new CountingNotifyCollection<int>();
        fixture.Items = replacement;

        Assert.AreSame(replacement, fixture.Items);
        Assert.AreEqual(1, changes, "the setter still replaces the value and raises notifications");
        Assert.AreEqual(0, replacement.SubscriptionCount);
    }

    [TestMethod]
    public void SealedUnhookedCollection_GetterReturnsTheFieldDirectly()
    {
        var (diagnostics, generated) = GeneratorProbe.Run(
            new VeloxDev.Generators.MVVM(),
            """
            using System.Collections.ObjectModel;
            using VeloxDev.MVVM;

            namespace Probe;

            public sealed partial class Vm
            {
                [VeloxProperty] private ObservableCollection<int> _items = [];
            }
            """,
            "MvvmSealedUnhookedProbe");

        Assert.IsEmpty(diagnostics, GeneratorProbe.Describe(diagnostics));
        StringAssert.Contains(generated, "get => this._items;");
        Assert.DoesNotContain("EnsureSubscribed", generated);
        Assert.DoesNotContain("Unsubscribe", generated);
        Assert.DoesNotContain("CollectionChangedHandler", generated);
        Assert.DoesNotContain("OnItemsCollectionChanged", generated);
        Assert.DoesNotContain("OnItemAddedToItems", generated);
        Assert.DoesNotContain("OnItemRemovedFromItems", generated);
        Assert.DoesNotContain("OnItemMovedInItems", generated);
        Assert.DoesNotContain("OnItemsResetInItems", generated);
        Assert.DoesNotContain("void OnCollectionChanged<T>", generated);
    }

    [TestMethod]
    public void SealedExpressionHookedCollection_StillTracksAndFiresHook()
    {
        var fixture = new SealedHookedExpressionCountingFixture();

        fixture.Items.Add(4);
        fixture.Items.Add(5);

        Assert.AreEqual(1, fixture.BackingCollection.SubscriptionCount);
        CollectionAssert.AreEqual(new[] { 4, 5 }, fixture.Added);
    }

    [TestMethod]
    public void SealedBlockHookedCollection_StillTracksAndFiresHook()
    {
        var fixture = new SealedHookedBlockCountingFixture();

        _ = fixture.Items;
        fixture.BackingCollection.RaiseReset();

        Assert.AreEqual(1, fixture.BackingCollection.SubscriptionCount);
        Assert.AreEqual(1, fixture.Resets);
    }

    [TestMethod]
    public void NonSealedUnhookedCollection_StillTracksForDerivedOverrides()
    {
        var fixture = new NonSealedUnhookedCountingFixture();
        _ = fixture.Items;

        Assert.AreEqual(1, fixture.BackingCollection.SubscriptionCount);

        var derived = new DerivedCountingOverrideFixture();
        var items = derived.Items;
        items.Add(9);

        Assert.AreEqual(1, derived.BackingCollection.SubscriptionCount);
        Assert.HasCount(1, derived.Observations);
        Assert.AreEqual(NotifyCollectionChangedAction.Add, derived.Observations[0].Action);
        CollectionAssert.AreEqual(new[] { 9 }, derived.Observations[0].New);
    }

    [TestMethod]
    public void SealedCollectionWithBaseObserver_StillTracks()
    {
        var fixture = new SealedBaseObservedCountingFixture();
        var items = fixture.Items;

        items.Add(3);

        Assert.AreEqual(1, items.SubscriptionCount);
        Assert.AreEqual(1, fixture.CountOf(NotifyCollectionChangedAction.Add));
        CollectionAssert.AreEqual(new object?[] { 3 }, fixture.Last.NewItems);
    }

    [TestMethod]
    public void Generator_KeepsTrackingForEachRetainedCondition()
    {
        var (noHookDiagnostics, noHookGenerated) = RunProbe(
            "public sealed partial class Vm { [VeloxProperty] private global::System.Collections.ObjectModel.ObservableCollection<int> _items = []; }");
        Assert.IsEmpty(noHookDiagnostics, GeneratorProbe.Describe(noHookDiagnostics));
        Assert.DoesNotContain("EnsureSubscribed", noHookGenerated);

        var (expressionDiagnostics, expressionGenerated) = RunProbe(
            """
            public sealed partial class Vm
            {
                [VeloxProperty] private global::System.Collections.ObjectModel.ObservableCollection<int> _items = [];
                private int Resets;
                partial void OnItemsResetInItems() => Resets++;
            }
            """);
        Assert.IsEmpty(expressionDiagnostics, GeneratorProbe.Describe(expressionDiagnostics));
        StringAssert.Contains(expressionGenerated, "EnsureSubscribed");
        StringAssert.Contains(expressionGenerated, "partial void OnItemsResetInItems();");

        var (blockDiagnostics, blockGenerated) = RunProbe(
            """
            public sealed partial class Vm
            {
                [VeloxProperty] private global::System.Collections.ObjectModel.ObservableCollection<int> _items = [];
                partial void OnItemAddedToItems(global::System.Collections.Generic.IEnumerable<int> items) { }
            }
            """);
        Assert.IsEmpty(blockDiagnostics, GeneratorProbe.Describe(blockDiagnostics));
        StringAssert.Contains(blockGenerated, "EnsureSubscribed");

        var (splitDiagnostics, splitGenerated) = RunProbe(
            """
            public sealed partial class Vm
            {
                [VeloxProperty] private global::System.Collections.ObjectModel.ObservableCollection<int> _items = [];
            }

            public sealed partial class Vm
            {
                partial void OnItemsResetInItems() { }
            }
            """);
        Assert.IsEmpty(splitDiagnostics, GeneratorProbe.Describe(splitDiagnostics));
        StringAssert.Contains(splitGenerated, "EnsureSubscribed",
            "a hook in another partial declaration of the same class must still count");

        var (nonSealedDiagnostics, nonSealedGenerated) = RunProbe(
            "public partial class Vm { [VeloxProperty] private global::System.Collections.ObjectModel.ObservableCollection<int> _items = []; }");
        Assert.IsEmpty(nonSealedDiagnostics, GeneratorProbe.Describe(nonSealedDiagnostics));
        StringAssert.Contains(nonSealedGenerated, "EnsureSubscribed");
        StringAssert.Contains(nonSealedGenerated, "virtual void OnCollectionChanged<T>");

        var (baseDiagnostics, baseGenerated) = RunProbe(
            """
            public abstract class Base
            {
                protected void OnCollectionChanged<T>(string propertyName, global::System.Collections.Specialized.NotifyCollectionChangedEventArgs e, global::System.Collections.Generic.IEnumerable<T>? oldItems, global::System.Collections.Generic.IEnumerable<T>? newItems) { }
            }

            public sealed partial class Vm : Base
            {
                [VeloxProperty] private global::System.Collections.ObjectModel.ObservableCollection<int> _items = [];
            }
            """);
        Assert.IsEmpty(baseDiagnostics, GeneratorProbe.Describe(baseDiagnostics));
        StringAssert.Contains(baseGenerated, "EnsureSubscribed");
        Assert.DoesNotContain("virtual void OnCollectionChanged<T>", baseGenerated,
            "the base already supplies the observer");
    }

    private static (IReadOnlyList<Microsoft.CodeAnalysis.Diagnostic> Diagnostics, string Generated) RunProbe(string members)
    {
        var source = $$"""
            using VeloxDev.MVVM;

            namespace Probe;

            {{members}}
            """;

        return GeneratorProbe.Run(new VeloxDev.Generators.MVVM(), source, "MvvmCollectionElisionProbe");
    }
}
