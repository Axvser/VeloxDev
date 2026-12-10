using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem.Input;


/// <summary>
/// Marks a key argument that came from <see cref="KeyEventPool"/> and is therefore reused by a later event.
/// </summary>
/// <remarks>
/// The marker is what lets <see cref="WorkflowInput.Route(KeyEventArgs)"/> return the instance to its pool once the
/// synchronous route ends. A subscriber must not keep an instance that carries it; call
/// <see cref="KeyEventArgs.Snapshot"/> for a copy that may be retained.
/// </remarks>
public interface IPooledKeyEventArgs
{
}
