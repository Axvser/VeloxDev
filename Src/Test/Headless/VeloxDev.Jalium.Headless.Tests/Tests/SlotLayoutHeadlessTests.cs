using global::Jalium.UI;
using global::Jalium.UI.Controls;
using VeloxDev.AdapterTestKit;
using VeloxDev.Jalium.Headless.Tests.Infrastructure;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.AttachedBehaviors;

namespace VeloxDev.Jalium.Headless.Tests.Tests;

// 与 WPF/Avalonia 同一条槽锚点契约：具名端口的视图中心 + 节点锚点 = slot.Anchor。
[TestClass]
public sealed class SlotLayoutHeadlessTests
{
    [TestMethod]
    public void NamedSlots_GetAnchorsFromTheirMeasuredCentres()
    {
        var graph = TestGraph.Create(connect: false);
        var node = graph.Left;
        var input = new SlotDefaultViewModel();
        var output = new SlotDefaultViewModel();
        node.GetHelper().CreateSlot(input);
        node.GetHelper().CreateSlot(output);

        var inputBorder = new Border
        {
            Width = 16d,
            Height = 16d,
            DataContext = input,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(8d, 8d, 0d, 0d),
        };
        var outputBorder = new Border
        {
            Width = 16d,
            Height = 16d,
            DataContext = output,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0d, 8d, 8d, 0d),
        };

        var grid = new Grid();
        grid.Children.Add(inputBorder);
        grid.Children.Add(outputBorder);

        var view = new UserControl
        {
            Width = 160d,
            Height = 90d,
            DataContext = node,
            Content = grid,
        };

        var scope = new NameScope();
        NameScope.SetNameScope(view, scope);
        view.RegisterName("PART_InputSlot", inputBorder);
        view.RegisterName("PART_OutputSlot", outputBorder);

        WorkflowSlotLayoutBehavior.SetSlotNames(view, "PART_InputSlot,PART_OutputSlot");
        WorkflowSlotLayoutBehavior.SetIsEnabled(view, true);

        JaliumHeadlessSurface.SetLoaded(view);
        view.Measure(new global::Jalium.UI.Size(160d, 90d));
        view.Arrange(new global::Jalium.UI.Rect(0d, 0d, 160d, 90d));
        JaliumHeadlessSurface.Pump();

