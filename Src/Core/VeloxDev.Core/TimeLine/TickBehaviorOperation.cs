namespace VeloxDev.TimeLine;

// 注册队列里的一条操作：按入队顺序结算，先注销再复注册会依次跑完移除与重新注册的钩子。
internal readonly struct TickBehaviorOperation
{
    public readonly ITickable Behavior;
    public readonly TickThreadMode ThreadMode;
    public readonly SynchronizationContext? OwnerContext;
    public readonly int OwnerThreadId;
    public readonly bool IsWeak;
    public readonly bool IsRemove;

    private TickBehaviorOperation(
        ITickable behavior,
        TickThreadMode threadMode,
        SynchronizationContext? ownerContext,
        int ownerThreadId,
        bool isWeak,
        bool isRemove)
    {
        Behavior = behavior;
        ThreadMode = threadMode;
        OwnerContext = ownerContext;
        OwnerThreadId = ownerThreadId;
        IsWeak = isWeak;
        IsRemove = isRemove;
    }

    public static TickBehaviorOperation Add(
        ITickable behavior,
        TickThreadMode threadMode,
        SynchronizationContext? ownerContext,
        int ownerThreadId)
        => new(behavior, threadMode, ownerContext, ownerThreadId, false, false);

    public static TickBehaviorOperation AddWeak(
        ITickable behavior,
        TickThreadMode threadMode,
        SynchronizationContext? ownerContext,
        int ownerThreadId)
        => new(behavior, threadMode, ownerContext, ownerThreadId, true, false);

    public static TickBehaviorOperation Remove(ITickable behavior)
        => new(behavior, TickThreadMode.Background, null, 0, false, true);
}
