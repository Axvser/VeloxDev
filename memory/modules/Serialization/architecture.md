# Serialization — 架构

> 代码：`Src/Core/VeloxDev.Core/Serialization/`。命名空间 `VeloxDev.Serialization`。
> 读写器各有同步 / 异步两份：`VeloxJsonReader(.Async).cs`、`VeloxJsonWriter(.Async).cs`、`VeloxJsonSerializer(.Async).cs`。
> 生成器：`Src/Generators/VeloxDev.Core.Generator/`（`VeloxJson.cs` / `Base/VeloxJsonModel.cs` / `Writers/VeloxJsonCodeWriter.cs`）。
> 通用 VM 序列化面：`Src/Core/VeloxDev.Core/Serialization/ViewModelSerializer.cs`（命名空间 `VeloxDev.Serialization`）。
> 工作流领域的两个封装在 `Src/Extensions/VeloxDev.Extensions.Execution/`：`CheckpointEx.cs`、`CompiledGraphEx.cs`。

---

## 一、分层与闭世界

| 层 | 在哪 | 是什么 |
| --- | --- | --- |
| **引擎** | `Src/Core/VeloxDev.Core/Serialization/` | 手写、零反射的 JSON 读写。`VeloxJsonSerializer` 是门面，`VeloxJsonReader` / `VeloxJsonWriter` 是游标 |
| **代码生成** | `Src/Generators/VeloxDev.Core.Generator/` | 为每个类型编出直写的 reader/writer，产物是消费者项目里的 C# 文本 |
| **通用序列化面** | `Src/Core/VeloxDev.Core/Serialization/ViewModelSerializer.cs` | VM 的 `Serialize` / `TryDeserialize` / `Deserialize` / 流 / 字节；没有引擎逻辑 |
| **领域封装** | `Src/Extensions/VeloxDev.Extensions.Execution/` | `CheckpointEx`（检查点 + 文件存储）、`CompiledGraphEx`（编译图快照） |

生成器只产出**调用引擎**的代码；改行为先判断改的是哪一层。

### 闭世界：什么类型进得了文档

**当且仅当生成器为它编出了读写器。** 收录条件：实现四个组件接口之一、或贴 `[VeloxProperty]`、或贴 `[Archivable]`、或带 `[WorkflowBuilder.*]`，或能从这些类型出发沿**成员的声明类型**走到。

`[Archivable(typeof(A), typeof(B))]` 把点名到的类型直接当根收进来（可链式；去重靠 `included`；发不出条目的报 `VELOX_JSON_ARCH001` 而不是静默丢掉）。

引擎里**没有反射、也没有兜底**（`VeloxJsonSerializer` 的 remarks）。进不了闭世界的类型写它会抛 `MissingWriter`，错误信息说明原因。

⚠ **这个闭世界与 AI 的 `AIContextTree` 闭世界不是同一个，条件互不蕴含。** 工具面有若干处是「模型给 JSON、宿主按类型名读回来」，那些地方两个闭世界都得成立：类型要能被 `AgentTypeResolver` 解开，也要有生成的 reader。实现 `ISlotProvider` 的普通类（如 `Examples/Workflow/Common/Lib/ViewModels/Workflow/PythonPortProvider.cs`）**必须自己带 `[Archivable]`**；清单与守卫见 [`AI/architecture.md`](../AI/architecture.md) §七·五。

### 收录面比「沿成员声明类型」宽三条

三条都在 `Base/VeloxJsonModel.cs` 的 `Build` 里：

1. **派生类向下展开。** 收一个类型时，本程序集里派生 / 实现它的类型一并收。声明成基类、装的却是派生类时，`$type` 写的是派生类（`WriteStartObject` 只在运行期类型 ≠ 声明类型时写 `$type`）。实现是预建的祖先索引 `BuildFamilyIndex`（键是「自己 + 基类链 + 全部接口」，跳过 `object`），查一次就拿到传递的派生类。具体基类也展开。
2. **字典的键与值同等。** `Reachable` 交出 `KeyType`（`Classify` 的第四个返回值，`VeloxJsonMember.KeyType`）。非接口键写成字符串、不经读写器；接口键写成键对象的引用 id，键对象必须在文档里别处以完整对象出现过。
3. **根形状开放泛型上的约束。** 开放泛型宿主自己发不出条目，但 `where T : X` 里的 X 及其一族被收进来。只认带根标记的宿主（`RootReason`）。封闭实例不需要这一条：Roslyn 在 `Foo<Dog>` 上取成员时 T 已被替换成 `Dog`，闭包本来就收得到。

