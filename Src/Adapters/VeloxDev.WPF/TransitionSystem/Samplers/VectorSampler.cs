using System.Windows;

namespace VeloxDev.Adapters.NativeSamplers
{
    public class VectorSampler : ISampler
    {
        /// <inheritdoc />
        public object? NormalizeStart(object? start, object? end, object? options) => start;
        /// <inheritdoc />
        public object? NormalizeEnd(object? start, object? end, object? options) => end;

        /// <inheritdoc />
        public void InsertFrame(object target, ITransitionProperty property, ref object? working, object? start, object? end, object? options, double t)
        {

            var vector1 = (Vector)(start ?? new Vector(0, 0));
            var vector2 = (Vector)(end ?? vector1);
            property.WriteTyped(ref working, target, new Vector(
                vector1.X + t * (vector2.X - vector1.X),
                vector1.Y + t * (vector2.Y - vector1.Y)));
        }
    }
}
