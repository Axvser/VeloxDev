using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VeloxDev.Adapters.NativeSamplers
{
    public class BrushSampler : ISampler
    {
        private const int RenderSize = 100;

        /// <inheritdoc />
        public object? NormalizeStart(object? start, object? end, object? options) => start;
        /// <inheritdoc />
        public object? NormalizeEnd(object? start, object? end, object? options) => end;

        /// <inheritdoc />
        public void InsertFrame(object target, ITransitionProperty property, ref object? working, object? start, object? end, object? options, double t)
        {

            if (start is SolidColorBrush sb && end is SolidColorBrush eb)
            {
                // 每帧零分配：复用同一个 scratch 画刷，每帧从原始 start/end 重算。
                if (working is not SolidColorBrush wb)
                {
                    wb = new SolidColorBrush(sb.Color) { Opacity = sb.Opacity };
                    working = wb;
                }
                wb.Color = InterpolateColor(sb.Color, eb.Color, t);
                wb.Opacity = Math.Max(0, Math.Min(1, sb.Opacity + t * (eb.Opacity - sb.Opacity)));
                property.SetValue(target, wb);
                return;
            }

            // 一个端点是 null、另一个是纯色 —— 那也还是纯色，同样复用便签（start/end 本身从不被改写）。
            var startBr = start as Brush ?? Brushes.Transparent;
            var endBr = end as Brush ?? Brushes.Transparent;
            if (startBr is SolidColorBrush sc && endBr is SolidColorBrush ec)
            {
                if (working is not SolidColorBrush ws)
                {
                    ws = new SolidColorBrush(sc.Color) { Opacity = sc.Opacity };
                    working = ws;
                }
                ws.Color = InterpolateColor(sc.Color, ec.Color, t);
                ws.Opacity = Math.Max(0, Math.Min(1, sc.Opacity + t * (ec.Opacity - sc.Opacity)));
                property.SetValue(target, ws);
                return;
            }

            // 两端不可比 —— 只有这一路是真的交叉淡出。
            if (working is not BlendScratch scratch)
            {
                scratch = new BlendScratch();
                working = scratch;
            }

            // 位图、DrawingVisual 与 ImageBrush 全部复用：每帧只重画位图，把同一枚画刷交回去。
            property.SetValue(target, scratch.Redraw(startBr, endBr, t));
        }

        private static Color InterpolateColor(Color c1, Color c2, double t)
        {
            // R/G/B 共用同一进度，越界时不会偏色；alpha 走自己的范围。
            var rgb = new BoundedProgress(t, 0d, 255d);
            rgb.Add(c1.R, c2.R);
            rgb.Add(c1.G, c2.G);
            rgb.Add(c1.B, c2.B);

            return Color.FromArgb(
                Channel(c1.A + (c2.A - c1.A) * t),
                Channel(rgb.At(c1.R, c2.R)),
                Channel(rgb.At(c1.G, c2.G)),
                Channel(rgb.At(c1.B, c2.B)));
        }

        /// <summary>Saturates instead of wrapping — a bare byte cast turns 300 into 44.</summary>
        private static byte Channel(double value)
        {
            if (value <= 0d) return 0;
            if (value >= 255d) return 255;
            return (byte)value;
        }

        /// <summary>The two endpoints' cross-fade, drawn again into a bitmap that outlives the frame.</summary>
        /// <remarks>
        /// The bitmap, its <see cref="DrawingVisual"/> and the <see cref="ImageBrush"/> are all cached per animated
        /// property: 100×100 Pbgra32 is 40 KB of managed bytes over a native surface of the same size, and this used to
        /// run once per frame per animated property. <c>Render</c> accumulates rather than replaces, so every frame
        /// clears first. The bitmap is mutated in place; after re-rendering, the brush is pointed at it again (via a
        /// null hop, because assigning the same reference is a no-op) so the visual re-reads the new pixels without
        /// allocating a fresh brush each frame.
        /// </remarks>
        private sealed class BlendScratch
        {
            private readonly RenderTargetBitmap _target =
                new(RenderSize, RenderSize, 96, 96, PixelFormats.Pbgra32);

            private readonly DrawingVisual _visual = new();

            private readonly ImageBrush _brush;

            public BlendScratch()
            {
                _brush = new ImageBrush(_target)
                {
                    Stretch = Stretch.Fill,
                    TileMode = TileMode.None,
                };
            }

            public ImageBrush Redraw(Brush start, Brush end, double t)
            {
                // 淡出系数是比例，表达不了越界：它在两端饱和，而不是接收 [0,1] 之外的值 —— 缓动时间现在可以越界。
                var blend = t <= 0d ? 0d : (t >= 1d ? 1d : t);

                using (var context = _visual.RenderOpen())
                {
                    context.PushOpacity(1 - blend);
                    context.DrawRectangle(start, null, new Rect(0, 0, RenderSize, RenderSize));
                    context.Pop();

                    context.PushOpacity(blend);
                    context.DrawRectangle(end, null, new Rect(0, 0, RenderSize, RenderSize));
                    context.Pop();
                }

                _target.Clear();
                _target.Render(_visual);

                // 同引用赋回 ImageSource 是 DP 空操作；先置空再指回去，逼画刷重读就地更新的位图。
                // 视觉结果与「每帧 new 一枚 ImageBrush」相同，但不再分配。
                _brush.ImageSource = null;
                _brush.ImageSource = _target;
                return _brush;
            }
        }
    }
}
