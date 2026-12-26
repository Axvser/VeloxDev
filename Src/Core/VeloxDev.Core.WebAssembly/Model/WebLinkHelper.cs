using System.Collections.ObjectModel;
using System.ComponentModel;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{
    internal sealed class WebLinkHelper : WebWorkflowHelper, ILinkHelper, ILinkHitTestable
    {
        private ILinkComponent? _link;
        public object? Visual => null;
        public LinkCurve? Curve { get; private set; }
        public void SetCurve(LinkCurve? curve, object? visual = null) => Curve = curve;
        public bool Contains(double x, double y, double radius) => Curve?.Contains(x, y, radius) ?? false;
        public void Install(ILinkComponent link) => _link = link;
        public void Uninstall(ILinkComponent link) => _link = null;
        public void Delete()
        {
            if (_link?.Sender?.Parent?.Parent is WebTree tree)
            {
                tree.RemoveLink(_link.Sender, _link.Receiver);
            }
        }
    }
}
