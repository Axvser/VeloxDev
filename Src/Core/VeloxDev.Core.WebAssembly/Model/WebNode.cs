using System.Collections.ObjectModel;
using System.ComponentModel;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{
    internal class WebNode : WebWorkflowComponent, INodeComponent
    {
        private readonly WebNodeHelper _helper = new();
        private ITreeComponent? _parent;
        private Anchor _anchor = new();
        private Size _size = new();
        private ObservableCollection<ISlotComponent> _slots = new();

        public WebNode()
        {
            MoveCommand = new VeloxCommand((p, _) => { if (p is Offset offset) _helper.Move(offset); return Task.CompletedTask; });
            SetAnchorCommand = new VeloxCommand((p, _) => { if (p is Anchor anchor) _helper.SetAnchor(anchor); return Task.CompletedTask; });
            SetSizeCommand = new VeloxCommand((p, _) => { if (p is Size size) _helper.SetSize(size); return Task.CompletedTask; });
            CreateSlotCommand = new VeloxCommand((p, _) => { if (p is ISlotComponent slot) _helper.CreateSlot(slot); return Task.CompletedTask; });
            DeleteCommand = new VeloxCommand((_, _) => { _helper.Delete(); return Task.CompletedTask; });
            ReceiveCommand = new VeloxCommand((p, ct) => _helper.ReceiveAsync(p as ITaskContext ?? throw new InvalidOperationException(), ct));
            BroadcastCommand = new VeloxCommand((p, ct) => _helper.BroadcastAsync(p, ct));
            ReverseBroadcastCommand = new VeloxCommand((p, ct) => _helper.ReverseBroadcastAsync(p, ct));
            _helper.Install(this);
        }

        public ITreeComponent? Parent
        {
            get => _parent;
            set
            {
                if (ReferenceEquals(_parent, value)) return;
                OnPropertyChanging(nameof(Parent));
                _parent = value;
                OnPropertyChanged(nameof(Parent));
            }
        }

        // 存储的世界坐标通过父布局 Scale 折叠读取，与 TS/C# 模型 getter 同式。
        public Anchor Anchor
        {
            get => _anchor.Collapse(_parent?.Layout?.Scale);
            set
            {
                if (Equals(_anchor, value)) return;
                OnPropertyChanging(nameof(Anchor));
                _anchor = value;
                OnPropertyChanged(nameof(Anchor));
            }
        }

        public Size Size
        {
            get => _size.Collapse(_parent?.Layout?.Scale);
            set
            {
                if (Equals(_size, value)) return;
                OnPropertyChanging(nameof(Size));
                _size = value;
                OnPropertyChanged(nameof(Size));
            }
        }

        public ObservableCollection<ISlotComponent> Slots
        {
            get => _slots;
            set
            {
                if (ReferenceEquals(_slots, value)) return;
                OnPropertyChanging(nameof(Slots));
                _slots = value;
                OnPropertyChanged(nameof(Slots));
            }
        }

        public IVeloxCommand MoveCommand { get; }
        public IVeloxCommand SetAnchorCommand { get; }
        public IVeloxCommand SetSizeCommand { get; }
        public IVeloxCommand CreateSlotCommand { get; }
        public IVeloxCommand DeleteCommand { get; }
        public IVeloxCommand ReceiveCommand { get; }
        public IVeloxCommand BroadcastCommand { get; }
        public IVeloxCommand ReverseBroadcastCommand { get; }

        public INodeHelper GetHelper() => _helper;
        public void SetHelper(INodeHelper helper) { }

        internal Anchor StoredAnchor => _anchor;
        internal Size StoredSize => _size;
        internal string Id { get; set; } = string.Empty;
        internal double DesignWidth { get; set; }

        private (double H, double V, double Layer, double W, double Ht, double Design, double Sx, double Sy) _geometryKey;
        private bool _hasGeometryKey;
        private WorkflowNodeGeometry? _cachedGeometry;

        internal void SetStoredGeometry(double horizontal, double vertical, int layer, double width, double height)
        {
            _anchor.SetPooledPosition(horizontal, vertical, layer);
            _size.SetPooledSize(width, height);
        }

        internal WorkflowNodeGeometry? GetOrBuildGeometry()
        {
            var scale = Parent?.Layout?.Scale;
            var sx = scale?.Horizontal ?? 1d;
            var sy = scale?.Vertical ?? 1d;
            var key = (_anchor.Horizontal, _anchor.Vertical, (double)_anchor.Layer, _size.Width, _size.Height, DesignWidth, sx, sy);
            if (_hasGeometryKey && key.Equals(_geometryKey))
            {
                return _cachedGeometry;
            }

            _geometryKey = key;
            _hasGeometryKey = true;
            _cachedGeometry = WorkflowSurfaceFrameBuilder.BuildNode(this, Id, DesignWidth);
            return _cachedGeometry;
        }
    }
}
