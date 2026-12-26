using System.Text.Json;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebSurfaceScrollHost : ISurfaceScrollHost
    {
        private readonly WebSurfaceSession _session;

        internal WebSurfaceScrollHost(WebSurfaceSession session) => _session = session;

        public CanvasLayout? Layout => _session.Tree.Layout;
        public double ViewportWidth => Math.Max(1d, _session.ViewportWidth);
        public double ViewportHeight => Math.Max(1d, _session.ViewportHeight);
        public double HorizontalOffset => _session.ScrollX;
        public double VerticalOffset => _session.ScrollY;

        public double HorizontalMaximum
        {
            get
            {
                var (width, _) = _session.ComputeContentExtent();
                return Math.Max(0d, _session.RulerReserve + width - ViewportWidth);
            }
        }

        public double VerticalMaximum
        {
            get
            {
                var (_, height) = _session.ComputeContentExtent();
                return Math.Max(0d, _session.RulerReserve + height - ViewportHeight);
            }
        }

        public SurfaceWheelProfile WheelProfile
            => SurfaceWheelProfile.FromPixels(SurfaceScrollerCore.DefaultWheelDelta, SurfaceScrollerCore.DefaultWheelDelta);

        public void ApplyOffset(double? horizontalOffset, double? verticalOffset)
        {
            if (horizontalOffset is { } x) _session.ScrollX = Math.Max(0d, x);
            if (verticalOffset is { } y) _session.ScrollY = Math.Max(0d, y);
        }

        public void ExpandCanvas()
        {
            // 范围由模型派生；ClampScrollOffset 已改写 layout cover。
        }
    }
}
