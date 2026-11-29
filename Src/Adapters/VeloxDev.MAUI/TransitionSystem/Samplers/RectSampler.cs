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

            // null 时给默认值。
            var r1 = (Rect)(start ?? new Rect(0, 0, 0, 0));
            var r2 = (Rect)(end ?? new Rect(0, 0, 0, 0));

            var deltaX = r2.X - r1.X;
            var deltaY = r2.Y - r1.Y;
            var deltaWidth = r2.Width - r1.Width;
            var deltaHeight = r2.Height - r1.Height;

            // 宽高共用同一进度，越界时不会变形，且在 0 处停住（负尺寸无法表示）；位置不受限。
            var size = new BoundedProgress(t, 0d, double.PositiveInfinity);
            size.Add(r1.Width, r2.Width);
            size.Add(r1.Height, r2.Height);
            property.WriteTyped(ref working, target, new Rect(
                r1.X + deltaX * t,
                r1.Y + deltaY * t,
                r1.Width + deltaWidth * size.Progress,
                r1.Height + deltaHeight * size.Progress
            ));
        }
    }
}