两条诊断都在 `Diagnostics.cs`、都进了 `AnalyzerReleases.Unshipped.md`：

- `VELOX_JSON_GENERIC001`（Warning）报类型参数没有能落成类 / 接口的约束（无约束，或只有 `class` / `struct` / `new()` / `object` / `ValueType`）。
- `VELOX_JSON_INCLUDE001`（Info）只报没有声明点名过、由向下展开带进来的类型：根、成员的直接声明类型、`[Archivable]` 点名的、类型参数的约束都不逐一报。全量清单（含 `$type` 名）写在生成文件的文件头注释里。

**没有公开无参构造的类型**：`SelectActivation` 选一个 public 构造器（多个时优先纯赋值，否则第一个）或一个非 public 无参构造；`Create()` 用 `Activator` 以构造参数默认值（或 `nonPublic: true`）激活。读侧两段式：各成员先读进局部变量，再按构造器赋值顺序优先回填它初始化过的可写成员，其余成员随后。构造器不是纯赋值时报 `VELOX_JSON_CTOR003`（Warning），多个 public 构造器报 `VELOX_JSON_CTOR002`；没有可用构造路径才保持 `NotSupportedException`（`VELOX_JSON_CTOR001` Info）。见 [pitfalls.md](pitfalls.md) §四·一。

### 同一个封闭泛型，可能被两个程序集各注册一次（归属由调用方说出）

跨程序集的条目分两种，只有一种会重复：

- **非泛型类型只有声明方能发**（`Base/VeloxJsonModel.cs` 的 `IsWritableType`，判据是 `DeclaredIn`）—— 消费方走到它时只运行期去注册表查声明方已登记的那份，不自己注册。
- **封闭泛型两边都可能发**：`SlotEnumerator<>` 定义在 Core，`SlotEnumerator<Demo.ViewModels.SlotViewModel>` 只有见过它的 Lib 命名得出来；`SlotEnumerator<SlotDefaultViewModel>` Core 也发得出。当实参对两边都可见时，同一个 `Type` 会两次到达注册处。声明方先生成时在生成文件顶部写出 `[assembly: VeloxJsonGeneratedType(typeof(...))]`（只含声明在本程序集、外部可见的封闭泛型）；消费方的 `ReadGeneratedTypes` 读取引用程序集的标记，`Take` 遇到已标记的外部封闭泛型时跳过条目。

注册处（`VeloxJsonRegistry.cs`）的归属规则：**声明方的注册永远写得上；消费方只在还没有条目时写得上**。`VeloxJsonRegistry.Register(VeloxJsonTypeRegistration[], VeloxJsonContainerRegistration[])` 是公共注册入口，每个 `VeloxJsonTypeRegistration` 带 `DeclaresType` 标志；生成的 `[ModuleInitializer]` 整个程序集一次加锁、一次快照复制、一次发布。逐条套用归属规则，名称与容器工厂重复时写入同一值（它们没有归属标志）。

- 不能「先到先得」：消费方看到的是窄的那一份（`IsReachableFromGeneratedCode` 排除外程序集的 `internal` 成员与回调），而 `[ModuleInitializer]` 跨程序集顺序不保证，先到先得会随机选中窄的产物，症状是静默少成员、少回调。
- `VeloxJsonModel.DeclaredIn(symbol, assembly)` 同时供 `IsWritableType` 与 `VeloxJsonType.DeclaredHere` 使用；`Writers/VeloxJsonCodeWriter.cs` 的注册块把它变成 `declaresType: true/false`。
- 守卫：`RegistryOwnershipTests`（声明方覆盖、消费方不覆盖、无人认领时可写、批量入口同规则），`RegistrationOwnershipEmissionTests`（走 `GeneratorProbe` 验证批量注册、归属 flag、声明方标记、消费方跳过已标记封闭泛型）。

