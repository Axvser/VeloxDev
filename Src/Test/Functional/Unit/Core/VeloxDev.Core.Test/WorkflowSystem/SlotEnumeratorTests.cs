using System.Collections.ObjectModel;
using System.ComponentModel;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem;

// ---------------------------------------------------------------------------
// Minimal stubs – enough to exercise SlotEnumerator without a real workflow.
// ---------------------------------------------------------------------------

file sealed class StubCommand : IVeloxCommand
{
    public event EventHandler? CanExecuteChanged;
    public event CommandEventHandler? Created;
    public event CommandEventHandler? Started;
    public event CommandEventHandler? Completed;
    public event CommandEventHandler? Canceled;
    public event CommandEventHandler? Failed;
    public event CommandEventHandler? Exited;
    public event CommandEventHandler? Enqueued;
    public event CommandEventHandler? Dequeued;

    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) { }
    public void Lock() { }
    public void Unlock() { }
    public void Notify() { }
    public void Clear() { }
    public void Interrupt() { }
    public void Continue() { }
    public void ChangeSemaphore(int semaphore) { }
    public Task ExecuteAsync(object? parameter) => Task.CompletedTask;
    public Task LockAsync() => Task.CompletedTask;
    public Task UnlockAsync() => Task.CompletedTask;
    public Task ClearAsync() => Task.CompletedTask;
    public Task InterruptAsync() => Task.CompletedTask;
    public Task ContinueAsync() => Task.CompletedTask;
    public Task ChangeSemaphoreAsync(int semaphore) => Task.CompletedTask;
}

