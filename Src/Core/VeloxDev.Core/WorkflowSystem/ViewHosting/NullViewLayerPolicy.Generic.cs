namespace VeloxDev.WorkflowSystem;


// 默认层级策略：不写 z 序，交给模板。
internal sealed class NullViewLayerPolicy<TItem> : IViewLayerPolicy<TItem>
    where TItem : class
{
    public static readonly NullViewLayerPolicy<TItem> Instance = new();

    public int GetZOrder(TItem item) => 0;
}