> ⚠ **生成物与 Core 必须同版本**：批量注册入口、注册类型与 `VeloxJsonGeneratedTypeAttribute` 在 Core 定义；旧 `.g.cs` 仍兼容单条注册方法，新 `.g.cs` 依赖新 Core。耦合在 [extension.md](extension.md) §二 的联动清单里。

### 成员规则

类型进了闭世界之后，「哪些成员进文档」由三条规则决定：默认规则（public 且 public setter 的属性、按声明顺序、加上 `[VeloxProperty]` 提升出来的）、成员级 `[Archive(ArchiveOptions, object?)]`、以及 .NET 自带的 `[JsonIgnore]`。

`ArchiveOptions` 的 `KeepProperty` / `KeepField` / `IgnoreField` / `ReName` / `EnumName` 都只动它标的那一个成员，不重排、不改其余成员的取舍 —— 顺序是逐字节契约。生成器把「文档里的名字」与「CLR 成员名」拆成 `VeloxJsonMember.DocumentName` 与 `.Name`；`WriteCondition`（条件写出）、`IsRequired`（必填）、`IsEnumName`（枚举写名字）是同一路上的另外三个开关。`IgnoreField` 对属性与字段都生效：`RuntimeContext` 的宿主能力属性（`Transactions` / `LogWriter` / `RetryPolicy` 等）和 `SubAgentTreeNodeViewModel`（`Src/Extensions/VeloxDev.Extensions.Agent/Agent/SubAgents/SubAgentTreeViewModel.cs`）的 UI 字段都用它排除；没有成员的根类型不生成条目，构造器分析随之跳过。

**必填**有两个口子：C# 的 `required` 与 STJ 的 `[JsonRequired]`。生成的工厂为必填成员写对象初始化器（`new T() { X = default! }`），生成的 reader 读完核对每个必填成员到没到，缺了就抛。判定与初始化器在 `Base/RequiredMembers.cs`，AIContextTree 生成器共用同一份。必填与「排除」「条件写出」互斥，组合时生成器报错。

`[JsonIgnore]` 按原本语义被认下来：`Always` = 排除，`Never` = 显式放行，`WhenWritingNull` / `WhenWritingDefault` = 条件写出（`VeloxJsonMember.WriteCondition`，写侧发守卫，读侧不配合）。它的 `Condition` 按名字判、不按数值 —— 见 [pitfalls.md](pitfalls.md) §六。

**生命周期钩子是 BCL 那四个特性**（`[OnSerializing]` / `[OnSerialized]` / `[OnDeserializing]` / `[OnDeserialized]`），生成器沿基类链先基后派生地调，带 `StreamingContext` 的传 `default`。

---

## 二、热路径与同步 / 异步两条链

三个结构事实：

1. **注册表读取无锁。** 五张表收在一个不可变 `Snapshot` 里，用 `private static volatile Snapshot _snapshot`（`VeloxJsonRegistry.cs`）发布；注册在 `Gate` 内造新快照再换，查询方法一把锁都不拿。
2. **成员名不落成字符串。** 生成器发出 `while (reader.NextMember())` + `reader.MemberNameEquals("字面量")` 的 `if/else if` 链（`Writers/VeloxJsonCodeWriter.cs` 的 `NextMember` 派发），名字在原文上就地比对（`VeloxJsonReader.NextMember` 的 `_memberHeld = true`、`VeloxJsonReader.MemberNameEquals`）。
3. **转义拼法只有一份。** 在 `VeloxJsonText.EscapeSequence`（`VeloxJsonText.cs`）—— 归档写入器与 JSON 树都从它取。没有转义字符的字符串整串一次写出。

