# 差分模式与跨会话锁

> 用户口述、agent 落笔。约束**代码在哪改**、**多个会话与子代理怎么互斥**、**差分副本怎么登记与回收**。
> 触发：修改 `Src/`、`Src/Templates/`、`Examples/` 或 `SubRepos/` 下子仓库代码之前；创建差分副本、合并回主树、提交子仓库指针之前；派发子代理之前；运行 `dotnet new` 安装/卸载、NuGet 发布或其它机器级写操作之前。

---

## 一、子仓库（`SubRepos/`）

子仓库统一放在主仓根目录的 `SubRepos/<名>/`，以 submodule 形式登记在 `.gitmodules`；submodule 名、目录名与 `repo:<名>` 锁 scope 三者一致。子仓库清单见 `AGENTS.md` 的「子仓库与并行改动」表。本文件与 `AGENTS.md` 的要求对它们同样有效。

- 每个子仓库是独立 git 仓库；开发在 VeloxDev 体内统筹，主仓的规范（`AGENTS.md`、`memory/specifications/`、`skills/` 的密度要求、提交与版本规范）直接适用于 `SubRepos/<名>/` 下的改动，**不向子仓库复制这些规范**；子仓库只维护自己的 `memory/`（模块记忆在 `SubRepos/<名>/memory/modules/`）与 `skills/`（如有）。改动在哪个子仓库发生，就在那个子仓库提交，再更新父仓库指针。
- 新增子仓库：放到 `SubRepos/<名>/`，`.gitmodules` 的 `path` 写 `SubRepos/<名>`，在 `AGENTS.md` 索引表加一行，并在 §三 的 scope 表加 `repo:<名>`；`DevTools/verify_pushes.py` 从 `.gitmodules` 自动发现，无需登记。移动或改名后运行 `git submodule sync`。
- 新克隆后 `git submodule update --init --recursive`；Debug 构建走子仓库源码，Release 走 NuGet 包。
- 差分副本把子仓库展开成普通目录；合并时按 **父仓库 / 各子仓库** 拆补丁。父仓库补丁排除 `SubRepos/`；子仓库补丁在各自目录里用 `git apply -p3`（补丁路径以 `a/SubRepos/<名>/...` 开头）。
- 子仓库的提交信息同样用 `[类型][模块]` 格式；父仓库的 `memory/`、`skills/` 与子仓库自己的 `skills/` 都受记忆密度约束。

---

## 二、差分模式

**代码修改一律在主工作树之外完成。** 主工作树只用于读取基线、合并与提交。

### 1. 建差分副本

先拿 `main` 锁，复制当前工作树（含子仓库工作文件，不复制任何 `.git`）：

```powershell
$env:VELOXDEV_SESSION_ID = "s-20261201-a"
python3.11 DevTools/coord.py acquire --owner $env:VELOXDEV_SESSION_ID --scope main --note "copy baseline"
robocopy . ..\VeloxDev-<slug> /E /XD .git .veloxdev bin obj .vs TestResults /XF .git *.user
python3.11 DevTools/coord.py release --owner $env:VELOXDEV_SESSION_ID --scope main
```

`robocopy` 的退出码 1–7 都是成功；`/XF .git` 同时排掉各子仓库根部的 `.git` 文件（那是指向父仓库 `.git/modules` 的指针，复制过去会坏）。`.veloxdev` 必须排除——它是本机协调状态，不属于副本内容。

- 目标在仓库外（同级目录），命名为 `VeloxDev-<slug>`；放在仓库内会被下一次复制带进去。
- 复制完成后在副本里 `git init`、`git add -A`、提交一个 `base:` 快照；把父仓库与各子仓库的基线 SHA、副本 `base:` 提交 SHA、`parent_root`、`coord_db` 绝对路径写进副本 `.git/veloxdev-base.json`：

  ```json
  {
    "parent": "<父仓库基线 SHA>",
    "base_commit": "<副本 base: 提交 SHA>",
    "subrepos": { "Easel": "<SHA>", "Wiki": "<SHA>", "AvalonMarkdown": "<SHA>" },
    "parent_root": "<主工作树绝对路径>",
    "coord_db": "<主工作树>/.veloxdev/coord.db"
  }
  ```

