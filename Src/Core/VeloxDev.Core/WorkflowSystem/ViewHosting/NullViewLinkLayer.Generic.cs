namespace VeloxDev.WorkflowSystem;


// 默认连线层：主池按普通条目物化每一条连线。
internal sealed class NullViewLinkLayer<THost, TItem> : IViewLinkLayer<THost, TItem>
    where THost : class
    where TItem : class
{
    public static readonly NullViewLinkLayer<THost, TItem> Instance = new();

    public bool IsActive => false;

    public bool Handles(TItem item) => false;

    public void Render(THost host, IReadOnlyList<TItem> items)
    {
    }
}
