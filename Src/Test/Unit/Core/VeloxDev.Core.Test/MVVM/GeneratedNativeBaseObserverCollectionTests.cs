using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Reflection;
using System.Runtime.CompilerServices;
using VeloxDev.MVVM;

namespace VeloxDev.Core.Test.MVVM;

/// <summary>Base with a real <c>OnCollectionChanged</c> that records ordered base and hook events.</summary>
public abstract class OrderedCollectionObservationBase
{
    private readonly List<string> _events = [];

    /// <summary>Gets the recorded base and hook events in call order.</summary>
    public IReadOnlyList<string> Events => _events;

    protected void OnCollectionChanged<T>(
        string propertyName,
        NotifyCollectionChangedEventArgs e,
        IEnumerable<T>? oldItems,
        IEnumerable<T>? newItems)
        => _events.Add(
            $"base:{e.Action}:{(oldItems is null ? "-" : string.Join(",", oldItems))}:{(newItems is null ? "-" : string.Join(",", newItems))}");

    protected void RecordHook(string entry) => _events.Add(entry);
}

/// <summary>Base-observer fixture implementing every partial collection hook.</summary>
public sealed partial class BaseObservedHookedFixture : OrderedCollectionObservationBase
{
    [VeloxProperty] private ObservableCollection<int> _items = [];

    partial void OnItemAddedToItems(IEnumerable<int> items) => RecordHook($"hook:add:{string.Join(",", items)}");

    partial void OnItemRemovedFromItems(IEnumerable<int> items) => RecordHook($"hook:remove:{string.Join(",", items)}");

    partial void OnItemMovedInItems(IEnumerable<int> items) => RecordHook($"hook:move:{string.Join(",", items)}");

    partial void OnItemsResetInItems() => RecordHook("hook:reset");
}

/// <summary>Minimal collection source that raises the exact event args supplied by the test.</summary>
public sealed class ManualNotifyCollection : IEnumerable<int>, INotifyCollectionChanged
{
    private NotifyCollectionChangedEventHandler? _collectionChanged;

    /// <inheritdoc />
    public event NotifyCollectionChangedEventHandler? CollectionChanged
    {
        add => _collectionChanged += value;
        remove => _collectionChanged -= value;
    }

    /// <summary>Raises <see cref="CollectionChanged"/> with the given arguments.</summary>
    public void Raise(NotifyCollectionChangedEventArgs args) => _collectionChanged?.Invoke(this, args);

    /// <inheritdoc />
    public IEnumerator<int> GetEnumerator() => Enumerable.Empty<int>().GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>Base-observer fixture with hooks used for unusual collection event arguments.</summary>
public sealed partial class UnusualEventArgsBaseObserverFixture : CollectionObservationBase
{
    [VeloxProperty] private ManualNotifyCollection _items = new();

    /// <summary>Gets the collection instance whose events the test raises.</summary>
    public ManualNotifyCollection Source => _items;

    /// <summary>Gets the hook entries recorded by collection item hooks.</summary>
    public List<string> HookLog { get; } = [];

    partial void OnItemAddedToItems(IEnumerable<int> items) => HookLog.Add("add");

    partial void OnItemRemovedFromItems(IEnumerable<int> items) => HookLog.Add("remove");

    partial void OnItemMovedInItems(IEnumerable<int> items) => HookLog.Add("move");

    partial void OnItemsResetInItems() => HookLog.Add("reset");
}

/// <summary>Base observer that allocates nothing so generated handler allocations can be compared.</summary>
public abstract class CountingCollectionObservationBase
{
    /// <summary>Gets the number of base observer calls.</summary>
    public int ObserverCalls { get; private set; }

    protected void OnCollectionChanged<T>(
        string propertyName,
        NotifyCollectionChangedEventArgs e,
        IEnumerable<T>? oldItems,
        IEnumerable<T>? newItems)
        => ObserverCalls++;
}

/// <summary>Base-observer fixture with non-allocating hooks.</summary>
public sealed partial class SilentHookedBaseCollectionFixture : CountingCollectionObservationBase
{
    [VeloxProperty] private ObservableCollection<int> _items = [];

    partial void OnItemAddedToItems(IEnumerable<int> items) => _ = items;

    partial void OnItemRemovedFromItems(IEnumerable<int> items) => _ = items;

    partial void OnItemMovedInItems(IEnumerable<int> items) => _ = items;

    partial void OnItemsResetInItems()
    {
    }
}

/// <summary>Base-observer fixture without hooks.</summary>
public sealed partial class PlainBaseCollectionFixture : CountingCollectionObservationBase
{
    [VeloxProperty] private ObservableCollection<int> _items = [];
}

[TestClass]
public class GeneratedNativeBaseObserverCollectionTests
{
    private const int Iterations = 10_000;

