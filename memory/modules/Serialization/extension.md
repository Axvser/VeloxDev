# Serialization — 扩展

> 引擎：`Src/Core/VeloxDev.Core/Serialization/`。生成器：`Src/Generators/VeloxDev.Core.Generator/Writers/VeloxJsonCodeWriter.cs`。闭世界与逐字节契约见 [architecture.md](architecture.md)。

---

## 一、想改「某个值怎么写」，先看改的是哪一侧

同一个拼写规则在三条路上都要成立，但只有一处是权威：

| 你要改的 | 打开 |
| --- | --- |
| 字符串怎么转义、double 怎么拼 | `VeloxJsonText.cs` —— 拼法只在这里定义。归档写入器（`VeloxJsonWriter.WriteEscaped` 只是转发）与 JSON 树（`VeloxJsonValue`）都走它 |
| 数字/布尔/`Guid` 的写法 | `VeloxJsonWriter.cs` 的 `WriteInt32` / `WriteInt64` / `WriteDouble` / … |
| 缩进、换行、成员分隔 | `VeloxJsonWriter.cs` 的 `NewLine()` / `Separate()` / `StartContainer()` |
| `$id` / `$type` / `$ref` 的书架结构 | `VeloxJsonWriter.WriteStartObject` 与 `VeloxJsonReader.BeginObject` |

**官方路径 vs 会在编译期通过的错误捷径：**

- ✅ 改 `VeloxJsonText`。
- ❌ 在 `VeloxJsonWriter` 里另写一份转义 —— 两处规则会各自漂移且不报错，让「归档写的」与「JSON 树写的」不是同一种文档。
- ❌ 把 `NewLine()` 里的 `Environment.NewLine` 换成 `"\n"`。见 [architecture.md](architecture.md) §三：会通过弱闸、在强闸上失败。

---

## 二、想改「生成出来的读写器长什么样」

生成器的产物调用引擎，引擎实现可以换，**两侧的调用面必须同时改**。

1. 引擎侧：在 `VeloxJsonReader` / `VeloxJsonWriter` / `VeloxJsonSerializer` 上加或改成员。**同步与异步两条链路都要改** —— 异步面在 `*.Async.cs` 里，生成器为每个类型产出 `X` 与 `XAsync` 一对。**`VeloxJsonRegistry` 的注册方法也是这条调用面的一部分**：生成物在 `[ModuleInitializer]` 里调批量 `Register(VeloxJsonTypeRegistration[], VeloxJsonContainerRegistration[])`，配套数据结构与声明方标记 `VeloxJsonGeneratedTypeAttribute` 同在 Core；签名一改，旧 `.g.cs` 编不过（归属与标记规则见 [architecture.md](architecture.md) §一）。
2. 生成器侧：`Writers/VeloxJsonCodeWriter.cs` 里对应的 `AppendLine` 字符串，两套都要发（`WriteWriterBody` / `WriteReaderBody` 各带一个 `async` 参数）。
3. 两侧一起提交。只改一侧的后果是产物编不过，或者编得过但行为与另一侧不一致。
4. 加完跑 `VeloxJsonStreamingTests`（两条路各跑一遍同一批语料）与两个标量对照测试（`ShapeRoundTripTests` / `ElementScalarRoundTripTests`）。

**联动清单（漏一处不报错，只静默不同步）：**

- 生成器的 `<Version>`（`VeloxDev.Core.Generator.csproj`）
- 每一处 `PackageReference Include="VeloxDev.Core.Generator"` —— `Examples/Workflow/Directory.Build.props`、`Examples/Theme/Directory.Build.props`、`Examples/Workflow/Avalonia Trimmed/Directory.Build.props` 与各测试工程
- 每一处配套的 `ProjectReference`（`Condition="'$(Configuration)' == 'Debug'"`）
- `Src/Test/Functional/Unit/Core/VeloxDev.Core.Test/VeloxDev.Core.Test.csproj` 是不分 Debug/Release 的那一处，动机写在它的注释里

> ⚠ 非 Debug 走生成器包；包缺席时仓库只有 Debug 可构建，证据见 [architecture.md](architecture.md) §五。改了生成器只在 Debug 生效；升版本号是单独一步。

---

## 三、想加一个新拼写/新成员类型（例如一种新的容器形状）

1. `Base/VeloxJsonModel.cs` 的 `Classify` 决定成员算标量、集合还是字典 —— 新形状先在这里加。它的返回值是四元组 `(Kind, Element, Key, InterfaceKeyed)`：**`Key` 是字典的键类型，也是 `Reachable` 的入口之一**，新形状要么给它一个键，要么显式给 `null`。
2. 若它需要读回来，还要 `CollectNestedContainers` 与 `IsContainerReadable` 认它。只加写侧会让嵌套容器写得出去、读不回来，见 `VeloxJsonRegistry.Register` 的容器注册说明。
3. `Writers/VeloxJsonCodeWriter.cs` 的 `ReadMember` 发对应的读法。
4. 跑 `Src/Test/Functional/Unit/Extensions/VeloxDev.Extensions.Test` —— 逐字节黄金与幂等测试会当场告诉你产物变了没有。

**成员收录顺序是契约的一部分**：手写可写属性（声明顺序）在前，`[VeloxProperty]` 提升出来的字段（字段顺序）在后，接口/继承来的再往后。规则在 `Base/VeloxJsonModel.cs` 的 `ReadMembers`。改它会直接打翻黄金文件，改之前先看 `SerializationOrderTests`。

