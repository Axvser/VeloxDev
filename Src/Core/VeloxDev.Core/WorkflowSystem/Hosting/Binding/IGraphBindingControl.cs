using System;
using System.Threading;

namespace VeloxDev.WorkflowSystem;


/// <summary>The write side of one component's graph-host binding.</summary>
public interface IGraphBindingControl
{
    /// <summary>Sets the effective graph host; <c>null</c> detaches.</summary>
    void SetGraphHost(IGraphServiceHost? value);

    /// <summary>Removes the effective graph host.</summary>
    void Detach();
}
