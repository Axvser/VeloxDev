using System;
using System.Collections.Generic;
using System.Text;

namespace VeloxDev.Extensions.DependencyInjection;

/// <summary>Raised when a workflow cannot be compiled.</summary>
public sealed class WorkflowCompilationException : Exception
{
    /// <summary>Creates the exception from one or more compilation errors.</summary>
    /// <param name="errors">The errors that stopped the compilation.</param>
    public WorkflowCompilationException(IReadOnlyList<WorkflowCompilationError> errors)
        : base(BuildMessage(errors))
        => Errors = errors ?? throw new ArgumentNullException(nameof(errors));

    /// <summary>The errors that stopped the compilation, in the order they were found.</summary>
    public IReadOnlyList<WorkflowCompilationError> Errors { get; }

    private static string BuildMessage(IReadOnlyList<WorkflowCompilationError>? errors)
    {
        if (errors is null || errors.Count == 0) return "Workflow compilation failed.";

        var builder = new StringBuilder();
        for (var index = 0; index < errors.Count; index++)
        {
            if (index > 0) builder.AppendLine();
            builder.Append(errors[index].Code).Append(": ").Append(errors[index].Message);
        }
        return builder.ToString();
    }
}
