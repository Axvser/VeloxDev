using System.Collections.ObjectModel;
using System.Collections.Specialized;
using VeloxDev.MVVM;

namespace VeloxDev.Core.Test.MVVM;

/// <summary>
/// The generated ObservableCollection getter must subscribe the tracker exactly once and keep notifying
/// add / remove / replace / reset after the handler delegate is cached. These tests pin the observable
/// contract of the generated property: every change reaches <c>OnCollectionChanged</c>, a replacement
/// moves the subscription to the new instance, and an empty collection is subscribed on its first read.
/// </summary>
[TestClass]
public sealed class GeneratedCollectionSubscriptionTests
{
    [TestMethod]
    public void AddRemoveReset_ReachTheGeneratedHandler()
    {
        var fixture = new TrackedCollectionFixture();
        var items = fixture.Items;

        items.Add(1);
        items.Add(2);
        items.Remove(1);
        items.Clear();

        Assert.AreEqual(2, fixture.CountOf(NotifyCollectionChangedAction.Add));
        Assert.AreEqual(1, fixture.CountOf(NotifyCollectionChangedAction.Remove));
        Assert.AreEqual(1, fixture.CountOf(NotifyCollectionChangedAction.Reset));
    }

    [TestMethod]
    public void EmptyCollection_IsSubscribedOnFirstRead()
    {
        var fixture = new TrackedCollectionFixture();
        Assert.AreEqual(0, fixture.Items.Count);
        Assert.AreEqual(0, fixture.CountOf(NotifyCollectionChangedAction.Add));

        fixture.Items.Add(7);

        Assert.AreEqual(1, fixture.CountOf(NotifyCollectionChangedAction.Add));
    }

    [TestMethod]
    public void RepeatedGetterReads_SubscribeOnlyOnce()
    {
        var fixture = new TrackedCollectionFixture();
        for (var index = 0; index < 16; index++)
        {
            _ = fixture.Items;
        }

        fixture.Items.Add(1);

        Assert.AreEqual(1, fixture.CountOf(NotifyCollectionChangedAction.Add));
    }

    [TestMethod]
    public void ReplacingCollection_MovesSubscriptionToTheNewInstance()
    {
        var fixture = new TrackedCollectionFixture();
        var original = fixture.Items;
        var replacement = new ObservableCollection<int>();

        fixture.Items = replacement;

        original.Add(1);
        replacement.Add(2);

        Assert.AreEqual(1, fixture.CountOf(NotifyCollectionChangedAction.Add),
            "only the replaced-in collection notifies");
        var observation = fixture.Last;
        Assert.AreEqual(nameof(TrackedCollectionFixture.Items), observation.Property);
        CollectionAssert.AreEqual(new object?[] { 2 }, observation.NewItems);
    }

    [TestMethod]
    public void ReplaceAction_CarriesTheOldAndNewItem()
    {
        var fixture = new TrackedCollectionFixture();
        fixture.Items.Add(1);
        fixture.ClearObservations();

        fixture.Items[0] = 9;

        Assert.AreEqual(1, fixture.CountOf(NotifyCollectionChangedAction.Replace));
        var observation = fixture.Last;
        CollectionAssert.AreEqual(new object?[] { 1 }, observation.OldItems);
        CollectionAssert.AreEqual(new object?[] { 9 }, observation.NewItems);
    }

    [TestMethod]
    public void EveryGeneratedCollectionProperty_IsTrackedIndependently()
    {
        var fixture = new TrackedCollectionFixture();

        fixture.Items.Add(1);
        fixture.Names.Add("a");
        fixture.Spare.Add(2);

        Assert.AreEqual(1, fixture.CountOf(nameof(TrackedCollectionFixture.Items)));
        Assert.AreEqual(1, fixture.CountOf(nameof(TrackedCollectionFixture.Names)));
        Assert.AreEqual(1, fixture.CountOf(nameof(TrackedCollectionFixture.Spare)));
        Assert.AreEqual(3, fixture.CountOf(NotifyCollectionChangedAction.Add));
    }

    [TestMethod]
    public void ExternalCollectionChangedSubscribers_StillReceiveEveryChange()
    {
        var fixture = new TrackedCollectionFixture();
        var external = 0;
        fixture.Items.CollectionChanged += (_, _) => external++;

        fixture.Items.Add(1);
        fixture.Items.Clear();

        Assert.AreEqual(2, external);
    }
}

/// <summary>The collection notification hook the generator detects in a base type.</summary>
public abstract class CollectionObservationBase
{
    private readonly List<Observation> observations = [];

    public IReadOnlyList<Observation> Observations => observations;

    public Observation Last => observations[observations.Count - 1];

    public int CountOf(NotifyCollectionChangedAction action)
        => observations.Count(observation => observation.Action == action);

    public int CountOf(string property)
        => observations.Count(observation => observation.Property == property);

    public void ClearObservations() => observations.Clear();

    protected void OnCollectionChanged<T>(
        string propertyName,
        NotifyCollectionChangedEventArgs e,
        IEnumerable<T>? oldItems,
        IEnumerable<T>? newItems)
        => observations.Add(new Observation(
            propertyName,
            e.Action,
            oldItems?.Cast<object?>().ToArray(),
            newItems?.Cast<object?>().ToArray()));

    public readonly record struct Observation(
        string Property,
        NotifyCollectionChangedAction Action,
        object?[]? OldItems,
        object?[]? NewItems);
}

/// <summary>Three tracked collections so the test can prove each generated property caches its own handler.</summary>
public sealed partial class TrackedCollectionFixture : CollectionObservationBase
{
    [VeloxProperty] private ObservableCollection<int> items = [];
    [VeloxProperty] private ObservableCollection<string> names = [];
    [VeloxProperty] private ObservableCollection<int> spare = [];
}
