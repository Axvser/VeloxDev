namespace VeloxDev.TransitionSystem.Abstractions;

/// <summary>
/// Builds a per-animation sampler that interpolates a struct (value type) implementing <see cref="ISampleable"/>:
/// each declared member is interpolated by its own sampler, then the struct is reconstructed through
/// <see cref="ISampleable.CreateFrameValue"/> (a compile-time constructor call — zero reflection).
/// </summary>
internal static class StructAssembler
{
    /// <summary>Returns a struct-assembling sampler, or null when the struct cannot be assembled (unresolvable
    /// member sampler or missing member value) — the property is skipped.</summary>
    public static ISampler? Create(ISampleable sampleable, object? start, object? end)
    {
        try
        {
            var members = sampleable.GetAnimatableMembers();
            if (members.Count == 0) return null;

            var memberSamplers = new ISampler[members.Count];
            var memberStarts = new object?[members.Count];
            var memberEnds = new object?[members.Count];
            for (var i = 0; i < members.Count; i++)
            {
                if (!InterpolatorCore.TryGetInterpolator(members[i].PropertyType, out var sampler) || sampler is null)
                {
                    return null; // a member cannot be interpolated → skip the property
                }
                memberSamplers[i] = sampler;
                memberStarts[i] = members[i].GetValue(start);
                memberEnds[i] = members[i].GetValue(end);
            }

            return new StructAssemblerSampler(sampleable, members, memberSamplers, memberStarts, memberEnds);
        }
        catch
        {
            return null; // member access failure → skip (never break the animation)
        }
    }
}

internal sealed class StructAssemblerSampler : ISampler
{
    private readonly ISampleable _sampleable;
    private readonly IReadOnlyList<ITransitionProperty> _members;
    private readonly ISampler[] _memberSamplers;
    private readonly object?[] _memberStarts;
    private readonly object?[] _memberEnds;
    private readonly object?[] _workings;
    private readonly CaptureProperty[] _captures;
    private readonly object?[] _values;

    // 全 double 成员且类型实现了 IDoubleSampleable 时走 typed lane：成员值进 double[]，整值经 typed setter 写回，中间帧不装箱。
    private readonly IDoubleSampleable? _typed;
    private readonly double[] _doubleValues;
    private object? _typedWorking;

    public StructAssemblerSampler(
        ISampleable sampleable,
        IReadOnlyList<ITransitionProperty> members,
        ISampler[] memberSamplers,
        object?[] memberStarts,
        object?[] memberEnds)
    {
        _sampleable = sampleable;
        _members = members;
        _memberSamplers = memberSamplers;
        _memberStarts = memberStarts;
        _memberEnds = memberEnds;
        _workings = new object?[members.Count];
        _captures = new CaptureProperty[members.Count];
        _values = new object?[members.Count];
        for (var i = 0; i < members.Count; i++) _captures[i] = new CaptureProperty();

        _typed = sampleable as IDoubleSampleable;
        if (_typed is not null && _typed.DoubleMemberCount == members.Count)
        {
            for (var i = 0; i < members.Count; i++)
            {
                if (members[i].PropertyType != typeof(double)) { _typed = null; break; }
            }
        }
        else
        {
            _typed = null;
        }

        // 装箱路径仍由 SetValue 写入 Value；只有确定走 typed lane 时才让捕获器接住 typed setter，
        // 否则 double 成员的 Value 会留空、CreateFrameValue 读回 0。
        if (_typed is not null)
        {
            for (var i = 0; i < members.Count; i++) _captures[i].TypedCapture = true;
        }

        _doubleValues = new double[members.Count];
    }

    public object? NormalizeStart(object? start, object? end, object? options) => start;
    public object? NormalizeEnd(object? start, object? end, object? options) => end;

    public void InsertFrame(object target, ITransitionProperty property, ref object? working, object? start, object? end, object? options, double t)
    {
        if (t <= 0) { property.SetValue(target, start); return; }
        if (t >= 1) { property.SetValue(target, end); return; }

        if (_typed is not null)
        {
            for (var i = 0; i < _members.Count; i++)
            {
                _memberSamplers[i].InsertFrame(null!, _captures[i], ref _workings[i], _memberStarts[i], _memberEnds[i], null, t);
                _doubleValues[i] = _captures[i].DoubleValue;
            }

            _typed.WriteDoubleFrame(target, property, ref _typedWorking, _doubleValues);
            return;
        }

        for (var i = 0; i < _members.Count; i++)
        {
            _memberSamplers[i].InsertFrame(null!, _captures[i], ref _workings[i], _memberStarts[i], _memberEnds[i], null, t);
            _values[i] = _captures[i].Value;
        }

        property.SetValue(target, _sampleable.CreateFrameValue(_values));
    }
}

/// <summary>A fake <see cref="ITransitionProperty"/> that captures the value a member sampler writes, so the struct
/// assembler can collect each interpolated member without writing to a real path (which would hit a boxed copy for a
/// value-type intermediate).</summary>
internal sealed class CaptureProperty : ITransitionProperty, ITypedTransitionProperty
{
    public object? Value;
    public double DoubleValue;

    // 只有 assembler 已选定 typed lane 的捕获器才接 typed setter；装箱路径必须继续由 SetValue 填 Value。
    public bool TypedCapture;

    public string Path => "$capture";
    public Type PropertyType { get; set; } = typeof(object);
    public bool CanRead => true;
    public bool CanWrite => true;
    public object? GetValue(object? target) => Value;

    public bool SetValue(object target, object? value)
    {
        Value = value;
        if (value is double number) DoubleValue = number;
        return true;
    }

    // typed lane 只认 double：sampler 的 WriteTyped<double> 直写 DoubleValue，避免每成员每帧装箱一次。
    public Func<object, T, bool>? GetTypedSetter<T>()
        => TypedCapture && typeof(T) == typeof(double)
            ? (Func<object, T, bool>)(object)new Func<object, double, bool>(WriteDouble)
            : null;

    private bool WriteDouble(object target, double value)
    {
        DoubleValue = value;
        return true;
    }
}