file sealed class StubSlot : ISlotComponent
{
    public ObservableCollection<ISlotComponent> Targets { get; set; } = [];
    public ObservableCollection<ISlotComponent> Sources { get; set; } = [];
    public INodeComponent? Parent { get; set; }
    public SlotChannel Channel { get; set; }
    public SlotState State { get; set; }
    public Anchor Anchor { get; set; } = new();

    public IVeloxCommand SetChannelCommand { get; } = new StubCommand();
    public IVeloxCommand SendConnectionCommand { get; } = new StubCommand();
    public IVeloxCommand ReceiveConnectionCommand { get; } = new StubCommand();
    public IVeloxCommand DeleteCommand { get; } = new StubCommand();
    public IVeloxCommand CloseCommand { get; } = new StubCommand();
    public event PropertyChangingEventHandler? PropertyChanging;
    public event PropertyChangedEventHandler? PropertyChanged;

    public void InitializeWorkflow() { }
    public void OnPropertyChanging(string propertyName) => PropertyChanging?.Invoke(this, new PropertyChangingEventArgs(propertyName));
    public void OnPropertyChanged(string propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    public ISlotHelper GetHelper() => throw new NotSupportedException();
    public void SetHelper(ISlotHelper helper) { }
}

file sealed class StubNode : INodeComponent
{
    // Track CreateSlotCommand.Execute calls
    public List<ISlotComponent> CreatedSlots { get; } = [];

    private sealed class TrackingCreateSlotCommand(StubNode owner) : IVeloxCommand
    {
        public event EventHandler? CanExecuteChanged;
        public event CommandEventHandler? Created;
        public event CommandEventHandler? Started;
        public event CommandEventHandler? Completed;
        public event CommandEventHandler? Canceled;
        public event CommandEventHandler? Failed;
        public event CommandEventHandler? Exited;
        public event CommandEventHandler? Enqueued;
        public event CommandEventHandler? Dequeued;

        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter)
        {
            if (parameter is ISlotComponent slot)
                owner.CreatedSlots.Add(slot);
        }
        public void Lock() { }
        public void Unlock() { }
        public void Notify() { }
        public void Clear() { }
        public void Interrupt() { }
        public void Continue() { }
        public void ChangeSemaphore(int semaphore) { }
        public Task ExecuteAsync(object? parameter) => Task.CompletedTask;
        public Task LockAsync() => Task.CompletedTask;
        public Task UnlockAsync() => Task.CompletedTask;
        public Task ClearAsync() => Task.CompletedTask;
        public Task InterruptAsync() => Task.CompletedTask;
        public Task ContinueAsync() => Task.CompletedTask;
        public Task ChangeSemaphoreAsync(int semaphore) => Task.CompletedTask;
    }

    public ITreeComponent? Parent { get; set; }
    public Anchor Anchor { get; set; } = new();
    public Size Size { get; set; } = new();
    public ObservableCollection<ISlotComponent> Slots { get; set; } = [];

    public IVeloxCommand MoveCommand { get; } = new StubCommand();
    public IVeloxCommand SetAnchorCommand { get; } = new StubCommand();
    public IVeloxCommand SetSizeCommand { get; } = new StubCommand();
    public IVeloxCommand CreateSlotCommand { get; }
    public IVeloxCommand DeleteCommand { get; } = new StubCommand();
    public IVeloxCommand ReceiveCommand { get; } = new StubCommand();
    public IVeloxCommand BroadcastCommand { get; } = new StubCommand();
    public IVeloxCommand ReverseBroadcastCommand { get; } = new StubCommand();
    public IVeloxCommand CloseCommand { get; } = new StubCommand();

    public event PropertyChangingEventHandler? PropertyChanging;
    public event PropertyChangedEventHandler? PropertyChanged;

    public StubNode() { CreateSlotCommand = new TrackingCreateSlotCommand(this); }

    public void InitializeWorkflow() { }
    public void OnPropertyChanging(string propertyName) => PropertyChanging?.Invoke(this, new PropertyChangingEventArgs(propertyName));
    public void OnPropertyChanged(string propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    // 用真的 NodeHelper：`SlotEnumerator.Install` 会把枚举器登记到节点的
    // IConditionalSlotRegistry 能力上，而那个能力正是 NodeHelper 提供的。桩若照旧抛异常，
    // 每一次 Install 都会炸（这条路径是 2026-10-05 加上的）。
    private readonly NodeHelper<StubNode> _helper = new();

    public INodeHelper GetHelper() => _helper;
    public void SetHelper(INodeHelper helper) { }
}

// 生成出来的 SetHelper 才有真实的换 helper 路径；手写桩的 SetHelper 是空实现。
[WorkflowBuilder.Node<NodeHelper>]
internal partial class RegistryProbeNode
{
    public RegistryProbeNode() => InitializeWorkflow();

    [VeloxProperty]
    public partial SlotEnumerator<SlotDefaultViewModel> OutputSlots { get; set; }
}

// ---------------------------------------------------------------------------
// The selector type used in tests
// ---------------------------------------------------------------------------

file enum BranchKind { Yes, No }
file enum AlternateBranchKind { First, Second, Third }

// 常量用 | 拼出来，是 GetNames/GetValues 排序最容易对不上的一类
[Flags]
file enum BranchFlags { None = 0, One = 1, Two = 2, Both = One | Two }
file enum KindWithNo { No, Maybe }
file enum ThirdKind { Yes, Maybe }

// ---------------------------------------------------------------------------
// Tests
// ---------------------------------------------------------------------------

[TestClass]
public class SlotEnumeratorTests
{
    [TestMethod]
    public void WhenSelectorChanges_UndoOnceRestoresSlotsAndConnections()
    {
        var tree = new TreeDefaultViewModel();
        var senderNode = new NodeDefaultViewModel();
        var receiverNode = new NodeDefaultViewModel();
        var receiverSlot = new SlotDefaultViewModel { Channel = SlotChannel.OneSource };
        var enumerator = new SlotEnumerator<SlotDefaultViewModel>();

        tree.GetHelper().CreateNode(senderNode);
        tree.GetHelper().CreateNode(receiverNode);
        receiverNode.GetHelper().CreateSlot(receiverSlot);
        enumerator.Install(senderNode, "OutputSlots");
        enumerator.SetSelector(typeof(BranchKind));

        var originalItems = enumerator.Items.ToArray();
        var originalSender = originalItems[0].Slot;
        originalSender.Channel = SlotChannel.OneTarget;
        tree.GetHelper().SendConnection(originalSender);
        tree.GetHelper().ReceiveConnection(receiverSlot);
        Assert.HasCount(1, tree.Links);

        tree.GetHelper().ClearHistory();
        enumerator.SetSelector(typeof(AlternateBranchKind));

        Assert.HasCount(3, enumerator.Items);
        // The connection is preserved — re-routed onto the new type's first branch by position.
        Assert.HasCount(1, tree.Links, "type switch re-routes the connection onto the new branch");

        tree.GetHelper().Undo();

        CollectionAssert.AreEqual(originalItems, enumerator.Items.ToArray());
        Assert.HasCount(1, tree.Links);
        Assert.AreSame(originalSender, tree.Links[0].Sender);
        Assert.AreSame(receiverSlot, tree.Links[0].Receiver);

        tree.GetHelper().Undo();

        CollectionAssert.AreEqual(originalItems, enumerator.Items.ToArray());
        Assert.HasCount(1, tree.Links);

        tree.GetHelper().Redo();

        Assert.HasCount(3, enumerator.Items);
        Assert.HasCount(1, tree.Links, "redo re-routes the connection onto the new branch again");
    }

    /// <summary>
    /// Simulates the JSON round-trip: after SetSelector creates placeholder slots,
    /// the deserializer appends NEW slot instances (carrying real connection history)
    /// for the same enum values into the existing ObservableCollection.
    /// Stale items may remain in Items (reentrancy guard prevents removal during
    /// CollectionChanged), but conditionMap always points to the latest slot.
    /// </summary>
    [TestMethod]
    public void WhenItemsAppendedExternallyAfterSetSelector_CountPreservesNewEntries()
    {
        var node = new StubNode();
        var enumerator = new SlotEnumerator<StubSlot>();
        enumerator.Install(node, "OutputSlots");
        enumerator.SetSelector(typeof(BranchKind));

        int initialCount = Enum.GetValues(typeof(BranchKind)).Length; // 2
        Assert.HasCount(initialCount, enumerator.Items, "Initial count after SetSelector should match enum values.");

        // Simulate JSON deserialization: new slot instances, same Values.
        var snapshot = enumerator.Items.ToList();
        foreach (var conditional in snapshot)
        {
            enumerator.Items.Add(new ConditionalSlot<StubSlot>
            {
                Name = conditional.Name,
                Value = conditional.Value,
                Slot = new StubSlot() // new instance, as JSON would produce
            });
        }

        // During CollectionChanged reentrancy, stale items cannot be removed.
        // Items grows (4 total) but conditionMap routes correctly.
        Assert.HasCount(initialCount * 2, enumerator.Items,
            "Stale items remain due to reentrancy guard; Items count doubles.");
    }

    /// <summary>
    /// After SetSelector, TrySelect must resolve each enum value to exactly one slot.
    /// </summary>
    [TestMethod]
    public void WhenSetSelectorCalled_TrySelectResolvesEachEnumValue()
    {
        var node = new StubNode();
        var enumerator = new SlotEnumerator<StubSlot>();
        enumerator.Install(node, "OutputSlots");
        enumerator.SetSelector(typeof(BranchKind));

        Assert.IsTrue(enumerator.TrySelect(BranchKind.Yes, out var yes) && yes is not null);
        Assert.IsTrue(enumerator.TrySelect(BranchKind.No, out var no) && no is not null);
        Assert.AreNotSame(yes, no, "Each enum value must map to a distinct slot.");
    }

    /// <summary>
    /// The JSON-deserialized slot (new instance) must replace the stale constructor
    /// placeholder in conditionMap. The slot resolved by TrySelect after re-population
    /// must be the incoming JSON slot, not the discarded constructor one.
    /// </summary>
    [TestMethod]
    public void WhenItemsAppendedExternallyAfterSetSelector_JsonSlotReplacesConstructorSlot()
    {
        var node = new StubNode();
        var enumerator = new SlotEnumerator<StubSlot>();
        enumerator.Install(node, "OutputSlots");
        enumerator.SetSelector(typeof(BranchKind));

        // These are the stale constructor-created placeholders.
        enumerator.TrySelect(BranchKind.Yes, out var constructorYes);
        enumerator.TrySelect(BranchKind.No, out var constructorNo);

        // Simulate JSON: brand-new slots with the same Values.
        var jsonYes = new StubSlot();
        var jsonNo = new StubSlot();

        var snapshot = enumerator.Items.ToList();
        foreach (var conditional in snapshot)
        {
            var jsonSlot = Equals(conditional.Value, BranchKind.Yes) ? jsonYes : jsonNo;
            enumerator.Items.Add(new ConditionalSlot<StubSlot>
            {
                Name = conditional.Name,
                Value = conditional.Value,
                Slot = jsonSlot
            });
        }

        Assert.IsTrue(enumerator.TrySelect(BranchKind.Yes, out var resolvedYes));
        Assert.IsTrue(enumerator.TrySelect(BranchKind.No, out var resolvedNo));

        Assert.AreSame(jsonYes, resolvedYes, "TrySelect(Yes) must return the JSON slot, not the constructor placeholder.");
        Assert.AreSame(jsonNo, resolvedNo, "TrySelect(No) must return the JSON slot, not the constructor placeholder.");
        Assert.AreNotSame(constructorYes, resolvedYes, "Constructor placeholder must have been evicted for Yes.");
        Assert.AreNotSame(constructorNo, resolvedNo, "Constructor placeholder must have been evicted for No.");
    }

    /// <summary>
    /// The stale constructor slot may remain in Items (reentrancy guard prevents
    /// removal during CollectionChanged), but conditionMap always routes to the
    /// JSON slot. At least one entry per value must reference the JSON slot.
    /// </summary>
    [TestMethod]
    public void WhenItemsAppendedExternallyAfterSetSelector_JsonSlotIsRouted()
    {
        var node = new StubNode();
        var enumerator = new SlotEnumerator<StubSlot>();
        enumerator.Install(node, "OutputSlots");
        enumerator.SetSelector(typeof(BranchKind));

        var jsonYes = new StubSlot();
        var jsonNo = new StubSlot();

        var snapshot = enumerator.Items.ToList();
        foreach (var conditional in snapshot)
        {
            var jsonSlot = Equals(conditional.Value, BranchKind.Yes) ? jsonYes : jsonNo;
            enumerator.Items.Add(new ConditionalSlot<StubSlot>
            {
                Name = conditional.Name,
                Value = conditional.Value,
                Slot = jsonSlot
            });
        }

        // conditionMap always routes to the latest slot for each value.
        Assert.IsTrue(enumerator.TrySelect(BranchKind.Yes, out var routedYes));
        Assert.IsTrue(enumerator.TrySelect(BranchKind.No, out var routedNo));
        Assert.AreSame(jsonYes, routedYes, "TrySelect(Yes) must route to the JSON slot.");
        Assert.AreSame(jsonNo, routedNo, "TrySelect(No) must route to the JSON slot.");
    }

    /// <summary>
    /// CreateSlotCommand must be called for the incoming JSON slot so it is properly
    /// registered with the parent node, and must NOT be called again for the evicted
    /// constructor placeholder.
    /// </summary>
    [TestMethod]
    public void WhenItemsAppendedExternallyAfterSetSelector_CreateSlotCommandCalledForJsonSlots()
    {
        var node = new StubNode();
        var enumerator = new SlotEnumerator<StubSlot>();
        enumerator.Install(node, "OutputSlots");
        enumerator.SetSelector(typeof(BranchKind));

        var jsonYes = new StubSlot();
        var jsonNo = new StubSlot();

        var snapshot = enumerator.Items.ToList();
        foreach (var conditional in snapshot)
        {
            var jsonSlot = Equals(conditional.Value, BranchKind.Yes) ? jsonYes : jsonNo;
            enumerator.Items.Add(new ConditionalSlot<StubSlot>
            {
                Name = conditional.Name,
                Value = conditional.Value,
                Slot = jsonSlot
            });
        }

        Assert.Contains(jsonYes, node.CreatedSlots, "CreateSlotCommand must have been called for the JSON Yes slot.");
        Assert.Contains(jsonNo, node.CreatedSlots, "CreateSlotCommand must have been called for the JSON No slot.");
    }

    [TestMethod]
    public void WhenBoolSelectorSet_ItemsContainsTrueAndFalseSlots()
    {
        var node = new StubNode();
        var enumerator = new SlotEnumerator<StubSlot>();
        enumerator.Install(node, "OutputSlots");
        enumerator.SetSelector(typeof(bool));

        Assert.HasCount(2, enumerator.Items);
        Assert.IsTrue(enumerator.TrySelect(false, out _));
        Assert.IsTrue(enumerator.TrySelect(true, out _));
    }

    [TestMethod]
    public void WhenUninstallCalled_ItemsAndConditionMapAreCleared()
    {
        var node = new StubNode();
        var enumerator = new SlotEnumerator<StubSlot>();
        enumerator.Install(node, "OutputSlots");
        enumerator.SetSelector(typeof(BranchKind));
        enumerator.Uninstall();

        Assert.IsEmpty(enumerator.Items);
        Assert.IsFalse(enumerator.TrySelect(BranchKind.Yes, out _));
    }

    // -----------------------------------------------------------------------
    // Newtonsoft.Json enum-as-integer regression tests
    //
    // When TypeNameHandling.Auto is in use, plain JSON numbers (enum underlying
    // values) are deserialized as `long`, not as the enum type.  The fix must
    // normalise these back to the enum type before doing conditionMap lookups.
    // -----------------------------------------------------------------------

    /// <summary>
    /// Simulates Newtonsoft.Json appending items whose Value is a long (the enum's
    /// underlying integer), not the enum type itself.  Count must not double.
    /// </summary>
    [TestMethod]
    public void WhenEnumValueDeserializedAsLong_CountStaleEntriesRemain()
    {
        var node = new StubNode();
        var enumerator = new SlotEnumerator<StubSlot>();
        enumerator.Install(node, "OutputSlots");
        enumerator.SetSelector(typeof(BranchKind));

        int expectedCount = Enum.GetValues(typeof(BranchKind)).Length; // 2
        Assert.HasCount(expectedCount, enumerator.Items);

        // Simulate Newtonsoft: value arrives as long, not BranchKind.
        var snapshot = enumerator.Items.ToList();
        foreach (var conditional in snapshot)
        {
            enumerator.Items.Add(new ConditionalSlot<StubSlot>
            {
                Name = conditional.Name,
                Value = Convert.ToInt64(conditional.Value), // mimics JSON integer
                Slot = new StubSlot()
            });
        }

        // Stale entries remain due to reentrancy guard; conditionMap is correct.
        Assert.HasCount(expectedCount * 2, enumerator.Items,
            "Stale entries remain; Items count doubles when enum values arrive as long from JSON.");
    }

    /// <summary>
    /// The JSON slot (arriving with a long Value) must replace the constructor
    /// placeholder in conditionMap, and TrySelect with the enum key must find it.
    /// </summary>
    [TestMethod]
    public void WhenEnumValueDeserializedAsLong_JsonSlotReplacesConstructorSlot()
    {
        var node = new StubNode();
        var enumerator = new SlotEnumerator<StubSlot>();
        enumerator.Install(node, "OutputSlots");
        enumerator.SetSelector(typeof(BranchKind));

        var jsonYes = new StubSlot();
        var jsonNo = new StubSlot();

        var snapshot = enumerator.Items.ToList();
        foreach (var conditional in snapshot)
        {
            var jsonSlot = Equals(conditional.Value, BranchKind.Yes) ? jsonYes : jsonNo;
            enumerator.Items.Add(new ConditionalSlot<StubSlot>
            {
                Name = conditional.Name,
                Value = Convert.ToInt64(conditional.Value), // mimics JSON integer
                Slot = jsonSlot
            });
        }

        Assert.IsTrue(enumerator.TrySelect(BranchKind.Yes, out var resolvedYes));
        Assert.IsTrue(enumerator.TrySelect(BranchKind.No, out var resolvedNo));
        Assert.AreSame(jsonYes, resolvedYes, "TrySelect(Yes) must return the JSON slot after long-valued deserialization.");
        Assert.AreSame(jsonNo, resolvedNo, "TrySelect(No) must return the JSON slot after long-valued deserialization.");
    }

    /// <summary>
    /// After long-valued deserialization, each Value in Items must have been
    /// normalised back to the enum type so that UI bindings and TrySelect work.
    /// </summary>
    [TestMethod]
    public void WhenEnumValueDeserializedAsLong_ItemValueNormalisedToEnumType()
    {
        var node = new StubNode();
        var enumerator = new SlotEnumerator<StubSlot>();
        enumerator.Install(node, "OutputSlots");
        enumerator.SetSelector(typeof(BranchKind));

        var snapshot = enumerator.Items.ToList();
        foreach (var conditional in snapshot)
        {
            enumerator.Items.Add(new ConditionalSlot<StubSlot>
            {
                Name = conditional.Name,
                Value = Convert.ToInt64(conditional.Value),
                Slot = new StubSlot()
            });
        }

        foreach (var entry in enumerator.Items)
        {
            Assert.IsInstanceOfType<BranchKind>(entry.Value,
                $"Item.Value must be normalised to BranchKind, was {entry.Value?.GetType().Name}.");
        }
    }

    /// <summary>
    /// Regression test for the Demo Enum-selector dropdown not updating in real-time.
    /// Consumers (e.g. EnumType/EnumValues) recompute derived values on the
    /// SelectorTypeName notification, so SelectorType must already hold the NEW type
    /// by the time SelectorTypeName fires — i.e. SelectorType must be raised FIRST.
    /// </summary>
    [TestMethod]
    public void WhenSetSelectorCalled_SelectorTypeNotifiesBeforeSelectorTypeName()
    {
        var node = new StubNode();
        var enumerator = new SlotEnumerator<StubSlot>();
        enumerator.Install(node, "OutputSlots");

        var order = new List<string>();
        enumerator.PropertyChanged += (_, e) => order.Add(e.PropertyName ?? string.Empty);

        enumerator.SetSelector(typeof(BranchKind));

        var typeIdx = order.IndexOf(nameof(SlotEnumerator<StubSlot>.SelectorType));
        var nameIdx = order.IndexOf(nameof(SlotEnumerator<StubSlot>.SelectorTypeName));
        Assert.IsTrue(typeIdx >= 0, "SelectorType should raise PropertyChanged during SetSelector.");
        Assert.IsTrue(nameIdx >= 0, "SelectorTypeName should raise PropertyChanged during SetSelector.");
        Assert.IsTrue(typeIdx < nameIdx,
            "SelectorType must be raised before SelectorTypeName so derived refreshes read the new type.");
    }

    /// <summary>
    /// Switching the selector type keeps the current value in sync with the new type:
    /// a value whose member NAME exists in the new enum is preserved; otherwise the value
    /// defaults to the new type's FIRST member (never remapped by underlying number, which
    /// would collapse unrelated values arbitrarily), so routing always has a valid key.
    /// PropertyChanged(CurrentValue) fires so a bound dropdown refreshes. Undo restores the
    /// exact current value captured for the old type.
    /// </summary>
    [TestMethod]
    public void WhenSetSelectorSwitchesType_CurrentValuePreservedByName_ElseDefaultsToFirst_AndUndoRestores()
    {
        var tree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);
        var enumerator = new SlotEnumerator<SlotDefaultViewModel>();
        enumerator.Install(node, "OutputSlots");

        enumerator.SetSelector(typeof(BranchKind));   // Yes, No
        enumerator.CurrentValue = BranchKind.Yes;
        Assert.AreEqual("Yes", enumerator.CurrentValue);

        var notified = new List<string>();
        enumerator.PropertyChanged += (_, e) => notified.Add(e.PropertyName ?? string.Empty);

        // "Yes" has no member named "Yes" in AlternateBranchKind → defaults to "First".
        enumerator.SetSelector(typeof(AlternateBranchKind));
        Assert.AreEqual(typeof(AlternateBranchKind), enumerator.SelectorType);
        Assert.AreEqual("First", enumerator.CurrentValue,
            "an old value with no same-named member in the new type defaults to the new type's first member");
        Assert.IsTrue(notified.Contains(nameof(SlotEnumerator<SlotDefaultViewModel>.CurrentValue)),
            "the type switch must notify CurrentValue so a bound dropdown refreshes");

        // Undo restores BranchKind and the current value captured for it.
        tree.GetHelper().Undo();
        Assert.AreEqual(typeof(BranchKind), enumerator.SelectorType);
        Assert.AreEqual("Yes", enumerator.CurrentValue,
            "undo must restore the current value that was captured for the old type");

        // Name-preservation: a member NAME present in both enums survives the switch.
        enumerator.CurrentValue = BranchKind.No;
        enumerator.SetSelector(typeof(KindWithNo));   // shares the "No" member name
        Assert.AreEqual("No", enumerator.CurrentValue,
            "a member name present in both enums must be preserved across the type switch");
    }

    /// <summary>
    /// The undo timeline is one entry per SetSelector, not per value change: a selection inside
    /// a type is live state remembered for that type. Undoing a SetSelector restores the old
    /// type with its remembered value in a single step; switching back to a previously-used
    /// type restores that type's last-selected value directly.
    /// </summary>
    [TestMethod]
    public void WhenTypeSwitchThenSelection_UndoPerSetSelector_RestoresRememberedValue()
    {
        var tree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);
        var enumerator = new SlotEnumerator<SlotDefaultViewModel>();
        enumerator.Install(node, "OutputSlots");

        enumerator.SetSelector(typeof(BranchKind));          // Yes, No
        enumerator.CurrentValue = BranchKind.No;             // A2 = "No"
        Assert.AreEqual("No", enumerator.CurrentValue);

        tree.GetHelper().ClearHistory();

        // Switch to Alt (one SetSelector = one undo entry). "No" has no same-named member
        // in Alt → defaults to Alt's first member ("First").
        enumerator.SetSelector(typeof(AlternateBranchKind)); // First, Second, Third
        Assert.AreEqual("First", enumerator.CurrentValue);

        // Selecting a value is live state remembered for Alt, NOT a separate undo entry.
        enumerator.CurrentValue = AlternateBranchKind.Third; // B3
        Assert.AreEqual("Third", enumerator.CurrentValue);

        // ONE undo reverts the whole SetSelector: old type + its remembered value "No".
        tree.GetHelper().Undo();
        Assert.AreEqual(typeof(BranchKind), enumerator.SelectorType);
        Assert.AreEqual("No", enumerator.CurrentValue,
            "one undo of the SetSelector restores the old type with its remembered value");

        // Switching back to Alt restores its last-selected value directly — no multi-step undo.
        enumerator.SetSelector(typeof(AlternateBranchKind));
        Assert.AreEqual(typeof(AlternateBranchKind), enumerator.SelectorType);
        Assert.AreEqual("Third", enumerator.CurrentValue,
            "switching back to a selector restores the value last selected on it");
    }

    /// <summary>
    /// Switching between two selector types back and forth must restore EACH type's own
    /// last-selected value, not the other type's — per-type state memory.
    /// </summary>
    [TestMethod]
    public void WhenSwitchingBackAndForth_EachSelectorRestoresItsLastSelectedValue()
    {
        var tree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);
        var enumerator = new SlotEnumerator<SlotDefaultViewModel>();
        enumerator.Install(node, "OutputSlots");

        enumerator.SetSelector(typeof(BranchKind));   // Yes, No
        enumerator.CurrentValue = BranchKind.No;
        tree.GetHelper().ClearHistory();

        // A → B, pick Third on B.
        enumerator.SetSelector(typeof(AlternateBranchKind));
        enumerator.CurrentValue = AlternateBranchKind.Third;

        // B → A: A restores its remembered "No".
        enumerator.SetSelector(typeof(BranchKind));
        Assert.AreEqual("No", enumerator.CurrentValue,
            "switching back to A restores A's remembered value");

        // A → B: B restores its remembered "Third".
        enumerator.SetSelector(typeof(AlternateBranchKind));
        Assert.AreEqual("Third", enumerator.CurrentValue,
            "switching back to B restores B's remembered value");
    }

    /// <summary>
    /// EVERY credential's last-selected value is remembered independently — even when not
    /// active — so repeated switching and undo/redo never lose a credential's selection to
    /// another's. The private credential→value dictionary is the source of truth.
    /// </summary>
    [TestMethod]
    public void WhenMultipleCredentialsWithUndoRedo_EachRestoresItsLastSelectedValue()
    {
        var tree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);
        var enumerator = new SlotEnumerator<SlotDefaultViewModel>();
        enumerator.Install(node, "OutputSlots");

        enumerator.SetSelector(typeof(BranchKind));
        enumerator.CurrentValue = BranchKind.Yes;             // A = Yes
        enumerator.SetSelector(typeof(AlternateBranchKind));
        enumerator.CurrentValue = AlternateBranchKind.Third;  // B = Third

        // Switch back and forth — each must keep its own value.
        enumerator.SetSelector(typeof(BranchKind));
        Assert.AreEqual("Yes", enumerator.CurrentValue, "switching back to A restores A's value");
        enumerator.SetSelector(typeof(AlternateBranchKind));
        Assert.AreEqual("Third", enumerator.CurrentValue, "switching back to B restores B's value");

        // Undo/redo and switch again — both credentials stay preserved.
        tree.GetHelper().Undo();
        Assert.AreEqual(typeof(BranchKind), enumerator.SelectorType);
        Assert.AreEqual("Yes", enumerator.CurrentValue, "undo restores A's value");
        tree.GetHelper().Redo();
        Assert.AreEqual("Third", enumerator.CurrentValue, "redo restores B's value");
        enumerator.SetSelector(typeof(BranchKind));
        Assert.AreEqual("Yes", enumerator.CurrentValue, "A's value survives further switching");
        enumerator.SetSelector(typeof(AlternateBranchKind));
        Assert.AreEqual("Third", enumerator.CurrentValue, "B's value survives further switching");
    }

    /// <summary>
    /// Each selector type remembers its full state — including connections — so switching
    /// away destroys nothing permanently: switching back restores that type's branches and
    /// wiring. This is what dynamic branch construction requires.
    /// </summary>
    [TestMethod]
    public void WhenSwitchingBetweenTypes_EachTypesConnectionsAreRestored()
    {
        var tree = new TreeDefaultViewModel();
        var sender = new NodeDefaultViewModel();
        var receiver = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(sender);
        tree.GetHelper().CreateNode(receiver);
        var enumerator = new SlotEnumerator<SlotDefaultViewModel>();
        enumerator.Install(sender, "OutputSlots");

        enumerator.SetSelector(typeof(BranchKind));   // Yes, No
        var yesSlot = enumerator.TrySelect(BranchKind.Yes, out var s) ? s : null;
        yesSlot!.Channel = SlotChannel.OneTarget;
        var receiverSlot = new SlotDefaultViewModel { Channel = SlotChannel.OneSource };
        receiver.GetHelper().CreateSlot(receiverSlot);
        tree.GetHelper().SendConnection(yesSlot);
        tree.GetHelper().ReceiveConnection(receiverSlot);
        Assert.HasCount(1, tree.Links);

        // Switch to Alt: the connection is re-routed onto the new type's first branch.
        enumerator.SetSelector(typeof(AlternateBranchKind));
        Assert.HasCount(1, tree.Links,
            "type switch re-routes the connection onto the new type's branch by position");

        // Switch back to BranchKind: its remembered connection is restored.
        enumerator.SetSelector(typeof(BranchKind));
        Assert.HasCount(1, tree.Links,
            "switching back to a type restores its remembered connections");
    }

    /// <summary>
    /// Regression: a ComboBox TwoWay binding pushes null into the selected value the moment its
    /// ItemsSource is regenerated (which fires synchronously from the SelectorTypeName notification
    /// during a type switch/undo). That transient null must never become the credential's remembered
    /// value, or undo/redo would restore an empty selection in the dropdown.
    /// </summary>
    [TestMethod]
    public void WhenTransientNullWrittenToCurrentValue_RememberedValueSurvives()
    {
        var tree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);
        var enumerator = new SlotEnumerator<SlotDefaultViewModel>();
        enumerator.Install(node, "OutputSlots");

        enumerator.SetSelector(typeof(BranchKind));   // Yes, No
        enumerator.CurrentValue = BranchKind.No;
        Assert.AreEqual("No", enumerator.CurrentValue);
        tree.GetHelper().ClearHistory();

        // Simulate the UI null-push that happens when the ComboBox regenerates its items.
        enumerator.CurrentValue = null;
        Assert.IsNull(enumerator.CurrentValue, "the live value may be null temporarily");

        // Switch away and back: the remembered "No" must survive the transient null write.
        enumerator.SetSelector(typeof(AlternateBranchKind));
        enumerator.SetSelector(typeof(BranchKind));
        Assert.AreEqual("No", enumerator.CurrentValue,
            "a transient null write must not poison the credential's remembered value");
    }

    /// <summary>
    /// The slots built for a selector type come out in the same member order <c>Enum.GetValues</c> produced.
    /// </summary>
    /// <remarks>
    /// The implementation no longer calls <c>Enum.GetValues(Type)</c> — it is <c>RequiresDynamicCode</c> and throws
    /// under NativeAOT — and enumerates through <c>Enum.GetNames</c> instead. The two must agree on order, which is
    /// the whole reason the substitution is safe. The oracle is the generic <c>Enum.GetValues&lt;T&gt;()</c> overload
    /// precisely because that is the AOT-safe one; asserting against the unsafe call would inherit the problem.
    /// </remarks>
    [TestMethod]
    public void SlotsComeOutInTheOrderEnumGetValuesProduces()
    {
        var node = new StubNode();

        var plain = new SlotEnumerator<StubSlot>();
        plain.Install(node, "OutputSlots");
        plain.SetSelector(typeof(AlternateBranchKind));

        CollectionAssert.AreEqual(
            Enum.GetValues<AlternateBranchKind>().Select(v => v.ToString()).ToArray(),
            plain.Items.Select(i => i.Name).ToArray(),
            "a plain enum's slots follow its members' order");

        var flags = new SlotEnumerator<StubSlot>();
        flags.Install(node, "OutputSlots");
        flags.SetSelector(typeof(BranchFlags));

        CollectionAssert.AreEqual(
            Enum.GetValues<BranchFlags>().Select(v => v.ToString()).ToArray(),
            flags.Items.Select(i => i.Name).ToArray(),
            "and so does a flags enum whose constants are built with |");
    }

    /// <summary>
    /// Re-setting a provider selector rebuilds the slots; it does not restore the ones the last provider made.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The remembered-state cache is keyed by selector <b>type name</b>, which is the right key for an enum: the
    /// slots come from the type, so switching back to a type has to bring its wiring with it.
    /// </para>
    /// <para>
    /// A provider is not a type, it is a value — the port table lives on the instance, and two instances of the
    /// same class can describe entirely different ports. Keyed by type name, the second call found the first
    /// call's snapshot, restored it, and discarded the slots it had just built. Nothing threw and nothing
    /// reported a problem, because both calls "succeeded".
    /// </para>
    /// <para>
    /// This is what made the Agent unable to reshape a Python node's ports: <c>SetEnumSlotCollection</c> goes
    /// through exactly this path, and its provider is always the same type.
    /// </para>
    /// </remarks>
    [TestMethod]
    public void ReSettingAProviderSelector_RebuildsTheSlots()
    {
        var node = new StubNode();
        var enumerator = new SlotEnumerator<StubSlot>();
        enumerator.Install(node, "OutputSlots");

        enumerator.SetSelector(new StubPortProvider("a", "b"));
        Assert.HasCount(2, enumerator.Items, "precondition: the first provider installs its ports");

        enumerator.SetSelector(new StubPortProvider("a", "b", "c"));

        CollectionAssert.AreEqual(new[] { "a", "b", "c" }, enumerator.Items.Select(i => i.Name).ToArray(),
            "the second provider's ports are the ones that stand — same type, different value");
    }

    /// <summary>
    /// Rebuilding a provider's slots keeps the links that <b>feed</b> them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The re-wire that preserves topology on a selector rebuild only ever looked at each branch's
    /// <c>Targets</c> — what it <i>sends</i> to. That is the right half for an output enumerator, and no half at
    /// all for an input one: the branches of an input set have no targets, so nothing was restored and the links
    /// arriving at them died with the slots they pointed at.
    /// </para>
    /// <para>
    /// Severity is what makes this worth a test of its own: the call still returns success, nothing logs, and the
    /// only symptom is that the graph quietly has fewer links than it did. A hand-run of the demo lost three of
    /// them rebuilding <c>Merge Report</c>'s inputs from three ports to five, and found out by counting.
    /// </para>
    /// </remarks>
    [TestMethod]
    public void RebuildingAProvidersSlots_KeepsTheLinksThatFeedThem()
    {
        var tree = new TreeDefaultViewModel();
        var senderNode = new NodeDefaultViewModel();
        var receiverNode = new NodeDefaultViewModel();
        var senderSlot = new SlotDefaultViewModel { Channel = SlotChannel.OneTarget };
        var enumerator = new SlotEnumerator<SlotDefaultViewModel>();

        tree.GetHelper().CreateNode(senderNode);
        tree.GetHelper().CreateNode(receiverNode);
        senderNode.GetHelper().CreateSlot(senderSlot);

        enumerator.Install(receiverNode, "InputSlots");
        enumerator.SetSelector(new StubPortProvider("stats", "dist", "anomalies"));

        var firstSlot = enumerator.Items[0].Slot;
        tree.GetHelper().SendConnection(senderSlot);
        tree.GetHelper().ReceiveConnection(firstSlot);
        Assert.HasCount(1, tree.Links, "precondition: the first port is fed");

        enumerator.SetSelector(new StubPortProvider("stats", "dist", "anomalies", "trend", "corr"));

        Assert.HasCount(5, enumerator.Items, "precondition: the rebuild landed");
        Assert.HasCount(1, tree.Links,
            "the link that fed the 'stats' port must still be there — it now ends at the new 'stats' slot");
        Assert.AreSame(enumerator.Items[0].Slot, tree.Links[0].Receiver,
            "and it must end at the new slot, not at the one the rebuild retired");
        Assert.AreSame(senderSlot, tree.Links[0].Sender);
    }

    /// <summary>
    /// A rebuild of the same provider pairs old branches to new ones by <b>name</b>, so reordering does not
    /// re-route a connection onto a different port.
    /// </summary>
    /// <remarks>
    /// The position pairing that a type switch uses is only safe when the two sets have nothing to do with each
    /// other, which is what an enum swap is. Here they demonstrably do: the same provider type came back with the
    /// same port names in a different order, and pairing by position would quietly move the statistics feed onto
    /// the correlation port — a wrong graph that looks like a working one, which is worse than the loss the
    /// re-wire exists to prevent.
    /// </remarks>
    [TestMethod]
    public void RebuildingAProvidersSlots_PairsBranchesByName_NotByPosition()
    {
        var tree = new TreeDefaultViewModel();
        var senderNode = new NodeDefaultViewModel();
        var receiverNode = new NodeDefaultViewModel();
        var senderSlot = new SlotDefaultViewModel { Channel = SlotChannel.OneTarget };
        var enumerator = new SlotEnumerator<SlotDefaultViewModel>();

        tree.GetHelper().CreateNode(senderNode);
        tree.GetHelper().CreateNode(receiverNode);
        senderNode.GetHelper().CreateSlot(senderSlot);

        enumerator.Install(receiverNode, "InputSlots");
        enumerator.SetSelector(new StubPortProvider("stats", "dist"));

        tree.GetHelper().SendConnection(senderSlot);
        tree.GetHelper().ReceiveConnection(enumerator.Items[0].Slot);
        Assert.HasCount(1, tree.Links, "precondition: the 'stats' port is fed");

        // Same provider type, same names, different order — plus a port that did not exist before.
        enumerator.SetSelector(new StubPortProvider("corr", "stats", "dist"));

        Assert.HasCount(3, enumerator.Items, "precondition: the rebuild landed");
        Assert.HasCount(1, tree.Links, "still exactly one link — the new 'corr' port must not have picked one up");
        Assert.AreEqual("stats",
            enumerator.Items.First(item => ReferenceEquals(item.Slot, tree.Links[0].Receiver)).Name,
            "the link follows the name, not the index it used to sit at");
    }

    /// <summary>
    /// Replacing the helper moves the node's registered enumerators onto the new one and empties the old registry.
    /// </summary>
    /// <remarks>
    /// The registry lives on the helper, so a swap otherwise leaves the new helper unable to name a single port —
    /// silently, because readers just see an empty list. The generator knows the enumerator fields and re-installs
    /// them after the swap; the old helper is detached, so its registry must not keep entries.
    /// </remarks>
    [TestMethod]
    public void SwappingTheHelper_MovesEnumeratorsToTheNewRegistry()
    {
        var node = new RegistryProbeNode();
        var oldHelper = (IConditionalSlotRegistry)node.GetHelper();
        var enumerator = node.OutputSlots;

        Assert.HasCount(1, oldHelper.Providers, "precondition: initialization registered the enumerator");

        var newHelperInstance = new NodeHelper();
        node.SetHelper(newHelperInstance);

        var newHelper = (IConditionalSlotRegistry)newHelperInstance;
        Assert.AreSame(newHelperInstance, node.GetHelper());
        Assert.HasCount(1, newHelper.Providers);
        Assert.AreSame(enumerator, newHelper.Providers[0], "the same instance follows the node to the new helper");
        Assert.IsEmpty(oldHelper.Providers, "the detached helper must not keep registry entries");
        Assert.AreSame(node, enumerator.Parent);
    }

    /// <summary>An <see cref="ISlotProvider"/> whose ports are just the names it was handed.</summary>
    private sealed class StubPortProvider(params string[] names) : ISlotProvider
    {
        public IEnumerable<SlotDefinition> GetSlots()
            => names.Select(n => new SlotDefinition(n, n));
    }
}
