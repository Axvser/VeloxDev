namespace VeloxDev.WorkflowSystem;


// 没有接入诊断的宿主用它，保证 Failed 永远有接收方。
internal sealed class NullViewDiagnostics<TItem> : IViewDiagnostics<TItem>
    where TItem : class
{
    public static readonly NullViewDiagnostics<TItem> Instance = new();

    public void Failed(TItem? item, ViewStage stage, Exception? exception)
    {
    }
}
