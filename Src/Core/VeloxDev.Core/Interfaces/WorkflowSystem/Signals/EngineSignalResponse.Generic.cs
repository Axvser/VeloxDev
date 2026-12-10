namespace VeloxDev.WorkflowSystem;

/// <summary>The typed response a signal port returns to the pipeline.</summary>
/// <typeparam name="TResult">The expected response type.</typeparam>
/// <param name="Handled">Whether the component handled the signal.</param>
/// <param name="Value">The typed response value.</param>
/// <param name="Diagnostic">A diagnostic when the response is unusable, when known.</param>
public readonly record struct EngineSignalResponse<TResult>(
    bool Handled,
    TResult? Value,
    WorkflowDiagnostic? Diagnostic);