---

## 四、想加一个能被序列化的类型

不需要动引擎，只需要让它进得了闭世界 —— 见 [architecture.md](architecture.md) §一。四条路：实现四个组件接口之一、贴 `[VeloxProperty]`、贴 `[Archivable]`、或带 `[WorkflowBuilder.*]`；或者从这些类型出发沿成员的声明类型走到。**能走到的比声明本身宽**（派生类向下展开、字典的键、根形状开放泛型的约束）。

`[Archivable(typeof(A), typeof(B))]` 把被点名的类型直接当根收进来，可以链式（被点名的类型自己也能再点名），去重靠 `included`。点名却发不出条目的类型报 `VELOX_JSON_ARCH001`（错误）—— 判据与措辞在 `Base/VeloxJsonModel.cs` 的 `WhyNotWritable`。

走不到也不打紧：写它时会抛 `MissingWriter`，错误信息本身写着为什么。不要加反射兜底 —— 闭世界是这套东西能裁剪的前提。

**成员类型声明成基类时，本程序集里它的派生类 / 实现类会被自动收进来**（对具体基类也成立）；跨程序集的实现者要自己贴 `[Archivable]`。失败形态（写抛 `MissingWriter`、读抛 `MissingReader`、`object` 成员静默降级成字典）见 [pitfalls.md](pitfalls.md) §五。

**收录了什么可以不用猜**：全量清单（类型名 + `$type` 名 + 出处）写在生成文件 `*_VeloxJson.g.cs` 的文件头注释里（VS：Dependencies → Analyzers；CLI：`-p:EmitCompilerGeneratedFiles=true`）。构建期只有两类出声：`VELOX_JSON_INCLUDE001`（Info）只报没有声明点名过的那些，`VELOX_JSON_GENERIC001`（Warning）报解析不出的类型参数。

---

## 四·五、想改「某一个成员怎么写」

`[Archive(ArchiveOptions, object?)]` 是成员级开关：`KeepProperty` 放行计算属性、`KeepField` 放行没有对应属性的字段、`IgnoreField` 把成员整个排除、`ReName` 换成员在文档里的名字（第二个实参给新名）、`EnumName` 让那一个枚举成员写值名（默认仍是底层整数）。

.NET 自带的 `[JsonIgnore]` 一并认：`Always`（默认）= 排除，`Never` = 显式放行，`WhenWritingNull` / `WhenWritingDefault` = 条件写出。给已经有 `[JsonIgnore]` 的类型接入这套格式时不必改写。

`EnumName` 只对枚举与可空枚举有意义，用在别处报 `VELOX_JSON_MEMBER001`。

**必填**走 C# 的 `required` 或 STJ 的 `[JsonRequired]`：生成的 reader 缺了它就抛 `InvalidOperationException`。必填与「排除」「条件写出」互斥，三者一起用会让文档永远无法满足，生成器报错。

**它只动单个成员，不动规则**：成员顺序是逐字节契约，`[Archive]` 不重排、不改变其余成员的取舍。改「所有成员」的粒度只有 `SerializationOptions.WithExcludedPropertyTypes`，按**声明类型**精确匹配（`ViewModelSerializer.cs` → `VeloxJsonSerializer.cs`）。

写这个特性时有三个约束（生成器看不见别的生成器、生成器引用不了目标程序集、引用程序集剥非 public 成员），都记在 [pitfalls.md](pitfalls.md) §六。

---

## 四·六、想让没有公开无参构造的类型可读

不用加特性。生成器选一个 public 构造器（多个时优先纯赋值，否则第一个），`Create()` 用 `Activator` 以参数默认值构造，然后回填可写成员；没有 public 构造器时，非 public 无参构造走 `nonPublic: true`。**构造器只应是赋值**：`Member = param;` / 常量 / `default`，目标是 auto-property、`[VeloxProperty]` 提升属性或字段。

分析器 `VELOX_JSON_CTOR003`（Warning）指出不纯的构造器：参数转换/计算、方法调用、事件订阅、控制流、`this(...)`/`base(...)`、目标 setter 有逻辑。多个 public 构造器报 `VELOX_JSON_CTOR002`；没有可用构造路径报 `VELOX_JSON_CTOR001`（Info）。

**构造器独有赋值的 get-only 成员读不回来**：它们不进文档，加载后是默认值。构造器是纯赋值时这没有副作用；有实际的转换/调用时分析器会警告。读侧先回填构造器初始化过的可写成员，再回填其余成员，避免 setter 的时序错误。

`VELOX_JSON_CTOR003` 的消息逐条列出现有构造器的时序点（行号 + 表达式/语句），`AdditionalLocations` 指向每个点；`VELOX_JSON_CTOR001/002/003` 的 lightbulb 只有两条：**给类型的归档成员加 `[Archive(ArchiveOptions.IgnoreField)]`**（这个类型不是文档状态）或**文件级 `#pragma warning disable`**（显式接受）。不提供「补 public 无参构造」的修补：那只是把同一组默认值换成另一条构造路径，纯赋值/转换/业务触发的判断仍留给开发者。`CodeFixes/ArchiveConstructorCodeFixProvider.cs`；`ArchiveCodeFixTests` 钉住两条修补与「没有加构造器动作」。
