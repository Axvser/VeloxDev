using Jalium.UI;

namespace VeloxDev.Adapters.NativeSamplers
{
    public class CornerRadiusSampler : ISampler
    {
        /// <inheritdoc />
        public object? NormalizeStart(object? start, object? end, object? options) => start;
        /// <inheritdoc />
        public object? NormalizeEnd(object? start, object? end, object? options) => end;

        /// <inheritdoc />
        public void InsertFrame(object target, ITransitionProperty property, ref object? working, object? start, object? end, object? options, double t)
        {

            var c1 = (CornerRadius)(start ?? new CornerRadius(0));
            var c2 = (CornerRadius)(end ?? c1);
            property.WriteTyped(ref working, target, new CornerRadius(
                c1.TopLeft + (c2.TopLeft - c1.TopLeft) * t,
                c1.TopRight + (c2.TopRight - c1.TopRight) * t,
                c1.BottomRight + (c2.BottomRight - c1.BottomRight) * t,
                c1.BottomLeft + (c2.BottomLeft - c1.BottomLeft) * t));
        }
    }
}
