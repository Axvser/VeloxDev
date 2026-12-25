using System;
using System.Collections.Generic;
using System.Linq;
using Demo.ViewModels;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.Input;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Extensions.Test.Examples;

[TestClass]
public class WorkflowForkDemoTests
{
    [TestMethod]
    public void Fork_ClonesControllerAndTimer_WithConfigurationAndLink()
    {
        using var session = HeadlessDemo.Create();
        var tree = session.Tree;

        var result = tree.Fork(new Viewport(0, 0, 600, 400), new Viewport(600, 400, 600, 400));

        Assert.AreEqual(2, result.Nodes.Count);
        Assert.AreEqual(1, result.Links.Count);
        Assert.AreEqual(17, tree.Nodes.Count);
        Assert.AreEqual(17, tree.Links.Count);

        var controller = result.Nodes.OfType<ControllerViewModel>().Single();
        var timer = result.Nodes.OfType<TimerNodeViewModel>().Single();
        Assert.AreEqual("compute-chain", controller.SeedPayload);
        Assert.AreEqual("Ticker", timer.Title);
        Assert.AreEqual(1000, timer.IntervalMilliseconds);
        Assert.AreEqual(660, controller.GetWorldAnchor().Horizontal);
        Assert.AreEqual(460, controller.GetWorldAnchor().Vertical);
        Assert.AreEqual(940, timer.GetWorldAnchor().Horizontal);
        Assert.AreEqual(510, timer.GetWorldAnchor().Vertical);
        Assert.AreEqual(SlotChannel.OneTarget, controller.OutputSlot.Channel);
        Assert.AreEqual(SlotChannel.OneSource, timer.InputSlot.Channel);
        Assert.AreSame(controller.OutputSlot, timer.InputSlot.Sources.Single());
        Assert.AreSame(timer.InputSlot, controller.OutputSlot.Targets.Single());
        Assert.AreSame(result.Links[0], tree.LinksMap[controller.OutputSlot][timer.InputSlot]);
    }

    [TestMethod]
    public void Fork_ClonesPythonNodes_WithDynamicPortsAndInternalLinks()
    {
        using var session = HeadlessDemo.Create();
        var tree = session.Tree;

        var result = tree.Fork(new Viewport(990, 0, 700, 900), new Viewport(990, 900, 700, 900));

        Assert.AreEqual(5, result.Nodes.Count);
        Assert.AreEqual(3, result.Links.Count);
        Assert.AreEqual(20, tree.Nodes.Count);
        Assert.AreEqual(19, tree.Links.Count);

        var generate = result.Nodes.OfType<PythonScriptNodeViewModel>().Single(n => n.Title == "Generate Dataset");
        Assert.IsNotEmpty(generate.Script);
        Assert.AreEqual(1, generate.InputSlots.Count);
        Assert.AreEqual(1, generate.OutputSlots.Count);
        Assert.AreEqual("trigger", generate.InputSlots.Items[0].Name);
        Assert.AreEqual("dataset", generate.OutputSlots.Items[0].Name);
        Assert.AreEqual(2, generate.Slots.Count);
        Assert.AreEqual(SlotChannel.MultipleTargets, generate.OutputSlots.Items[0].Slot.Channel);
        Assert.AreEqual(3, generate.OutputSlots.Items[0].Slot.Targets.Count);
        foreach (var link in result.Links)
        {
            Assert.AreSame(generate.OutputSlots.Items[0].Slot, link.Sender);
            Assert.AreSame(link, tree.LinksMap[link.Sender][link.Receiver]);
            Assert.IsTrue(result.Nodes.Any(node => ReferenceEquals(node, link.Receiver.Parent)));
        }
    }

