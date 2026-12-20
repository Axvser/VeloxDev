namespace VeloxDev.TransitionSystem.Abstractions;

// 等待实现已挪到 Timing/PreciseTimerWait.cs（TimeLine 也要用同一条高分辨率路径）；这里保留类型名给采样循环。
internal sealed class ReusableTimerWait : VeloxDev.Timing.PreciseTimerWait
{
}
