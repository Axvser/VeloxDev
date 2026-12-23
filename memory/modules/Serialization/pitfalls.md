# Serialization — 坑

> 与 [architecture.md](architecture.md) / [extension.md](extension.md) 配套。

---

## 一、数组与集合：支持到哪一层

**按声明类型分四种读法**（`Writers/VeloxJsonCodeWriter.cs` 的 `ReadCollection`）：

| 声明类型 | 读法 |
| --- | --- |
| `List<T>` / `ObservableCollection<T>` 等实现了 `IList` 的类型 | 就地填；成员为 null 时先造一个再填 |
| `IReadOnlyList<T>` / `ICollection<T>` / `IEnumerable<T>` 等接口 | 读进 `new List<T>()` 再赋过去 |
| `T[]` | 读进 `new List<T>()` 再 `.ToArray()` |
| `HashSet<T>` / `Queue<T>` / `Stack<T>` | 读进 `new List<T>()` 再 `new 声明类型(list)` |

四种都由**声明类型**决定，类型实参在那一层已知；数组因此能在不碰 `Array.CreateInstance` 的前提下读回来。

**仍然读不回来的是「嵌在容器里的数组」**：`List<int[]>`、`int[][]`。读到元素时手上只有一个 `Type`，按它造数组要反射。生成器报 `VELOX_JSON_MEMBER001`（`Base/VeloxJsonModel.cs` 的 `ReportNestedArray`），不是留到运行期炸。要改就声明成 `List<List<int>>`。

**`byte[]` 是标量，不是数组**：走 base64 字符串（`Classify` 里的 `IsScalar` 分支排在数组分支之前，否则它会被当成普通序列）。与 STJ / Json.NET 一致。

**Map 同理**：成员为 null 时造实例再读（`ReadMap`）。

---

## 二、Map 的键，三种写法

| 键 | 写法 | 锚点 |
| --- | --- | --- |
| `string` / `object` | 键文本直接当属性名，读回是同一个字符串 | `VeloxJsonSerializer.cs` 的 `ReadMapKey` |
| 枚举 | 写 `ToString()` 的**名字**，读 `Enum.Parse(ignoreCase: true)` —— 一致 | 同上 |
| 其它（`int` / `double` / …） | 同步写用 `Convert.ToString(key, InvariantCulture)`，读用 `Convert.ChangeType(..., InvariantCulture)`；**异步 `WriteMapAsync` 的普通键当前写成 `entry.Key.ToString()`（当前区域性）**，与同步面不一致 | 写 `WriteMap` / `WriteMapAsync`，读 `ReadMapKey` |

`double` / `decimal` 这类 `IFormattable` 键在非 invariant 区域下会被异步写漂掉；改任何一侧都要同时看另一侧。

**接口键的字典是这套格式独有的形状**：键写成键对象的引用 id，而且映射本身不写 `$id`、不写 `$type`。STJ / Json.NET 都没有这种形状，互操作时对不上。

**键类型进闭包**（`Reachable` 交出 `VeloxJsonMember.KeyType`），走的是与其它成员类型同一条路 —— 接口键因此能拿到实现类的条目。但两件事是已知契约：

- **写侧只发 id、不写对象**（`VeloxJsonWriter.GetOrAddReference` 只分配 id）。每个键对象都必须在文档别处以完整对象出现过，`ResolveReference` 才解析得回来；不成立时读侧当场 `SkipValue`，条目静默丢掉（[`VeloxJsonSerializer.cs`](../../../Src/Core/VeloxDev.Core/Serialization/VeloxJsonSerializer.cs)）。这取决于遍历顺序。
- **`object` 键不走引用 id**：`Classify` 只在 `TypeArguments[0].TypeKind == Interface` 时置 `InterfaceKeyed`，而 `object` 的 `TypeKind` 是 `Class` —— 于是它走 `Convert.ToString`，读回 `ReadMapKey` 给的字符串，装箱对象降级。这是故意的：`SlotEnumerator.conditionMap` 的 `Dictionary<object, TSlot>` 重建就假定键是字符串。

---

## 三、`DateTime` 与值拼写

