using System.Collections.ObjectModel;
using System.Collections.Specialized;
using VeloxDev.MVVM;

namespace VeloxDev.Core.Test.MVVM;

/// <summary>Get-only generated collection property with all partial hooks implemented.</summary>
public sealed partial class GetOnlyHookedCollectionFixture
{
    private readonly ObservableCollection<int> _items = [1, 2];

    /// <summary>Gets the get-only generated collection property.</summary>
    [VeloxProperty]
    public partial ObservableCollection<int> Items { get; }

    /// <summary>Gets the items delivered to the add hook.</summary>
    public List<int> Added { get; } = [];

    /// <summary>Gets the items delivered to the remove hook.</summary>
    public List<int> Removed { get; } = [];

    /// <summary>Gets the number of move hook calls.</summary>
    public int Moves { get; private set; }

    /// <summary>Gets the number of reset hook calls.</summary>
    public int Resets { get; private set; }

    partial void OnItemAddedToItems(IEnumerable<int> items)
    {
        Added.AddRange(items);
    }

    partial void OnItemRemovedFromItems(IEnumerable<int> items) => Removed.AddRange(items);

    partial void OnItemMovedInItems(IEnumerable<int> items) => Moves++;

    partial void OnItemsResetInItems() => Resets++;
}

/// <summary>Get-only generated collection property observed by a base's real <c>OnCollectionChanged</c>.</summary>
public sealed partial class GetOnlyBaseObservedCollectionFixture : CollectionObservationBase
{
    private readonly ObservableCollection<int> _items = [10];

    /// <summary>Gets the get-only generated collection property.</summary>
    [VeloxProperty]
    public partial ObservableCollection<int> Items { get; }
}

[TestClass]
public class GeneratedNativeGetOnlyCollectionTests
{
    [TestMethod]
    public void GetOnlyCollectionProperty_CompilesAndFiresPartialHooks()
    {
        var fixture = new GetOnlyHookedCollectionFixture();

        fixture.Items.Add(3);
        fixture.Items.Remove(1);
        fixture.Items[0] = 7;
        fixture.Items.Move(0, 1);
        fixture.Items.Clear();

        CollectionAssert.Contains(fixture.Added, 3);
        CollectionAssert.Contains(fixture.Added, 7);
        CollectionAssert.Contains(fixture.Removed, 1);
        CollectionAssert.Contains(fixture.Removed, 2);
        Assert.AreEqual(1, fixture.Moves);
        Assert.AreEqual(1, fixture.Resets);
    }

    [TestMethod]
    public void GetOnlyCollectionProperty_NotifiesBaseObserverAndHooks()
    {
        var fixture = new GetOnlyBaseObservedCollectionFixture();
        var items = fixture.Items;

        items.Add(20);
        items.Remove(10);

        Assert.AreEqual(1, fixture.CountOf(NotifyCollectionChangedAction.Add));
        Assert.AreEqual(1, fixture.CountOf(NotifyCollectionChangedAction.Remove));
        var addObservation = fixture.Observations[0];
        Assert.AreEqual(nameof(GetOnlyBaseObservedCollectionFixture.Items), addObservation.Property);
        CollectionAssert.AreEqual(new object?[] { 20 }, addObservation.NewItems);
        var removeObservation = fixture.Observations[1];
        CollectionAssert.AreEqual(new object?[] { 10 }, removeObservation.OldItems);
    }

    [TestMethod]
    public void Generator_EmitsFullHandlerForGetOnlyCollectionProperty()
    {
        var (diagnostics, generated) = GeneratorProbe.Run(
            new VeloxDev.Generators.MVVM(),
            """
            using System.Collections.Generic;
            using System.Collections.ObjectModel;
            using VeloxDev.MVVM;

            namespace Probe;

            public sealed partial class Vm
            {
                private readonly ObservableCollection<int> _items = [1];

                [VeloxProperty]
                public partial ObservableCollection<int> Items { get; }

                partial void OnItemAddedToItems(IEnumerable<int> items) => _ = items;
            }
            """,
            "MvvmGetOnlyCollectionProbe");

        Assert.IsEmpty(diagnostics, GeneratorProbe.Describe(diagnostics));
        StringAssert.Contains(generated, "ObservableCollectionTracker.EnsureSubscribed(_items, ItemsCollectionChangedHandler);");
        StringAssert.Contains(generated, "private void OnItemsCollectionChanged(");
        StringAssert.Contains(generated, "partial void OnItemAddedToItems(");
        StringAssert.Contains(generated, "partial void OnItemRemovedFromItems(");
        StringAssert.Contains(generated, "partial void OnItemMovedInItems(");
        StringAssert.Contains(generated, "partial void OnItemsResetInItems(");
        Assert.DoesNotContain("Unsubscribe(", generated, "a get-only property has no setter path to unsubscribe");
    }
}
