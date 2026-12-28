using System.Collections.ObjectModel;
using System.ComponentModel;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{
    internal sealed class WebLinkHelper : WebWorkflowHelper, ILinkHelper, ILinkHitTestable
    {
        private ILinkComponent? _link;
        private (double Sx, double Sy, double Ex, double Ey, double Sscale, double Rscale,
            double Sax, double Say, double Saw, double Sah, double SaxLayer,
            double Rax, double Ray, double Raw, double Rah, double RaxLayer,
            double ScaleX, double ScaleY) _cachedKey;
        private bool _hasCachedKey;
        private LinkCurve? _cachedCurve;
        private bool _hasCachedCurve;
        private WorkflowLinkGeometry? _cachedGeometry;
        private bool _hasCachedGeometry;
        private LinkCurve? _publishedCurve;
        private bool _hasPublishedCurve;

        public object? Visual => null;
        public LinkCurve? Curve => _hasPublishedCurve ? _publishedCurve : BuildPublishedCurve();
        public void SetCurve(LinkCurve? curve, object? visual = null)
        {
            _hasPublishedCurve = true;
            _publishedCurve = curve;
        }
        public bool Contains(double x, double y, double radius) => Curve?.Contains(x, y, radius) ?? false;

        private LinkCurve? BuildPublishedCurve()
        {
            if (_link is not WebLink link || !link.IsVisible
                || link.Sender is not WebSlot sender || link.Receiver is not WebSlot receiver)
            {
                return null;
            }

            var tree = sender.Parent?.Parent;
            var scale = tree?.Layout?.Scale;
            return GetOrBuildCurve(link, sender, receiver, scale?.Horizontal ?? 1d, scale?.Vertical ?? 1d);
        }

        internal LinkCurve GetOrBuildCurve(WebLink link, WebSlot sender, WebSlot receiver, double scaleX, double scaleY)
        {
            var same = EnsureKey(link, sender, receiver, scaleX, scaleY);
            if (same && _hasCachedCurve)
            {
                return _cachedCurve!;
            }

            var sa = sender.Anchor;
            var ra = receiver.Anchor;
            var built = LinkCurve.BuildLinkCubic(
                link, sa.Horizontal, sa.Vertical, ra.Horizontal, ra.Vertical,
                WorkflowLinkPathFormatter.DefaultPullMinimum);
            _cachedCurve = built;
            _hasCachedCurve = true;
            return built;
        }

        internal WorkflowLinkGeometry? GetOrBuildFrameGeometry(WebLink link, double scaleX, double scaleY)
        {
            if (link.Sender is not WebSlot sender || link.Receiver is not WebSlot receiver)
            {
                return WorkflowSurfaceFrameBuilder.BuildLink(link, link.Id);
            }

            var same = EnsureKey(link, sender, receiver, scaleX, scaleY);
            if (!same || !_hasCachedGeometry)
            {
                _cachedGeometry = WorkflowSurfaceFrameBuilder.BuildLink(
                    link, link.Id,
                    scaleFactor: 1d,
                    slotOverrides: null,
                    pullMinimum: WorkflowLinkPathFormatter.DefaultPullMinimum,
                    slotScaleSelector: static slot => ((WebSlot)slot).MeasuredScale,
                    currentScale: Math.Max(1e-12d, scaleX));
                _hasCachedGeometry = true;
            }

            return _cachedGeometry;
        }

        // Returns true when the geometry key was already cached (and unchanged).
        private bool EnsureKey(WebLink link, WebSlot sender, WebSlot receiver, double scaleX, double scaleY)
        {
            var senderNode = sender.Parent as WebNode;
            var receiverNode = receiver.Parent as WebNode;
            var sa = sender.Anchor;
            var ra = receiver.Anchor;
            var key = (
                sa.Horizontal, sa.Vertical, ra.Horizontal, ra.Vertical,
                sender.MeasuredScale, receiver.MeasuredScale,
                senderNode?.StoredAnchor.Horizontal ?? double.NaN,
                senderNode?.StoredAnchor.Vertical ?? double.NaN,
                senderNode?.StoredSize.Width ?? double.NaN,
                senderNode?.StoredSize.Height ?? double.NaN,
                senderNode is null ? double.NaN : senderNode.StoredAnchor.Layer,
                receiverNode?.StoredAnchor.Horizontal ?? double.NaN,
                receiverNode?.StoredAnchor.Vertical ?? double.NaN,
                receiverNode?.StoredSize.Width ?? double.NaN,
                receiverNode?.StoredSize.Height ?? double.NaN,
                receiverNode is null ? double.NaN : receiverNode.StoredAnchor.Layer,
                scaleX, scaleY);
            if (_hasCachedKey && key.Equals(_cachedKey))
            {
                return true;
            }

            _cachedKey = key;
            _hasCachedKey = true;
            _hasCachedCurve = false;
            _hasCachedGeometry = false;
            _cachedGeometry = null;
            return false;
        }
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
