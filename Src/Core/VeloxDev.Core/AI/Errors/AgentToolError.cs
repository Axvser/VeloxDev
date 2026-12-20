using System.Collections.Generic;

namespace VeloxDev.AI;

/// <summary>Structured tool error shared by Core operations and Extension tool bodies.</summary>
/// <param name="Code">A stable machine-readable code from <see cref="AgentToolErrorCodes"/>.</param>
/// <param name="Message">A concise, model-readable explanation.</param>
/// <param name="Details">Optional structured details serialized alongside the message.</param>
public sealed record AgentToolError(
    string Code,
    string Message,
    IReadOnlyDictionary<string, object?>? Details = null);
