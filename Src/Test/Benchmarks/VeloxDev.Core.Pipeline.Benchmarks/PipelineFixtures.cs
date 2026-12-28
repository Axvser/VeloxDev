using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.Pipeline.Benchmarks;

/// <summary>Synthetic trees used by the Core pipeline benchmarks.</summary>
internal static class PipelineFixtures
{
    internal const double GridCellSize = 200d;
    internal const double GridPrefetchRange = 400d;
    internal const int GridColumns = 60;
    internal const int GridRows = 40;
    internal const int GeometryLinkCount = 64;

    internal static TreeDefaultViewModel CreateVirtualizationTree()
    {
        var tree = new TreeDefaultViewModel();
        var slots = new SlotDefaultViewModel[GridColumns * GridRows];
        var index = 0;
        for (var row = 0; row < GridRows; row++)
        {
            for (var column = 0; column < GridColumns; column++)
            {
                var node = new NodeDefaultViewModel
                {
                    Parent = tree,
                    Anchor = new Anchor(column * 220d, row * 160d, 0),
                    Size = new Size(160d, 90d),
                };
                var slot = new SlotDefaultViewModel
                {
                    Parent = node,
                    Anchor = new Anchor((column * 220d) + 160d, (row * 160d) + 45d, 0),
                };
                node.Slots.Add(slot);
                tree.Nodes.Add(node);
                slots[index++] = slot;
            }
        }

        for (var row = 0; row < GridRows; row++)
        {
            for (var column = 0; column < GridColumns; column++)
            {
                var current = (row * GridColumns) + column;
                if (column + 1 < GridColumns)
                {
                    AddLink(tree, slots[current], slots[current + 1]);
                }

                if (row + 1 < GridRows)
                {
                    AddLink(tree, slots[current], slots[current + GridColumns]);
                }
            }
        }

        tree.EnableMap(GridCellSize, tree.GetHelper().VisibleItems);
        tree.SetVirtualizePrefetch(GridPrefetchRange);
        return tree;
    }

    internal static TreeDefaultViewModel CreateGeometryTree(out ILinkComponent[] links, out INodeComponent[] nodes)
    {
        var tree = new TreeDefaultViewModel();
        var nodeList = new List<INodeComponent>(GeometryLinkCount + 1);
        var slotList = new List<SlotDefaultViewModel>(GeometryLinkCount + 1);
        for (var index = 0; index <= GeometryLinkCount; index++)
        {
            var node = new NodeDefaultViewModel
            {
                Parent = tree,
                Anchor = new Anchor((index % 8) * 260d, (index / 8) * 180d, 0),
                Size = new Size(180d, 100d),
            };
            var input = new SlotDefaultViewModel
            {
                Parent = node,
                Anchor = new Anchor((index % 8) * 260d, ((index / 8) * 180d) + 50d, 0),
            };
            var output = new SlotDefaultViewModel
            {
                Parent = node,
                Anchor = new Anchor(((index % 8) * 260d) + 180d, ((index / 8) * 180d) + 50d, 0),
            };
            node.Slots.Add(input);
            node.Slots.Add(output);
            tree.Nodes.Add(node);
            nodeList.Add(node);
            slotList.Add(index == 0 ? output : input);
        }

        var linkList = new List<ILinkComponent>(GeometryLinkCount);
        for (var index = 0; index < GeometryLinkCount; index++)
        {
            var link = new LinkDefaultViewModel
            {
                Sender = slotList[index],
                Receiver = slotList[index + 1],
                IsVisible = true,
            };
            tree.Links.Add(link);
            linkList.Add(link);
        }

        links = linkList.ToArray();
        nodes = nodeList.ToArray();
        return tree;
    }

    internal static TreeDefaultViewModel CreateHitTestTree(int linkCount, out ILinkComponent[] links)
    {
        var tree = new TreeDefaultViewModel();
        var visible = tree.GetHelper().VisibleItems;
        visible.Clear();
        var list = new List<ILinkComponent>(linkCount);
        for (var index = 0; index < linkCount; index++)
        {
            var nodeA = new NodeDefaultViewModel
            {
                Parent = tree,
                Anchor = new Anchor(0d, index * 30d, 0),
                Size = new Size(120d, 20d),
            };
            var nodeB = new NodeDefaultViewModel
            {
                Parent = tree,
                Anchor = new Anchor(260d, index * 30d, 0),
                Size = new Size(120d, 20d),
            };
            var sender = new SlotDefaultViewModel { Parent = nodeA, Anchor = new Anchor(120d, (index * 30d) + 10d, 0) };
            var receiver = new SlotDefaultViewModel { Parent = nodeB, Anchor = new Anchor(260d, (index * 30d) + 10d, 0) };
            nodeA.Slots.Add(sender);
            nodeB.Slots.Add(receiver);
            tree.Nodes.Add(nodeA);
            tree.Nodes.Add(nodeB);
            var link = new LinkDefaultViewModel
            {
                Sender = sender,
                Receiver = receiver,
                IsVisible = true,
            };
            link.PublishCurve(LinkCurve.BuildCubic(120d, (index * 30d) + 10d, 260d, (index * 30d) + 10d, 40d));
            tree.Links.Add(link);
            visible.Add(link);
            list.Add(link);
        }

        links = list.ToArray();
        return tree;
    }

    private static void AddLink(ITreeComponent tree, ISlotComponent sender, ISlotComponent receiver)
    {
        tree.Links.Add(new LinkDefaultViewModel
        {
            Sender = sender,
            Receiver = receiver,
            IsVisible = true,
        });
    }
}
