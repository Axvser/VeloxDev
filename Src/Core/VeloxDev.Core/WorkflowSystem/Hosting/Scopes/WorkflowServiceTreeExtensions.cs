using System;

namespace VeloxDev.WorkflowSystem;


/// <summary>Binds a workflow service root to a tree.</summary>
public static class WorkflowServiceTreeExtensions
{
    /// <summary>Binds <paramref name="services"/> to <paramref name="tree"/>; the tree creates its graph scope from it.</summary>
    /// <typeparam name="TTree">The tree type, returned for chaining.</typeparam>
    /// <param name="tree">The tree to bind.</param>
    /// <param name="services">The root that owns the graph, run and compile scopes.</param>
    /// <returns>The same tree.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="tree"/> or <paramref name="services"/> is <c>null</c>.</exception>
    /// <exception cref="InvalidOperationException">
    /// The tree implements <see cref="IGraphServiceHost"/> without <see cref="IWorkflowServiceBinder"/>, or neither the
    /// tree nor its helper can accept a root.
    /// </exception>
    public static TTree Services<TTree>(this TTree tree, IWorkflowServiceRoot services)
        where TTree : ITreeComponent
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));
        if (services is null) throw new ArgumentNullException(nameof(services));

        if (tree is IWorkflowServiceBinder binder)
        {
            binder.BindServices(services);
            return tree;
        }

        // 自己是 graph host 却不接受绑定：绑到 Helper 也不会被 Services 读取，直接报错而不是静默失效。
        if (tree is IGraphServiceHost)
            throw new InvalidOperationException(
                $"Tree '{tree.GetType().FullName}' implements {nameof(IGraphServiceHost)} but not {nameof(IWorkflowServiceBinder)}.");

        if (tree.GetHelper() is IWorkflowServiceBinder helper)
        {
            helper.BindServices(services);
            return tree;
        }

        throw new InvalidOperationException(
            $"Tree '{tree.GetType().FullName}' and its helper cannot accept a workflow service root.");
    }
}