    [TestMethod]
    public void NodeSelection_ForkSelected_UsesTheTreeForkExtension()
    {
        using var session = HeadlessDemo.Create();
        var tree = session.Tree;
        tree.GetHelper().Viewport = new Viewport(0, 0, 1000, 1000);
        var input = WorkflowInput.For(tree);

        input.Route(PointerEventPool.RentPressed(
            50, 50, 0, InputModifiers.Alt, null, null, MouseButton.Left, 1));
        input.Route(PointerEventPool.RentMoved(
            600, 300, 0, InputModifiers.Alt, null, null));
        input.Route(PointerEventPool.RentReleased(
            600, 300, 0, InputModifiers.None, null, null, MouseButton.Left, 1));

        Assert.AreEqual(2, tree.NodeSelection.SelectedNodes.Count);

        var (nodes, links) = tree.NodeSelection.ForkSelected();

        Assert.AreEqual(2, nodes);
        Assert.AreEqual(1, links);
        Assert.AreEqual(17, tree.Nodes.Count);
        Assert.AreEqual(17, tree.Links.Count);
        Assert.AreEqual(2, tree.NodeSelection.SelectedNodes.Count);
        Assert.IsTrue(tree.NodeSelection.SelectedNodes.Any(n =>
            n is ControllerViewModel && n.GetWorldAnchor().Horizontal == 140));
        Assert.IsTrue(tree.NodeSelection.SelectedNodes.Any(n =>
            n is TimerNodeViewModel && n.GetWorldAnchor().Horizontal == 420));
    }

    [TestMethod]
    public void NodeSelection_ForkSelected_IgnoresUnselectedNodeInsideTheFrame()
    {
        using var session = HeadlessDemo.Create();
        var tree = session.Tree;
        tree.GetHelper().Viewport = new Viewport(0, 0, 1000, 1000);
        var input = WorkflowInput.For(tree);
        input.Route(PointerEventPool.RentPressed(
            50, 50, 0, InputModifiers.Alt, null, null, MouseButton.Left, 1));
        input.Route(PointerEventPool.RentMoved(
            600, 300, 0, InputModifiers.Alt, null, null));
        input.Route(PointerEventPool.RentReleased(
            600, 300, 0, InputModifiers.None, null, null, MouseButton.Left, 1));
        Assert.AreEqual(2, tree.NodeSelection.SelectedNodes.Count);

        var intruder = tree.Nodes.First(n => !tree.NodeSelection.IsSelected(n));
        intruder.MoveCommand.Execute(new Offset(
            200 - intruder.Anchor.Horizontal,
            100 - intruder.Anchor.Vertical));
        var before = tree.Nodes.Count;

        var (nodes, links) = tree.NodeSelection.ForkSelected();

        Assert.AreEqual(2, nodes);
        Assert.AreEqual(1, links);
        Assert.AreEqual(before + 2, tree.Nodes.Count);
        Assert.IsTrue(tree.NodeSelection.SelectedNodes.All(n => !ReferenceEquals(n, intruder)));
    }

