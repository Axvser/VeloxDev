using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;

/// <summary>A synchronous value or a pending <see cref="Task{T}"/> a signal handler can complete.</summary>
/// <typeparam name="T">The response type.</typeparam>
/// <remarks>
/// A default instance is <see cref="NotHandled"/>. Use <see cref="From(T)"/> for a synchronous result and
/// <see cref="From(Task{T})"/> for an asynchronous one. The pipeline awaits <see cref="PendingTask"/> once;
/// it never consumes the value twice.
/// </remarks>
public readonly struct AsyncSignalResult<T>
{
    private AsyncSignalResult(bool handled, T? value, Task<T>? pendingTask)
    {
        Handled = handled;
        Value = value;
        PendingTask = pendingTask;
    }

    /// <summary>Whether the component handled the signal.</summary>
    public bool Handled { get; }

    /// <summary>The synchronous response when <see cref="PendingTask"/> is <see langword="null"/>.</summary>
    public T? Value { get; }

    /// <summary>The asynchronous response, or <see langword="null"/> for a synchronous result.</summary>
    public Task<T>? PendingTask { get; }

    /// <summary>The component did not handle the signal.</summary>
    public static AsyncSignalResult<T> NotHandled => default;

    /// <summary>Completes the signal synchronously.</summary>
    /// <param name="value">The response value.</param>
    public static AsyncSignalResult<T> From(T value) => new(true, value, null);

    /// <summary>Completes the signal asynchronously.</summary>
    /// <param name="task">The pending response.</param>
    public static AsyncSignalResult<T> From(Task<T> task) => new(true, default, task);

#if !NETSTANDARD2_0 && !NETFRAMEWORK
    /// <summary>Completes the signal from a <see cref="ValueTask{TResult}"/> on modern targets.</summary>
    /// <param name="valueTask">The pending response.</param>
    public static AsyncSignalResult<T> From(ValueTask<T> valueTask)
        => new(true, default, valueTask.AsTask());
#endif
}