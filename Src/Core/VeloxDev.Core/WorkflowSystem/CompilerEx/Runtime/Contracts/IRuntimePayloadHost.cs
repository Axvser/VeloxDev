namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// The entry payload a run starts from and the payload it leaves behind. The engine reads <see cref="Seed"/> before
/// the first drive and writes <see cref="Result"/> after every drive, so a host-side session that implements this
/// contract keeps the chained payload the built-in session exposes.
/// </summary>
/// <remarks>
/// Optional, like <see cref="IRuntimeServices"/>: a session that does not implement it is still driven, but its
/// entry seed reads as <see langword="null"/> and the final result is not written back.
/// </remarks>
public interface IRuntimePayloadHost
{
    /// <summary>The value the run starts from; the built-in session sets it from the checkpoint when resuming.</summary>
    object? Seed { get; set; }

    /// <summary>The value the most recent drive produced; the engine writes it after each node.</summary>
    object? Result { get; set; }
}
