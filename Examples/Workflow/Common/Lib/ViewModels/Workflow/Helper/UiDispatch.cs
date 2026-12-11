using System;
using System.Threading;
using System.Threading.Tasks;

namespace Demo.ViewModels.Workflow.Helper;

// Node bodies can run on the engine's thread-pool continuation once the executor has yielded; the demo's node
// state is bound to the UI. Running the body on the context captured at install time keeps every write there,
// and the body is async, so the UI thread is never blocked waiting for a process.
internal static class UiDispatch
{
    public static Task<T> RunAsync<T>(SynchronizationContext? host, Func<Task<T>> body)
    {
        if (host is null || ReferenceEquals(SynchronizationContext.Current, host))
            return body();

        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Post(async _ =>
        {
            try { completion.TrySetResult(await body().ConfigureAwait(true)); }
            catch (Exception ex) { completion.TrySetException(ex); }
        }, null);
        return completion.Task;
    }
}
