using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.Test.WorkflowSystem;

/// <summary>
/// Pins what a virtualization pass puts into <c>VisibleItems</c>: which items and in what order.
/// Order is the pool's materialization order, and a pass that reuses its working buffers must still
/// reproduce the same sequence when it returns to a viewport it has already visited.
/// </summary>
[TestClass]
public sealed class SpatialVirtualizationVisibleSetTests
{
    private const double CellSize = 100d;
    private const double NodeSize = 40d;

    [TestMethod]
    public void ReturningToTheSameViewportReproducesTheSameItemsInTheSameOrder()
    {
        var tree = Chain(6);
        var first = Snapshot(tree);

        tree.Virtualize(new Viewport(5000d, 5000d, 100d, 100d));
        Assert.HasCount(1, tree.GetHelper().VisibleItems, "a viewport away from every node leaves only VirtualLink");

        var second = Snapshot(tree);
        AssertSameSequence(first, second);
    }

    [TestMethod]
    public void DirectlyVisibleNodesKeepTheLinksThatReachOneHopOut()
    {
        var tree = Chain(6);
        tree.Virtualize(new Viewport(0d, 0d, 250d, 50d));

        var visible = Snapshot(tree);

        // 视口直接罩住 node0/node1，pair(1,2) 的并集也压到右边界 —— 扩张一层再把 node3 与它那条连线带进来。
        CollectionAssert.Contains(visible, tree.Nodes[0]);
        CollectionAssert.Contains(visible, tree.Nodes[1]);
        CollectionAssert.Contains(visible, tree.Nodes[2]);
        CollectionAssert.Contains(visible, tree.Nodes[3]);
        Assert.IsFalse(visible.Contains(tree.Nodes[4]), "one hop past the frontier is not expanded");
        CollectionAssert.Contains(visible, tree.Links[0]);
        CollectionAssert.Contains(visible, tree.Links[1]);
        CollectionAssert.Contains(visible, tree.Links[2]);
        Assert.IsFalse(visible.Contains(tree.Links[3]), "the link beyond the expanded node is not included");
        Assert.AreSame(tree.VirtualLink, visible[0], "VirtualLink always leads the sequence");
        Assert.HasCount(8, visible);
    }

    [TestMethod]
    public void TheInsetWidensOnlyTheQueryNotTheAuthoritativeViewport()
    {
        var tree = Isolated(0d, 250d, 400d);
        var viewport = new Viewport(0d, 0d, 250d, 100d);

        tree.Virtualize(viewport);
        var before = Snapshot(tree);
        CollectionAssert.Contains(before, tree.Nodes[0]);
        Assert.IsFalse(before.Contains(tree.Nodes[1]), "left edge exactly on the right edge does not intersect");
        Assert.IsFalse(before.Contains(tree.Nodes[2]));

        // 右边缘补 100：只把查询矩形向右长，节点属性与视口本身不动。
        tree.SetVirtualizeInset(right: 100d);
        tree.Virtualize(viewport);
        var after = Snapshot(tree);
        CollectionAssert.Contains(after, tree.Nodes[0]);
        CollectionAssert.Contains(after, tree.Nodes[1], "the inset pulls in the node that was just past the edge");
        Assert.IsFalse(after.Contains(tree.Nodes[2]), "the inset is 100 px, not unbounded");
    }

    [TestMethod]
    public void PrefetchRangeWidensEverySideOfTheQuery()
    {
        var tree = Grid((0d, 0d), (270d, 0d), (0d, 120d), (400d, 400d));
        var viewport = new Viewport(0d, 0d, 250d, 100d);

        tree.Virtualize(viewport);
        var before = Snapshot(tree);
        CollectionAssert.Contains(before, tree.Nodes[0]);
        Assert.IsFalse(before.Contains(tree.Nodes[1]), "precondition: the right-hand node is just past the viewport");
        Assert.IsFalse(before.Contains(tree.Nodes[2]), "precondition: the lower node is just past the viewport");
        Assert.IsFalse(before.Contains(tree.Nodes[3]));

        tree.SetVirtualizePrefetch(36d);
        tree.Virtualize(viewport);
        var after = Snapshot(tree);
        CollectionAssert.Contains(after, tree.Nodes[0]);
        CollectionAssert.Contains(after, tree.Nodes[1], "the right prefetch margin pulls in the node just past the edge");
        CollectionAssert.Contains(after, tree.Nodes[2], "the bottom prefetch margin pulls in the node just past the edge");
        Assert.IsFalse(after.Contains(tree.Nodes[3]), "the prefetch range is 36, not unbounded");
    }

