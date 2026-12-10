namespace VeloxDev.WorkflowSystem;

/// <summary>An engine-to-component signal whose response is a <typeparamref name="TResult"/>.</summary>
/// <typeparam name="TResult">The response type the engine expects.</typeparam>
public interface IEngineSignal<TResult> : IEngineSignal
{
}