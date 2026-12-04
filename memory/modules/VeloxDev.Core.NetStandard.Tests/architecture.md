# VeloxDev.Core.NetStandard.Tests — 架构

> 代码：`Src/Test/Compatibility/VeloxDev.Core.NetStandard.Tests/`。不放进 `VeloxDev.slnx`。

---

## 一、是什么

在 net10 测试宿主里**实际加载 netstandard2.0 的 `VeloxDev.Core` 资产**，让 `#if NETSTANDARD2_0` 分支进入执行，而不是只被编译。其余 Core 测试项目从 ProjectReference 选中的都是 net8.0 资产。

## 二、怎么绑定

`VeloxDev.Core.NetStandard.Tests.csproj` 的 ProjectReference 带：

```xml
SetTargetFramework="TargetFramework=netstandard2.0"
```

项目启用 `EnableMSTestRunner` + `OutputType=Exe`，因此不在 `VeloxDev.slnx`：.NET 10 的根 `dotnet test` 会要求全仓 MTP opt-in。CI 在 `test.yml` 的 unit job 里按路径 `dotnet run`。

## 三、测试覆盖

| 文件 | 证明 |
|---|---|
| `NetStandardCoreTests.cs` | `TargetFrameworkAttribute` 是 `.NETStandard,Version=v2.0`；`VeloxCommand` 执行/Exited；netstandard 下没有 `CreateTaskOnlyWithValueTaskParameter`；ProbeGraph 编译；`ExecutionCheckpoint` JSON 往返；`Vector2` 没有 interpolator |
| `MSTestSettings.cs` | 串行/测试宿主设置 |

探针节点与 `ProbeGraph` 从 `VeloxDev.Core.Test/WorkflowSystem/CompilerEx/` 链接，不复制。
