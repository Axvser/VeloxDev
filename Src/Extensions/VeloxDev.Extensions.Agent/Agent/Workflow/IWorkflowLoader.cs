using System;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.AI.Workflow;

/// <summary>Restores a workflow tree from the document <c>LoadWorkflowFromFile</c> read.</summary>
/// <remarks>
/// Register one through the tree's graph scope to make every scope over that tree use it. An explicit
/// <c>WithWorkflowLoader</c> delegate still wins; without either, the scope deserializes a
/// <c>TreeDefaultViewModel</c>.
/// </remarks>
public interface IWorkflowLoader
{
    /// <summary>Builds the tree for <paramref name="document"/>.</summary>
    /// <param name="document">The document the scope read.</param>
    /// <returns>The restored tree; must not be <see langword="null"/>.</returns>
    ITreeComponent Load(string document);
}

/// <summary>Wraps a delegate as an <see cref="IWorkflowLoader"/>.</summary>
public sealed class DelegateWorkflowLoader : IWorkflowLoader
{
    private readonly Func<string, ITreeComponent> loader;

    /// <summary>Creates the adapter.</summary>
    /// <param name="loader">The delegate to run.</param>
    /// <exception cref="ArgumentNullException"><paramref name="loader"/> is <see langword="null"/>.</exception>
    public DelegateWorkflowLoader(Func<string, ITreeComponent> loader)
        => this.loader = loader ?? throw new ArgumentNullException(nameof(loader));

    /// <inheritdoc />
    public ITreeComponent Load(string document) => loader(document);
}
