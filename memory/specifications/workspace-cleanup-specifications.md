# 工作区临时目录与清理规范

> 用户口述、agent 落笔。触发：提交前、推送前、创建新临时目录前。

## 允许的仓库根临时目录

只有以下目录可以出现在仓库根：

- `.git/`
- `.github/`
- `.vscode/`
- `.claude/`
- `.scratch/`：人工/agent 日志与探针输出，必须被 `.gitignore` 忽略
- `.veloxdev/`：`DevTools/coord.py` 的锁与协调数据库
- `.vs/`：Visual Studio
- `bin/`、`obj/`、`TestResults/`、`artifacts/`、`packages/`：构建/测试输出，必须被忽略

其他 `.xxx/` 根目录视为异常。

## 清理

提交前运行：

```powershell
pwsh DevTools/clean_workspace.ps1 -Check
```

`-Check` 检查：

- 未批准的根临时目录；
- 被跟踪的 `bin/obj/TestResults/artifacts/packages` 或 `dll/pdb/exe/nupkg/trx`；
- 空目录数量。

需要清理时运行：

```powershell
pwsh DevTools/clean_workspace.ps1 -Apply
```

`-Apply` 只删除空目录；永不删除 `.git/`，不删除 `.veloxdev/`、`.scratch/` 或已跟踪文件。

## 提交要求

每次提交前执行 `clean_workspace.ps1 -Check`；输出非零时不得提交。提交信息不记录清理结果。