    [TestMethod]
    public void BaseObserverAndHooks_ReceiveItemsForEveryActionInOrder()
    {
        var fixture = new BaseObservedHookedFixture();

        fixture.Items.Add(1);
        fixture.Items.Add(2);
        fixture.Items[0] = 5;
        fixture.Items.Move(0, 1);
        fixture.Items.Remove(2);
        fixture.Items.Clear();

        var events = fixture.Events;
        Assert.HasCount(13, events);
        Assert.AreEqual("base:Add:-:1", events[0]);
        Assert.AreEqual("hook:add:1", events[1]);
        Assert.AreEqual("base:Add:-:2", events[2]);
        Assert.AreEqual("hook:add:2", events[3]);
        Assert.AreEqual("base:Replace:1:5", events[4]);
        Assert.AreEqual("hook:remove:1", events[5]);
        Assert.AreEqual("hook:add:5", events[6]);
        StringAssert.StartsWith(events[7], "base:Move:");
        StringAssert.EndsWith(events[7], ":5");
        Assert.AreEqual("hook:move:5", events[8]);
        Assert.AreEqual("base:Remove:2:-", events[9]);
        Assert.AreEqual("hook:remove:2", events[10]);
        Assert.AreEqual("base:Reset:-:-", events[11]);
        Assert.AreEqual("hook:reset", events[12]);
    }

    [TestMethod]
    public void BaseObserver_IsCalledForUnusualAddAndMoveWithNullItems()
    {
        var fixture = new UnusualEventArgsBaseObserverFixture();
        var source = fixture.Source;
        _ = fixture.Items;

        source.Raise(CreateActionOnlyArgs(NotifyCollectionChangedAction.Add));
        source.Raise(CreateActionOnlyArgs(NotifyCollectionChangedAction.Move));

        Assert.HasCount(2, fixture.Observations);
        Assert.AreEqual(NotifyCollectionChangedAction.Add, fixture.Observations[0].Action);
        Assert.IsNull(fixture.Observations[0].OldItems);
        Assert.IsNull(fixture.Observations[0].NewItems);
        Assert.AreEqual(NotifyCollectionChangedAction.Move, fixture.Observations[1].Action);
        Assert.IsNull(fixture.Observations[1].OldItems);
        Assert.IsNull(fixture.Observations[1].NewItems);
        Assert.IsEmpty(fixture.HookLog, "hooks guarded by e.NewItems/e.OldItems stay silent");
    }

    [TestMethod]
    public void HookedBaseObserver_DoesNotDoubleEnumerateForAddAndRemove()
    {
        var plain = new PlainBaseCollectionFixture();
        var hooked = new SilentHookedBaseCollectionFixture();
        _ = plain.Items;
        _ = hooked.Items;
        plain.Items.Add(1);
        plain.Items.RemoveAt(0);
        hooked.Items.Add(1);
        hooked.Items.RemoveAt(0);

        var plainBytes = MeasureAddRemove(plain.Items);
        var hookedBytes = MeasureAddRemove(hooked.Items);

        Assert.IsTrue(
            hookedBytes <= plainBytes,
            $"the hooked handler allocated {hookedBytes - plainBytes} B more per Add+Remove pair than the plain handler");
        Assert.IsGreaterThan(0, plain.ObserverCalls);
        Assert.IsGreaterThan(0, hooked.ObserverCalls);
    }

    [TestMethod]
    public void Generator_SharesEnumeratedItemsBetweenBaseObserverAndHooks()
    {
        var (diagnostics, generated) = GeneratorProbe.Run(
            new VeloxDev.Generators.MVVM(),
            """
            using System.Collections.Generic;
            using System.Collections.ObjectModel;
            using System.Collections.Specialized;
            using VeloxDev.MVVM;

            namespace Probe;

            public abstract class Base
            {
                protected void OnCollectionChanged<T>(string propertyName, NotifyCollectionChangedEventArgs e, IEnumerable<T>? oldItems, IEnumerable<T>? newItems) { }
            }

            public sealed partial class Vm : Base
            {
                [VeloxProperty] private ObservableCollection<int> _items = [];

                partial void OnItemAddedToItems(IEnumerable<int> items) { }
                partial void OnItemRemovedFromItems(IEnumerable<int> items) { }
                partial void OnItemMovedInItems(IEnumerable<int> items) { }
                partial void OnItemsResetInItems() { }
            }
            """,
            "MvvmBaseObserverSharingProbe");

        Assert.IsEmpty(diagnostics, GeneratorProbe.Describe(diagnostics));
        StringAssert.Contains(generated, "OnCollectionChanged(nameof(Items), e, oldItems, newItems);");
        StringAssert.Contains(generated, "OnItemAddedToItems(newItems!);");
        StringAssert.Contains(generated, "OnItemRemovedFromItems(oldItems!);");
        StringAssert.Contains(generated, "OnItemMovedInItems(newItems!);");
        Assert.DoesNotContain("OnItemAddedToItems(EnumerateItems(e.", generated);
        Assert.DoesNotContain("OnItemRemovedFromItems(EnumerateItems(e.", generated);
        Assert.DoesNotContain("OnItemMovedInItems(EnumerateItems(e.", generated);
    }

    private static NotifyCollectionChangedEventArgs CreateActionOnlyArgs(NotifyCollectionChangedAction action)
    {
        var args = (NotifyCollectionChangedEventArgs)RuntimeHelpers.GetUninitializedObject(
            typeof(NotifyCollectionChangedEventArgs));
        typeof(NotifyCollectionChangedEventArgs)
            .GetField("_action", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(args, action);
        return args;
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
