using Avalonia;

namespace VeloxDev.Adapters.NativeSamplers
{
    public class PixelPointSampler : ISampler
    {
        /// <inheritdoc />
        public object? NormalizeStart(object? start, object? end, object? options) => start;
        /// <inheritdoc />
        public object? NormalizeEnd(object? start, object? end, object? options) => end;

        /// <inheritdoc />
        public void InsertFrame(object target, ITransitionProperty property, ref object? working, object? start, object? end, object? options, double t)
        {

            var p1 = (PixelPoint)(start ?? default(PixelPoint));
            var p2 = (PixelPoint)(end ?? p1);

            var deltaX = p2.X - p1.X;
            var deltaY = p2.Y - p1.Y;

            property.WriteTyped(ref working, target, new PixelPoint(
                p1.X + (int)(deltaX * t),
                p1.Y + (int)(deltaY * t)
            ));
        }
    }
}