using System.Collections.ObjectModel;
using System.ComponentModel;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.WebAssembly
{
    internal sealed class WebSlotHelper : WebWorkflowHelper, ISlotHelper
    {
        private WebSlot? _slot;

        public event EventHandler<ISlotComponent>? TargetAdded;
        public event EventHandler<ISlotComponent>? TargetRemoved;
        public event EventHandler<ISlotComponent>? SourceAdded;
        public event EventHandler<ISlotComponent>? SourceRemoved;

        public void Install(ISlotComponent slot) => _slot = slot as WebSlot;
        public void Uninstall(ISlotComponent slot) => _slot = null;

        public void SetChannel(SlotChannel channel) { if (_slot is not null) _slot.Channel = channel; }

        public void UpdateState()
        {
            _slot?.StandardUpdateState();
        }

        public void SendConnection()
        {
            if (_slot?.Parent?.Parent is WebTree tree && tree.GetHelper() is WebTreeHelper helper)
                helper.SendConnection(_slot);
        }

        public void ReceiveConnection()
        {
            if (_slot?.Parent?.Parent is WebTree tree && tree.GetHelper() is WebTreeHelper helper)
                helper.ReceiveConnection(_slot);
        }

        public void Delete()
        {
            if (_slot?.Parent is WebNode node)
            {
                node.Slots.Remove(_slot);
                _slot.Parent = null;
            }
        }
    }
}
