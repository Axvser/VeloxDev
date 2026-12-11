using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 一次运行的线程池调度器。只把节点体交给 Task.Run；框架自己的接缝（观察、产物登记、检查点、
// 错误记录、取消）仍回到运行开始时捕获的宿主上下文。
internal sealed class ThreadPoolScheduler
{
    // 当前异步流所属的调度器。Inline 运行与框架外代码为 null。
    private static readonly AsyncLocal<ThreadPoolScheduler?> ActiveRun = new();

    // 当前异步流是否在已交给线程池的节点体里。节点自己调 ErrorAsync/WarnAsync 时据此切回宿主。
    private static readonly AsyncLocal<bool> InBody = new();

    private readonly SemaphoreSlim _gate;
    private readonly SynchronizationContext? _captured;

    internal ThreadPoolScheduler(SynchronizationContext? captured, int maxConcurrency)
    {
        _captured = captured;
        var capacity = maxConcurrency < 1 ? 1 : maxConcurrency;
        _gate = new SemaphoreSlim(capacity, capacity);
    }

    // 当前异步流的调度器；Inline 运行与框架外代码为 null。
    internal static ThreadPoolScheduler? Current => ActiveRun.Value;

    // 当前是否正在节点体里执行。
    internal static bool IsOffloadedBody => InBody.Value;

    // 在运行入口调用一次：把调度器挂到本异步流上，供驱动与错误报告取用。
    internal static ThreadPoolScheduler BeginRun(SynchronizationContext? captured, int maxConcurrency)
    {
        var scheduler = new ThreadPoolScheduler(captured, maxConcurrency);
        ActiveRun.Value = scheduler;
        return scheduler;
    }

    internal static void EndRun(ThreadPoolScheduler? previous) => ActiveRun.Value = previous;

    // 节点体：等信号量之后在线程池上执行，进入时清掉同步上下文，返回前恢复。
    // 等信号量这一步仍在调用者的上下文上，所以驱动在 RunAsync 返回后能接着回到宿主。
    internal async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> body, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(true);

        try
        {
            return await Task.Run(async () =>
            {
                var previousContext = SynchronizationContext.Current;
                var previousInBody = InBody.Value;
                SynchronizationContext.SetSynchronizationContext(null);
                InBody.Value = true;

                try
                {
                    return await body(ct).ConfigureAwait(false);
                }
                finally
                {
                    InBody.Value = previousInBody;
                    SynchronizationContext.SetSynchronizationContext(previousContext);
                }
            }, ct).ConfigureAwait(true);
        }
        finally
        {
            _gate.Release();
        }
    }

    // 把框架回调送回捕获的宿主上下文；没有捕获上下文（无 UI 的宿主）就在当前线程执行。
    internal Task DispatchAsync(Func<Task> action)
    {
        if (_captured is null) return action();

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _captured.Post(_ => { _ = PumpAsync(action, completion); }, null);
        return completion.Task;
    }

    // 已经在本运行的捕获上下文上就直接执行，避免多绕一次投递。
    internal Task DispatchIfNotOnCaptured(Func<Task> action)
        => _captured is null || ReferenceEquals(SynchronizationContext.Current, _captured)
            ? action()
            : DispatchAsync(action);

    // 节点体内的框架回调只有确实在池线程上时才切回宿主。
    internal static Task DispatchIfOffloaded(Func<Task> action)
        => IsOffloadedBody && Current is { } scheduler ? scheduler.DispatchAsync(action) : action();

    private static async Task PumpAsync(Func<Task> action, TaskCompletionSource<bool> completion)
    {
        try
        {
            await action().ConfigureAwait(false);
            completion.TrySetResult(true);
        }
        catch (Exception ex)
        {
            completion.TrySetException(ex);
        }
    }
}
