namespace VeloxDev.WorkflowSystem;

/// <summary>The untyped response a component returns from a signal handler.</summary>
/// <param name="Handled">Whether the component handled the signal.</param>
/// <param name="Value">The response value, boxed.</param>
/// <param name="Diagnostic">A diagnostic when the response is a rejection, when known.</param>
public readonly record struct EngineSignalResult(
    bool Handled,
    object? Value,
    WorkflowDiagnostic? Diagnostic)
{
    /// <summary>The component did not handle the signal.</summary>
    public static EngineSignalResult NotHandled => default;

    /// <summary>Handled without a response value.</summary>
    public static EngineSignalResult Ok() => new(true, null, null);

    /// <summary>Handled with a response value.</summary>
    /// <typeparam name="T">The response type.</typeparam>
    /// <param name="value">The response value.</param>
    public static EngineSignalResult Ok<T>(T value) => new(true, value, null);
}