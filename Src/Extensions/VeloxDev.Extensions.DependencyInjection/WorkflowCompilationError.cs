using System;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.DependencyInjection;

/// <summary>One reason a workflow compilation could not produce a graph.</summary>
/// <param name="Code">A stable machine-readable code, such as <c>EntryNotFound</c>.</param>
/// <param name="Message">The human-readable description.</param>
/// <param name="Node">The node the error belongs to, when known.</param>
/// <param name="Inner">The original exception, when this error wraps one.</param>
public sealed record WorkflowCompilationError(
    string Code,
    string Message,
    INodeComponent? Node = null,
    Exception? Inner = null);