- 副本里的子仓库是普通目录；不要在那里执行 `git submodule` 命令。
- 登记：`python3.11 DevTools/coord.py copy add --slug <slug>`。默认路径为同级 `VeloxDev-<slug>`，要求 base 标记存在；旧副本用 `copy adopt`。

### 2. 改与验

- 所有子代理、构建、测试都在副本里进行。
- 一个会话一个 `VELOXDEV_SESSION_ID`；派发子代理时把它写进子代理的提示词与环境，子代理不另建 owner。
- 开始改一个副本前，把 `copy:<slug>` 与模块 scope 一起申请。
- 并行只发生在**不同模块的锁**之间；同一模块同一时间只允许一个会话。

### 3. 合并回主树

1. 生成补丁：父仓库（排除 `SubRepos/`）、每个子仓库各一份（保留前缀）。
2. 一次性申请需要的锁（脚本在单个事务里排序并全部成功或全部回退）：

   ```powershell
   python3.11 DevTools/coord.py acquire --owner <session> `
       --scope repo:Easel --scope module:Easel --scope main --wait 120
   ```

3. 按子仓库先、父仓库后的顺序应用并提交：
   - 在 `SubRepos/Easel/` 里 `git apply --check -p3 easel.patch`，通过后 `git apply -p3 easel.patch`，跑 Easel 测试，提交；
   - 更新父仓库的 `Easel` 指针；
   - 父仓库应用补丁，跑 Headless / 模板 harness / demo 构建，提交；
   - `git push` 按版本与记忆门禁检查；`DevTools/verify_pushes.py` 同时扫描父仓库与 `SubRepos/`。
4. 推送完成后标记副本：`python3.11 DevTools/coord.py copy set-state <slug> merged`。
5. 把副本重置回 base 快照并清掉未跟踪文件；这一步之后副本才可被 `copy gc` 回收：

   ```powershell
   cd ..\VeloxDev-<slug>
   git reset --hard <base_commit>
   git clean -fdx
   ```
6. 释放全部锁。

- 应用前先 `git apply --check`；失败就回副本修，不在主树手改。
- 主树构建会向 `Src/` 写生成文件；需要构建时在副本里构建。
- 重置会丢弃副本里的提交和未跟踪文件；执行前确认已推送。

---

## 三、跨会话锁

### 1. 存储与租约

锁与副本登记都在 `<主工作树>/.veloxdev/coord.db`（SQLite，WAL）。`.veloxdev/` 由 `.gitignore` 忽略，是本机临时状态：不提交、不跨机器。所有副本与工作树通过 `.git/veloxdev-base.json` 解析到同一份库。

解析顺序：`--db` / `VELOXDEV_COORD_DB` → 当前根若为副本，用 base 标记的 `coord_db` 或 `parent_root` → 否则 `<当前根>/.veloxdev/coord.db`。副本里解析不到就报错，不就地新建。

锁是**租约行**：默认 20 分钟，`renew` 续期；过期行可被下一次 `acquire` 接管，崩溃的会话不会卡住仓库。owner 是会话 id，不是进程 id；父会话设置 `VELOXDEV_SESSION_ID`，子代理继承并重入。

`.veloxdev/` 只能被 `git clean -xdf` 连带删除；不要对主树跑该命令。库损坏或丢失时，`copy scan` 与 `doctor` 负责重建与对账。

### 2. 作用域

| scope | 保护什么 | 什么时候拿 |
| --- | --- | --- |
| `main` | 主工作树、父仓库提交/推送、版本号、子仓库指针、复制基线 | 合并、提交、复制主树时 |
| `repo:Easel` / `repo:Wiki` / `repo:AvalonMarkdown` | 各子仓库工作树的写入、提交、推送 | 合并该子仓库时 |
| `module:<名>` | 一个模块的编辑与合并；名字取 `Src/` 或 `memory/modules/` 的目录名（`Easel`、`WinForms`、`Core`、`Templates`、`Docs`…） | 动该模块前后 |
| `copy:<slug>` | 一个差分副本的编辑 | 开始改该副本时 |
| `global` | `dotnet new` 安装/卸载、NuGet 发布/下架、其它机器级写操作 | 执行前 |

- 只锁实际要改的模块；跨模块任务一次申请整组。
- 申请顺序由脚本排序；**不要**先拿一把再在别处拿第二把。需要多把时一次 `acquire` 完。
- 同一 owner 重复申请同一 scope 是重入；子代理可直接复用父会话的 owner。
- `global` 是仓库生态级：同一台机器上两个 clone 各自使用自己的库，不互相阻塞。

### 3. CLI

```powershell
$env:VELOXDEV_SESSION_ID = "s-20261201-a"
python3.11 DevTools/coord.py acquire --owner $env:VELOXDEV_SESSION_ID --scope module:WinForms --ttl 30
python3.11 DevTools/coord.py renew  --owner $env:VELOXDEV_SESSION_ID --scope module:WinForms
python3.11 DevTools/coord.py status
python3.11 DevTools/coord.py release --owner $env:VELOXDEV_SESSION_ID --scope module:WinForms
```

```bash
export VELOXDEV_SESSION_ID=s-20261201-a
python3.11 DevTools/coord.py acquire --scope module:WinForms --ttl 30
```

- `acquire --wait 120` 等别人释放；默认立即失败并打印持有者，适合改去另一个模块。
- `status --json` 给 agent 读，含 `remaining_seconds`。
- `release --force` 只在确认持有者已崩溃且用户同意时用；不要用它绕过正常等待。
- owner 唯一；父会话在派发子代理前设置 `VELOXDEV_SESSION_ID`，子代理继承。只有顶层会话 release，子代理不释放父会话的锁。
- 长任务在租约过半时 `renew`；会话结束（成功或失败）都 release。
- 过期锁不占锁：下一次 `acquire` 同 scope 时接管。`prune --apply` 主动清掉过期行、旧事件与旧墓碑；默认只报告。

### 4. 迁移

旧目录租约（默认 `%LOCALAPPDATA%\VeloxDev\locks`）用 `python3.11 DevTools/coord.py migrate --remove` 导入后删除。`DevTools/repo_lock.py` 保留为转发 shim，旧命令继续有效。

---

## 四、差分副本登记与回收

副本登记在 `copies` 表，状态机：

```text
active ──合并完成──▶ merged ──gc──▶ deleting ──▶ deleted
   └────放弃──────▶ abandoned ──gc──▶ deleting ──▶ deleted