    [TestMethod]
    public void PrefetchTargetAddsDestinationWithoutDroppingCurrentViewport()
    {
        var tree = Isolated(0d, 1500d, 3000d, 6000d);
        tree.SetVirtualizePrefetch(0d);
        var current = new Viewport(0d, 0d, 250d, 100d);
        tree.Virtualize(current);
        Assert.IsFalse(Snapshot(tree).Contains(tree.Nodes[2]));

        tree.RequestVirtualizePrefetch(current, new Viewport(3000d, 0d, 250d, 100d));
        var prefetched = Snapshot(tree);
        CollectionAssert.Contains(prefetched, tree.Nodes[0], "the current viewport stays materialized");
        CollectionAssert.Contains(prefetched, tree.Nodes[2], "the minimap landing viewport is prefetched");
        Assert.IsFalse(prefetched.Contains(tree.Nodes[1]), "the gap between current and target is not queried");
        Assert.IsFalse(prefetched.Contains(tree.Nodes[3]));

        tree.RequestVirtualizePrefetch(current, new Viewport(6000d, 0d, 250d, 100d));
        var moved = Snapshot(tree);
        CollectionAssert.Contains(moved, tree.Nodes[0]);
        CollectionAssert.Contains(moved, tree.Nodes[3]);
        Assert.IsFalse(moved.Contains(tree.Nodes[2]), "the previous target is released when the pointer moves");

        tree.ClearVirtualizePrefetch(current);
        var cleared = Snapshot(tree);
        CollectionAssert.Contains(cleared, tree.Nodes[0]);
        Assert.IsFalse(cleared.Contains(tree.Nodes[3]), "the prefetch target is removed on release");
    }

    [TestMethod]
    public void PanPrefetchTargetShiftsHalfViewportInMovedDirections()
    {
        var current = new Viewport(100d, 50d, 400d, 200d);

        var right = WorkflowSurfaceMath.PanPrefetchViewport(current, new Viewport(80d, 50d, 400d, 200d));
        Assert.AreEqual(300d, right.Horizontal, 1e-9);
        Assert.AreEqual(50d, right.Vertical, 1e-9);
        Assert.AreEqual(400d, right.Width, 1e-9);
        Assert.AreEqual(200d, right.Height, 1e-9);

        var diagonal = WorkflowSurfaceMath.PanPrefetchViewport(current, new Viewport(120d, 80d, 400d, 200d));
        Assert.AreEqual(-100d, diagonal.Horizontal, 1e-9);
        Assert.AreEqual(-50d, diagonal.Vertical, 1e-9);

        var belowThreshold = WorkflowSurfaceMath.PanPrefetchViewport(current, new Viewport(99.8d, 49.8d, 400d, 200d));
        Assert.AreEqual(current, belowThreshold);
    }

    [TestMethod]
    public void PrepareVirtualizePanPrefetchAddsAheadAndClearReleasesIt()
    {
        var tree = Isolated(150d, 300d, 430d, 800d);
        tree.SetVirtualizePrefetch(0d);
        tree.GetHelper().Viewport = new Viewport(0d, 0d, 250d, 100d);

        tree.PrepareVirtualizePanPrefetch(100d, 0d, 250d, 100d);
        var current = new Viewport(100d, 0d, 250d, 100d);
        tree.Virtualize(current);
        var prefetched = Snapshot(tree);
        CollectionAssert.Contains(prefetched, tree.Nodes[0]);
        CollectionAssert.Contains(prefetched, tree.Nodes[1]);
        CollectionAssert.Contains(prefetched, tree.Nodes[2], "the pan lookahead pulls in the node ahead of the viewport");
        Assert.IsFalse(prefetched.Contains(tree.Nodes[3]));

        tree.ClearVirtualizePrefetch(current);
        var cleared = Snapshot(tree);
        CollectionAssert.Contains(cleared, tree.Nodes[0]);
        CollectionAssert.Contains(cleared, tree.Nodes[1]);
        Assert.IsFalse(cleared.Contains(tree.Nodes[2]), "clearing the pan target releases the ahead node");
    }

    [TestMethod]
    public async Task AConcurrentPrefetchTargetIsAppliedAfterTheActivePass()
    {
        var tree = Isolated(0d, 3000d, 6000d);
        var visible = tree.GetHelper().VisibleItems;
        var current = new Viewport(0d, 0d, 250d, 100d);
        tree.Virtualize(current);

        using var firstPassEntered = new ManualResetEventSlim();
        using var releaseFirstPass = new ManualResetEventSlim();
        var armed = 1;

        void BlockFirstPass(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            if (Interlocked.Exchange(ref armed, 0) != 1) return;
            firstPassEntered.Set();
            releaseFirstPass.Wait();
        }

        visible.CollectionChanged += BlockFirstPass;
        try
        {
            var first = Task.Run(() => tree.RequestVirtualizePrefetch(
                current, new Viewport(3000d, 0d, 250d, 100d)));
            Assert.IsTrue(firstPassEntered.Wait(30_000), "the first prefetch pass never reached the visible set");

            var second = Task.Run(() => tree.RequestVirtualizePrefetch(
                current, new Viewport(6000d, 0d, 250d, 100d)));
            Assert.IsTrue(second.Wait(30_000), "a prefetch request during an active pass must return instead of blocking");

            releaseFirstPass.Set();
            await Task.WhenAll(first, second);

            Assert.IsTrue(await WaitUntilAsync(() => Snapshot(tree).Contains(tree.Nodes[2]), 30_000),
                "the latest prefetch target must be applied after the active pass finishes");
            Assert.IsFalse(Snapshot(tree).Contains(tree.Nodes[1]), "the superseded target must not linger");
        }
        finally
        {
            visible.CollectionChanged -= BlockFirstPass;
            releaseFirstPass.Set();
        }
    }

