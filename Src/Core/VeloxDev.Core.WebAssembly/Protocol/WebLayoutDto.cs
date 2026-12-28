using System.Text.Json;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebLayoutDto
    {
        public double OriginWidth { get; set; } = 1920d;
        public double OriginHeight { get; set; } = 1080d;
        public double PositiveX { get; set; }
        public double PositiveY { get; set; }
        public double NegativeX { get; set; }
        public double NegativeY { get; set; }
        public double ScaleX { get; set; } = 1d;
        public double ScaleY { get; set; } = 1d;
        public double ViewportOffsetX { get; set; }
        public double ViewportOffsetY { get; set; }
        public int ZoomCenter { get; set; } = 1;
        public double CollapsePivotX { get; set; }
        public double CollapsePivotY { get; set; }
        public int CollapsePivotLayer { get; set; }

        internal void ApplyTo(CanvasLayout layout)
        {
            var zoomCenter = ZoomCenter == 0 ? VeloxDev.WorkflowSystem.ZoomCenter.WorldOrigin : VeloxDev.WorkflowSystem.ZoomCenter.ViewportCenter;
            if (layout.OriginSize.Width == OriginWidth && layout.OriginSize.Height == OriginHeight
                && layout.PositiveOffset.Horizontal == PositiveX && layout.PositiveOffset.Vertical == PositiveY
                && layout.NegativeOffset.Horizontal == NegativeX && layout.NegativeOffset.Vertical == NegativeY
                && layout.Scale.Horizontal == ScaleX && layout.Scale.Vertical == ScaleY
                && layout.ViewportOffset.Horizontal == ViewportOffsetX && layout.ViewportOffset.Vertical == ViewportOffsetY
                && layout.ZoomCenter == zoomCenter
                && layout.CollapsePivot.Horizontal == CollapsePivotX && layout.CollapsePivot.Vertical == CollapsePivotY
                && layout.CollapsePivot.Layer == CollapsePivotLayer)
            {
                return;
            }

            layout.OriginSize = new Size(OriginWidth, OriginHeight);
            layout.PositiveOffset = new Offset(PositiveX, PositiveY);
            layout.NegativeOffset = new Offset(NegativeX, NegativeY);
            layout.ZoomCenter = zoomCenter;
            layout.CollapsePivot = new Anchor(CollapsePivotX, CollapsePivotY, CollapsePivotLayer);
            layout.Scale = new Scale(ScaleX, ScaleY);
            layout.ViewportOffset = new Offset(ViewportOffsetX, ViewportOffsetY);
        }

        internal static WebLayoutDto From(CanvasLayout layout) => new()
        {
            OriginWidth = layout.OriginSize.Width,
            OriginHeight = layout.OriginSize.Height,
            PositiveX = layout.PositiveOffset.Horizontal,
            PositiveY = layout.PositiveOffset.Vertical,
            NegativeX = layout.NegativeOffset.Horizontal,
            NegativeY = layout.NegativeOffset.Vertical,
            ScaleX = layout.Scale.Horizontal,
            ScaleY = layout.Scale.Vertical,
            ViewportOffsetX = layout.ViewportOffset.Horizontal,
            ViewportOffsetY = layout.ViewportOffset.Vertical,
            ZoomCenter = layout.ZoomCenter == VeloxDev.WorkflowSystem.ZoomCenter.WorldOrigin ? 0 : 1,
            CollapsePivotX = layout.CollapsePivot.Horizontal,
            CollapsePivotY = layout.CollapsePivot.Vertical,
            CollapsePivotLayer = layout.CollapsePivot.Layer,
        };
    }
}
