# VeloxDev.Cli.Protocol

Contract for node libraries loaded by `VeloxDev.Cli`. A library implements `ICliPlugin`, registers the services
its nodes need in `Configure`, and receives the running host in `Initialize`. A task worker discovers
implementations in the assemblies copied into the task's `source/lib/`, builds the workflow service root, and only
then deserializes the runtime snapshot.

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

The contract references no VeloxDev package and no GUI framework. Reference it next to `VeloxDev.Core` in the node
library; the CLI supplies the implementation.
