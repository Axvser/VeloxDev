using System.Collections.ObjectModel;
using System.Collections.Specialized;
using VeloxDev.MVVM;

namespace VeloxDev.Core.Test.MVVM;

/// <summary>Sealed generated collection fixture without hooks or overrides.</summary>
public sealed partial class SealedCollectionProbe
{
    [VeloxProperty] private ObservableCollection<int> _items = [];
}

/// <summary>Non-sealed generated collection fixture for exact-type allocation and derived override tests.</summary>
public partial class BaseCollectionProbe
{
    [VeloxProperty] private ObservableCollection<int> _items = [];
}

/// <summary>Generated collection fixture implementing all partial hooks.</summary>
public sealed partial class HookedCollectionProbe
{
    [VeloxProperty] private ObservableCollection<int> _items = [];

    /// <summary>Gets the items delivered to the add hook.</summary>
    public List<int> Added { get; } = [];
    /// <summary>Gets the number of remove hook calls.</summary>
    public int Removes { get; private set; }
    /// <summary>Gets the number of reset hook calls.</summary>
    public int Resets { get; private set; }
    /// <summary>Gets the number of move hook calls.</summary>
    public int Moves { get; private set; }

    partial void OnItemAddedToItems(IEnumerable<int> items) => Added.AddRange(items);
    partial void OnItemRemovedFromItems(IEnumerable<int> items) => Removes++;
    partial void OnItemMovedInItems(IEnumerable<int> items) => Moves++;
    partial void OnItemsResetInItems() => Resets++;
}

/// <summary>Derived fixture overriding the generated <c>OnCollectionChanged</c> observer.</summary>
public sealed class DerivedCollectionOverrideProbe : BaseCollectionProbe
{
    /// <summary>Gets the observer calls recorded by the derived override.</summary>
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

/// <summary>Allocation and observer guards for generated collection handlers.</summary>
[TestClass]
public class GeneratedCollectionAllocationTests
{
    private const int Iterations = 10_000;

    [TestMethod]
    public void ExactTypeWithoutHooks_AddRemove_DoesNotMakeTheHandlerAllocate()
    {
        var probe = new SealedCollectionProbe();
        _ = probe.Items;
        probe.Items.Add(1);
        probe.Items.RemoveAt(0);

        var plain = new ObservableCollection<int>();
        plain.Add(1);
        plain.RemoveAt(0);

        var trackedBytes = MeasureAddRemove(probe.Items);
        var plainBytes = MeasureAddRemove(plain);

        Assert.IsTrue(
            trackedBytes <= plainBytes,
            $"the generated handler added {trackedBytes - plainBytes} B per Add+Remove pair; with no override and no partial hook it must not allocate arrays");
    }

    [TestMethod]
    public void ExactNonSealedType_AddRemove_DoesNotMakeTheHandlerAllocate()
    {
        var probe = new BaseCollectionProbe();
        _ = probe.Items;
        probe.Items.Add(1);
        probe.Items.RemoveAt(0);

        var plain = new ObservableCollection<int>();
        plain.Add(1);
        plain.RemoveAt(0);

        var trackedBytes = MeasureAddRemove(probe.Items);
        var plainBytes = MeasureAddRemove(plain);

        Assert.IsTrue(
            trackedBytes <= plainBytes,
            $"the exact generated type added {trackedBytes - plainBytes} B per Add+Remove pair");
    }

    [TestMethod]
    public void PartialHooks_StillReceiveItemsAndActions()
    {
        var probe = new HookedCollectionProbe();
        _ = probe.Items;

        probe.Items.Add(1);
        probe.Items.Add(2);
        probe.Items.Remove(1);
        probe.Items[0] = 9;
        probe.Items.Clear();

        Assert.IsTrue(probe.Added.Contains(1) && probe.Added.Contains(2) && probe.Added.Contains(9));
        Assert.IsGreaterThan(0, probe.Removes);
        Assert.AreEqual(1, probe.Resets);
    }

    [TestMethod]
    public void DerivedOverride_StillReceivesOldAndNewItemsForEveryAction()
    {
        var probe = new DerivedCollectionOverrideProbe();
        _ = probe.Items;

        probe.Items.Add(1);
        probe.Items.Add(2);
        probe.Items[0] = 5;
        probe.Items.Move(0, 1);
        probe.Items.Remove(2);
        probe.Items.Clear();

        Assert.HasCount(6, probe.Observations);
        CollectionAssert.AreEqual(new[] { 1 }, probe.Observations[0].New);
        CollectionAssert.AreEqual(new[] { 1 }, probe.Observations[2].Old);
        CollectionAssert.AreEqual(new[] { 5 }, probe.Observations[2].New);
        CollectionAssert.AreEqual(new[] { 5 }, probe.Observations[3].New);
        CollectionAssert.AreEqual(new[] { 2 }, probe.Observations[4].Old);
        Assert.IsNull(probe.Observations[5].Old);
        Assert.IsNull(probe.Observations[5].New);
    }

    private static long MeasureAddRemove(ObservableCollection<int> items)
    {
        for (var i = 0; i < 256; i++)
        {
            items.Add(1);
            items.RemoveAt(0);
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < Iterations; i++)
        {
            items.Add(1);
            items.RemoveAt(0);
        }

        var after = GC.GetAllocatedBytesForCurrentThread();
        return (after - before) / Iterations;
    }
}
