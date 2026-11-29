using System;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// [ Component Helper ] Provide standard supports for Link Component.
/// </summary>
public class LinkHelper : LinkHelper<ILinkComponent>
{

}

/// <summary>
/// [ Component Helper ] Provide standard supports for Link Component.
/// </summary>
/// <typeparam name="T">The type of the Link ViewModel that this helper is designed for. </typeparam>
public class LinkHelper<T> : ILinkHelper, ILinkHitTestable, ILinkCurveObservable, IInputEvents
    where T : class, ILinkComponent
{
    /// <summary>The link this helper is installed on, when it matches <typeparamref name="T"/>.</summary>
    public T? Component { get; protected set; }
    private IReadOnlyCollection<IVeloxCommand> commands = [];

    /// <inheritdoc />
    public InputRelay Input { get; } = new();

    // 视图发布的曲线与那个控件。存引用不拷贝 —— 它每帧可能重发一次，发布路径上不该有分配。
    private LinkCurve? hitCurve;
    private int curveVersion;

    /// <inheritdoc />
    public virtual object? Visual { get; private set; }

    /// <inheritdoc />
    public virtual LinkCurve? Curve => hitCurve;

    /// <inheritdoc />
    public int CurveVersion => curveVersion;

    /// <inheritdoc />
    public event EventHandler? CurveChanged;

    /// <inheritdoc />
    public virtual void SetCurve(LinkCurve? curve, object? visual = null)
    {
        // 只有真正换了一条曲线才通知：多数视图每帧重发同一个引用，索引那边不该因此每帧重排。
        var changed = !ReferenceEquals(hitCurve, curve);
        hitCurve = curve;
        // 曲线撤掉时控件跟着走，否则会把一个已经不画这条线的控件当成事件的 sender 报出去。
        Visual = curve is null ? null : visual;

        if (changed)
        {
            curveVersion++;
            CurveChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <inheritdoc />
    public virtual bool Contains(double x, double y, double radius)
        => hitCurve is not null && hitCurve.Contains(x, y, radius);

    /// <inheritdoc />
    public virtual void Install(ILinkComponent link)
    {
        Component = link as T;
        commands = link.GetStandardCommands();
    }
    /// <inheritdoc />
    public virtual void Uninstall(ILinkComponent link)
    {
        Component = null;
        commands = [];
        // 解绑之后视图不会再发布，留着旧曲线等于让一条已经不画了的线继续可命中。
        var hadCurve = hitCurve is not null;
        hitCurve = null;
        Visual = null;
        if (hadCurve)
        {
            curveVersion++;
            CurveChanged?.Invoke(this, EventArgs.Empty);
        }
    }
    /// <inheritdoc />
    public virtual void Closing() => commands.StandardClosing();
    /// <inheritdoc />
    public virtual async Task CloseAsync() => await commands.StandardCloseAsync();
    /// <inheritdoc />
    public virtual void Closed() => commands.StandardClosed();

    /// <inheritdoc />
    public virtual void Delete() => Component?.StandardDelete();
}
