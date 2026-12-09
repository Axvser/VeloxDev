namespace VeloxDev.WorkflowSystem;


// 默认批策略：与旧 ViewManager 一致，3 个一批，回收不限量。
internal sealed class DefaultViewPoolPolicy : IViewPoolPolicy
{
    public static readonly DefaultViewPoolPolicy Instance = new();

    public int BatchSize => 3;

    public double FrameBudgetMilliseconds => 0d;

    public int MaxRecycledViewsPerType => 0;

    public int MaxActiveViews => 0;
}
