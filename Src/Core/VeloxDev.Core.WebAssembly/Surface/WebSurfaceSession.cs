using System.Text.Json;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebSurfaceSession
    {
        private readonly Dictionary<string, WebNode> _nodes = new(StringComparer.Ordinal);
        private readonly Dictionary<string, WebSlot> _slots = new(StringComparer.Ordinal);
        private readonly Dictionary<string, WebLink> _links = new(StringComparer.Ordinal);

        internal WebSurfaceSession(string id)
        {
            Id = id;
            Tree = new WebTree();
            WorkflowInput.For(Tree).EnableEscapePreset();
        }

        internal string Id { get; }
        internal WebTree Tree { get; }
        internal double ViewportWidth { get; set; } = 800d;
        internal double ViewportHeight { get; set; } = 600d;
        internal double RulerReserve { get; set; }
        internal double ScrollX { get; set; }
        internal double ScrollY { get; set; }
        internal double LastContentWidth { get; set; } = 1920d;
        internal double LastContentHeight { get; set; } = 1080d;
        internal int LastEpoch { get; set; } = 1;
        private long _frameId;
        private readonly List<WebNode> _desiredNodes = new();
        private readonly List<WebSlot> _desiredSlots = new();
        private readonly List<WebLink> _desiredVisibleLinks = new();
        private readonly HashSet<string> _seenLinks = new(StringComparer.Ordinal);
        private readonly List<string> _deadLinks = new();
        private readonly List<IWorkflowComponent> _desiredVisibleItems = new();

        internal long NextFrameId() => ++_frameId;

        internal long ResolveFrameId(long requested)
        {
            // 事件帧也会推进内部帧号；客户端在事件到达前发出的请求可能带来更小的 id，
            // 此时必须分配一个更新的帧号，否则返回帧会被客户端按旧帧丢弃。
            if (requested <= 0L || requested <= _frameId) return NextFrameId();
            _frameId = requested;
            return requested;
        }

        internal WebSlot? FindSlot(string? id)
            => id is not null && _slots.TryGetValue(id, out var slot) ? slot : null;

        internal WebNode? FindNode(string? id)
            => id is not null && _nodes.TryGetValue(id, out var node) ? node : null;

        internal WebLink? FindLink(string? id)
            => id is not null && _links.TryGetValue(id, out var link) ? link : null;

        internal List<INodeComponent> NodesFor(IEnumerable<string>? ids)
        {
            var result = new List<INodeComponent>();
            if (ids is null) return result;
            foreach (var id in ids)
            {
                if (id is not null && _nodes.TryGetValue(id, out var node))
                {
                    result.Add(node);
                }
            }
            return result;
        }

        internal void Apply(WebSurfaceSyncRequest request)
        {
            if (request.ViewportWidth > 0d) ViewportWidth = request.ViewportWidth;
            if (request.ViewportHeight > 0d) ViewportHeight = request.ViewportHeight;
            if (request.RulerReserve >= 0d) RulerReserve = request.RulerReserve;

            var layout = Tree.Layout;
            if (request.Layout is { } layoutDto)
            {
                layoutDto.ApplyTo(layout);
            }

            _desiredNodes.Clear();
            foreach (var nodeDto in request.Nodes ?? Array.Empty<WebNodeDto>())
            {
                if (nodeDto is null || string.IsNullOrEmpty(nodeDto.Id)) continue;
                if (!_nodes.TryGetValue(nodeDto.Id, out var node))
                {
                    node = new WebNode { Id = nodeDto.Id };
                    _nodes[nodeDto.Id] = node;
                }

                node.SetStoredGeometry(
                    nodeDto.AnchorX, nodeDto.AnchorY, nodeDto.Layer,
                    nodeDto.Width, nodeDto.Height);
                node.DesignWidth = nodeDto.DesignWidth;
                node.Parent = Tree;

                _desiredSlots.Clear();
                foreach (var slotDto in nodeDto.Slots ?? Array.Empty<WebSlotDto>())
                {
                    if (slotDto is null || string.IsNullOrEmpty(slotDto.Id)) continue;
                    if (!_slots.TryGetValue(slotDto.Id, out var slot))
                    {
                        slot = new WebSlot { Id = slotDto.Id };
                        _slots[slotDto.Id] = slot;
                    }

                    slot.Parent = node;
                    slot.MeasuredScale = slotDto.MeasuredScale;
                    slot.Channel = slotDto.Channel switch
                    {
                        0 => SlotChannel.None,
                        1 => SlotChannel.OneTarget,
                        2 => SlotChannel.OneSource,
                        3 => SlotChannel.OneBoth,
                        4 => SlotChannel.MultipleTargets,
                        8 => SlotChannel.MultipleSources,
                        12 => SlotChannel.MultipleBoth,
                        _ => SlotChannel.MultipleBoth,
                    };
                    slot.SetStoredAnchor(slotDto.AnchorX, slotDto.AnchorY, slotDto.Layer);
                    _desiredSlots.Add(slot);
                }

                if (!SameSequence(node.Slots, _desiredSlots))
                {
                    node.Slots.Clear();
                    foreach (var slot in _desiredSlots) node.Slots.Add(slot);
                }

                _desiredNodes.Add(node);
            }

            // 增量对齐代理节点：先移除离树节点，再移动/追加，避免 Clear 触发选择通道的 Reset 对账。
            for (var i = Tree.Nodes.Count - 1; i >= 0; i--)
            {
                if (Tree.Nodes[i] is not WebNode existing || !_desiredNodes.Contains(existing))
                {
                    Tree.Nodes.RemoveAt(i);
                }
            }

            for (var i = 0; i < _desiredNodes.Count; i++)
            {
                var node = _desiredNodes[i];
                if (i < Tree.Nodes.Count && ReferenceEquals(Tree.Nodes[i], node)) continue;
                var currentIndex = Tree.Nodes.IndexOf(node);
                if (currentIndex >= 0)
                {
                    Tree.Nodes.Move(currentIndex, Math.Min(i, Tree.Nodes.Count - 1));
                }
                else
                {
                    Tree.Nodes.Insert(Math.Min(i, Tree.Nodes.Count), node);
                }
            }

            _desiredVisibleLinks.Clear();
            _seenLinks.Clear();
            var linksMapDirty = false;
            foreach (var linkDto in request.Links ?? Array.Empty<WebLinkDto>())
            {
                if (linkDto is null || string.IsNullOrEmpty(linkDto.Id)) continue;
                _seenLinks.Add(linkDto.Id);
                if (!_links.TryGetValue(linkDto.Id, out var link))
                {
                    link = new WebLink { Id = linkDto.Id };
                    _links[linkDto.Id] = link;
                }

                if (!_slots.TryGetValue(linkDto.SenderId ?? string.Empty, out var sender)
                    || !_slots.TryGetValue(linkDto.ReceiverId ?? string.Empty, out var receiver))
                {
                    continue;
                }

                if (!ReferenceEquals(link.Sender, sender) || !ReferenceEquals(link.Receiver, receiver))
                {
                    linksMapDirty = true;
                    link.Sender = sender;
                    link.Receiver = receiver;
                }

                if (link.IsVisible != linkDto.IsVisible)
                {
                    link.IsVisible = linkDto.IsVisible;
                    linksMapDirty = true;
                }

                if (link.IsVisible)
                {
                    _desiredVisibleLinks.Add(link);
                }
            }

            if (linksMapDirty || !SameSequence(Tree.Links, _desiredVisibleLinks))
            {
                Tree.Links.Clear();
                Tree.LinksMap.Clear();
                foreach (var link in _desiredVisibleLinks)
                {
                    Tree.Links.Add(link);
                    if (!Tree.LinksMap.TryGetValue(link.Sender, out var map))
                    {
                        map = new Dictionary<ISlotComponent, ILinkComponent>();
                        Tree.LinksMap[link.Sender] = map;
                    }

                    map[link.Receiver] = link;
                }
            }

            _deadLinks.Clear();
            foreach (var pair in _links)
            {
                if (!_seenLinks.Contains(pair.Key)) _deadLinks.Add(pair.Key);
            }
            foreach (var dead in _deadLinks)
            {
                _links.Remove(dead);
            }

            // Core link hit testing walks VisibleItems in reverse (topmost last) and checks the
            // published curve plus node occlusion. The browser surface has no virtualization set
            // yet, so the synced tree is the visible set; publish each drawn link's curve once here
            // so hit tests and frame geometry use the same LinkCurve computation.
            var visible = Tree.GetHelper().VisibleItems;
            _desiredVisibleItems.Clear();
            for (var i = 0; i < Tree.Nodes.Count; i++) _desiredVisibleItems.Add(Tree.Nodes[i]);
            for (var i = 0; i < Tree.Links.Count; i++) _desiredVisibleItems.Add(Tree.Links[i]);
            if (!SameSequence(visible, _desiredVisibleItems))
            {
                visible.Clear();
                foreach (var item in _desiredVisibleItems) visible.Add(item);
            }

            // 曲线由 WebLinkHelper.Curve 在命中测试时按当前端点惰性计算并缓存；同步本身不再为每条线
            // 重建一份 3 个采样数组，拖动节点时每帧的分配只剩代理模型本身。
        }

        internal (double Width, double Height) ComputeContentExtent()
        {
            double maxX = 0d, maxY = 0d;
            for (var i = 0; i < Tree.Nodes.Count; i++)
            {
                if (Tree.Nodes[i] is not INodeComponent component) continue;
                var anchor = component.Anchor;
                var size = component.Size;
                maxX = Math.Max(maxX, anchor.Horizontal + size.Width);
                maxY = Math.Max(maxY, anchor.Vertical + size.Height);
            }

            return WorkflowSurfaceFrameBuilder.ComputeContentExtent(
                Tree.Layout, maxX, maxY, ViewportWidth, ViewportHeight);
        }

        internal (double Width, double Height) SyncExtentWithReach(double reachWidth, double reachHeight)
        {
            var (width, height) = ComputeContentExtent();
            return (
                Math.Max(1d, Math.Max(width, IsFinite(reachWidth) ? Math.Max(0d, reachWidth) : 0d)),
                Math.Max(1d, Math.Max(height, IsFinite(reachHeight) ? Math.Max(0d, reachHeight) : 0d)));
        }

        internal WorkflowSurfaceFrame BuildFrame(
            long frameId, int epoch, double viewportWidth, double viewportHeight,
            double rulerReserve, double? scrollX, double? scrollY,
            double? contentWidth, double? contentHeight,
            bool includeNodes, bool includeLinks, WorkflowNodeDragFrame? drag)
        {
            var vw = Math.Max(1d, IsFinite(viewportWidth) ? viewportWidth : 1d);
            var vh = Math.Max(1d, IsFinite(viewportHeight) ? viewportHeight : 1d);
            ViewportWidth = vw;
            ViewportHeight = vh;
            RulerReserve = Math.Max(0d, IsFinite(rulerReserve) ? rulerReserve : 0d);

            double width;
            double height;
            if (contentWidth is { } cw && contentHeight is { } ch && IsFinite(cw) && IsFinite(ch))
            {
                width = Math.Max(1d, cw);
                height = Math.Max(1d, ch);
            }
            else
            {
                (width, height) = ComputeContentExtent();
            }

            LastContentWidth = width;
            LastContentHeight = height;

            IReadOnlyList<WorkflowNodeGeometry>? nodes = null;
            IReadOnlyList<WorkflowLinkGeometry>? links = null;
            if (includeNodes)
            {
                var nodeList = new List<WorkflowNodeGeometry>(Tree.Nodes.Count);
                for (var i = 0; i < Tree.Nodes.Count; i++)
                {
                    if (Tree.Nodes[i] is not WebNode webNode) continue;
                    var geometry = webNode.GetOrBuildGeometry();
                    if (geometry is not null) nodeList.Add(geometry);
                }
                nodes = nodeList;
            }

            if (includeLinks)
            {
                var linkList = new List<WorkflowLinkGeometry>(Tree.Links.Count);
                var scaleX = Tree.Layout.Scale.Horizontal;
                var scaleY = Tree.Layout.Scale.Vertical;
                for (var i = 0; i < Tree.Links.Count; i++)
                {
                    if (Tree.Links[i] is not WebLink webLink
                        || webLink.Sender is not WebSlot sender
                        || webLink.Receiver is not WebSlot receiver)
                    {
                        continue;
                    }

                    var geometry = ((WebLinkHelper)webLink.GetHelper())
                        .GetOrBuildFrameGeometry(webLink, scaleX, scaleY);
                    if (geometry is not null) linkList.Add(geometry);
                }
                links = linkList;
            }

            return WorkflowSurfaceFrameBuilder.BuildFrame(
                Tree, vw, vh, RulerReserve, width, height, scrollX, scrollY, frameId, epoch, nodes, links, drag);
        }

        private static bool SameSequence<TSource, TItem>(IList<TSource> list, List<TItem> desired)
            where TItem : class, TSource
        {
            if (list.Count != desired.Count) return false;
            for (var i = 0; i < desired.Count; i++)
            {
                if (!EqualityComparer<TSource>.Default.Equals(list[i], desired[i])) return false;
            }
            return true;
        }

        private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
