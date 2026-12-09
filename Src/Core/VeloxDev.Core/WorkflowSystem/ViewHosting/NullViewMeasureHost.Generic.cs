namespace VeloxDev.WorkflowSystem;


// 默认测量层：不做事，几何由绑定/布局/浏览器负责。
internal sealed class NullViewMeasureHost<THost, TView, TItem>
    : IViewMeasureHost<THost, TView, TItem>
    where THost : class
    where TView : class
    where TItem : class
{
    public static readonly NullViewMeasureHost<THost, TView, TItem> Instance = new();

    public void Measure(THost host, TView view, TItem item)
    {
    }
}