读写两侧各有两条完整链路：同步的（`VeloxJsonReader.cs` / `VeloxJsonWriter.cs`）与异步的（`VeloxJsonReader.Async.cs` / `VeloxJsonWriter.Async.cs`）。生成器为每个类型同时产出 `Read`/`ReadAsync` 与 `Write`/`WriteAsync`；内存内那条路（`Serialize()` / `Deserialize<T>(string)`）不发生 I/O。两条路必须同义，守卫是 `VeloxJsonStreamingTests`：同一批语料在两条路各跑一遍。读写各有一对「手写抄的」标量表（`TryWriteScalar(.Async)` / `TryReadScalar(.Async)`），没有东西强制同步，守卫是 `ShapeRoundTripTests.TheTwoChains_SpellEveryScalarTheSameWay` 与 `ElementScalarRoundTripTests`（集合元素才走得到读表）—— 见 [pitfalls.md](pitfalls.md) §八。

⚠ **语料跑两条路 ≠ 两条路对称**：`VeloxJsonStreamingTests` 只保证两边对语料里有的形状给同一个答案。语料没有的东西（字符串转义、容器套容器、`object` 成员、接口键的 map）两边可以悄悄不同，见 [pitfalls.md](pitfalls.md) §十。

四条不显眼但必须守的规矩：

- **异步方法不能有 `out`**（CS1988）。`BeginObjectAsync` 因此返回 `(bool Opened, int ReferenceId, string? TypeName)`，`PeekCodeAsync` 用 `-1` 表示文档结束。同步面保留 `out`。
- **写侧缓冲只给异步面。** 同步写入器不缓冲，直接写进 `TextWriter`；异步面有内部缓冲，收尾必须 `CompleteAsync()`。
- **`Task` 而不是 `ValueTask`**：`ValueTask` 在 netstandard2.0/net461 上不在框架里，用它就得让生成产物随 TFM 变化，而生成器判断不了消费者的 TFM。
- **`FileCheckpointStore` 的落盘是流式的**（`CheckpointEx.cs`）：同目录临时文件直接接收 `VeloxJsonSerializer.WriteTo(stream, …)`，不先拼整份 string/byte[]，`Flush(true)` 后替换目标；读取同样从 `FileStream` 流式反序列化，读者以 `FileShare.ReadWrite | FileShare.Delete` 打开并重试替换窗口。损坏的非空文件抛 `InvalidDataException`，缺失/空文件才返回 `null`；缺失但 `.lock` 已存在时先等锁复查同一窗口。
- **保存默认同步、可 opt-in 线程池**：默认在调用线程上流式同步写；`new FileCheckpointStore(path, offloadWrites: true)` 在门下用 store 自有的 `ArrayPool<byte>` 缓冲（`PooledBufferStream`）同步序列化，再 `Task.Run` 写盘；缓冲跨保存复用。`VeloxJsonSerializer.WriteToAsync` 对每 token 分配，未采用为 store 的默认写路径。
- **`ExecutionCheckpoint.CurrentFormatVersion` 为 3**：`FormatVersion < 0` 或 `> CurrentFormatVersion` 抛 `InvalidDataException`（`CheckpointEx.EnsureSupported`）；缺失（旧文档读成 `0`）按当前格式接受，`CheckpointEx` 读入时把 `FormatVersion` 归一化为当前值。v1 文档只对 PNFJ 接受；`ExecutionCheckpoint.UpgradeToV3` 迁移扁平 `LoopIterations` → `RegionIterations`，并在 `NodeExecutions` 为空时按 `ActivationStates` + `Outputs` 合成（`GeneralGraphExecutor.Restore` / `TransactionRecovery`）。
- **run 归属与跨进程锁**：`ExecutionCheckpoint.RunId` 由引擎赋值；store 可带 expected run id，首次保存原子写 `<path>.run` sidecar，`<path>.lock` 在每次 Save/Load 期间以 `FileShare.None` 持有（默认 5 s 可配置超时，`DefaultLockTimeout`）。同一路径上不同 run 的保存/加载被拒绝；同一 run 的并发由 `_gate` 串行；expected-id store 接受无 `RunId` 的旧检查点并归一化。

---

## 三、逐字节契约

