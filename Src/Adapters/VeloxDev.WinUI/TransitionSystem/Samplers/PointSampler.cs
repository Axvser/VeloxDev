using Windows.Foundation;

namespace VeloxDev.Adapters.NativeSamplers
{
    public class PointSampler : ISampler
    {
        private static double Lerp(double a, double b, double t) => a + (b - a) * t;

        /// <inheritdoc />
        public object? NormalizeStart(object? start, object? end, object? options) => start;
        /// <inheritdoc />
        public object? NormalizeEnd(object? start, object? end, object? options) => end;

        /// <inheritdoc />
        public void InsertFrame(object target, ITransitionProperty property, ref object? working, object? start, object? end, object? options, double t)
        {

            var p1 = start is Point s ? s : new(0, 0);
            var p2 = end is Point e ? e : p1;

            property.WriteTyped(ref working, target, new Point(Lerp(p1.X, p2.X, t), Lerp(p1.Y, p2.Y, t)));
        }
    }
}
