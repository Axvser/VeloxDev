# VeloxDev.Cli.Tasks — 架构

> 代码：`Src/Cli/VeloxDev.Cli.Tasks/`。任务目录格式与文件操作，不含 MCP、图模型或沙箱。

## 一、它解决什么

把「一个 workspace 下多个自描述任务」落到磁盘：

```text
<workspace>/tasks/<uuid>/
  .task.json      TaskMetadata
  .lock           写者独占
  source/         workflow.vxwf、workflow.vxwf.manifest.json、lib/
  runtime/        worker 快照（runtime/<openId>/）
  runs/           CSV 与 worker 日志
  checkpoints/    checkpoint 文件
  state/          插件状态（state/<plugin>/）
```

`tasks/` 下另有 `.create.lock`（创建与 requestId 查找）与 `.trash/`（软删除）。没有根注册表；`TaskStore.List` 扫描直接子目录里的 `.task.json`，坏目录只报告并跳过。

## 二、类型

| 类型 | 职责 |
|---|---|
| `TaskId` | UUIDv7 生成/校验；小写、路径安全。 |
| `TaskMetadata` / `TaskJson` | 持久字段与 JSON 选项；`TaskPackage` / `TaskResources`；可选 `Owner`（null 时不写入 `.task.json`）。`TaskSummary` 带 `Owner` 供列表过滤。 |
| `TaskLayout` | 固定目录/文件名与相对路径常量。 |
| `TaskPaths` | 相对路径解析、真实路径前缀检查、链接拒绝。 |
| `AtomicFile` | 同目录临时文件 + 刷盘 + `File.Move(overwrite: true)`。 |
| `TaskLock` | `FileShare.None` 跨进程租约；进程退出由内核释放。 |
| `TaskStore` | 创建/扫描/读取/更新/删除；`requestId` 去重；目录定位。 |
| `TaskDirectory` | 直接按任务目录访问（worker 用），读写都复用 `TaskStore.ValidateMetadata`。 |
| `TaskImporter` | 复制归档/清单/程序集、生成 manifest、哈希、建立/清理 runtime 快照。 |

## 三、不变量

1. 目录名 = `.task.json.id`；不匹配即损坏。
2. 所有元数据路径相对任务目录，读取时重新校验；不得逃逸或指向链接。
3. 创建先 `Directory.CreateDirectory` 占目录；UUIDv7 碰撞重试（最多 16 次）。
4. `.task.json` 原子写；扫描只读，不加锁。
5. 写者必须持 `.lock`；删除/移动前必须先释放自己的锁（`TaskStore.Delete` 先 `Acquire` 再立刻 `Dispose`）。
6. `source/` 不加载；`TaskImporter.CreateSnapshot` 复制并核对 `metadata.Hashes`。
7. 任务 manifest 生成时省略 `null` 根类型；`rootType: null` 会让读取器拒绝。
8. `owner` 是可选字段，最长 256 字符；`TaskStore.CreateOrGet(..., owner:)` 记录创建主体，`Update`/`TaskImporter.Import` 用 `with` 保留原值。

## 四、入口

| 要改 | 先打开 |
|---|---|
| 目录布局/字段 | `TaskLayout.cs`、`TaskMetadata.cs` |
| 创建/扫描/删除 | `TaskStore.cs` |
| 导入/快照/哈希 | `TaskImporter.cs` |
| worker 直接访问 | `TaskDirectory.cs` |
