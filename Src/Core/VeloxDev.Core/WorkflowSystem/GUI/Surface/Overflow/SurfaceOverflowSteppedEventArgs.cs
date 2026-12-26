using System;

namespace VeloxDev.WorkflowSystem;

/// <summary>Event arguments for one changed overflow step.</summary>
public sealed class SurfaceOverflowSteppedEventArgs : EventArgs
{
    /// <summary>Creates the arguments.</summary>
    /// <param name="result">The step result.</param>
    public SurfaceOverflowSteppedEventArgs(SurfaceOverflowResult result) => Result = result;

    /// <summary>The step result.</summary>
    public SurfaceOverflowResult Result { get; }
}
