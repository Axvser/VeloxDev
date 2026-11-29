using Avalonia.Media;
using System;
using System.Collections.Generic;

namespace VeloxDev.Adapters.NativeSamplers
{
    public class BoxShadowsSampler : ISampler
    {
        /// <inheritdoc />
        public object? NormalizeStart(object? start, object? end, object? options) => start;
        /// <inheritdoc />
        public object? NormalizeEnd(object? start, object? end, object? options) => end;

        /// <inheritdoc />
        public void InsertFrame(object target, ITransitionProperty property, ref object? working, object? start, object? end, object? options, double t)
        {

            var shadows1 = start as BoxShadows? ?? default;
            var shadows2 = end as BoxShadows? ?? shadows1;

            if (shadows1.Count == 0 && shadows2.Count == 0)
            {
                property.SetValue(target, default(BoxShadows));
                return;
            }

            // 复用的暂存挂在 working 上（每个属性一份）；动画循环在 UI 线程上同步跑，同一属性不会重入。
            if (working is not Scratch scratch)
            {
                scratch = new Scratch();
                working = scratch;
            }

            var interpolatedShadows = scratch.Shadows;
            interpolatedShadows.Clear();

            var count = Math.Max(shadows1.Count, shadows2.Count);

            for (int j = 0; j < count; j++)
            {
                var shadow1 = j < shadows1.Count ? shadows1[j] : default;
                var shadow2 = j < shadows2.Count ? shadows2[j] : default;

                interpolatedShadows.Add(InterpolateBoxShadow(shadow1, shadow2, t));
            }

            BoxShadows resultShadows;
            if (count == 0)
            {
                resultShadows = default;
            }
            else if (count == 1)
            {
                resultShadows = new BoxShadows(interpolatedShadows[0]);
            }
            else
            {
                // BoxShadows 的构造函数会把 rest 复制进自己的数组，所以缓冲可以跨帧复用；
                // 但它按 rest.Length 取个数，缓冲长度必须正好是 count - 1。
                var rest = scratch.Rent(count - 1);
                for (int i = 1; i < count; i++)
                {
                    rest[i - 1] = interpolatedShadows[i];
                }

                resultShadows = new BoxShadows(interpolatedShadows[0], rest);
            }

            property.SetValue(target, resultShadows);
        }

        // 每帧可复用的暂存：一个 List 与一条按长度缓存的数组。
        private sealed class Scratch
        {
            public readonly List<BoxShadow> Shadows = new();

            private BoxShadow[] rest = Array.Empty<BoxShadow>();

            public BoxShadow[] Rent(int length)
            {
                if (rest.Length != length)
                {
                    rest = new BoxShadow[length];
                }

                return rest;
            }
        }

        private static BoxShadow InterpolateBoxShadow(BoxShadow s1, BoxShadow s2, double t)
        {
            if (s1 == default && s2 == default)
                return default;

            if (s1 == default)
                return s2;

            if (s2 == default)
                return s1;

            return new BoxShadow
            {
                OffsetX = s1.OffsetX + (s2.OffsetX - s1.OffsetX) * t,
                OffsetY = s1.OffsetY + (s2.OffsetY - s1.OffsetY) * t,
                Blur = s1.Blur + (s2.Blur - s1.Blur) * t,
                Spread = s1.Spread + (s2.Spread - s1.Spread) * t,
                Color = InterpolateColor(s1.Color, s2.Color, t),
                IsInset = t < 0.5 ? s1.IsInset : s2.IsInset
            };
        }

        private static Color InterpolateColor(Color c1, Color c2, double t)
        {
            // R/G/B 共用同一进度，越界时不会偏色；alpha 走自己的范围。
            var rgb = new BoundedProgress(t, 0d, 255d);
            rgb.Add(c1.R, c2.R);
            rgb.Add(c1.G, c2.G);
            rgb.Add(c1.B, c2.B);

            return Color.FromArgb(
                Channel(c1.A + (c2.A - c1.A) * t),
                Channel(rgb.At(c1.R, c2.R)),
                Channel(rgb.At(c1.G, c2.G)),
                Channel(rgb.At(c1.B, c2.B)));
        }

        /// <summary>Saturates instead of wrapping — a bare byte cast turns 300 into 44.</summary>
        private static byte Channel(double value)
        {
            if (value <= 0d) return 0;
            if (value >= 255d) return 255;
            return (byte)value;
        }
    }
}