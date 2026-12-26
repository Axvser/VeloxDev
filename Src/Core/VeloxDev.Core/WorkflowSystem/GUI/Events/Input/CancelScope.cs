using System;

namespace VeloxDev.WorkflowSystem;

internal sealed class CancelScope : IDisposable
{
    private WorkflowInput? _owner;
    private Func<bool>? _cancel;

    internal CancelScope(WorkflowInput owner, Func<bool> cancel)
    {
        _owner = owner;
        _cancel = cancel;
    }

    internal bool IsDisposed => _cancel is null;

    internal bool Invoke()
    {
        var cancel = _cancel;
        return cancel is not null && cancel();
    }

    public void Dispose()
    {
        var cancel = _cancel;
        _cancel = null;
        if (cancel is not null) _owner?.RemoveCancelScope(this);
        _owner = null;
    }
}
