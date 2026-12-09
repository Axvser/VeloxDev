using System;
using Demo.ViewModels;
using VeloxDev.AI.Workflow;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;

namespace Demo.DependencyInjection;

/// <summary>Restores the demo's own tree type; the library fallback would produce a plain <c>TreeDefaultViewModel</c>.</summary>
public sealed class DemoWorkflowLoader : IWorkflowLoader
{
    /// <inheritdoc />
    public ITreeComponent Load(string document)
        => ViewModelSerializer.Deserialize<TreeViewModel>(document)
           ?? throw new InvalidOperationException("The demo workflow loader returned null.");
}
