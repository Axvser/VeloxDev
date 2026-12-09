# VeloxDev.Cli.Protocol — 扩展

> 这份回答「要给 CLI 加一个宿主服务 / 让一个节点库接入 CLI，动哪几处」。

## 一、节点库接入（官方做法）

1. 节点库加 `VeloxDev.Cli.Protocol` 引用（连同已有的 `VeloxDev.Core`）。
2. 写一个公共无参构造的 `ICliPlugin`：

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

3. 用 `CreateTask` / `task create` 把程序集导入任务的 `source/lib/`，或让源 manifest 列出它。
4. 用 `GetHostDiagnostics` 核对：`plugins[].services` 有注册项，`nodes[].helper` 不是 `ContainerNodeHelper`。

## 二、看着能编译但错的捷径

| 捷径 | 实际后果 |
|---|---|
| 在模块初始化器里自行构建并绑定 workflow provider | 覆盖 CLI 的会话 provider，其他插件的注册丢失 |
| 在 `Configure` 里解析服务 | 容器尚未构建，`GetService` 返回 null |
| 用工厂注册 `IHelperLocator` | CLI 需要在配置期合成 locator，只接受实例 |
| 两个插件注册同一个非 locator 服务 | `CliServiceRegistry` 抛错；不要指望 last-wins |
| 在 worker 运行后直接改 `source/lib` | worker 只加载 `runtime/<openId>/` 快照；关闭后重新导入才生效 |
| 在 worker 节点级执行后期望活树更新 | worker 用独立 `nodeSession`，结果只有 `stateFile` |

## 三、加一个服务作用域

1. `CliServiceScope` 加枚举值；
2. `CliServiceRegistry.Builder` 的 `switch` 加映射到 `WorkflowServiceConfiguration` 的对应 builder；
3. `extension.md` 的表格与 `ICliServiceRegistry` 文档同步；
4. 测试至少覆盖「注册后能解析」与「重复注册报错」。

不需要改 Core：作用域映射只在 CLI 侧。

## 四、联动清单

| 位置 | 为什么 |
|---|---|
| `WorkflowSession.Create` | root 必须在反序列化之前 attach |
| `WorkflowSession.DisposeAsync` | 插件与会话同生命周期 |
| `TaskWorkerHost` | 每个任务 worker 在反序列化前建 root；插件实例每任务一份 |
| `PluginLoader.CheckVersionsUnsafe` | `VeloxDev.Cli.Protocol` 版本漂移要说出来 |
| `ArchiveInfo` / `GetCapabilities` / `GetHostDiagnostics` | 插件与 helper 的可观测面 |
