using System.Windows;

namespace VeloxDev.Adapters.NativeSamplers
{
    public class RectSampler : ISampler
    {
        /// <inheritdoc />
        public object? NormalizeStart(object? start, object? end, object? options) => start;
        /// <inheritdoc />
        public object? NormalizeEnd(object? start, object? end, object? options) => end;

        /// <inheritdoc />
        public void InsertFrame(object target, ITransitionProperty property, ref object? working, object? start, object? end, object? options, double t)
        {
            var rect1 = (Rect)(start ?? new Rect(0, 0, 0, 0));
            var rect2 = (Rect)(end ?? rect1);

            // 宽高共用同一进度，越界时不会变形，且在 0 处停住（负尺寸无法表示）；位置不受限。
            var size = new BoundedProgress(t, 0d, double.PositiveInfinity);
            size.Add(rect1.Width, rect2.Width);
            size.Add(rect1.Height, rect2.Height);

            property.WriteTyped(ref working, target, new Rect(
                rect1.X + t * (rect2.X - rect1.X),
                rect1.Y + t * (rect2.Y - rect1.Y),
                rect1.Width + size.Progress * (rect2.Width - rect1.Width),
                rect1.Height + size.Progress * (rect2.Height - rect1.Height)));
        }
    }
}
