using System.Drawing.Drawing2D;
using VeloxDev.TransitionSystem;
using VeloxDev.TransitionSystem.Abstractions;

namespace VeloxDev.Adapters.NativeSamplers
{
    /// <summary>Interpolates the six affine components of a <see cref="Matrix"/>.</summary>
    /// <remarks>
    /// Each frame builds a new <see cref="Matrix"/>: the dependency-property store compares values by reference for
    /// a reference type, so mutating one instance in place would change every stored layer without notifying the
    /// element. The matrix being replaced is disposed — otherwise every animated frame parks a native GDI+ handle
    /// on the finalizer queue.
    /// </remarks>
    public class MatrixSampler : ISampler
    {
        /// <inheritdoc />
        public object? NormalizeStart(object? start, object? end, object? options) => start;

        /// <inheritdoc />
        public object? NormalizeEnd(object? start, object? end, object? options) => end;

        /// <inheritdoc />
        public void InsertFrame(object target, ITransitionProperty property, ref object? working, object? start, object? end, object? options, double t)
        {
            var from = start is Matrix startMatrix ? startMatrix : new Matrix();
            var to = end is Matrix endMatrix ? endMatrix : from;

            var a = from.Elements;
            var b = to.Elements;

            // 读旧值只为释放：不能释放动画的起点/终点（它们归调用方，可能正被别处使用）。
            var previous = property.CanRead ? property.GetValue(target) : null;
            var next = new Matrix(
                Lerp(a[0], b[0], t),
                Lerp(a[1], b[1], t),
                Lerp(a[2], b[2], t),
                Lerp(a[3], b[3], t),
                Lerp(a[4], b[4], t),
                Lerp(a[5], b[5], t));
            if (property.SetValue(target, next)
                && previous is Matrix replaced
                && !ReferenceEquals(replaced, next)
                && !ReferenceEquals(replaced, start)
                && !ReferenceEquals(replaced, end))
            {
                replaced.Dispose();
            }
        }

        private static float Lerp(float start, float end, double t)
            => (float)(start + ((end - start) * t));
    }
}
