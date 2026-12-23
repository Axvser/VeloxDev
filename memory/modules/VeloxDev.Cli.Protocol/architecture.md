# VeloxDev.Cli.Protocol — 架构

> 代码：`Src/Cli/VeloxDev.Cli.Protocol/`。一个只含契约的包，不引用 `VeloxDev.Core`、`VeloxDev.Cli` 或任何 GUI 框架；TFM 只有 `netstandard2.0`。

## 一、它是什么

节点库 DLL 与 CLI 之间的宿主服务契约。节点库实现 `ICliPlugin`：

1. `Configure(ICliServiceRegistry)`：在服务容器构建前注册；
2. `Initialize(ICliHostContext)`：在插件 root 构建之后、树反序列化之前调用；
3. `Dispose()`：会话销毁时释放。

`[CliPlugin]` 在实例化之前提供 `Name` / `Version` / `ProtocolVersion` / `Requires` / `Order` / `DependsOn`；`IAsyncCliPlugin` 是可选异步生命周期，宿主优先于同步成员。`CliHostCapabilities`、`ICliTaskContext`、`ICliLogger`、`CliDiagnostic` 与 `ICliServiceRegistry.AddMany` 是其余契约面。

CLI 侧的实现是 `Src/Cli/VeloxDev.Cli/CliPluginHost.cs`；本包只定义契约类型（接口、`CliPluginAttribute`、枚举、`CliDiagnostic`、`CliProtocol`），不认识 `IWorkflowServiceRoot`、`IServiceProvider` 或 `WorkflowServiceConfiguration`。

## 二、依赖方向

```text
节点库 DLL ──► VeloxDev.Cli.Protocol
CLI        ──► VeloxDev.Cli.Protocol
节点库 DLL ──► VeloxDev.Core（节点类型自身需要）
VeloxDev.Core ──► 不引用本包
```

`ICliServiceRegistry` 只收 `Type` + `object`，因此本包不需要引用 Core；插件自己把 `typeof(IHelperLocator)` 与实例传进来。

## 三、不变量

1. **一类型一实例，每会话一份。** CLI 只认公共无参构造函数；`Configure`/实例化失败是启动错误，`Initialize` 失败记 warning 并保留服务注册。
2. **顺序不可换。** `Configure` → 建插件 provider → `Initialize` → 反序列化 → `tree.Services(provider)`。节点构造函数在反序列化时解析 locator；晚于 provider 构建的注册等于没注册。
3. **locator 合成，非 locator 服务只允许一个注册。** `IHelperLocator` 的多次实例注册由 CLI 合成；其他服务类型的 `Add` 重复即报错（集合服务用 `AddMany`，见 9）。
4. **只发现任务导入的程序集。** worker 扫描 `PluginLoader.LoadedAssemblies`；程序集由任务导入时复制到 `source/lib/`，worker 只加载 runtime 快照。
5. **`ICliHostContext` 不暴露安全策略。** 工具白名单、workspace、执行开关仍由 CLI 决定；插件只拿 `ArchivePath` / `Workspace` / `ExecutionEnabled` / `Capabilities` / `Task` / `StateDirectory` / `Stopping` / `Logger` / `GetService` / `Log` / `Report`。
6. **协议门在实例化之前。** `CliPluginAttribute.ProtocolVersion` 高于 `CliProtocol.Version` 直接拒绝；`Requires` 的任一 capability 不在宿主集合里也拒绝。
7. **插件名互不相同，依赖先于依赖者。** `DependsOn` 缺失或成环是启动错误；同一层按 `Order` 再按名字排序。
8. **同步/异步只走一条。** 实现了 `IAsyncCliPlugin` 的插件只调用 `InitializeAsync` / `DisposeAsync`；同步 `Initialize` / `Dispose` 不参与生命周期。
9. **`Add` 一类型一注册，`AddMany` 才是集合。** 两种模式混用时注册失败；`IHelperLocator` 只接受实例，同样由 CLI 合成。
10. **状态只写 `StateDirectory`。** 任务模式下它是 `<task>/state/<plugin>`；`source/` 与 `runtime/` 是只读输入。

## 四、入口

| 想改 | 先打开 |
|---|---|
| 契约本身 / 生命周期 | `ICliPlugin.cs`、`IAsyncCliPlugin.cs`、`ICliHostContext.cs` |
| 协议版本 / 元数据 / 能力 | `CliProtocol.cs`、`CliPluginAttribute.cs`、`CliHostCapabilities.cs` |
| 任务上下文 / 日志 / 诊断 | `ICliTaskContext.cs`、`ICliLogger.cs`、`CliDiagnostic.cs` |
| 服务作用域 / 生命周期枚举 | `CliServiceScope.cs`、`CliServiceLifetime.cs`、`ICliServiceRegistry.cs` |
| CLI 的发现、root 构建、合成 locator | `Src/Cli/VeloxDev.Cli/CliPluginHost.cs`、`CliServiceRegistry.cs`、`CliCompositeHelperLocator.cs` |
| 诊断输出 | `WorkflowSession.DescribeHost`、`ArchiveTools.GetHostDiagnostics` |
