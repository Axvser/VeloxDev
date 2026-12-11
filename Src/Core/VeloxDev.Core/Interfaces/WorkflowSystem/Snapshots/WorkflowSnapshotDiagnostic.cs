namespace VeloxDev.WorkflowSystem.Snapshots;

/// <summary>One non-fatal observation made while capturing or restoring a snapshot.</summary>
/// <param name="Code">The stable diagnostic code.</param>
/// <param name="Message">The human-readable text.</param>
/// <param name="DescriptorId">The descriptor the observation concerns, when one is known.</param>
public sealed record WorkflowSnapshotDiagnostic(string Code, string Message, int? DescriptorId = null);
