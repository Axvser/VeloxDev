# 代码文件与目录规范

> 用户口述（2026-12-27）。

## 一、一个文件一个顶层类型

- 每个 `.cs` 文件只定义一个顶层类型（`class` / `interface` / `enum` / `struct` / `record`），这是底线。
- 不得在同一个文件里并列第二个类型，也不把辅助类型嵌套进宿主类型文件；辅助类型拆成独立文件（通常 `internal`），放到同主题目录。
- 修改既有文件时，新增类型必须新建文件，不追加进已有类型文件。
- 未触及的历史文件不顺手全仓拆分；改动落在你碰过的文件上。

## 二、目录归属

- 先按子系统/职责归目录，再按类型命名文件；文件名与顶层类型同名（`partial` 除外）。
- 同一管道/机制集中成子目录，不在旧目录根部继续平铺：例如 `Src/Core/VeloxDev.Core/WorkflowSystem/GUI/Surface/Overflow/`、`.../GUI/Surface/Frame/`、`Src/Core/VeloxDev.Core.WebAssembly/Frames/`、`.../Model/`、`.../Protocol/`、`.../Surface/`。
- 跨多处使用的请求/响应 DTO 放 `Protocol/`，契约放 `Interfaces/` 或对应子系统目录，实现放职责目录；根目录只留模块入口与公共外观。

## 三、自查

- 文件里是否只有一个顶层类型、没有第二个 `class` / `interface` / `enum` / `struct` / `record` 定义？有就拆。
- 文件是否在职责对应的目录、文件名是否等于类型名？不是就移。