写 `ToString("O")`，读 `DateTime.Parse(text, InvariantCulture, DateTimeStyles.RoundtripKind)` —— 生成器侧（`VeloxJsonCodeWriter.ScalarRead`）与引擎侧（`TryReadScalar` / `TryReadScalarAsync`）各一处，都要带 `RoundtripKind`。不带它时 `Kind = Utc` 的值（`…Z`）读回来是 `Local` 且时刻被平移。

其余值拼写见 [architecture.md](architecture.md) §三：`double` 最短往返且整数值补 `.0`、NaN/±Infinity 写成字符串、枚举默认写底层整数（写名字用 `[Archive(ArchiveOptions.EnumName)]`）、非 ASCII 不转义、空容器写 `{}` / `[]`。

---

## 四、get-only 属性默认不进文档

`ReadMembers` 要求 `property.SetMethod` 是 public 且非 init-only。只读计算属性默认既不写出、也不读入。

`[Archive(ArchiveOptions.KeepProperty)]` 把它写进文档，但读侧仍然跳过：没有 setter 可赋值，生成器不给它发读分支（`Writers/VeloxJsonCodeWriter.cs` 里 `member.WriteOnly` 跳过的就是它）。往返仍然丢这个成员。

**排除单个成员**用 `[Archive(ArchiveOptions.IgnoreField)]` 或 .NET 自带的 `[JsonIgnore]`（`Always` 排除、`Never` 放行、两个条件值条件写出）。按**声明类型**整批排除用 `SerializationOptions.WithExcludedPropertyTypes`（`ViewModelSerializer.cs` → `VeloxJsonSerializer.cs`），做不到「排掉基类、留下派生」。

---

## 四·一、没有公开无参构造：默认值激活 + 两段式读取

`SelectActivation`（`Base/VeloxJsonModel.cs`）选构造路径：

- 有 public 无参构造（或 struct）→ 既有 `new T()`；
- 否则 public 有参构造：多个时优先纯赋值的，仍没有就走声明顺序第一个；
- 没有 public 有参构造：非 public 的无参构造走 `Activator.CreateInstance(type, nonPublic: true)`；
- 都没有 → `VELOX_JSON_CTOR001`（Info），读取仍抛 `NotSupportedException`。

`Create()` 发出 `Activator.CreateInstance(typeof(T), new object?[] { default(P1), … })`。构造参数只提供初始值：可写成员随后由文档回填。AOT 探针验证了 public 有参、public 无参、`nonPublic: true` 三种形态。

**两段式读取**：每个成员先读进 `__m_<成员>` 局部变量；`FinishObject` 之后先按构造器赋值顺序回填它初始化过的可写成员，再回填其余成员。依赖构造参数初始化成员的 setter 不会在文档顺序提前时看到默认值（`OrderSensitive` 钉住）。

**分析器**：`VELOX_JSON_CTOR003`（Warning）只报不纯的激活构造器 —— 参数被转换/计算、调用方法、事件订阅、控制流、显式 `this(...)`/`base(...)`、或目标 setter 有逻辑。消息逐条列出每个时序点（`line N: parameter 'x' is transformed by ...` / `it executes ...`），并把风险表达式/语句作为 `AdditionalLocations`。纯赋值（`Member = param;` / 常量 / default，目标是 auto-property、`[VeloxProperty]` 提升属性或字段）静默。多个 public 构造器报 `VELOX_JSON_CTOR002`（Warning）。

**边界**：构造函数独自赋值的 get-only 成员不写进文档，加载后是默认值（`AgentMessages` 的 `Role` / 工具字段就是这样）；分析器是语法级判定，被调用方法内部的副作用证明不了，生成 setter 与 `OnXChanged` 钩子按已知规则视为纯。

---

## 五、成员声明成基类：派生类跨程序集不会被自动收进来

闭包那一趟（`Base/VeloxJsonModel.cs`）按祖先索引（`BuildFamilyIndex`，键是「自己 + 基类链 + 全部接口」）收集本程序集里派生 / 实现了这个类型的具体类型。接口、抽象类、具体基类都走这一条 —— 只展开接口/抽象类会让「声明成 `Animal`、装的却是 `Dog`」写得出读不回来。两点：

