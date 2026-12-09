using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


internal static class ContainerScopeSupport
{
    internal static IWorkflowScopeHost? Find(ITreeComponent? tree)
    {
        if (tree is IWorkflowScopeHost direct) return direct;

        var helper = tree?.GetHelper() as IWorkflowScopeHost;
        if (helper is IContainerTreeScopeHost host && !host.IsAttached) return null;
        return helper;
    }
}
