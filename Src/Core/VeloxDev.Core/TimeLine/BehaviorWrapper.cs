using System;
using System.Runtime.CompilerServices;
namespace VeloxDev.TimeLine;

internal sealed class BehaviorWrapper
{
    public ITick? Behavior;
    // 弱注册：只留弱引用。字段本身不能缓存解析结果，否则又变回强引用，对象永远死不掉。
    private WeakReference<ITick>? weakBehavior;
    // 显式排序值（来自 ITickOrder，缺省 0）；ExecutionOrder 是注册序号，作为同序时的稳定次序。
    public int Order;
    public int ExecutionOrder;
    // 入队时捕获的线程模式与宿主上下文；OwnerThreadId 只在 Owner 且上下文非空时有效。
    public TickThreadMode ThreadMode;
    public SynchronizationContext? OwnerContext;
    public int OwnerThreadId;
    public volatile bool IsActive;
    // 注册结算只跑 Awake；Start 推迟到首次帧阶段前的统一结算。
    public bool StartPending;

    public void Reset(
        ITick behavior,
        int order,
        int executionOrder,
        TickThreadMode threadMode,
        SynchronizationContext? ownerContext,
        int ownerThreadId)
    {
        Behavior = behavior;
        weakBehavior = null;
        Order = order;
        ExecutionOrder = executionOrder;
        ThreadMode = threadMode;
        OwnerContext = ownerContext;
        OwnerThreadId = ownerThreadId;
        IsActive = true;
        StartPending = true;
    }

    public void ResetWeak(
        ITick behavior,
        int order,
        int executionOrder,
        TickThreadMode threadMode,
        SynchronizationContext? ownerContext,
        int ownerThreadId)
    {
        Behavior = null;
        weakBehavior = new WeakReference<ITick>(behavior);
        Order = order;
        ExecutionOrder = executionOrder;
        ThreadMode = threadMode;
        OwnerContext = ownerContext;
        OwnerThreadId = ownerThreadId;
        IsActive = true;
        StartPending = true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ITick? Resolve()
    {
        var strong = Behavior;
        if (strong is not null) return strong;
        return ResolveWeak();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ITick? ResolveWeak()
        => weakBehavior is not null && weakBehavior.TryGetTarget(out var target) ? target : null;

    public void Clear()
    {
        Behavior = null;
        weakBehavior = null;
        OwnerContext = null;
        OwnerThreadId = 0;
        IsActive = false;
        StartPending = false;
    }
}
