# 本地临时目录登记与清理规范

> 触发：需要创建本地临时目录之前；提交前；推送前；需要清理本机缓存时。

## 目录不是写死的

仓库不规定 `.scratch`、`artifacts` 这类固定名字。任何本地临时目录都通过 `DevTools/coord.py` 的 `temp` 设施登记：

```powershell
python3.11 DevTools/coord.py temp add --path .scratch --note "agent logs and probes"
python3.11 DevTools/coord.py temp list
python3.11 DevTools/coord.py temp check
python3.11 DevTools/coord.py temp clean --path .scratch
python3.11 DevTools/coord.py temp clean --all
python3.11 DevTools/coord.py temp remove --path .scratch
```

- `add`：登记并创建目录；必须已被 `.gitignore` 忽略，否则拒绝；
- `list`：查询本机登记了哪些目录、是否存在、是否已忽略；
- `check`：检查所有登记目录的忽略状态；未忽略或路径缺失时退出非零；
- `clean`：删除登记目录及其内容，但保留登记；
- `remove`：取消登记，不删除目录。

登记库在 `.veloxdev/coord.db`，是本地状态，不进入仓库。

## 提交要求

提交前运行：

```powershell
pwsh DevTools/clean_workspace.ps1 -Check
```

它执行：

1. `coord.py temp check`；
2. 检查被跟踪的构建产物（`bin/obj/TestResults`、`dll/pdb/exe/nupkg/trx`）；
3. 报告空目录数量。

需要清理时运行 `-Apply`：删除所有已登记临时目录及空目录。未登记的目录不会被自动删除。

## 约定

- Agent 创建临时目录前必须先 `temp add`；
- 新增临时目录必须在 `.gitignore` 中声明；
- 不把本地临时目录写进仓库文件；
- 不删除 `.git/`、`.veloxdev/` 或未登记目录。