    /// <summary>
    /// A viewport that arrives while another thread is mid-pass must not be dropped: the holder runs the latest one
    /// after it finishes, so the visible set ends on the newer viewport.
    /// </summary>
    [TestMethod]
    public async Task AConcurrentNewerViewport_IsNotDropped()
    {
        var tree = Chain(6);
        var visible = tree.GetHelper().VisibleItems;
        var firstNode = tree.Nodes[0];
        var lastNode = tree.Nodes[5];

        using var firstPassEntered = new ManualResetEventSlim();
        using var releaseFirstPass = new ManualResetEventSlim();
        var armed = 1;

        void BlockFirstPass(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            if (Interlocked.Exchange(ref armed, 0) != 1) return;
            firstPassEntered.Set();
            releaseFirstPass.Wait();
        }

        visible.CollectionChanged += BlockFirstPass;
        try
        {
            // Chain places node0 at x=0 and node5 at x=1000, 200 apart.
            var first = Task.Run(() => tree.Virtualize(new Viewport(0d, 0d, 100d, 100d)));
            Assert.IsTrue(firstPassEntered.Wait(30_000), "the first pass never reached the visible set");

            var second = Task.Run(() => tree.Virtualize(new Viewport(1_000d, 0d, 100d, 100d)));
            Assert.IsTrue(second.Wait(30_000), "a concurrent pass must return instead of blocking");

            releaseFirstPass.Set();
            await Task.WhenAll(first, second);

            Assert.IsTrue(await WaitUntilAsync(() => Snapshot(tree).Contains(lastNode), 30_000),
                "the concurrent newer viewport was dropped; the visible set stayed on the older one");
            Assert.IsFalse(Snapshot(tree).Contains(firstNode), "the older viewport's node should be gone");
        }
        finally
        {
            visible.CollectionChanged -= BlockFirstPass;
            releaseFirstPass.Set();
        }
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMilliseconds)
    {
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        while (deadline.ElapsedMilliseconds < timeoutMilliseconds)
        {
            if (condition()) return true;
            await Task.Delay(10);
        }

        return condition();
    }

    private static List<IWorkflowComponent> Snapshot(TreeDefaultViewModel tree)
        => [.. tree.GetHelper().VisibleItems];

    private static void AssertSameSequence(
        IReadOnlyList<IWorkflowComponent> expected,
        IReadOnlyList<IWorkflowComponent> actual)
    {
        Assert.HasCount(expected.Count, actual);
        for (var index = 0; index < expected.Count; index++)
        {
            Assert.AreSame(expected[index], actual[index], $"visible item {index} moved or changed");
        }
    }

    // 6 个节点排成一行、相邻节点连线；所有节点与连线在开索引之前就位。
    private static TreeDefaultViewModel Chain(int count)
    {
        var tree = new TreeDefaultViewModel();
        var outputs = new ISlotComponent[count];
        for (var index = 0; index < count; index++)
        {
            var node = new NodeDefaultViewModel
            {
                Parent = tree,
                Anchor = new Anchor(index * 200d, 0d, 0),
                Size = new Size { Width = NodeSize, Height = NodeSize },
            };
            var output = new SlotDefaultViewModel { Parent = node, Channel = SlotChannel.MultipleBoth };
            node.Slots.Add(output);
            outputs[index] = output;
            tree.Nodes.Add(node);
        }

        for (var index = 0; index + 1 < count; index++)
        {
            tree.Links.Add(new LinkDefaultViewModel
            {
                Sender = outputs[index],
                Receiver = outputs[index + 1],
                IsVisible = true,
            });
        }

        tree.EnableMap(CellSize, tree.GetHelper().VisibleItems);
        return tree;
    }

    // 没有连线的一组节点，用来单独钉查询边界。
    private static TreeDefaultViewModel Isolated(params double[] columns)
    {
        var positions = new (double X, double Y)[columns.Length];
        for (var index = 0; index < columns.Length; index++)
            positions[index] = (columns[index], 0d);
        return Grid(positions);
    }

    private static TreeDefaultViewModel Grid(params (double X, double Y)[] positions)
    {
        var tree = new TreeDefaultViewModel();
        foreach (var (x, y) in positions)
        {
            tree.Nodes.Add(new NodeDefaultViewModel
            {
                Parent = tree,
                Anchor = new Anchor(x, y, 0),
                Size = new Size { Width = NodeSize, Height = NodeSize },
            });
        }

        tree.EnableMap(CellSize, tree.GetHelper().VisibleItems);
        return tree;
    }
}