**写入口默认 compact**：`VeloxJsonSerializer.Serialize` / `WriteTo*` 与 `ViewModelSerializer.Serialize*` 的 `indented` 默认是 `false`；`SerializationOptions.Create().WithIndented()` / `indented: true` 才排版。`CheckpointEx.SerializeCheckpoint` 固定 `indented: true`。黄金文件仍是排版版，逐字节测试显式请求排版输出。

冻结文档在 `Src/Test/Functional/Unit/Extensions/VeloxDev.Extensions.Test/Serialization/Golden/*.json`。**任何改动都不得让它们差一个字节。**

| 闸 | 位置 | 比法 |
| --- | --- | --- |
| **强** | `SerializationGoldenTests.cs` 的 `Assert.AreEqual(File.ReadAllText(...))` | `File.ReadAllText` 精确比较，不归一化 |
| 弱 | `VeloxJsonSerializerTests.cs` 的 `Replace("\r\n", "\n")` 归一化 | 先把 `\r\n` 归一化成 `\n` 再比 |

> ⚠ **换行必须写 `Environment.NewLine`**（`VeloxJsonWriter.NewLine`）。黄金文件在索引里是 LF、工作区里是 CRLF（`.gitattributes` 为 `* text=auto`），这是能同时过两道闸的写法。把 `Environment.NewLine` 硬编码成 `"\n"` 会在弱闸通过、强闸失败。

同一族里另外几条：`$id`/`$type` 必须是对象的前两个成员；`$type` 的值是注册表的键（`Namespace.Type, AssemblyName`，泛型再带上每个类型实参 —— 见 [pitfalls.md](pitfalls.md) §五·五）；重复对象写 `{"$ref":"n"}`；double 用最短往返且整数值补 `.0`；NaN/±Infinity 写成字符串；枚举写底层整数；非 ASCII 不转义；空容器写 `{}`/`[]`。

### `$id` 的值是带引号的字符串

`VeloxJsonWriter.WriteStartObject` 用 `WriteString(...)` 写 `$id`（`VeloxJsonWriter.cs`）；文档里是 `"$id": "1"` 而不是 `"$id": 1`。读侧 `ReadReferenceId`（`VeloxJsonReader.ReadReferenceId`）两种都认。

`SerializationIdempotenceTests.cs` 断言 `write(read(golden)) == golden`，读原文、不归一化。黄金测试只钉 `write(read model)`；读回来对象图变了这类回归只有幂等测试看得见。

---

## 四、性能基准

基准在 `Src/Test/Performance/Benchmarks/VeloxDev.Serialization.Benchmarks/`（跑法见 `Src/Test/README.md`）。

**工具的形状**：两个基准类共享 `Scales.cs` 的四档当量 —— 小 100 / 中 1 000 / 大 10 000 / 超大 30 000 个节点；默认四档全跑，`--scale N` 收窄到一档。档位走 `[ParamsSource]`，不用 `[Params]`。`SerializationBenchmarks` 只量归档自己（回归用），`ComparisonBenchmarks` 让同一个对象图过归档 / System.Text.Json / Newtonsoft（三家都开引用保留）。一条命令跑完并留 Markdown 报告到 `%TEMP%/VeloxDev.Benchmarks/serialization/serialization-performance.md`。报告由 `PerformanceReport.cs` 从 BenchmarkDotNet 的结构化结果生成，不解析控制台输出；分配指标键是 `Allocated Memory`。

报告里每个当量一行一个序列化器，耗时与存储同表；表后是自校（同一个归档写被两个类各量一次，两者之差就是这一档的噪声），并给出每一侧的 IQR。**耗时取中位数**，不取均值；每格按本档噪声标「噪声内」。噪声是当次读数精度，不能沿用上一次运行；换一次运行比加迭代次数更能缩小漂移。完整结论在 `PerformanceReport.Surface` 常量（§十二「与别家序列化器的边界」是 [pitfalls.md](pitfalls.md) §九同批事实的读者版）。