```

- `copy add` / `copy adopt` 登记；`copy list` / `copy show` 查询（`--json` 给 agent）。
- 推送完成后执行 `copy set-state <slug> merged`；放弃则标 `abandoned`。
- `copy scan` 报告同级目录中未登记（有 base 标记）、无标记、已失联的副本；`copy adopt` 逐个纳入。
- `copy gc` 默认只报告。候选必须 `merged`/`abandoned`、无存活 `copy:<slug>` 锁，并验证路径为同级 `VeloxDev-<slug>`、工作树干净、基线之后无提交；基线取 marker 的 `base_commit`，旧副本缺该字段时回退到副本自己的根提交。`--apply` 才删除；删除前先写 `deleting`，防止并发使用。未重置回 base 的副本会因工作树/提交检查被拒绝。
- 已删除副本保留墓碑；`prune` 清理旧墓碑。

---

## 五、自查

- [ ] 改动是否在差分副本里完成，主树只做了合并/提交？
- [ ] 副本是否已 `copy add` 登记，开始改时拿了 `copy:<slug>` 锁？
- [ ] 动过的子仓库是否先在子仓库提交，再更新父指针？
- [ ] 申请的是最小 scope 集合，且一次申请、按脚本排序？
- [ ] 派发子代理前设置了 `VELOXDEV_SESSION_ID`，子代理没有另建 owner？
- [ ] 合并前 `git apply --check` 通过，合并后在副本里跑过对应测试？
- [ ] 推送后是否 `copy set-state <slug> merged`？
- [ ] 会话结束释放了全部锁？
- [ ] 回收前跑过 `copy gc`（默认 dry-run），确认 `--apply` 的目标？
