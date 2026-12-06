# Node-library plugins

A component library whose nodes rely on host-provided helpers or services implements `ICliPlugin` from
`VeloxDev.Cli.Protocol`. The CLI discovers it in the assemblies named by the manifest or `--assembly`, creates one
instance per session through a public parameterless constructor, and drives the lifecycle below.

```powershell
dotnet add package VeloxDev.Cli.Protocol
```

```csharp
using VeloxDev.Cli.Protocol;
```

The package targets `netstandard2.0` and `net8.0`, so it fits a `net8.0` node library, and the contract references
no VeloxDev package or GUI framework. It is versioned with the CLI; a plugin built against another Protocol version
is reported in `ArchiveInfo.compatibility.mismatches[]` like the Core references.

⚙ **`IHelperLocator` is in `VeloxDev.WorkflowSystem` (`VeloxDev.Core`), not in the Protocol package.** It has four
methods — `ITreeHelper? LocateTree(ITreeComponent)`, `INodeHelper? LocateNode(INodeComponent)`,
`ISlotHelper? LocateSlot(ISlotComponent)`, `ILinkHelper? LocateLink(ILinkComponent)` — and returning `null` falls
back to the default helper. Reference `VeloxDev.Core` beside the Protocol package to implement one.

## The contract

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

`Configure` runs before the workflow service container is built, so it may only register. `Initialize` runs after
the root is attached and before the tree is deserialized; it may resolve services from
`ICliHostContext.GetService` or the library's own `WorkflowServices.Root`.

## What can be registered

| Scope | Use |
|---|---|
| `Application` | Helper locators, graph bindings and process-wide configuration. |
| `Graph` | Graph-owned helpers and node/slot/link behaviours. |
| `Runtime` | Observers, retry policies, error sinks, gates and compensation. |
| `Compile` | Compile-time validators and context configurators. |

Register an existing instance with `Add(scope, type, instance)`, or a factory with
`Add(scope, lifetime, type, factory)`. Service types are plain `Type` values; the contract does not reference
VeloxDev Core or any GUI framework.

## Rules that decide success

⚙ **The plugin root exists before the tree.** A non-generic `[WorkflowBuilder.Node]` generates
`ContainerNodeHelper`, which resolves `IHelperLocator` when it is installed. Registering the locator before
deserialization is what makes that node run its real helper instead of returning `null`.

⚙ **Every plugin's locator is composed.** The CLI builds one `IHelperLocator` that asks each registered locator in
order. Two node libraries therefore do not overwrite each other. Register other service types once; a duplicate is
a startup error that names both plugins.

⚙ **Do not attach `WorkflowServices` yourself.** The CLI owns the root and its lifetime. A plugin that calls
`WorkflowServices.Attach` can replace another plugin's registrations.

⚙ **Startup only.** A plugin discovered through `LoadAssemblies` after the root is built is reported as requiring a
restart; the live root is not rebuilt. List service-providing plugin assemblies in the manifest or pass
`--assembly` at launch.

⚙ **The same plugin runs in the worker.** Isolated runs and node-level worker operations load the same assemblies
and drive the same lifecycle in the child process. A plugin that resolves a service in the server must also be
able to resolve it there.

⚙ **Inspect the wiring.** `GetHostDiagnostics` lists the plugins, their services, and each node's helper type. If a
node executes as a no-op, this is the first place to look.

⚙ **Loading the DLL is code execution.** Module initializers and `ICliPlugin` constructors run before the graph is
read. Treat the archive and its assemblies as executable input.
