namespace VeloxDev.TimeLine;

// 同步编组到 owner 上下文的复用槽：调用方填写目标后 Post 回调，State 的 CAS 决定由回调还是超时兜底执行。
// 未执行完的槽会被调用方弃用（换新槽），晚到的旧回调仍只引用旧槽，不会与下一次调用串台。
internal sealed class OwnerSyncDispatchSlot
{
    internal ITickable? Behavior;
    internal FrameEventArgs? Args;
    internal string? Stage;
    // 0 待认领 / 1 回调已认领 / 2 调用方兜底已认领。
    internal int State;
    internal bool Completed;
}
