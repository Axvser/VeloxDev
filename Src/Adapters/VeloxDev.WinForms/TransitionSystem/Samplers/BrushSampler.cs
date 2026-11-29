using System.Drawing;
using VeloxDev.TransitionSystem;
using VeloxDev.TransitionSystem.Abstractions;

namespace VeloxDev.Adapters.NativeSamplers
{
    /// <summary>
    /// Interpolates Easel brushes by structure: colour, stop list, gradient geometry and brush opacity.
    /// </summary>
    /// <remarks>
    /// The algorithm lives in Easel (<see cref="Easel.BrushInterpolation"/>) because the brush kinds live there;
    /// this sampler is only the transition-engine adapter. A gradient therefore keeps its shape while it moves,
    /// and a pair with no shared structure comes back as a composed cross-fade instead of a flat colour.
    /// <para>
    /// A solid-to-solid pair is written through two owned brushes that alternate frame by frame. The dependency
    /// property store compares reference types by reference, so writing the same instance back would not notify the
    /// element; the buffer that is not currently stored is mutated and written, which keeps the notification and
    /// stops the per-frame brush allocation. Gradient and cross-fade pairs still go through
    /// <see cref="Easel.BrushInterpolation"/>.
    /// </para>
    /// </remarks>
    public class BrushSampler : ISampler
    {
        /// <inheritdoc />
        public object? NormalizeStart(object? start, object? end, object? options) => start;

        /// <inheritdoc />
        public object? NormalizeEnd(object? start, object? end, object? options) => end;

        /// <inheritdoc />
        public void InsertFrame(
            object target,
            ITransitionProperty property,
            ref object? working,
            object? start,
            object? end,
            object? options,
            double t)
        {
            if (start is null && end is null)
            {
                property.SetValue(target, null);
                return;
            }

            if (start is not (null or Easel.SolidColorBrush) || end is not (null or Easel.SolidColorBrush))
            {
                property.SetValue(target, Easel.BrushInterpolation.Interpolate(start as Easel.Brush, end as Easel.Brush, t));
                return;
            }

            var buffers = working as SolidBuffers;
            if (buffers is null)
            {
                buffers = new SolidBuffers();
                working = buffers;
            }

            var from = start as Easel.SolidColorBrush;
            var to = end as Easel.SolidColorBrush;
            var color = Easel.BrushInterpolation.LerpColor(
                from?.Color ?? Color.Transparent,
                to?.Color ?? Color.Transparent,
                t);

            var brush = buffers.Next();
            brush.Color = color;
            brush.Opacity = (from?.Opacity ?? 1d) + (((to?.Opacity ?? 1d) - (from?.Opacity ?? 1d)) * t);

            // 写成功才认定它是新的已存值；写失败时下一次仍写同一块，避免原地改到被 DP 持有的那块。
            if (property.SetValue(target, brush))
            {
                buffers.MarkStored(brush);
            }
        }

        // 两块自有的纯色画刷轮换：刚写进 DP 的那块不再触碰，下一帧只改另一块。
        private sealed class SolidBuffers
        {
            private readonly Easel.SolidColorBrush[] brushes = [new(), new()];
            private int stored = -1;

            public Easel.SolidColorBrush Next() => brushes[stored < 0 ? 0 : 1 - stored];

            public void MarkStored(Easel.SolidColorBrush brush)
                => stored = ReferenceEquals(brush, brushes[0]) ? 0 : 1;
        }
    }
}
