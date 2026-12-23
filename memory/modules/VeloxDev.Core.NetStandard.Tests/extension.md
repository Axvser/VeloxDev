# VeloxDev.Core.NetStandard.Tests — 扩展

> 加一条指定 TFM 的 Core 行为断言时读；同目录的 net5 / netcoreapp3.0 套件共用这套规矩，net461 是独立控制台 runner（只复用 `Shared/TimingFallbackProbe.cs`）。

---

## 一、加测试

1. 在对应项目的共享矩阵 `Shared/CoreTfmSmokeTests.cs` 或项目自己的测试类加 `[TestMethod]`；公开方法写英语 `/// <summary>`。
2. 断言先确认 `typeof(<Core type>).Assembly` 的 `TargetFrameworkAttribute` 仍是 `NETStandard v2.0`，再验行为。
3. 只测在 netstandard 与 net10 下实现不同的路径；完全同源的普通行为留在 Core.Test，不要复制。

## 二、官方做法 vs 捷径

| 场景 | 官方做法 | 看着能过、但错的捷径 |
|---|---|---|
| 绑定资产 | `ProjectReference` 加 `SetTargetFramework="TargetFramework=<tfm>"`（netstandard2.0 / net5.0 / netcoreapp3.0） | 普通 ProjectReference：net10 测试会绑 net10.0，断言全在 net10 上跑 |
| net461 | 独立 net461 控制台 runner，在 .NET Framework 4.8 上运行 | 试图让 net10 宿主加载 net461 资产：CLR 不允许 |
| 运行 | 按路径 `dotnet run --project ...`；net461 只在 Windows | 加进 `VeloxDev.slnx`：MTP 项目会让根 `dotnet test` 失去 VSTest / 要求全仓 opt-in |
| 平台裁剪 | 用反射断言成员不存在（如 ValueTask 工厂、Vector2 interpolator） | 只断言现有 API 能跑：证明不了裁剪分支 |
| 覆盖范围 | netstandard2.0 行为；net461 的 polyfill 另算 | 把 netstandard 结果当成 net461 已测 |

## 三、联动

- 新增 Core 的 `#if NETSTANDARD2_0` 分支时，先在这里补一条行为断言，再改实现。
- CI 入口在 `.github/workflows/test.yml` 的 `NetStandard Core behavior tests` / `Net5 Core behavior tests` / `NetCoreApp3.0 Core behavior tests` 与 Windows-only `Core net461 smoke`。
