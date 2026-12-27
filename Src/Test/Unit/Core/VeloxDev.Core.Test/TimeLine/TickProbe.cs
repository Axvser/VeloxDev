using System.Collections.Concurrent;
using VeloxDev.TimeLine;

namespace VeloxDev.Core.Test.TimeLine;

// 可编排的手写 Tickable：记录生命周期阶段、可让指定钩子抛异常，并转发帧钩子给测试用的回调。
internal sealed class TickProbe(ConcurrentQueue<string>? stages = null, string? label = null) : ITickable, ITickableLifecycle, ITickableOrder
{
    private int _updates;
    private int _fixedUpdates;
    private int _fixedBatches;

    public int Order { get; set; }

    public int Updates => Volatile.Read(ref _updates);

    public int FixedUpdates => Volatile.Read(ref _fixedUpdates);

    public int FixedBatches => Volatile.Read(ref _fixedBatches);

    public bool RecordFrames { get; set; }

    public Action<FrameEventArgs>? UpdateCallback { get; set; }

    public Action<FrameEventArgs>? LateUpdateCallback { get; set; }

    public Action<FrameEventArgs>? FixedUpdateCallback { get; set; }

    public Action<FixedBatchEventArgs>? FixedBatchCallback { get; set; }

    public bool ThrowOnAwake { get; set; }

    public bool ThrowOnStart { get; set; }

    public bool ThrowOnExit { get; set; }

    public void InitializeTickable()
    {
    }

    public void CloseTickable()
    {
    }

    private string Stage(string name) => label is null ? name : $"{label}:{name}";

    public void InvokeAwake()
    {
        stages?.Enqueue(Stage("Awake"));
        if (ThrowOnAwake) throw new InvalidOperationException("awake");
    }

    public void InvokeStart()
    {
        stages?.Enqueue(Stage("Start"));
        if (ThrowOnStart) throw new InvalidOperationException("start");
    }

    public void InvokeUpdate(FrameEventArgs e)
    {
        if (RecordFrames) stages?.Enqueue(Stage("Update"));
        Interlocked.Increment(ref _updates);
        UpdateCallback?.Invoke(e);
    }

    public void InvokeLateUpdate(FrameEventArgs e)
    {
        if (RecordFrames) stages?.Enqueue(Stage("LateUpdate"));
        LateUpdateCallback?.Invoke(e);
    }

    public void InvokeFixedUpdate(FrameEventArgs e)
    {
        if (RecordFrames) stages?.Enqueue(Stage("FixedUpdate"));
        Interlocked.Increment(ref _fixedUpdates);
        FixedUpdateCallback?.Invoke(e);
    }

    public void InvokeFixedBatch(FixedBatchEventArgs e)
    {
        if (RecordFrames) stages?.Enqueue(Stage("FixedBatch"));
        Interlocked.Increment(ref _fixedBatches);
        FixedBatchCallback?.Invoke(e);
    }

    public void InvokeExit()
    {
        stages?.Enqueue(Stage("Exit"));
        if (ThrowOnExit) throw new InvalidOperationException("exit");
    }
}
