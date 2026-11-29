using System.Runtime.Serialization;
using VeloxDev.MVVM;

namespace VeloxDev.WorkflowSystem;

/// <summary>A component's spatial position: horizontal and vertical coordinates and a layer.</summary>
public sealed partial class Anchor(double left = 0d, double top = 0d, int layer = 0)
    : ICloneable, IEquatable<Anchor>
{
    [VeloxProperty]
    private double _horizontal = left;
    [VeloxProperty]
    private double _vertical = top;
    [VeloxProperty]
    private int _layer = layer;

    // 序列化状态（仅运行期，不写入 JSON）：
    //  - _collapseScale：瞬态被坍缩时的缩放，供 [OnSerializing] 写出原始/世界值。
    //  - _owner：这个瞬态所映射的那个字段。加载时 Newtonsoft 就地填充瞬态并绕过节点的 Anchor setter，
    //    所以 [OnDeserialized] 把原始值推回 _owner。
    [NonSerialized]
    private Scale? _collapseScale;
    [NonSerialized]
    private Anchor? _owner;

    /// <inheritdoc />
    public override bool Equals(object? obj)
    {
        if (obj is Anchor other)
        {
            return Horizontal == other.Horizontal && Vertical == other.Vertical && Layer == other.Layer;
        }
        return false;
    }

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Horizontal, Vertical, Layer);

    /// <inheritdoc />
    public override string ToString() => $"Anchor({Horizontal},{Vertical},{Layer})";

    /// <inheritdoc />
    public object Clone() => new Anchor(Horizontal, Vertical, Layer);

    /// <summary>Returns whether <paramref name="other"/> has the same coordinates and layer.</summary>
    public bool Equals(Anchor? other) => other is not null && Horizontal == other.Horizontal && Vertical == other.Vertical && Layer == other.Layer;

    // 池化位置专用：直接写字段，不发通知。池里的 Anchor 只挂在瞬时事件上、从不作为模型被订阅，
    // 走生成的 setter 反而会为「值没变」逐次装箱。
    internal void SetPooledPosition(double horizontal, double vertical, int layer)
    {
        _horizontal = horizontal;
        _vertical = vertical;
        _layer = layer;
    }

    /// <summary>View value collapsed toward the world origin by <paramref name="scale"/> (identity when null/1). The transient remembers its scale and owner so serialization can restore the raw value.</summary>
    public Anchor Collapse(Scale? scale)
    {
        if (scale is null || (scale.Horizontal == 1d && scale.Vertical == 1d)) return this;
        var sx = scale.Horizontal == 0d ? 1d : 1d / scale.Horizontal;
        var sy = scale.Vertical == 0d ? 1d : 1d / scale.Vertical;
        if (sx == 1d && sy == 1d) return this;
        return new Anchor(Horizontal * sx, Vertical * sy, Layer) { _collapseScale = scale, _owner = this };
    }

    /// <summary>World value recovered from a collapsed view value: <c>world = view * scale</c> (identity when null/1/0). Inverse of <see cref="Collapse"/>.</summary>
    public Anchor Expand(Scale? scale)
    {
        if (scale is null || (scale.Horizontal == 1d && scale.Vertical == 1d)) return this;
        var sx = scale.Horizontal == 0d ? 1d : scale.Horizontal;
        var sy = scale.Vertical == 0d ? 1d : scale.Vertical;
        if (sx == 1d && sy == 1d) return this;
        return new Anchor(Horizontal * sx, Vertical * sy, Layer);
    }

    // 钩子直接挂在 BCL 那四个特性上，生成器会调它们。方法必须是 internal 或更宽 ——
    // 生成代码在同一个程序集的 VeloxDev.Serialization.Generated 里，private 够不着。
    [OnSerializing]
    internal void OnSerializing(StreamingContext context)
    {
        // 把坍缩的瞬态展开回原始/世界值，让 JSON 文件存的是世界坐标。
        if (_collapseScale is { } scale && scale.Horizontal != 1d && scale.Horizontal != 0d)
        {
            _horizontal *= scale.Horizontal;
        }
        if (_collapseScale is { } scaleY && scaleY.Vertical != 1d && scaleY.Vertical != 0d)
        {
            _vertical *= scaleY.Vertical;
        }
    }

    [OnSerialized]
    internal void OnSerialized(StreamingContext context)
    {
        if (_collapseScale is { } scale && scale.Horizontal != 1d && scale.Horizontal != 0d)
        {
            _horizontal /= scale.Horizontal;
        }
        if (_collapseScale is { } scaleY && scaleY.Vertical != 1d && scaleY.Vertical != 0d)
        {
            _vertical /= scaleY.Vertical;
        }
    }

    [OnDeserialized]
    internal void OnDeserialized(StreamingContext context)
    {
        // 读取器把原始 JSON 值填进了这个瞬态（经节点的 getter 读入）却跳过了 setter；
        // 把还原出来的值推回它坍缩自的那个字段。
        if (_owner is not null)
        {
            _owner._horizontal = _horizontal;
            _owner._vertical = _vertical;
            _owner._layer = _layer;
            _owner = null;
        }
        _collapseScale = null;
    }

    /// <summary>Returns whether <paramref name="left"/> and <paramref name="right"/> are equal.</summary>
    public static bool operator ==(Anchor left, Anchor right) => left.Equals(right);

    /// <summary>Returns whether <paramref name="left"/> and <paramref name="right"/> differ.</summary>
    public static bool operator !=(Anchor left, Anchor right) => !left.Equals(right);

    /// <summary>Adds two anchors component-wise.</summary>
    public static Anchor operator +(Anchor left, Anchor right) => new(left.Horizontal + right.Horizontal, left.Vertical + right.Vertical, left.Layer + right.Layer);

    /// <summary>Subtracts <paramref name="right"/> from <paramref name="left"/> component-wise.</summary>
    public static Anchor operator -(Anchor left, Anchor right) => new(left.Horizontal - right.Horizontal, left.Vertical - right.Vertical, left.Layer - right._layer);
}