- 抽象类型与接口自己永远没有条目 —— `IsWritableType` 只认 `Class`/`Struct` 且显式拒绝抽象；`ReaderFor(接口)` 恒为 `null`。
- 候选集只有 `candidates`，即本程序集的类型；`IsWritableType` 对外程序集只放**封闭泛型 + 公开无参构造**（且非框架容器）。普通具体类若在别的程序集且在那儿不是 root，不会被自动收进来。

失败形态：

| 情况 | 写 | 读 |
| --- | --- | --- |
| 实现者与抽象同程序集且可访问 | 自动计入，成功 | 成功 |
| 实现者在别的程序集且在那儿不是 root | 抛 `MissingWriter` | 抛 `MissingReader` |
| ↳ 例外：该类型实现了 `IEnumerable` | 静默写成数组，不抛 | — |
| 成员声明成 `object` | 同上 | 不抛：`ReadByShape` 降级成 `Dictionary<string, object?>` |
| 被计入但没有公开无参构造 | 成功 | `Create()` 用 `Activator` + 构造参数默认值；可写成员回填（见 §四·一） |

**修法**：给具体类型贴 `[Archivable]`（或 `[Archivable(typeof(它))]`），让它在自己所在的程序集里成为 root。前提是那个程序集引用了 `VeloxDev.MVVM`，否则生成器在那一边不跑。不要加反射兜底。

---

## 五·五、`$type` 的名字是注册表的键，泛型要带上实参

`NameOf` / `TypeOf` 是一对字典查找，`ReadObjectValue` 靠 `TypeOf($type) ?? 声明类型` 落回一个类型。名字必须唯一标识一个封闭类型。

**泛型名字必须带类型实参**：不带时同一泛型定义的两个封闭实例会注册同一个字符串（`SlotEnumerator<SlotDefaultViewModel>` 与 `SlotEnumerator<Demo.ViewModels.SlotViewModel>` 都会写成 `"VeloxDev.WorkflowSystem.SlotEnumerator, VeloxDev.Core"`），`TypesByName[那个名字]` 谁后注册谁赢。

- **写侧不受影响**：读写器表按 `Type` 索引；`$type` 只在声明类型 ≠ 运行期类型时写。
- **读侧受影响**，只在 `$type` 真的出现时：解析可能落到另一个封闭实例 → `Create()` 造出错类型 → 生成 reader 的转型失败。
- `SlotEnumerator` 只作为具体声明类型出现时不写 `$type`；黄金文件里的 `$type` 全是非泛型。`ConditionalSlot<T>` 同样会撞。
- **嵌套泛型逐层写**：`A<int>.B<string>` 与 `A.B<int, string>` 是两个类型，挤平会拼成同一个字符串。每层的实参紧跟自己那层的名字，嵌套用 `+` 连（与 `Type.FullName` 一致）。
- **Roslyn 的 `TypeArguments` 是平铺的**（外层在前），自己那一段靠 `Arity` 从尾部切（`Skip(Length - Arity)`），判定在 `OwnTypeArgumentsOf`。
- 这个字符串没有任何人解析它 —— 只需要稳定且单射，不必是 `Type.GetType` 认的形式。已知边界：实参来自 BCL（`int`、`string`）时程序集名随 TFM 变（`System.Private.CoreLib` / `mscorlib`），跨 TFM 读旧文档时那一段可能对不上。

---

## 六、`[Archive]` 与钩子的实现约束

三条都实测过，撞上时不会报错 —— 只会静默少一个成员或一次回调。

