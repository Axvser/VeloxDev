using System.Collections.ObjectModel;
using System.ComponentModel;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{
    internal class WebTree : WebWorkflowComponent, ITreeComponent
    {
        private readonly WebTreeHelper _helper;
        private CanvasLayout _layout = new();
        private ILinkComponent _virtualLink = null!;
        private ObservableCollection<INodeComponent> _nodes = new();
        private ObservableCollection<ILinkComponent> _links = new();
        private Dictionary<ISlotComponent, Dictionary<ISlotComponent, ILinkComponent>> _linksMap = new();
        private int _dirty;

        public CanvasLayout Layout
        {
            get => _layout;
            set
            {
                if (ReferenceEquals(_layout, value)) return;
                OnPropertyChanging(nameof(Layout));
                _layout = value;
                OnPropertyChanged(nameof(Layout));
            }
        }

        public ILinkComponent VirtualLink
        {
            get => _virtualLink;
            set
            {
                if (ReferenceEquals(_virtualLink, value)) return;
                OnPropertyChanging(nameof(VirtualLink));
                _virtualLink = value;
                OnPropertyChanged(nameof(VirtualLink));
            }
        }

        public ObservableCollection<INodeComponent> Nodes
        {
            get => _nodes;
            set
            {
                if (ReferenceEquals(_nodes, value)) return;
                OnPropertyChanging(nameof(Nodes));
                _nodes = value;
                OnPropertyChanged(nameof(Nodes));
            }
        }

        public ObservableCollection<ILinkComponent> Links
        {
            get => _links;
            set
            {
                if (ReferenceEquals(_links, value)) return;
                OnPropertyChanging(nameof(Links));
                _links = value;
                OnPropertyChanged(nameof(Links));
            }
        }

        public Dictionary<ISlotComponent, Dictionary<ISlotComponent, ILinkComponent>> LinksMap
        {
            get => _linksMap;
            set
            {
                if (ReferenceEquals(_linksMap, value)) return;
                OnPropertyChanging(nameof(LinksMap));
                _linksMap = value;
                OnPropertyChanged(nameof(LinksMap));
            }
        }

        public IVeloxCommand CreateNodeCommand { get; }
        public IVeloxCommand SetPointerCommand { get; }
        public IVeloxCommand ResetVirtualLinkCommand { get; }
        public IVeloxCommand SendConnectionCommand { get; }
        public IVeloxCommand ReceiveConnectionCommand { get; }
        public IVeloxCommand SubmitCommand { get; }
        public IVeloxCommand RedoCommand { get; }
        public IVeloxCommand UndoCommand { get; }

        public WebTree()
        {
            _helper = new WebTreeHelper();
            _virtualLink = new WebLink { Sender = new WebSlot(), Receiver = new WebSlot(), IsVisible = false };
            CreateNodeCommand = new VeloxCommand((p, _) => { if (p is INodeComponent node) _helper.CreateNode(node); return Task.CompletedTask; });
            SetPointerCommand = new VeloxCommand((p, _) => { if (p is Anchor anchor) _helper.SetPointer(anchor); return Task.CompletedTask; });
            ResetVirtualLinkCommand = new VeloxCommand((_, _) => { _helper.ResetVirtualLink(); return Task.CompletedTask; });
            SendConnectionCommand = new VeloxCommand((p, _) => { if (p is ISlotComponent slot) _helper.SendConnection(slot); return Task.CompletedTask; });
            ReceiveConnectionCommand = new VeloxCommand((p, _) => { if (p is ISlotComponent slot) _helper.ReceiveConnection(slot); return Task.CompletedTask; });
            SubmitCommand = new VeloxCommand((p, _) => { if (p is IActionPair pair) _helper.Submit(pair); return Task.CompletedTask; });
            RedoCommand = new VeloxCommand((_, _) => { _helper.Redo(); return Task.CompletedTask; });
            UndoCommand = new VeloxCommand((_, _) => { _helper.Undo(); return Task.CompletedTask; });
            _helper.Install(this);
        }

        public ITreeHelper GetHelper() => _helper;
        public void SetHelper(ITreeHelper helper) { }

        internal void RemoveLink(ISlotComponent sender, ISlotComponent receiver)
        {
            if (!LinksMap.TryGetValue(sender, out var map) || !map.TryGetValue(receiver, out var link)) return;
            map.Remove(receiver);
            if (map.Count == 0) LinksMap.Remove(sender);
            sender.Targets.Remove(receiver);
            receiver.Sources.Remove(sender);
            Links.Remove(link);
        }

        public void MarkDirty() => _dirty = 1;
        internal bool ConsumeDirty() { if (_dirty == 0) return false; _dirty = 0; return true; }
    }
}
