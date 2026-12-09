using System.Collections.ObjectModel;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;


/// <summary>Where the run currently is, and how it ended.</summary>
public interface IRunProgress
{
    /// <summary>Whether a run is in progress.</summary>
    bool IsRunning { get; set; }

    /// <summary>Index of the current node within its chain.</summary>
    int NodeIndex { get; set; }

    /// <summary>The CompileSegment currently executing.</summary>
    CompileSegment? CurrentEntry { get; set; }

    /// <summary>Current branch key.</summary>
    object? BranchKey { get; set; }

    /// <summary>Optional target node a result/terminal run tracks.</summary>
    INodeComponent? Target { get; set; }

    /// <summary>Whether <see cref="Target"/> was actually driven during this run.</summary>
    bool TargetReached { get; set; }

    /// <summary>How the run ended; <see cref="RunOutcome.Unknown"/> until it ends.</summary>
    RunOutcome Outcome { get; set; }
}
