using System.Collections.ObjectModel;
using System.ComponentModel;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{
    internal class WebSlot : WebWorkflowComponent, ISlotComponent
    {
        private readonly WebSlotHelper _helper = new();
        private ObservableCollection<ISlotComponent> _targets = new();
        private ObservableCollection<ISlotComponent> _sources = new();
        private INodeComponent? _parent;
        private SlotChannel _channel = SlotChannel.MultipleBoth;
        private SlotState _state = SlotState.StandBy;
        private Anchor _anchor = new(double.NaN, double.NaN, 0);

        public WebSlot()
        {
            SetChannelCommand = new VeloxCommand((p, _) => { if (p is SlotChannel c) _helper.SetChannel(c); return Task.CompletedTask; });
            SendConnectionCommand = new VeloxCommand((_, _) => { _helper.SendConnection(); return Task.CompletedTask; });
            ReceiveConnectionCommand = new VeloxCommand((_, _) => { _helper.ReceiveConnection(); return Task.CompletedTask; });
            DeleteCommand = new VeloxCommand((_, _) => { _helper.Delete(); return Task.CompletedTask; });
            _helper.Install(this);
        }

        public ObservableCollection<ISlotComponent> Targets
        {
            get => _targets;
            set { _targets = value; OnPropertyChanged(nameof(Targets)); }
        }

        public ObservableCollection<ISlotComponent> Sources
        {
            get => _sources;
            set { _sources = value; OnPropertyChanged(nameof(Sources)); }
        }

        public INodeComponent? Parent
        {
            get => _parent;
            set { if (ReferenceEquals(_parent, value)) return; _parent = value; OnPropertyChanged(nameof(Parent)); }
        }

        public SlotChannel Channel
        {
            get => _channel;
            set { if (_channel == value) return; OnPropertyChanging(nameof(Channel)); _channel = value; OnPropertyChanged(nameof(Channel)); }
        }

        public SlotState State
        {
            get => _state;
            set { if (_state == value) return; OnPropertyChanging(nameof(State)); _state = value; OnPropertyChanged(nameof(State)); }
        }

        public Anchor Anchor
        {
            get => _anchor;
            set { if (Equals(_anchor, value)) return; OnPropertyChanging(nameof(Anchor)); _anchor = value; OnPropertyChanged(nameof(Anchor)); }
        }

        public IVeloxCommand SetChannelCommand { get; }
        public IVeloxCommand SendConnectionCommand { get; }
        public IVeloxCommand ReceiveConnectionCommand { get; }
        public IVeloxCommand DeleteCommand { get; }

        public ISlotHelper GetHelper() => _helper;
        public void SetHelper(ISlotHelper helper) { }

        internal void SetStoredAnchor(double horizontal, double vertical, int layer)
            => _anchor.SetPooledPosition(horizontal, vertical, layer);

        // 记录槽位锚点最近一次测量时的折叠缩放。
        internal double MeasuredScale { get; set; }
        internal string Id { get; set; } = string.Empty;
    }
}