    [TestMethod]
    public void NodeSelection_GroupFrameDrag_ReusesTheGroupAcrossFlushes()
    {
        using var session = HeadlessDemo.Create();
        var tree = session.Tree;
        tree.GetHelper().Viewport = new Viewport(0, 0, 1000, 1000);
        var input = WorkflowInput.For(tree);
        input.Route(PointerEventPool.RentPressed(
            50, 50, 0, InputModifiers.Alt, null, null, MouseButton.Left, 1));
        input.Route(PointerEventPool.RentMoved(
            600, 300, 0, InputModifiers.Alt, null, null));
        input.Route(PointerEventPool.RentReleased(
            600, 300, 0, InputModifiers.None, null, null, MouseButton.Left, 1));

        var selected = tree.NodeSelection.SelectedNodes.ToArray();
        Assert.AreEqual(2, selected.Length);
        var before = selected.Select(n => n.GetWorldAnchor()).ToArray();

        void DragFrame(double x, double y)
        {
            input.Route(PointerEventPool.RentPressed(
                x, y, 0, InputModifiers.None, null, null, MouseButton.Left, 1));
            input.Route(PointerEventPool.RentMoved(
                x + 15, y + 10, 0, InputModifiers.None, null, null));
            Thread.Sleep(20);
            input.Route(PointerEventPool.RentMoved(
                x + 30, y + 20, 0, InputModifiers.None, null, null));
            input.Route(PointerEventPool.RentReleased(
                x + 30, y + 20, 0, InputModifiers.None, null, null, MouseButton.Left, 1));
        }

        var startX = tree.NodeSelection.FrameLeft + 2;
        var startY = tree.NodeSelection.FrameTop + 2;
        DragFrame(startX, startY);

        for (var index = 0; index < selected.Length; index++)
        {
            var moved = selected[index].GetWorldAnchor();
            Assert.AreEqual(before[index].Horizontal + 30, moved.Horizontal, 0.01);
            Assert.AreEqual(before[index].Vertical + 20, moved.Vertical, 0.01);
        }

        // 第二次拖动从当前选中集合重新建立 NodeGroup，继续按增量移动。
        DragFrame(tree.NodeSelection.FrameLeft + 2, tree.NodeSelection.FrameTop + 2);
        for (var index = 0; index < selected.Length; index++)
        {
            var moved = selected[index].GetWorldAnchor();
            Assert.AreEqual(before[index].Horizontal + 60, moved.Horizontal, 0.01);
            Assert.AreEqual(before[index].Vertical + 40, moved.Vertical, 0.01);
        }
    }

    [TestMethod]
    public void NodeSelection_PublishesFrameGeometryBeforeSelectionChanged()
    {
        using var session = HeadlessDemo.Create();
        var tree = session.Tree;
        tree.GetHelper().Viewport = new Viewport(0, 0, 1000, 1000);
        var input = WorkflowInput.For(tree);
        var frameVisible = false;
        var frameWidth = 0d;
        tree.NodeSelection.SelectionChanged += () =>
        {
            frameVisible = tree.NodeSelection.IsFrameVisible;
            frameWidth = tree.NodeSelection.FrameWidth;
        };

        input.Route(PointerEventPool.RentPressed(
            50, 50, 0, InputModifiers.Alt, null, null, MouseButton.Left, 1));
        input.Route(PointerEventPool.RentMoved(
            600, 300, 0, InputModifiers.Alt, null, null));
        input.Route(PointerEventPool.RentReleased(
            600, 300, 0, InputModifiers.None, null, null, MouseButton.Left, 1));

        Assert.IsTrue(frameVisible, "SelectionChanged subscribers must see the updated frame");
        Assert.IsTrue(frameWidth > 0d);
    }

    [TestMethod]
    public void Fork_ClonesEnumSelector_WithSelectorTypeValueAndMode()
    {
        using var session = HeadlessDemo.Create();
        var tree = session.Tree;
        var original = tree.Nodes.OfType<EnumSelectorNodeViewModel>().Single(n => n.Title == "Source Selector");

        var result = tree.Fork(new Viewport(600, 80, 320, 420), new Viewport(1000, 500, 320, 420));

        Assert.AreEqual(1, result.Nodes.Count);
        Assert.AreEqual(0, result.Links.Count);
        var clone = (EnumSelectorNodeViewModel)result.Nodes[0];
        Assert.AreEqual("Source Selector", clone.Title);
        Assert.IsNotNull(original.OutputSlots.SelectorType);
        Assert.AreEqual(original.OutputSlots.SelectorType, clone.OutputSlots.SelectorType);
        Assert.AreEqual(original.SelectedValue, clone.SelectedValue);
        Assert.AreEqual(original.CompileMode, clone.CompileMode);
        Assert.AreEqual(original.AutoBroadcast, clone.AutoBroadcast);
        Assert.AreEqual(original.OutputSlots.Count, clone.OutputSlots.Count);
        Assert.AreEqual(original.Slots.Count, clone.Slots.Count);
        Assert.AreEqual(original.InputSlot.Channel, clone.InputSlot.Channel);
        foreach (var item in original.OutputSlots.Items)
            Assert.IsNotNull(clone.GetSlotForValue(item.Value!));
    }

