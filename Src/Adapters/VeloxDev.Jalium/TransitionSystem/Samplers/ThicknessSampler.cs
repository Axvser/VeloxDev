using Jalium.UI;

namespace VeloxDev.Adapters.NativeSamplers
{
    public class ThicknessSampler : ISampler
    {
        /// <inheritdoc />
        public object? NormalizeStart(object? start, object? end, object? options) => start;
        /// <inheritdoc />
        public object? NormalizeEnd(object? start, object? end, object? options) => end;

        /// <inheritdoc />
        public void InsertFrame(object target, ITransitionProperty property, ref object? working, object? start, object? end, object? options, double t)
        {

            var t1 = (Thickness)(start ?? new Thickness(0));
            var t2 = (Thickness)(end ?? t1);
            property.WriteTyped(ref working, target, new Thickness(
                t1.Left + (t2.Left - t1.Left) * t,
                t1.Top + (t2.Top - t1.Top) * t,
                t1.Right + (t2.Right - t1.Right) * t,
                t1.Bottom + (t2.Bottom - t1.Bottom) * t));
        }
    }
}
