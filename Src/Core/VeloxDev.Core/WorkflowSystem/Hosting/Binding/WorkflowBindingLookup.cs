using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


internal static class WorkflowBindingLookup
{
    public static bool TryGet<TService>(IWorkflowServiceProvider provider, out TService value) where TService : class
    {
        try
        {
            return provider.TryGet(out value);
        }
        catch (InvalidOperationException)
        {
            value = null!;
            return false;
        }
    }

    public static TService? Resolve<TService>(IGraphServiceHost? host) where TService : class
    {
        if (host?.Services is { } services && TryGet(services, out TService found)) return found;
        return WorkflowServices.Root is { } root && TryGet(root, out TService fallback) ? fallback : null;
    }
}
