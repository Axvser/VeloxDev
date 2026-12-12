# Plugins inside a task worker

A node library implements `ICliPlugin` to register host services before the workflow tree is deserialized. The
worker creates one plugin instance per task session. `VeloxDev.Cli.Protocol` 15 targets netstandard2.0 only.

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

## Metadata is checked before construction

`CliPluginAttribute` declares `ProtocolVersion`, `Requires`, `Order` and `DependsOn`. The CLI refuses a plugin
whose `ProtocolVersion` is newer than `CliProtocol.Version`, or whose `Requires` flag the host does not provide,
before it calls the constructor. `DependsOn` names other plugins; missing names and cycles are startup errors,
and a dependency initializes first. A plugin without the attribute is legacy: protocol 0, no requirements.

## Host context

- `Capabilities` — `TaskMode`, `Execution`, `Commands`, `ReadOnly`, plus reserved host flags.
- `Task` — `ICliTaskContext` in task mode; `null` in-process.
- `StateDirectory` — writable per-plugin directory (`<task>/state/<plugin>`); `null` when absent.
- `Stopping` — cancelled when the host starts disposing.
- `Logger` — structured logging tagged with the plugin name.
- `Report(CliDiagnostic)` — surfaces a degraded state through `GetHostDiagnostics`.

Write state only under `StateDirectory`. `ICliTaskContext.SourceDirectory` and `RuntimeDirectory` are read-only
inputs; host-owned `RunsDirectory` and `CheckpointsDirectory` are not plugin output.

## Services

`Add` keeps one registration per service type; duplicates are a startup error naming both plugins. `AddMany`
registers a collection resolved as `IEnumerable<T>` (observers, validators). `IHelperLocator` instances are
composed by the CLI in both methods.

## Async lifecycle

Implement `IAsyncCliPlugin` in addition to `ICliPlugin` when initialization or disposal needs to await. The CLI
prefers the async members and does not call the synchronous `Initialize` / `Dispose`; leave them as no-ops.
`InitializeAsync` receives the host's `Stopping` token and must not require a synchronization context.

## What the worker does

- Opens the task directory, takes `.lock`, copies `source/` to `runtime/<openId>/`.
- Creates the plugin instance, calls `Configure`, attaches the workflow service root, calls the lifecycle, then
  deserializes the runtime archive.
- A node with `[WorkflowBuilder.Node<THelper>]` receives the locator-provided helper at construction.
- Multiple plugins' `IHelperLocator`s are composed; other duplicate services are an error naming both plugins.

## Trust

The router verifies each imported assembly with `--plugin-allowlist` and/or `--plugin-signer` **before** copying it
into `source/`. The worker loads only the hash-pinned runtime snapshot. A task manifest is not a trust root.

`--plugin-signer` uses Authenticode and is Windows-only; on Linux/macOS use the SHA-256 allowlist. Docker mode
does not pass host allowlist/signer paths into the container; verification still happens in the router.

Plugins are not unloaded while the worker lives. Closing the task kills the worker; the next open starts a new
process and a new plugin instance.
