using System.Collections.ObjectModel;
using System.ComponentModel;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{
    internal sealed class WebNodeHelper : WebWorkflowHelper, INodeHelper
    {
        private WebNode? _node;

        public event EventHandler<ISlotComponent>? SlotAdded;
        public event EventHandler<ISlotComponent>? SlotRemoved;

        public void Install(INodeComponent node) => _node = node as WebNode;
        public void Uninstall(INodeComponent node) => _node = null;

        public void CreateSlot(ISlotComponent slot)
        {
            if (_node is null || slot is null) return;
            slot.Parent = _node;
            _node.Slots.Add(slot);
            slot.InitializeWorkflow();
            SlotAdded?.Invoke(this, slot);
        }

        public void Move(Offset offset)
        {
            if (_node is null) return;
            var anchor = _node.Anchor;
            _node.Anchor = new Anchor(anchor.Horizontal + offset.Horizontal, anchor.Vertical + offset.Vertical, anchor.Layer);
        }

        public void SetAnchor(Anchor newValue) { if (_node is not null) _node.Anchor = newValue; }
        public void SetSize(Size newValue) { if (_node is not null) _node.Size = newValue; }

        public Task<object?> ReceiveAsync(ITaskContext context, CancellationToken ct) => Task.FromResult<object?>(null);
        public Task BroadcastAsync(object? parameter, CancellationToken ct) => Task.CompletedTask;
        public Task ReverseBroadcastAsync(object? parameter, CancellationToken ct) => Task.CompletedTask;

        public void Delete()
        {
            var node = _node;
            if (node?.Parent is not WebTree tree) return;
            foreach (var slot in node.Slots.ToArray())
            {
                foreach (var target in slot.Targets.ToArray()) tree.RemoveLink(slot, target);
                foreach (var source in slot.Sources.ToArray()) tree.RemoveLink(source, slot);
            }
            tree.Nodes.Remove(node);
            node.Parent = null;
        }
    }
}
