using System.Collections.ObjectModel;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;


/// <summary>The run-wide blackboard readable and writable by nodes, the engine and the UI.</summary>
public interface ISharedVariables
{
    /// <summary>Writes a shared variable (ignored when the key is empty).</summary>
    void Set(string key, object? value);

    /// <summary>Reads a shared variable.</summary>
    bool TryGet(string key, out object? value);
}
