namespace VeloxDev.Core.WorkflowSystem.CompilerEx;


/// <summary>
/// A line the writer refused. Raised on the session so a broken sink is visible instead of merely quiet — the
/// line is still dropped, and the run still continues.
/// </summary>
/// <seealso cref="RuntimeContext.LogWriteFailed"/>
public sealed class LogWriteFailedEventArgs(string line, Exception error) : EventArgs
{
    /// <summary>The line that could not be written. It is in <see cref="IRunLog.Logs"/> regardless.</summary>
    public string Line { get; } = line;

    /// <summary>What the writer threw.</summary>
    public Exception Error { get; } = error;
}