1. **生成器不能引用它为之生成代码的程序集。** `ArchiveOptions` 在生成器里镜像成 `ArchiveFlags`，枚举值只能手工保持同步；特性实参到达时是底层整数。**`JsonIgnoreCondition` 故意没有镜像**：它按名字判（`ReadJsonIgnoreCondition` 拿常量值反查字段名再 `switch`）。.NET 11 加了 `WhenWriting`/`WhenReading`；按名字判后新增值不会被误读，不认识的会报 `UnusableArchiveDeclaration`。
2. **源生成器看不见别的生成器的产物。** `[VeloxProperty]` 提升出来的属性在 VeloxJson 生成器的视图里不存在 —— 「忽略字段、改用属性」不可表达（两者产出的代码完全一样），`IgnoreField` 取「该成员整个不进文档」这个可实现的语义。
3. **引用程序集剥掉非 public 成员 —— 消费方看不见它们。** 测试程序集看 `SlotEnumerator<SlotDefaultViewModel>` 时看不到 `internal` 的 `OnDeserializing`/`OnDeserialized`。钩子方法要能被别的程序集调必须是 `public`；`internal` 只在类型由它自己的程序集序列化时够用。判据是 `IsReachableFromGeneratedCode`，按程序集判。外程序集里 `internal`/`private` 的钩子生成器看不到、无法出声，症状是回调静默不跑；`VELOX_JSON_HOOK002` / `VELOX_JSON_MEMBER001` 只覆盖够得着却不可调的情况。

钩子本体是 BCL 四个特性，调用顺序与约束见 [architecture.md](architecture.md) §一。不要用「接口 + 转发壳」加钩子：活的是这四条 BCL 特性。

---

## 七、编译器合成的特性，源码符号上看不到

**`[RequiredMember]` 是编译器在 emit 阶段合成的**，对本次编译里声明的类型，`ISymbol.GetAttributes()` 看不到它 —— 只有从元数据读回来的符号才有。按特性找 required 成员会静默失败：生成的 `Create()` 没有对象初始化器，带 required 成员的类型编不过。

判据是编译器 API `IPropertySymbol.IsRequired` / `IFieldSymbol.IsRequired`（Roslyn ≥ 4.4；生成器与 `VeloxDev.Core.Test` 用 4.8.0）。判定与工厂初始化器在 `Base/RequiredMembers.cs`，VeloxJson 与 AIContextTree 两个生成器共用 —— 漏一处就是一个洞。

同类还有一处：**`typeof(可空的枚举)` 拿到的是 `Nullable<T>`，不是枚举本身**，`Enum.Parse` 会当场抛「Type provided must be an Enum」。写 `EnumName` 的读法时 `typeof` 要用 `UnwrapNullable` 之后的类型，赋值那侧的转型仍用可空类型。

---

## 八、两条链路是手写抄的两份，靠测试拴住

**写侧**有两张手写的标量表：`TryWriteScalar`（`VeloxJsonSerializer.cs`）与 `TryWriteScalarAsync`（`VeloxJsonSerializer.Async.cs`）。没有任何东西强制它们一致 —— 给同步那份加新标量而忘了异步那份时，两条路写出不同文档。守卫是 `ShapeRoundTripTests.TheTwoChains_SpellEveryScalarTheSameWay`：同一种对象过两条路，文档必须逐字节相同。

**读侧**也有两张表：`TryReadScalar`（`VeloxJsonSerializer.cs`）与 `TryReadScalarAsync`（`.Async.cs`）。这条路只在集合元素 / map 值 / `object` 成员上走 —— 成员自己声明成标量时，读法是生成代码直写的 `reader.ReadInt32()`，与这两张表无关。两张表都带 `byte[]`（base64）与 `DateTime` 的 `RoundtripKind`；守卫是 `ElementScalarRoundTripTests`（`VeloxDev.Extensions.Test/Serialization/`，一个模型成员是一整个标量集合，两条链各过一遍）。写侧漂移是文档不同，读侧漂移是值不同。

**仍有一处不对称**：`WriteMapAsync` 的普通键写成 `entry.Key.ToString()`，同步 `WriteMap` 用 `Convert.ToString(..., InvariantCulture)`（见 §二）。

---

## 九、与别家的边界

**与 System.Text.Json 形状不通**：STJ 的 `$type` 默认是 `FullName`（基准桥接 `StjSerializationBridge.DiscriminatorOf` 也写成 `type.FullName`），集合包成 `{"$id":…,"$values":[…]}`，字典写 `$id`，成员集是反射公开面；归档 `$type` 是注册表键，集合写裸数组，接口键字典不写 `$id`（`VeloxJsonWriter.WriteStartObjectWithoutReference`），成员集是生成契约。

