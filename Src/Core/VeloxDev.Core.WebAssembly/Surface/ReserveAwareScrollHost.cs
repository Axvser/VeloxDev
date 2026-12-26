using System.Text.Json;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{

    // 溢出管道使用的宿主：把滚动坐标换算到与 CanvasLayout.ActualOffset 同一坐标系（去掉 rulerReserve 偏移）。
    internal sealed class ReserveAwareScrollHost
        : ISurfaceScrollHost, ISurfaceScrollHostRange, ISurfaceScrollHostOffsetGrid
    {
        private readonly WebSurfaceSession _session;

        internal ReserveAwareScrollHost(WebSurfaceSession session) => _session = session;

        public CanvasLayout? Layout => _session.Tree.Layout;

        // 滚动容器按整数像素落位；后端滚动状态与触发事件使用同一网格，跟随方才能稳定贴住指针。
        public double HorizontalOffsetStep => 1d;

        public double VerticalOffsetStep => 1d;
        public double ViewportWidth => Math.Max(1d, _session.ViewportWidth);
        public double ViewportHeight => Math.Max(1d, _session.ViewportHeight);
        public double HorizontalOffset => _session.ScrollX - _session.RulerReserve;
        public double VerticalOffset => _session.ScrollY - _session.RulerReserve;
        public double HorizontalMinimum => -_session.RulerReserve;
        public double VerticalMinimum => -_session.RulerReserve;

        public double HorizontalMaximum
        {
            get
            {
                var (width, _) = _session.ComputeContentExtent();
                return Math.Max(0d, width - ViewportWidth);
            }
        }

        public double VerticalMaximum
        {
            get
            {
                var (_, height) = _session.ComputeContentExtent();
                return Math.Max(0d, height - ViewportHeight);
            }
        }

        public SurfaceWheelProfile WheelProfile
            => SurfaceWheelProfile.FromPixels(SurfaceScrollerCore.DefaultWheelDelta, SurfaceScrollerCore.DefaultWheelDelta);

        public void ApplyOffset(double? horizontalOffset, double? verticalOffset)
        {
            if (horizontalOffset is { } x) _session.ScrollX = Math.Max(0d, _session.RulerReserve + x);
            if (verticalOffset is { } y) _session.ScrollY = Math.Max(0d, _session.RulerReserve + y);
        }

        public void ExpandCanvas()
        {
            // 范围由模型派生；ClampScrollOffset 已改写 layout cover。
        }
    }
}
