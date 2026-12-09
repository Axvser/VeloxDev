using System.Collections.ObjectModel;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;


/// <summary>The run's log surface and the node-facing report methods.</summary>
public interface IRunLog
{
    /// <summary>Runtime logs (with sequence prefixes).</summary>
    ObservableCollection<string> Logs { get; set; }

    /// <summary>Pushes a plain log line (with a sequence prefix).</summary>
    void Log(string entry);

    /// <summary>Pushes a warning line; the run continues with the node's returned value.</summary>
    void Warn(string message);

    /// <summary>Pushes an error line and stops the drive unless a redirect contract places the run.</summary>
    void Error(string message);

    /// <summary><see cref="Warn"/> plus the host's record.</summary>
    Task WarnAsync(string message);

    /// <summary><see cref="Error"/> plus the host's record.</summary>
    Task ErrorAsync(string message);
}
