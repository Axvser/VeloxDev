namespace VeloxDev.WorkflowSystem;

// 一次虚拟化读取到的预取元数据快照。按值复制，读取时不会看到被撕裂的两组视口坐标。
internal readonly struct VirtualizationPrefetchSnapshot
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
