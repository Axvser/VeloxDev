using VeloxDev.TimeLine;

namespace VeloxDev.Core.Test.TimeLine;

// 手动推进的宿主帧驱动：Fire 模拟一帧，FireStale 模拟摘除后仍晚到的旧回调。
internal sealed class FakeFrameDriver : ITickFrameDriver
{
    private readonly object _gate = new();
    private Action? _onFrame;
    private Action? _lastCallback;
    private int _attachCount;
    private int _detachCount;

    public int AttachCount => Volatile.Read(ref _attachCount);

    public int DetachCount => Volatile.Read(ref _detachCount);

    public bool IsAttached
    {
        get
        {
            lock (_gate) return _onFrame is not null;
        }
    }

    public void Attach(Action onFrame)
    {
        lock (_gate)
        {
            _onFrame = onFrame;
            _lastCallback = onFrame;
        }
        Interlocked.Increment(ref _attachCount);
    }

    public void Detach()
    {
        lock (_gate)
        {
            _onFrame = null;
        }
        Interlocked.Increment(ref _detachCount);
    }

    public bool Fire()
    {
        Action? callback;
        lock (_gate) callback = _onFrame;
        if (callback is null) return false;
        callback();
        return true;
    }

    public bool FireStale()
    {
        Action? callback;
        lock (_gate) callback = _lastCallback;
        if (callback is null) return false;
        callback();
        return true;
    }
}
