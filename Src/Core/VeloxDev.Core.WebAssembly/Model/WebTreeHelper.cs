using System.Collections.ObjectModel;
using System.ComponentModel;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{
    internal sealed class WebTreeHelper : WebWorkflowHelper, ITreeHelper
    {
        private readonly Stack<IActionPair> _undo = new();
        private readonly Stack<IActionPair> _redo = new();
        private WebTree? _component;

        public event EventHandler<INodeComponent>? NodeAdded;
        public event EventHandler<INodeComponent>? NodeRemoved;
        public event EventHandler<ILinkComponent>? LinkAdded;
        public event EventHandler<ILinkComponent>? LinkRemoved;
        public event EventHandler<IWorkflowComponent>? VisibleItemAdded;
        public event EventHandler<IWorkflowComponent>? VisibleItemRemoved;

        public ObservableCollection<IWorkflowComponent> VisibleItems { get; set; } = new();
        public Viewport Viewport { get; set; }

        public void Install(ITreeComponent tree) => _component = tree as WebTree;
        public void Uninstall(ITreeComponent tree) => _component = null;

        public void CreateNode(INodeComponent node)
        {
            if (_component is null || node is null) return;
            node.Parent = _component;
            _component.Nodes.Add(node);
            node.InitializeWorkflow();
            NodeAdded?.Invoke(this, node);
            MarkDirty();
        }

        public ILinkComponent CreateLink(ISlotComponent sender, ISlotComponent receiver)
        {
            var link = new WebLink { Sender = sender, Receiver = receiver, IsVisible = true };
            AttachLink(link);
            return link;
        }

        private void AttachLink(ILinkComponent link)
        {
            if (_component is null) return;
            link.Sender.Targets.Add(link.Receiver);
            link.Receiver.Sources.Add(link.Sender);
            if (!_component.Links.Contains(link))
            {
                _component.Links.Add(link);
            }

            if (!_component.LinksMap.TryGetValue(link.Sender, out var map))
            {
                map = new Dictionary<ISlotComponent, ILinkComponent>();
                _component.LinksMap[link.Sender] = map;
            }

            map[link.Receiver] = link;
            link.GetHelper().Install(link);
            LinkAdded?.Invoke(this, link);
        }

        public ILinkComponent CreateVirtualLink()
        {
            var virtualLink = new WebLink
            {
                Sender = new WebSlot(),
                Receiver = new WebSlot(),
                IsVisible = false,
            };
            if (_component is not null)
            {
                _component.VirtualLink = virtualLink;
            }

            return virtualLink;
        }

        public void SetPointer(Anchor anchor)
        {
            if (_component?.VirtualLink is { } link && link.Receiver is not null)
            {
                link.Receiver.Anchor = anchor;
            }
        }

        public bool ValidateConnection(ISlotComponent sender, ISlotComponent receiver)
        {
            if (sender is null || receiver is null || ReferenceEquals(sender, receiver)) return false;
            if (sender.Parent is null || receiver.Parent is null) return false;
            if (ReferenceEquals(sender.Parent, receiver.Parent)) return false;
            if (_component?.LinksMap.TryGetValue(sender, out var existing) == true && existing.ContainsKey(receiver))
            {
                return false;
            }

            return true;
        }

        public void SendConnection(ISlotComponent slot)
        {
            if (_component is null) return;
            ResetVirtualLink();
            var virtualLink = _component.VirtualLink as WebLink;
            if (virtualLink is null)
            {
                CreateVirtualLink();
                virtualLink = _component.VirtualLink as WebLink;
            }

            if (virtualLink is null) return;
            virtualLink.Sender = slot;
            slot.State |= SlotState.PreviewSender;
        }

        public void ReceiveConnection(ISlotComponent slot)
        {
            if (_component?.VirtualLink is not { } virtualLink || virtualLink.Sender is null) return;
            var sender = virtualLink.Sender;
            if (!ValidateConnection(sender, slot))
            {
                ResetVirtualLink();
                return;
            }

            ResetVirtualLink();
            EnforceChannelLimits(sender, slot);
            CreateLink(sender, slot);
        }

        private void EnforceChannelLimits(ISlotComponent sender, ISlotComponent receiver)
        {
            var senderAllowsMultiple = sender.Channel.HasFlag(SlotChannel.MultipleTargets);
            var receiverAllowsMultiple = receiver.Channel.HasFlag(SlotChannel.MultipleSources);
            if (!senderAllowsMultiple && _component is not null)
            {
                foreach (var target in sender.Targets.ToArray())
                {
                    _component.RemoveLink(sender, target);
                }
            }

            if (!receiverAllowsMultiple && _component is not null)
            {
                foreach (var source in receiver.Sources.ToArray())
                {
                    _component.RemoveLink(source, receiver);
                }
            }
        }

        public void ResetVirtualLink()
        {
            if (_component?.VirtualLink is not { } link) return;
            if (link.Sender is not null) link.Sender.State &= ~SlotState.PreviewSender;
            if (link.Receiver is not null) link.Receiver.State &= ~SlotState.PreviewReceiver;
            ((WebLink)link).ResetEndpoints();
        }

        public void Virtualize(Viewport viewport)
        {
            if (_component is null) return;
            Viewport = viewport;
            var next = new HashSet<IWorkflowComponent>();
            foreach (var node in _component.Nodes)
            {
                if (node is not INodeComponent nodeComponent) continue;
                var anchor = nodeComponent.Anchor;
                var size = nodeComponent.Size;
                if (viewport.IntersectsWith(anchor.Horizontal, anchor.Vertical, size.Width, size.Height))
                {
                    next.Add(nodeComponent);
                }
            }

            foreach (var link in _component.Links)
            {
                if (link is ILinkComponent linkComponent
                    && linkComponent.Sender?.Parent is INodeComponent senderNode
                    && linkComponent.Receiver?.Parent is INodeComponent receiverNode
                    && next.Contains(senderNode) && next.Contains(receiverNode))
                {
                    next.Add(linkComponent);
                }
            }

            for (var i = VisibleItems.Count - 1; i >= 0; i--)
            {
                var item = VisibleItems[i];
                if (next.Remove(item)) continue;
                VisibleItems.RemoveAt(i);
                VisibleItemRemoved?.Invoke(this, item);
            }

            foreach (var item in next)
            {
                VisibleItems.Add(item);
                VisibleItemAdded?.Invoke(this, item);
            }
        }

        public void Submit(IActionPair actionPair)
        {
            if (actionPair is null) throw new ArgumentNullException(nameof(actionPair));
            actionPair.Redo.Invoke();
            _redo.Clear();
            _undo.Push(actionPair);
        }

        public void Redo()
        {
            if (_redo.Count == 0) return;
            var pair = _redo.Peek();
            pair.Redo.Invoke();
            _redo.Pop();
            _undo.Push(pair);
        }

        public void Undo()
        {
            if (_undo.Count == 0) return;
            var pair = _undo.Peek();
            pair.Undo.Invoke();
            _undo.Pop();
            _redo.Push(pair);
        }

        public void ClearHistory()
        {
            _undo.Clear();
            _redo.Clear();
        }

        public void MarkDirty() => _component?.MarkDirty();
    }
}
