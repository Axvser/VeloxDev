# VeloxDev.Cli.Protocol

Contract for node libraries loaded by `VeloxDev.Cli`. A library implements `ICliPlugin`, registers the services
its nodes need in `Configure`, and receives the running host in `Initialize`. A task worker discovers
implementations in the assemblies copied into the task's `source/lib/`, builds the workflow service root, and only
then deserializes the runtime snapshot.

The package targets **netstandard2.0 only** and references no VeloxDev package and no GUI framework.

```csharp
[CliPlugin("MyNodes", Version = "1.0.0", Requires = CliHostCapabilities.TaskMode)]
public sealed class MyNodesPlugin : ICliPlugin
{
    public string Name => "MyNodes";

    public void Configure(ICliServiceRegistry services)
        => services.Add(CliServiceScope.Application, typeof(IHelperLocator), new MyHelperLocator());

    public void Initialize(ICliHostContext host)
    {
        host.Logger.Write(CliLogLevel.Information, "plugin.ready", "helper locator registered");
    }

    public void Dispose() { }
}
```

## Contract metadata

`CliPluginAttribute` is read **before** the constructor runs:

| Member | Meaning |
|---|---|
| `Name` | Stable diagnostic name; also the target of `DependsOn`. |
| `Version` | Optional plugin version shown in host diagnostics. |
| `ProtocolVersion` | Contract version; defaults to `CliProtocol.Version`. A newer request is refused. |
| `Requires` | `CliHostCapabilities` the plugin needs; a missing flag refuses the plugin. |
| `Order` | Lower values initialize first within the same dependency level. |
| `DependsOn` | Names of plugins that must initialize first; missing names and cycles are startup errors. |

A plugin without the attribute is treated as a legacy plugin (protocol 0, no requirements, no ordering).

## Host context

`ICliHostContext` exposes:

- `Capabilities` — task mode, execution, commands, read-only, and the other reserved host flags.
- `Task` — `ICliTaskContext` in task mode; `null` in an in-process session.
- `StateDirectory` — a writable directory reserved for this plugin; `null` when the host has none.
- `Stopping` — cancelled when the host starts disposing.
- `Logger` — structured logging tagged with the plugin name.
- `Report(CliDiagnostic)` — records a diagnostic that `GetHostDiagnostics` shows next to the plugin.

`ArchivePath`, `Workspace`, `ExecutionEnabled`, `GetService` and `Log` remain.

## Task paths

`ICliTaskContext` exposes `TaskId`, `TaskDirectory`, `SourceDirectory`, `RuntimeDirectory`, `RunsDirectory`,
`CheckpointsDirectory`, `StateDirectory` and `Description`. `SourceDirectory` and `RuntimeDirectory` are read-only
inputs; host-owned run and checkpoint directories are not for plugin writes. Write plugin state under
`ICliHostContext.StateDirectory` (`<task>/state/<plugin>`).

## Services

`Add` keeps the one-registration rule; duplicate non-locator services are a startup error. `AddMany` is the
explicit collection registration: observers, validators and similar contracts resolve as an `IEnumerable<T>`.
`IHelperLocator` instances are composed by the CLI in both methods.

## Async lifecycle

`IAsyncCliPlugin` is the optional asynchronous lifecycle. The CLI prefers it over `Initialize` / `Dispose`; a
plugin implementing both should leave the synchronous members as no-ops. `InitializeAsync` receives the host's
stopping token. Implementations must not require a synchronization context.

Reference this package next to `VeloxDev.Core` in the node library; the CLI supplies the implementation.
