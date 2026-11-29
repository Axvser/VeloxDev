namespace VeloxDev.Adapters.NativeSamplers
{
    public class PaddingSampler : ISampler
    {
        // 端点缺失时复用同一个装箱值，避免每帧多分配一次。
        private static readonly object DefaultPadding = new Padding(0);

        /// <inheritdoc />
        public object? NormalizeStart(object? start, object? end, object? options) => start;
        /// <inheritdoc />
        public object? NormalizeEnd(object? start, object? end, object? options) => end;

        /// <inheritdoc />
        public void InsertFrame(object target, ITransitionProperty property, ref object? working, object? start, object? end, object? options, double t)
        {

            var padding1 = (Padding)(start ?? DefaultPadding);
            var padding2 = (Padding)(end ?? padding1);
            property.WriteTyped(ref working, target, new Padding(
                padding1.Left + (int)(t * (padding2.Left - padding1.Left)),
                padding1.Top + (int)(t * (padding2.Top - padding1.Top)),
                padding1.Right + (int)(t * (padding2.Right - padding1.Right)),
                padding1.Bottom + (int)(t * (padding2.Bottom - padding1.Bottom))));
        }
    }
}
