using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Optional host hook invoked once when a runtime context and its run scope have been created.
/// Telemetry and other per-run bridges use it to attach without knowing the DI package.
/// </summary>
public interface IRuntimeContextConfigurator
{
    /// <summary>Configures <paramref name="context"/> for this run.</summary>
    void Configure(RuntimeContext context);
}
