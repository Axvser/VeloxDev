namespace VeloxDev.WebAssembly
{
    // 共享 rAF 循环上的一个等待项：pacer 与 PreciseTimerWait 的后端句柄都实现它。
    internal interface IBrowserFrameWait
    {
        // 收到一帧时调用：未锚定则用这一帧锚定，返回这一帧是否已到期。
        bool CheckDue(double timestampMs);

        // 已经在其他等待项的续体里被改期/取消之后再核对一次。
        bool IsDue(double timestampMs);

        // 到期后放行自身。
        void OnDue();
    }
}
