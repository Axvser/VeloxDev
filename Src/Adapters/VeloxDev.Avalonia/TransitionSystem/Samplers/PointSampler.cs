using Avalonia;

namespace VeloxDev.Adapters.NativeSamplers
{
    public class PointSampler : ISampler
    {
        /// <inheritdoc />
        public object? NormalizeStart(object? start, object? end, object? options) => start;
        /// <inheritdoc />
        public object? NormalizeEnd(object? start, object? end, object? options) => end;

        /// <inheritdoc />
        public void InsertFrame(object target, ITransitionProperty property, ref object? working, object? start, object? end, object? options, double t)
        {

            var point1 = (Point)(start ?? new Point(0, 0));
            var point2 = (Point)(end ?? point1);

            var x = point1.X + t * (point2.X - point1.X);
            var y = point1.Y + t * (point2.Y - point1.Y);
            property.WriteTyped(ref working, target, new Point(x, y));
        }
    }
}