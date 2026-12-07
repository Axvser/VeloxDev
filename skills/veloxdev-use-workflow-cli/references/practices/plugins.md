# Plugins inside a task worker

`ICliPlugin` is unchanged: a node library implements it to register host services before the workflow tree is
deserialized. The worker creates one plugin instance per task session.

```csharp
public sealed class MyNodesPlugin : ICliPlugin
{
    public string Name => "MyNodes";

    public void Configure(ICliServiceRegistry services)
        => services.Add(CliServiceScope.Application, typeof(IHelperLocator), new MyHelperLocator());

    public void Initialize(ICliHostContext host) { }

    public void Dispose() { }
}
```

## What the worker does

- Opens the task directory, takes `.lock`, copies `source/` to `runtime/<openId>/`.
- Creates the plugin instance, calls `Configure`, attaches the workflow service root, calls `Initialize`, then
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
