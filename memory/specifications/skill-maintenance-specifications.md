# Skills 维护规范

> 用户口述、agent 落笔。约束 **`skills/` 下技能文档的提交、位置与检查**。
> 触发：修改 `skills/` 下任何文件之前；新增 / 删除 / 改名一个技能之前；**每次 `git push` 之前**。

---

## 一、提交形状

- 一次推送里的全部 `skills/**` 改动放进**同一笔**提交，首行固定 `[doc][skills] English subject`。
- 这笔只能动 `skills/**`：不混代码、`memory/`、CI、csproj 或版本号。
- 发现错误就修正原提交（`--amend` / `--fixup` + autosquash），**不要**再加一笔 `[doc][skills]`。
- 技能内容本身按 [skills/README.md](../../skills/README.md)：`SKILL.md` + `references/practices/`（正向路径）+ `references/pitfalls/`（症状→原因→修复）；`name` 与目录名一致；无行号引用。

## 二、在提交树上的位置

Skills 提交是**文档闸门**，与 `[version][repo]` 的最后一笔规则配套：

| 待推送范围 | Skills 提交的位置 |
|---|---|
| 含 `[version][repo]` | **紧邻版本提交之前**（倒数第二笔），版本仍是最后一笔 |
| 不含版本提交 | **待推送范围的最后一笔**（tip） |

未推送范围里按时间顺序只能有一笔改 `skills/**` 的提交。它前面可以有代码 / 测试 / 配置提交；它后面只能有版本提交（如果有）。

## 三、落笔内容

- **当前事实**：包 ID、路径、类型、成员、命令对当前源码核实；不写已删除的 ID、旧版本号、旧路径。
- **可解析**：所有相对 Markdown 链接指向树里真实存在的文件；仓库根路径（`Src/` / `Examples/` / `deploy/` 等）存在。
- **可编译/可核对**：代码示例只使用真实类型与成员；示例是 shape，不是 demo 的 internal 脚手架。
- **结构**：`SKILL.md` 索引 practices 与 pitfalls；practices 说正常路径，pitfalls 只收实际发生过的故障，格式为症状→原因→修复。
- **密度**：不写仓库历史、不重复、不写“将来/建议”、不写行号、不写机械计数。
- **索引**：新增或删除技能时同步 `skills/README.md` 的技能表与引用表；README 必须列出每个含 `SKILL.md` 的目录。

## 四、检查时机

每次 `git push` 前运行：

```
python DevTools/verify_pushes.py
```

它会调用 `DevTools/verify_skills.py` 检查父仓库的未推送范围与 `skills/` 树，机械检查包括：

- 技能提交数量、首行、文件范围、相对版本提交的位置；
- `SKILL.md` 的 `name` 与目录名；
- 相对链接、行号引用、旧包 ID / 13.x / 12.x；
- README 是否列出每个技能；`references/` 的 practices/pitfalls 结构。

退出码非 0 时，把修复 amend / autosquash 进那笔技能提交，重跑通过后再推送。语义、准确性、密度仍需按本文与 [skills/README.md](../../skills/README.md) 人工复核。