    [TestMethod]
    public void Fork_ClonesEnumSelectorLinks_OnTheSlotsTheCopyExposes()
    {
        using var session = HeadlessDemo.Create();
        var tree = session.Tree;
        var original = tree.Nodes.OfType<EnumSelectorNodeViewModel>().Single(n => n.Title == "Enum Selector");
        var selected = new List<INodeComponent> { original };
        foreach (var item in original.OutputSlots.Items)
        {
            foreach (var target in item.Slot.Targets)
                if (target.Parent is { } node && !selected.Contains(node)) selected.Add(node);
        }
        foreach (var source in original.InputSlot.Sources)
            if (source.Parent is { } node && !selected.Contains(node)) selected.Add(node);

        var result = tree.SelectGroup(selected).Fork(new Offset(80, 80));

        var clone = result.Nodes.OfType<EnumSelectorNodeViewModel>().Single(n => n.Title == original.Title && !ReferenceEquals(n, original));
        Assert.AreEqual(original.OutputSlots.Count, clone.OutputSlots.Count);
        Assert.AreEqual(original.Slots.Count, clone.Slots.Count);
        foreach (var item in clone.OutputSlots.Items)
        {
            var slot = item.Slot;
            Assert.IsTrue(clone.Slots.Any(s => ReferenceEquals(s, slot)), "the enumerator slot must be the node's slot");
            Assert.AreEqual(1, slot.Targets.Count, "the copied link must attach to the enumerator slot");
            Assert.IsTrue(result.Nodes.Any(n => ReferenceEquals(n, slot.Targets[0].Parent)), "the link must reach a copy");
        }
        Assert.AreEqual(original.OutputSlots.Count, result.Links.Count(l => ReferenceEquals(l.Sender?.Parent, clone)));
        Assert.AreEqual(1, clone.InputSlot.Sources.Count);
        Assert.IsTrue(result.Nodes.Any(n => ReferenceEquals(n, clone.InputSlot.Sources[0].Parent)));
    }

    [TestMethod]
    public void DetachedSelectorSwitch_LeavesNoStaleSlots_AndFullForkStaysInternal()
    {
        using var session = HeadlessDemo.Create();
        var tree = session.Tree;
        var original = tree.Nodes.OfType<EnumSelectorNodeViewModel>().Single(n => n.Title == "Source Selector");
        Assert.AreEqual(original.OutputSlots.Count + 1, original.Slots.Count, "detached selector switch must drop the constructor slots");

        var before = tree.Nodes.ToList();
        var beforeLinks = tree.Links.ToList();
        var result = tree.SelectGroup(before).Fork(new Offset(80, 80));
        var clones = new HashSet<INodeComponent>(result.Nodes);
        var copiedLinks = tree.Links.Where(link => !beforeLinks.Contains(link)).ToList();

        Assert.AreEqual(before.Count, result.Nodes.Count);
        Assert.AreEqual(beforeLinks.Count, copiedLinks.Count);
        foreach (var link in copiedLinks)
        {
            Assert.IsTrue(clones.Contains(link.Sender!.Parent!), "a copied link's sender must be a copied node");
            Assert.IsTrue(clones.Contains(link.Receiver!.Parent!), "a copied link's receiver must be a copied node");
        }

        var clone = result.Nodes.OfType<EnumSelectorNodeViewModel>().Single(n => n.Title == original.Title && !ReferenceEquals(n, original));
        foreach (var item in clone.OutputSlots.Items)
        {
            Assert.IsTrue(clone.Slots.Any(s => ReferenceEquals(s, item.Slot)), "the enumerator slot must be the node's slot");
            Assert.AreEqual(1, item.Slot.Targets.Count, "each selector branch must reach one copied node");
            Assert.IsTrue(clones.Contains(item.Slot.Targets[0].Parent!), "the branch target must be a copied node");
        }
    }
}