        Assert.AreEqual(56d, input.Anchor.Horizontal, 1d);
        Assert.AreEqual(56d, input.Anchor.Vertical, 1d);
        Assert.AreEqual(184d, output.Anchor.Horizontal, 1d);
        Assert.AreEqual(56d, output.Anchor.Vertical, 1d);
    }

    [TestMethod]
    public void SlotLayout_RetriesAfterAVisiblePartIsLaidOut()
    {
        var graph = TestGraph.Create(connect: false);
        var node = graph.Left;
        var slot = new SlotDefaultViewModel { Parent = node };
        node.Slots.Add(slot);

        var slotBorder = new Border
        {
            Name = "PART_Slot",
            Width = 16d,
            Height = 16d,
            DataContext = slot,
            Margin = new Thickness(8d),
        };
        var view = new UserControl { Width = 160d, Height = 90d, DataContext = node, Content = slotBorder };
        var scope = new NameScope();
        NameScope.SetNameScope(view, scope);
        view.RegisterName("PART_Slot", slotBorder);

        WorkflowSlotLayoutBehavior.SetSlotNames(view, "PART_Slot");
        WorkflowSlotLayoutBehavior.SetCoordinateHostName(view, "PART_Canvas");
        JaliumHeadlessSurface.SetLoaded(view);
        WorkflowSlotLayoutBehavior.SetIsEnabled(view, true);
        Assert.IsTrue(double.IsNaN(slot.Anchor.Horizontal), "a visible part with no bounds must not write an anchor");

        var requestMeasure = typeof(WorkflowSlotLayoutBehavior).GetMethod(
            "RequestMeasure",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.IsNotNull(requestMeasure, "WorkflowSlotLayoutBehavior.RequestMeasure exists");

        view.Measure(new global::Jalium.UI.Size(160d, 90d));
        view.Arrange(new global::Jalium.UI.Rect(0d, 0d, 160d, 90d));
        JaliumHeadlessSurface.Pump();
        requestMeasure!.Invoke(null, new object?[] { view, SlotLayoutTrigger.Layout });
        JaliumHeadlessSurface.Pump();

        Assert.IsFalse(double.IsNaN(slot.Anchor.Horizontal), "the layout pass after the slot is laid out must measure it");
    }

    [TestMethod]
    public void EnumeratorContainers_RebuiltForTheSameSlots_ReMeasureTheSentinels()
    {
        var graph = TestGraph.Create(connect: false);
        var node = graph.Left;
        var first = new SlotDefaultViewModel { Parent = node };
        var second = new SlotDefaultViewModel { Parent = node };
        node.Slots.Add(first);
        node.Slots.Add(second);

        var slots = new System.Collections.ObjectModel.ObservableCollection<SlotDefaultViewModel> { first, second };
        var template = new DataTemplate();
        template.SetVisualTree(() => new Border { Width = 8d, Height = 8d });
        var items = new ItemsControl { Name = "PART_OutputSlots", ItemsSource = slots, ItemTemplate = template };

        var view = new UserControl { Width = 160d, Height = 90d, DataContext = node, Content = items };
        var scope = new NameScope();
        NameScope.SetNameScope(view, scope);
        view.RegisterName("PART_OutputSlots", items);

        WorkflowSlotLayoutBehavior.SetSlotEnumeratorNames(view, "PART_OutputSlots");
        WorkflowSlotLayoutBehavior.SetIsEnabled(view, true);

        JaliumHeadlessSurface.SetLoaded(view);
        view.Measure(new global::Jalium.UI.Size(160d, 90d));
        view.Arrange(new global::Jalium.UI.Rect(0d, 0d, 160d, 90d));
        JaliumHeadlessSurface.Pump();
        Assert.IsFalse(double.IsNaN(first.Anchor.Horizontal), "the initial containers must be measured");

        // Same model slots, a rebuilt container set: the model hash and the count are unchanged, so only
        // the realized-control identity can invalidate the stamp.
        first.Anchor = new Anchor(-1000d, -1000d, 0);
        second.Anchor = new Anchor(-2000d, -2000d, 0);
        items.ItemsSource = new System.Collections.ObjectModel.ObservableCollection<SlotDefaultViewModel> { first, second };
        // The bare headless harness has no window/layout manager: swapping ItemsSource only marks the
        // ItemsControl dirty, while the already-measured view stays measure-valid and would short-circuit,
        // so the host never rebuilds its containers. Invalidate explicitly to force that pass.
        view.InvalidateMeasure();
        view.Measure(new global::Jalium.UI.Size(160d, 90d));
        view.Arrange(new global::Jalium.UI.Rect(0d, 0d, 160d, 90d));

        // The bare headless harness has no window, so the framework does not raise its SizeChanged/Layout
        // trigger; invoke the behavior's layout entry directly so the stamp path under test does run.
        var requestMeasure = typeof(WorkflowSlotLayoutBehavior).GetMethod(
            "RequestMeasure",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.IsNotNull(requestMeasure, "WorkflowSlotLayoutBehavior.RequestMeasure exists");
        requestMeasure!.Invoke(null, new object?[] { view, SlotLayoutTrigger.Layout });
        JaliumHeadlessSurface.Pump();

        Assert.AreNotEqual(-1000d, first.Anchor.Horizontal, "a rebuilt container set must re-measure the same model slots");
        Assert.AreNotEqual(-2000d, second.Anchor.Horizontal, "the second rebuilt container must be re-measured too");
    }

    [TestMethod]
    public void EnumeratorContainers_VirtualizingItemsPanel_AreMeasuredThroughTheGenerator()
    {
        var graph = TestGraph.Create(connect: false);
        var node = graph.Left;
        var first = new SlotDefaultViewModel { Parent = node };
        var second = new SlotDefaultViewModel { Parent = node };
        node.Slots.Add(first);
        node.Slots.Add(second);

        var slots = new System.Collections.ObjectModel.ObservableCollection<SlotDefaultViewModel> { first, second };
        var template = new DataTemplate();
        template.SetVisualTree(() => new Border { Width = 8d, Height = 8d });
        var itemsPanel = new ItemsPanelTemplate();
        itemsPanel.SetVisualTree(() => new VirtualizingStackPanel());
        var items = new ItemsControl
        {
            Name = "PART_OutputSlots",
            ItemsSource = slots,
            ItemTemplate = template,
            ItemsPanel = itemsPanel,
        };

        var view = new UserControl { Width = 160d, Height = 90d, DataContext = node, Content = items };
        var scope = new NameScope();
        NameScope.SetNameScope(view, scope);
        view.RegisterName("PART_OutputSlots", items);

        WorkflowSlotLayoutBehavior.SetSlotEnumeratorNames(view, "PART_OutputSlots");
        WorkflowSlotLayoutBehavior.SetIsEnabled(view, true);

        JaliumHeadlessSurface.SetLoaded(view);
        view.Measure(new global::Jalium.UI.Size(160d, 90d));
        view.Arrange(new global::Jalium.UI.Rect(0d, 0d, 160d, 90d));
        JaliumHeadlessSurface.Pump();

        // The virtualizing host registers its real containers, so the behavior's primary read path applies.
        Assert.IsNotNull(items.ItemContainerGenerator?.ContainerFromIndex(0), "the virtualizing host registers its containers");
        Assert.IsNotNull(items.ItemContainerGenerator?.ContainerFromIndex(1), "the virtualizing host registers every container");
        Assert.IsFalse(double.IsNaN(first.Anchor.Horizontal), "the first virtualized container must be measured");
        Assert.IsFalse(double.IsNaN(second.Anchor.Horizontal), "the second virtualized container must be measured");

        // Same model slots rebuilt through the generator: only the container identity can invalidate the stamp.
        first.Anchor = new Anchor(-1000d, -1000d, 0);
        second.Anchor = new Anchor(-2000d, -2000d, 0);
        items.ItemsSource = new System.Collections.ObjectModel.ObservableCollection<SlotDefaultViewModel> { first, second };
        view.InvalidateMeasure();
        view.Measure(new global::Jalium.UI.Size(160d, 90d));
        view.Arrange(new global::Jalium.UI.Rect(0d, 0d, 160d, 90d));

        var requestMeasure = typeof(WorkflowSlotLayoutBehavior).GetMethod(
            "RequestMeasure",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.IsNotNull(requestMeasure, "WorkflowSlotLayoutBehavior.RequestMeasure exists");
        requestMeasure!.Invoke(null, new object?[] { view, SlotLayoutTrigger.Layout });
        JaliumHeadlessSurface.Pump();

        Assert.AreNotEqual(-1000d, first.Anchor.Horizontal, "the rebuilt virtualized container must re-measure");
        Assert.AreNotEqual(-2000d, second.Anchor.Horizontal, "the second rebuilt virtualized container must re-measure");
    }
}
