using System;

namespace VeloxDev.WorkflowSystem.StandardEx;

/// <summary>Tree-side convenience for creating the session a run needs.</summary>
public static class WorkflowRunContextEx
{
    /// <summary>Creates a run context whose run-scoped services are populated from <paramref name="tree"/>'s graph scope.</summary>
    /// <param name="tree">The tree whose graph scope parents the run scope.</param>
    /// <returns>The run context; dispose it after the run.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="tree"/> is <see langword="null"/>.</exception>
    public static WorkflowRunContext CreateRunContext(this ITreeComponent tree)
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));
        return WorkflowRunContext.Create(tree);
    }
}