- **产物必须落在 OS 临时目录**：`BenchmarkArtifacts` 解析到 `%TEMP%/VeloxDev.Benchmarks/<工程>/`，`BenchmarkConfig` 用 `WithArtifactsPath` 钉住；报告写同一处。
- **`超大` 停在 30 000 是有意的**：Newtonsoft 在 1 000 节点上单次操作就分配约 50 MB，再上一个数量级量到的是 GC。
- **入口不能把空参数交给 `BenchmarkSwitcher`**：它会进交互式选择，无人应答就什么也不跑、还不报错（报告为空）。空参数走 `BenchmarkRunner.Run([两个类])`。
- **一次全量跑是分钟级**：BDN 每用例 jitting + pilot + warmup + actual 约 10 次真实操作；调参用 `--scale N --filter`。语料按档缓存（`Corpus.Shared`）。
- **基准以 `-c Debug -p:Optimize=true` 构建、用 `InProcessEmitToolchain` 运行**（`BenchmarkConfig.cs`，`3 warmup + 15 iterations`）；`-t:Rebuild` 是必需的，增量构建会留下 `dotnet test` 构出的未优化 DLL，BDN 拒绝且只把原因写进 `%TEMP%/VeloxDev.Benchmarks/<工程>/BenchmarkRun-*.log`，命令行不报错，报告照常生成但结果为空。`dotnet run` 会再构建一次把优化冲掉，直接执行 `bin/Debug/net10.0/` 下的产物。
- **量基准时不要在机器上做别的事**（同跑 demo 或重建会污染读数）。
- **语料 `Corpus.BuildTree` 不覆盖新特性**（条件写出、`EnumName`、必填、数组）；它量的是既有文档那条路。它也**不覆盖接口键字典 `LinksMap`**：树用的是 `NodeDefaultViewModel` / `SlotDefaultViewModel`，只有 `SlotEnumerator.ConnectSlots` 会填 `LinksMap`，黄金文件 `tree.json` 同样写着 `"LinksMap": {}`。要补这一维会让 STJ 需要转换器（它的字典键必须是属性名），比较就不对等。
- 在同一份 Core 修订、同一语料的同机同会话下，归档文档约为 STJ 的 1/5.95、Newtonsoft 的 1/4.87；换成不开引用保留的简单 POCO，结论不成立。跨序列化器比文档大小只能在同一份 Core 修订之间比。

**STJ 在这张图上的配置**（`StjSerializationBridge.cs`，全部实测）：

- **写**：默认对 NaN/±Infinity 抛 `ArgumentException`，要 `AllowNamedFloatingPointLiterals` 才写得出去 —— 与 §三「非有限值写成字符串」是同一个分歧。
- **读，构造器绑定报错**：主构造器类的提升属性名（`Horizontal`）与构造器形参名（`left`）不同；修法是 `TypeInfoResolver` 修饰器把 `CreateObject` 换成 `GetUninitializedObject`（只对没有公开无参构造的类型生效，与生成器 `Create()` 同源）。
- **读，接口 / 抽象类型**：修法是 `JsonPolymorphismOptions` 加枚举出来的派生表，写侧也要配；派生表要排掉泛型 —— STJ 拒绝泛型派生类型，实测对着 `VeloxCommand\`1[T1…T9,TResult]` 抛 `must not be generic`。
- 这些都是配置，不是替它手写转换器；一旦手写转换器，那一行就不是「System.Text.Json」的比较。

### 可续读窗口

没有采纳「内部游标从 UTF-16 换成 UTF-8 字节」：`ReadString`/`ReadText` 与属性赋值要 `string`；公开的 `VeloxJsonReader` 是 class，`Utf8JsonReader` 是 `ref struct` 不能当字段；`string` 入口改字节要先转码一次。

省 UTF-16 常驻走可续读窗口：

