using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;


/// <summary>An <see cref="IExecutionGate"/> over a delegate — the one-liner form for a host that already has the logic.</summary>
/// <param name="wait">Asked before each node; return a completed task to proceed.</param>
public sealed class DelegateExecutionGate(Func<CancellationToken, Task> wait) : IExecutionGate
{
    private readonly Func<CancellationToken, Task> _wait = wait ?? throw new ArgumentNullException(nameof(wait));

    /// <inheritdoc />
    public Task WaitAsync(CancellationToken cancellationToken) => _wait(cancellationToken);
}
