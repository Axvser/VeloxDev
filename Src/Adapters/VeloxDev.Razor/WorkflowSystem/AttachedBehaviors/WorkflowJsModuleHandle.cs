using System;
using System.Threading.Tasks;
using Microsoft.JSInterop;

namespace VeloxDev.WorkflowSystem.AttachedBehaviors;

/// <summary>
/// Shares one imported JS module across a surface and the node/slot/minimap behaviors rendered inside
/// its content fragments, so a virtualization step does not re-import the module — and allocate a new
/// <see cref="IJSObjectReference"/> — once per node and slot.
/// </summary>
/// <remarks>
/// The surface owns the import and disposes it once. Descendants await <see cref="Ready"/>; when the
/// surface is disabled or the import fails the handle completes with <see langword="null"/> and each
/// descendant falls back to its own import, which is the pre-sharing behavior.
/// </remarks>
internal sealed class WorkflowJsModuleHandle : IAsyncDisposable
{
    private readonly TaskCompletionSource<IJSObjectReference?> _ready =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private IJSObjectReference? _module;
    private bool _ownsModule;

    /// <summary>Completes once the owner imported the module (the reference) or declined to (null).</summary>
    internal Task<IJSObjectReference?> Ready => _ready.Task;

    internal void SetModule(IJSObjectReference module)
    {
        _module = module;
        _ownsModule = true;
        _ready.TrySetResult(module);
    }

    internal void SetUnavailable() => _ready.TrySetResult(null);

    public async ValueTask DisposeAsync()
    {
        // 先放开等待者，再释放模块：等待者拿到的引用在同一次收尾里由表面释放。
        _ready.TrySetResult(null);

        if (!_ownsModule || _module is null)
        {
            return;
        }

        try
        {
            await _module.DisposeAsync();
        }
        catch
        {
        }
    }
}