- `VeloxJsonReader` 有 `TextReader` / `Stream` 入口。`_position` 是文档绝对偏移，窗口压缩时改 `_origin` 而不动偏移；`Require(floorAbs, count)` 负责压缩、增长、续读。**一个 token 在窗口里始终连续**靠 `floorAbs` 保证 —— 扫描不定长 token 的循环把起点传下去。
- 两个钉住下限的字段：`_checkpointFloor`（`$ref`/`$id`/`$type` 探测回退期间必须 `try/finally`）与 `_memberHeld`（`NextMember()` 记下名字后置位，任何取值方法都要清掉，否则长字符串值会把下限钉在名字上）。`PrepareSpace` 要把 `_memberHeld` 保到 `_memberStart - 1`（开引号），见 `VeloxJsonReader.cs`。
- 写侧提供 `WriteTo(TextWriter, …)` 与 `WriteTo(Stream, …)`。`$ref` 只向后指，单遍前向读就够。峰值为「缓冲区 + 对象图」；缓冲区会为一个超长 token 增长到那个 token 的大小。`CharAt`/`Require` 的间接层曾让 10 000 节点两用例各慢 3%；`SkipWhitespace`、`ReadQuoted` 扫描、`ReadBareToken` 与 `MemberNameEquals` 各有 string 直连快路径。

### 四处「长度感知」的比较

窗口截断时不能拿前缀去比：`NextIsNull`、`ReadLiteral`、`StartsWithQuoted`、`MemberNameEquals` 四个都必须先 `Require` 足长度再比。漏掉任一处，症状是「只在分块边界上、只在恰好截断时」解析出错，普通测试抓不住。守卫在 `VeloxJsonStreamingTests`：黄金文件按 1 字符一段喂入（缓冲区小到 1 逼出增长路径），断言 `write(read(golden)) == golden`。

---

## 五、生成器包缺席时 Release 通道跑不起来

`VeloxDev.Core.csproj` 在非 Debug 下引用 `VeloxDev.Core.Generator` 包；Debug 用本地生成器源码。重新验证 Release 前先确认包里有 `analyzers/dotnet/cs/VeloxDev.Core.Generator.dll`，否则 Core 会以「不实现接口成员」错误失败。生成器包缺席时本仓库只有 Debug 可构建。基准的 `-c Debug -p:Optimize=true` 与 `-t:Rebuild` 条件见 §四。

---

## 六、生成器产物不会落到 `obj/` 下，除非显式打开

`obj/Debug/*/generated/...` 里的 `*_VeloxJson.g.cs` 可能是上一次显式开启 `EmitCompilerGeneratedFiles` 时的遗留。Roslyn 默认只在内存里持有生成结果；要落盘得加 `-p:EmitCompilerGeneratedFiles=true`。**别用文件时间戳判断生成器跑没跑。**

**`CompilerGeneratedFilesOutputPath` 不要指进工程目录。** 指到 `generated/` 这类工程内路径时，下一次构建的默认 `**/*.cs` glob 会把上一轮产物当源码再编一遍，报 `CS0102` 一堆重复定义（仓库外无 UI 验证工程实测）。落点留在 `obj/` 下，或对该目录加 `<Compile Remove>`。

---

## 七、覆盖率怎么量才准

`Src/Core/VeloxDev.Core/Serialization/` 的覆盖率报告里只有 `Annotations/ArchiveOptions.cs` 不在（它只有枚举定义，没有可测语句）。

**两个测试程序集各出一份读数**（`VeloxDev.Core.Test` 与 `VeloxDev.Extensions.Test`），覆盖率按项目出报告，必须合并：两个项目各跑一次 `dotnet test --collect:"XPlat Code Coverage"`，再 `dotnet-coverage merge -f cobertura -o 合并.xml <所有 coverage.cobertura.xml>`。

- **不要手工按「每个文件取较大的 covered」合并** —— 同一条 `&&` 的两条臂可能各落在不同报告里，取最大值等于丢掉一半。
- **`dotnet vstest <两个 dll> --Collect:"XPlat Code Coverage"` 找不到收集器**（coverlet 的收集器不在输出目录里）。
- **edge-case 测试大多写在 `VeloxDev.Core.Test/Serialization/`**：`VeloxJsonText`、`VeloxJsonWriter` 的内部构造器与 `FlushBuffer`、`SerializationOptions.ExcludedPropertyTypes` 都是 `internal`，而 `InternalsVisibleTo` 只给了 `VeloxDev.Core.Test`（`Src/Core/VeloxDev.Core/Properties/AssemblyInfo.cs`）。`VeloxDev.Extensions.Test` 看不到它们，那边只放需要生成类型的往返测试。
