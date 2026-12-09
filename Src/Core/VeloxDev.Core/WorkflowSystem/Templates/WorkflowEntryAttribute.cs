using System;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Marks a node as the default entry of its tree for <see cref="WorkflowEngine.Compile(ITreeComponent, WorkflowCompileOptions?)"/>.
/// </summary>
/// <remarks>
/// A tree may contain exactly one marked node when the compile facade is called with only the tree. Use
/// <c>WorkflowCompileOptions.Entry</c> or the <c>Compile(INodeComponent)</c> overload when the entry is dynamic.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class WorkflowEntryAttribute : Attribute
{
}
