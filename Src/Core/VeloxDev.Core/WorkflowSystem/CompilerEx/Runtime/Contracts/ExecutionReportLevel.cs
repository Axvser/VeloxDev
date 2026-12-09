using System;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;


/// <summary>How serious a record is, so a host can show a warning differently from a failure.</summary>
public enum ExecutionReportLevel
{
    /// <summary>The node called <see cref="IRunLog.WarnAsync"/>: worth knowing, nothing went wrong.</summary>
    Warning = 0,

    /// <summary>The node called <see cref="IRunLog.ErrorAsync"/>, threw, or the engine itself gave up.</summary>
    Error,
}
