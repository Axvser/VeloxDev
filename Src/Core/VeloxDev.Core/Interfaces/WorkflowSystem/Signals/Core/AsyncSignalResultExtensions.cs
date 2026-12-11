using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;

/// <summary>Completion helpers for <see cref="AsyncSignalResult{T}"/>.</summary>
public static class AsyncSignalResultExtensions
{
    /// <summary>Waits for the pending task, when any, and wraps the response.</summary>
    /// <typeparam name="T">The response type.</typeparam>
    /// <param name="result">The handler result.</param>
    /// <returns>The untyped result the pipeline consumes.</returns>
    public static Task<EngineSignalResult> CompleteAsync<T>(this AsyncSignalResult<T> result)
    {
        if (!result.Handled)
            return Task.FromResult(EngineSignalResult.NotHandled);

        if (result.PendingTask is null)
            return Task.FromResult(EngineSignalResult.Ok(result.Value));

        return AwaitAsync(result.PendingTask);
    }

    private static async Task<EngineSignalResult> AwaitAsync<T>(Task<T> task)
        => EngineSignalResult.Ok(await task.ConfigureAwait(false));
}