**语义层可转换，成员集那条不可逆**：枚举两边都是底层整数、`byte[]` 两边都是 base64、空容器两边都是 `{}` / `[]`；标量拼写有几处不同（`double` 整数值这里补 `.0`、`DateTime` 这里写 `"O"`、非 ASCII 这里不转义）。但归档少写的那些（命令、`Helper`、`EventContext`、`IsBusy`）在别家的文档里有、在这里没有，转换是有损的。闭世界与零反射是能裁剪、能 AOT 的前提，库不承诺互操作。

**`$type` 进不了注册表会怎样**：`ReadObjectValue` 退回声明类型 —— 具体类静默丢多态，接口 / 抽象抛 `MissingReader`。

`PerformanceReport.cs` 的 `Surface` 常量 §十二「与别家序列化器的边界」是同一批事实的读者版 —— 改这里就得改那里。

---

## 十、实现上的不对称与不变量

- **异步成员名扫描与同步面同义**：`NextMemberAsync` 跳转义字符并用 `ReadMemberNameAsync` → `DecodeMemberNameAsync`；同步面走 `NextMember(out name)` 整串读。`DecodeMemberName` 不能用在异步面（它回退读的是同步 `ReadQuoted()`，流源上只会返回 false）。两边回退都依赖 `PrepareSpace` 把 `_memberHeld` 保到 `_memberStart - 1`（开引号）。
- **`ReadArray` / `ReadArrayAsync` 与 `ReadMap` / `ReadMapAsync` 都先清空非定长目标**（`if (!target.IsFixedSize) target.Clear();`）：文档说的是成员现在有什么，不是追加。定长数组跳过清空。判据 `MemberInitializerTests` 的 `write(read(document)) == document`。
- **生成的 setter 对浮点按位模式判「没变」**（生成器 `Analizer.cs`）：`BitConverter.DoubleToInt64Bits`，`float` 按值拓宽；`(-0.0).Equals(0.0)` 为真会让 `-0.0` 丢符号。判据 `NumberSpellingTests`：`-0.0`、`-0.0f`、`double?` 的 `-0.0` 各断言位模式，并对照集合元素里的 `-0.0`。
- **用 System.Text.Json 校验归档文档会多一道 64 层限制**：`JsonDocumentOptions.MaxDepth` 默认 64，而 `VeloxJsonValue` 把 Python / 表格数据写成深层对象时可以超过它；归档自己的 reader 没有这个上限。demo 的 `Examples/Workflow/Common/Lib/DependencyInjection/DemoWorkflowLoader.cs` 用 `MaxDepth = 4096`。判据：`LoadWorkflowFromFile` 读回深层文档不报 `The maximum configured depth of 64 has been exceeded`。
- **`VeloxJsonObject.Reindex(from)` 只重编 `from` 起的那些成员**（`VeloxJsonValue.cs`），不清索引：删掉一格时它之前的成员下标没动；清空重来会让删掉成员之前的那段从索引里消失（`Has` / 索引器拿不到）。
- **可空值类型的 null 必须被消费**：生成器对 `Nullable<T>` 标量发出 `(reader.ReadNullIfPresent() ? null : reader.ReadInt32())`（异步用 `ReadNullIfPresentAsync`）。`NextIsNull()` 是前瞻、不推进游标，别把它改成消费版：`ReadEnum`、集合/字典读法都把它当前瞻用。`ExecutionCheckpoint.ActiveRedirectTarget`（`int?`）为 null 时曾复现「没有重定向、没有 payload 的检查点写得出、读不回」；判据 `ExecutionCheckpointSerializationTests.ACheckpointWithNoRedirectOrData_RoundTrips`，以及 CLI 的 `AnIsolatedRunWritesTheCheckpointFile_AndInProcessCanContinueFromIt`。
- **排除表是 `AsyncLocal`，不是 `[ThreadStatic]`**：`VeloxJsonSerializer._excludedTypes` 要跟随 await 跨线程；生成的 writer 每个成员都经 `IsExcluded` 读它。判别测试 `AsyncExclusionScopeTests.AnAwaitThatResumesOnAnotherThread_StillSeesTheExclusions`。
