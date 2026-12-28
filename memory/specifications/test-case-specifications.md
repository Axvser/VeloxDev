# 测试用例记忆规范

> 适用范围：`Src/Test/` 下的测试代码，以及 `memory/modules/` 下测试模块的记忆。
> 触发：新增、修改、改名或删除测试用例之前；修改 `Src/Test/` 之前；读写测试模块记忆之前；按条件查询测试之前。

---

## 一、位置与分类

所有测试代码位于 `Src/Test/`，按两类组织：

| 目录 | 放什么 |
| --- | --- |
| `Src/Test/Functional/` | 功能测试：单元、无头、兼容、端到端验收与测试夹具 |
| `Src/Test/Performance/` | 性能测试：基准、压力与长稳 |

新增测试项目归入对应子目录，不直接放在 `Src/Test/` 根下。`Directory.Build.props`、`TestPaths.cs` 与 `README.md` 留在根目录供两类共用。

## 二、测试模块记忆：只写测试用例表

测试模块指代码位于 `Src/Test/` 下的模块（模块名取测试项目名，或 `Src/Test/<类别>/` 下的目录名）。它在 `memory/modules/<模块名>/` 下只放一份 `test-cases.md`，不写 `architecture.md`、`extension.md`、`pitfalls.md`。

`test-cases.md` 只包含测试用例表，列固定为五项：

| 测试类别 | 场景描述 | 符号 | 输入 | 预期 |
| --- | --- | --- | --- | --- |

- **测试类别**：必须是 §三 的标准类别之一。
- **场景描述**：一句话说明被测场景（前置状态 + 动作）。
- **符号**：测试方法名（函数名），不带括号、命名空间与类名；同名方法跨项目重复时写 `类名.方法名`。`DevTools/find_test.py` 用它在 `Src/Test/` 中定位。
- **输入**：测试输入数据或参数，可空；无输入写 `—`。
- **预期**：可观察的预期结果；不写「测试通过」。

## 三、标准测试类别

| 类别 | 判据 |
| --- | --- |
| 基础功能 | 正常路径、主流程成功 |
| 备选流程 | 可选路径、备用分支、降级路径 |
| 分支覆盖 | 条件判定、状态分支、规则组合 |
| 状态同步 | 模型、视图、缓存、索引、事件与持久化之间的一致性 |
| 边界条件 | 空值、极值、上下限、截断、非有限数 |
| 异常处理 | 非法输入、异常、失败、取消、超时 |
| 并发竞态 | 多线程、并发调用、重入、竞争 |
| 兼容性 | 目标框架、平台、序列化格式与协议兼容 |
| 性能预算 | 延迟、吞吐、分配量与 GC 预算 |
| 压力长稳 | 大规模、压力、长稳、故障注入 |
| 安全权限 | 权限、信任、隔离、路径逃逸、凭据 |
| 集成验证 | 跨模块、端到端、真实窗口或真实工具链 |

## 四、查询

```bash
python3.11 DevTools/find_test.py --category 基础功能
python3.11 DevTools/find_test.py --symbol ArrangeLayout_AppliesTheRegisteredSolution
python3.11 DevTools/find_test.py --category 异常处理 --symbol Throws
python3.11 DevTools/find_test.py --module VeloxDev.Core.Test --category 状态同步
python3.11 DevTools/find_test.py --check
```

输出每行一个匹配：`路径:行号  类名.方法名  [测试类别]  场景描述`。`--category`、`--symbol`、`--module`、`--project`、`--scenario`、`--input` 可组合；`--json` 输出结构化结果；`--check` 校验所有 `test-cases.md` 的类别属于标准集合且符号能在 `Src/Test/` 中定位。
