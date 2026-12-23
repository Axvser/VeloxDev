# Plugins inside a task worker

Namespace `VeloxDev.Cli.Protocol`; the package targets `netstandard2.0` only and references no VeloxDev
package or GUI framework. A node library implements `ICliPlugin` to contribute host services before the
workflow tree is deserialized. The CLI discovers concrete implementations with a public parameterless
constructor in the imported assemblies, creates one instance per worker session, calls `Configure` before
building the workflow service root, then calls `Initialize`, and only then deserializes the archive.

The library references `VeloxDev.Core` (its NuGet package brings `VeloxDev.Core.Generator`) and
`VeloxDev.Cli.Protocol`; see [terminal.md](terminal.md#component-library).

## Example

```csharp
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Cli.Protocol;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;

[WorkflowBuilder.Node]                         // non-generic: the container-aware helper asks the locator
[DefaultSize(160, 80)]
public partial class MyNode
{
    public MyNode() => InitializeWorkflow();

    [VeloxProperty] public partial SlotDefaultViewModel InputSlot { get; set; }
    [VeloxProperty] public partial SlotDefaultViewModel OutputSlot { get; set; }
}

public sealed class MyNodeHelper : NodeHelper<MyNode>
{
    public override Task<object?> ReceiveAsync(ITaskContext context, CancellationToken ct)
        => Task.FromResult<object?>(context.Input.Value);
}

public sealed class MyHelperLocator : IHelperLocator
{
    public ITreeHelper? LocateTree(ITreeComponent tree) => null;

    public INodeHelper? LocateNode(INodeComponent node)
        => node is MyNode ? new MyNodeHelper() : null;

    public ISlotHelper? LocateSlot(ISlotComponent slot) => null;

    public ILinkHelper? LocateLink(ILinkComponent link) => null;
}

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

`CliPluginAttribute(string name)` declares `Name`, `Version`, `ProtocolVersion` (default
`CliProtocol.Version`, currently `1`), `Requires` (`CliHostCapabilities` flags), `Order` (lower first) and
`DependsOn` (plugin names). Before calling the constructor the CLI refuses a plugin whose `ProtocolVersion`
is newer than `CliProtocol.Version`, whose `Requires` flags the host does not provide, or whose name
duplicates another plugin's. `DependsOn` missing names and cycles are startup errors; a dependency
initializes first. A plugin without the attribute is legacy: protocol 0, no requirements, no ordering.

A task worker provides `TaskMode`; it adds `Execution` with `--allow-execution`, `Commands` with
`--allow-command`, and `ReadOnly` with `--read-only`. The enum also defines `Http`, `Metrics`, `Sandbox` and
`PackageRestore`, which this host does not set in a session.

## Host context

`ICliHostContext` exposes:

- `ArchivePath` — the loaded archive (the runtime snapshot in task mode).
- `Workspace` — the path sandbox; in task mode this is the task directory.
- `ExecutionEnabled` — whether node execution tools are exposed.
- `Capabilities` — the `CliHostCapabilities` flags listed above.
- `Task` — `ICliTaskContext` in task mode; `null` in-process.
- `StateDirectory` — writable per-plugin directory (`<task>/state/<plugin>`); `null` when the host has no
  per-plugin state root; the directory exists when the value is non-null.
- `Stopping` — cancelled when the host starts disposing.
- `Logger` — `ICliLogger.Write(CliLogLevel level, string eventName, string message,
  IReadOnlyDictionary<string, object?>? fields = null)`, tagged with the plugin name.
- `GetService(Type)` — resolves a service from the attached workflow root, or `null`.
- `Log(string)` — writes one information line under event `plugin.log`.
- `Report(CliDiagnostic)` — records a diagnostic surfaced by `GetHostDiagnostics`; `CliDiagnostic` takes
  `(string code, CliDiagnosticSeverity severity, string message, IReadOnlyDictionary<string, object?>? data = null)`.

`ICliTaskContext` exposes `TaskId`, `TaskDirectory`, `SourceDirectory`, `RuntimeDirectory`,
`RunsDirectory`, `CheckpointsDirectory`, `StateDirectory` and `Description`. Write plugin state only under
`ICliHostContext.StateDirectory`. `SourceDirectory` and `RuntimeDirectory` are read-only inputs; the
host-owned `RunsDirectory` and `CheckpointsDirectory` are not plugin output.

## Services

`CliServiceScope` values are `Application`, `Graph`, `Runtime` and `Compile`; `CliServiceLifetime` values
are `Singleton`, `Scoped` and `Transient`.

- `Add(scope, serviceType, instance)` and `Add(scope, lifetime, serviceType, Func<object> factory)` register
  one service. A second registration of the same service type from any plugin is a startup error naming both
  plugins; mixing `Add` and `AddMany` for one type is also an error.
- `AddMany(scope, serviceType, instance)` and `AddMany(scope, lifetime, serviceType, Func<object> factory)`
  register a collection service resolved as `IEnumerable<T>` (observers, validators, ...). Open generics
  are rejected.
- `IHelperLocator` is the exception to the single-registration rule: register it as an instance with `Add`
  or `AddMany`; the CLI composes every plugin's locator in registration order and the first non-null answer
  wins. The factory overloads reject `IHelperLocator`.
- `Configure` must not resolve services; the container does not exist yet. `Initialize` runs after the root
  is attached, so `host.GetService` resolves there.

## Async lifecycle

Implement `IAsyncCliPlugin` in addition to `ICliPlugin` when initialization or disposal needs to await:

```csharp
public interface IAsyncCliPlugin
{
    Task InitializeAsync(ICliHostContext host, CancellationToken cancellationToken);
    Task DisposeAsync();
}
```

When a plugin implements it, the CLI prefers the async members and does not call the synchronous
`Initialize` / `Dispose`; leave those as no-ops. `InitializeAsync` receives the host's `Stopping` token
(not cancelled while the call runs) and must not require a synchronization context.

## What the worker does

- Opens the task directory, takes `.lock`, and copies `source/` to `runtime/<openId>/`.
- Discovers and constructs the plugins, calls `Configure`, builds the workflow service root, attaches it to
  the tree, calls the lifecycle, then deserializes the runtime archive.
- A node, tree, slot or link declared with the non-generic `[WorkflowBuilder.Node]` / `Tree` / `Slot` /
  `Link` attribute (or a default view model) starts with the container-aware helper; that helper asks
  `IHelperLocator` for a replacement and installs it. A generic `[WorkflowBuilder.Node<THelper>]` installs
  `THelper` directly and never consults the locator.
- Multiple plugins' locators compose in registration order; other duplicate services are an error naming
  both plugins. An exception in `Initialize` is recorded as a warning; an exception in `Configure` fails
  worker startup.

`GetHostDiagnostics(taskId)` reports each discovered plugin (name, type, assembly, version, protocol version,
requires, order, depends-on, initialized flag, registered services, diagnostics, warnings), the attached
service root, the trust policy, and every node's helper type. A node that behaves as a no-op because no
specialized helper was located shows its container-aware helper there.

## Trust

The router verifies each imported assembly with `--plugin-allowlist` and/or `--plugin-signer` **before**
copying it into `source/`. The worker loads only the hash-pinned runtime snapshot. A task manifest is not a
trust root.

- `--plugin-allowlist <path>` — the path must be inside the workspace. The file has one SHA-256 entry per
  line: a 64-hex hash optionally followed by a label or file name; blank lines and `#` comments are skipped;
  `sha256sum lib/*.dll` and `Get-FileHash -Algorithm SHA256 lib\*.dll` output are both accepted; a malformed
  line is an error naming the line number.
- `--plugin-signer <thumbprint>` — repeatable; accepts a 40-hex (SHA-1) or 64-hex (SHA-256) certificate
  thumbprint; colons, hyphens and spaces are ignored. Verification uses Authenticode and is Windows-only;
  Linux and macOS refuse the option, so use the SHA-256 allowlist there.
- When both are configured, both checks apply.
- `--strict-plugin-versions` refuses a plugin whose VeloxDev.Core / Extensions / Protocol reference has a
  different major version from the host; without it the default load context unifies by simple name and
  reports a warning in diagnostics.
- Docker mode strips host allowlist/signer paths from the container command; verification still happens in
  the router before the copy.
- Plugins are not unloaded while the worker lives. Closing the task kills the worker; the next open starts a
  new process and a new plugin instance.
