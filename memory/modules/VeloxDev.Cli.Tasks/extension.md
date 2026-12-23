# VeloxDev.Cli.Tasks — 扩展

## 加一个元数据字段

1. `TaskMetadata` 加属性；不确定是否兼容旧目录时提升 `CurrentSchema`；
2. `TaskStore.ValidateMetadata` 校验（路径字段必须走 `TaskPaths.ResolveInside`）；
3. `TaskDirectory.Read/Write` 自动复用校验；
4. `TaskImporter` 与任务管理工具同步写入；
5. 读写测试补一条合法值与一条拒绝值。

**错的做法**：把 live worker 状态（dirty、pid、lastError）写进 `.task.json`。它会让每次状态变化都变成元数据写冲突；live 状态在 `TaskRegistry`。

## 加一个任务操作

1. 只读写任务目录的操作放 `TaskStore`；需要「先证明无 writer」的操作先 `Acquire`；
2. 删除/移动前释放自己的 `.lock`：`TaskStore.Delete` 的形状就是 `Acquire` → `Dispose` → 删除/移动（Windows 不允许删除本进程仍持有的 `.lock`）；
3. 任务管理 MCP 工具放 `TaskAdminTools`，终端等价放 `TaskCli`；
4. 两者共用同一 `TaskStore`/`TaskImporter`，不要各写一份。

## 加一个导入来源

1. `TaskImportRequest.SourceRoots` 必须包含所有允许的源根；
2. `ValidateSource` 拒绝链接、超大文件（`MaxResourceBytes`）与根外路径；
3. 复制到 `source/` 后计算哈希，生成 manifest 时使用 `lib/` 相对路径；
4. 程序集信任在复制前由 CLI 的 `PluginTrustPolicy` 完成，本模块不读 allowlist。

**错的做法**：直接从源目录加载/`Assembly.LoadFrom`。任务隔离依赖 `source/` 只是字节副本，worker 只加载 `runtime/`。

## 加一个快照规则

`TaskImporter.CreateSnapshot` 复制 `source/` 到 `runtime/<openId>/`，逐项核对哈希；遇到链接直接失败。清理只删 `runtime/` 下除当前 `openId` 外的目录，启动时再清理。
