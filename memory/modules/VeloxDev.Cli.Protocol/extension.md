# VeloxDev.Cli.Protocol — 扩展

> 这份回答「要给 CLI 加一个宿主服务 / 让一个节点库接入 CLI，动哪几处」。

## 一、节点库接入（官方做法）

1. 节点库加 `VeloxDev.Cli.Protocol` 引用（连同已有的 `VeloxDev.Core`）。
2. 写一个公共无参构造的 `ICliPlugin`，需要元数据时加 `[CliPlugin]`：

   ```csharp
   [CliPlugin("MyNodes", Version = "1.0.0", Requires = CliHostCapabilities.TaskMode)]
   public sealed class MyNodesPlugin : ICliPlugin
   {
       public string Name => "MyNodes";
       public void Configure(ICliServiceRegistry services)
           => services.Add(CliServiceScope.Application, typeof(IHelperLocator), new MyHelperLocator());
       public void Initialize(ICliHostContext host) { }
       public void Dispose() { }
   }
   ```

   初始化/释放需要等待时再实现 `IAsyncCliPlugin`；同步成员留空。

3. 用 `CreateTask` / `task create` 把程序集导入任务的 `source/lib/`，或让源 manifest 列出它。
4. 用 `GetHostDiagnostics` 核对：`plugins[].services` 有注册项，`nodes[].helper` 不是 `ContainerNodeHelper`。

## 二、看着能编译但错的捷径

| 捷径 | 实际后果 |
|---|---|
| 在模块初始化器里自行构建并绑定 workflow provider | 覆盖 CLI 的会话 provider，其他插件的注册丢失 |
| 在 `Configure` 里解析服务 | 容器尚未构建，`GetService` 返回 null |
| 用工厂注册 `IHelperLocator` | CLI 需要在配置期合成 locator，只接受实例 |
| 两个插件注册同一个非 locator 服务 | `CliServiceRegistry` 抛错；不要指望 last-wins |
| 对同一类型混用 `Add` 与 `AddMany` | 注册期抛错；集合服务从第一次注册起就只用 `AddMany` |
| 声明 `ProtocolVersion` 高于 `CliProtocol.Version` | 实例化前被拒绝；`ProtocolVersion` 写当前契约版本 |
| `Requires` 写了宿主没有的 capability | 实例化前被拒绝；`Capabilities` 是运行事实，不是愿望 |
| 两个插件同名，或 `DependsOn` 指向未加载/成环 | 启动错误；名字是依赖图的键 |
| 实现 `IAsyncCliPlugin` 还依赖同步 `Initialize` / `Dispose` | 同步成员不会被调用 |
| 把插件状态写进 `source/` 或 `runtime/` | 前者改变 `source/` 的内容，后者随快照删除；只写 `StateDirectory` |
| 在 worker 运行后直接改 `source/lib` | worker 只加载 `runtime/<openId>/` 快照；关闭后重新导入才生效 |
| 在 router 侧期望看到 worker 的未保存编辑 | 编辑只改 worker 的内存图；`SaveArchive`（或 `CloseTask(save: true)`）才写回 `source/workflow.vxwf` |

## 三、加一个服务作用域

1. `CliServiceScope` 加枚举值；
2. `CliServiceRegistry.Builder` 的 `switch` 加映射到 `WorkflowServiceConfiguration` 的对应 builder；
3. 本文件与 `ICliServiceRegistry` 文档同步；
4. 测试至少覆盖「注册后能解析」与「重复注册报错」。

不需要改 Core：作用域映射只在 CLI 侧。

## 四、联动清单

| 位置 | 为什么 |
|---|---|
| `WorkflowSession.Create` | 插件 provider 与 `Initialize` 在反序列化之前；树反序列化后 `tree.Services(services)` 绑定 |
| `WorkflowSession.DisposeAsync` | 插件与会话同生命周期；`StateDirectory` 与 `Capabilities` 在 `Create` 里传入插件宿主 |
| `TaskWorkerHost` | 每个任务 worker 在反序列化前建 root；插件实例每任务一份，`ICliTaskContext` 传入 |
| `PluginLoader.CheckVersionsUnsafe` | `VeloxDev.Cli.Protocol` 版本漂移要说出来 |
| `CliPluginHost.BuildDescriptors` / `OrderDescriptors` | 协议门、能力门、名字去重与依赖排序都在这两处 |
| `CliPluginHost.InitializeAll` / `Dispose` | 同步/异步只走一条；`Stopping` 在 Dispose 时取消 |
| `ArchiveInfo` / `GetCapabilities` / `GetHostDiagnostics` | 插件元数据、能力、诊断与 helper 的可观测面 |
