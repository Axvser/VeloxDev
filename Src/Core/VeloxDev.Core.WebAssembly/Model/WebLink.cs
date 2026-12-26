using System.Collections.ObjectModel;
using System.ComponentModel;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{
    internal class WebLink : WebWorkflowComponent, ILinkComponent
    {
        private readonly WebLinkHelper _helper = new();
        private ISlotComponent _sender = null!;
        private ISlotComponent _receiver = null!;
        private bool _isVisible = true;

        public WebLink()
        {
            DeleteCommand = new VeloxCommand((_, _) => { _helper.Delete(); return Task.CompletedTask; });
            _helper.Install(this);
        }

        public ISlotComponent Sender
        {
            get => _sender;
            set { if (ReferenceEquals(_sender, value)) return; OnPropertyChanging(nameof(Sender)); _sender = value; OnPropertyChanged(nameof(Sender)); }
        }

        public ISlotComponent Receiver
        {
            get => _receiver;
            set { if (ReferenceEquals(_receiver, value)) return; OnPropertyChanging(nameof(Receiver)); _receiver = value; OnPropertyChanged(nameof(Receiver)); }
        }

        public bool IsVisible
        {
            get => _isVisible;
            set { if (_isVisible == value) return; OnPropertyChanging(nameof(IsVisible)); _isVisible = value; OnPropertyChanged(nameof(IsVisible)); }
        }

        public IVeloxCommand DeleteCommand { get; }
        public ILinkHelper GetHelper() => _helper;
        public void SetHelper(ILinkHelper helper) { }

        internal string Id { get; set; } = string.Empty;

        internal void ResetEndpoints()
        {
            if (_sender is WebSlot s) s.Anchor = new Anchor(double.NaN, double.NaN, 0);
            if (_receiver is WebSlot r) r.Anchor = new Anchor(double.NaN, double.NaN, 0);
        }
    }
}
