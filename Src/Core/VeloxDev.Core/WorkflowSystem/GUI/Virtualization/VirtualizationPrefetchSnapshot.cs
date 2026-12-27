namespace VeloxDev.WorkflowSystem;

// 一次虚拟化读取到的预取元数据快照。写入方整对象替换，读侧不会看到被撕裂的两组视口坐标。
internal sealed class VirtualizationPrefetchSnapshot
{
    internal static readonly VirtualizationPrefetchSnapshot Empty =
        new(default, default, false, 0d);

    internal VirtualizationPrefetchSnapshot(
        Viewport baseViewport,
        Viewport targetViewport,
        bool hasTarget,
        double range)
    {
        BaseViewport = baseViewport;
        TargetViewport = targetViewport;
        HasTarget = hasTarget;
        Range = range;
    }

    internal Viewport BaseViewport { get; }

    internal Viewport TargetViewport { get; }

    internal bool HasTarget { get; }

    internal double Range { get; }
}
