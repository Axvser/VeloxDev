# MVVM — 扩展

> 面向「我要加一个新东西」和「我要写一个新视图模型」。架构见 [architecture.md](architecture.md)。
> **下文不带路径的文件名都指 `Src/Generators/VeloxDev.Core.Generator/`**（`Writers/MVVMWriter.cs`、`Writers/CommandWriter.cs`、`Base/Analizer.cs`），不在本模块目录下。
> **本模块没有 `adapters/`**：运行期只依赖 `System.Windows.Input.ICommand` 与 BCL，各适配器里没有一行 MVVM 代码。

---

## 一、扩展点在哪

| 扩展点 | 具体成员 / 位置 | 类型 |
|---|---|---|
| 声明可观察属性 | `[VeloxProperty]`（`VeloxPropertyAttribute.cs`，`AttributeUsage(Field \| Property)`） | 用户 |
| 字段与属性**成对**声明同一个逻辑属性 | 同一条 `[VeloxProperty]` 同时标在字段与 `partial` 属性上：字段承载默认值与**字段专属特性**，属性承载访问形态与**属性专属特性**。属性路会复用那个字段，不另声明（`MVVMWriter.ResolveBackingStorage`） | 用户 |
| 命令参数是具体类型 → 属性变**强类型** | `[VeloxCommand] Task M(MoveArgs a)` ⇒ 属性类型 `IVeloxCommand<MoveArgs, object?>`，`canValidate` 的 partial 也拿到 `MoveArgs` | 用户 |
| 命令有**多个**形参 | 最多 15 个前导形参（+ 可选尾随 `CancellationToken`）⇒ 元数族 `IVeloxCommand<TParam1..TParamN, TResult>`。调用点写 `cmd.ExecuteAsync(a, b, ct)`，元组只在门面与管道之间 | 用户 |
| 取命令体的**返回值** | 命令体返回 `Task<R>`/`ValueTask<R>` ⇒ 属性类型 `IVeloxCommand<P, R>`：`await cmd.ExecuteAsync(p, ct)` 直接得 `R`；非强类型命令走 `IVeloxCommandResult.ExecuteAsync(object?, ct)`（装箱）。**失败即抛**（`Failed` 重抛原异常、`Canceled`/`Refused` 各抛对应类型）。无返回值时 `R = object?` 恒 null | 用户 |
| 同步取返回值 | `Execute(p, out r)` —— 阻塞调用线程到本次执行结束。**在命令体内部对自己调用会自锁** | 用户 |
| 泛型方法（T 在参数类型里）→ **访问器方法** | `[VeloxCommand] Task M<T>(T x)` ⇒ `IVeloxCommand<T, object?> GetMCommand<T>()`，按类型实参缓存。**不可绑定**，每个封闭 T 一套队列/锁 | 用户 |
| 读生成器报出的声明冲突 | `VELOX_MVVM_PROP001`（Error）/ `VELOX_MVVM_PROP002`、`VELOX_MVVM_PROP003`（Warning），见 `Diagnostics.cs`；命令侧是 `VELOX_MVVM_CMD001` | 用户读诊断 |
| 声明命令 | `[VeloxCommand(name="Auto", canValidate=false, semaphore=1)]`（`VeloxCommandAttribute.cs` 的 `VeloxCommandAttribute`） | 用户 |
| 集合项级钩子 | 四个 `partial void OnItemAddedTo{名} / OnItemRemovedFrom{名} / OnItemMovedIn{名} / OnItemsResetIn{名}`（`Base/Analizer.cs` 的 `GenerateCollectionMembers`） | 用户实现 |
| 属性级钩子 | `partial void On{名}Changing/Changed(old, new)`（`MVVMPropertyFactory.Generate`，仅当 `HasSetter`） | 用户实现 |
| 集合总闸 | `protected virtual void OnCollectionChanged<T>(string, NotifyCollectionChangedEventArgs, IEnumerable<T>?, IEnumerable<T>?)`（`Writers/MVVMWriter.cs` 的 `GenerateBody`，仅当基类没有） | 用户覆写 |
| 命令参数校验 | `canValidate: true` 时生成 `private partial bool CanExecute{名}Command({P} {源形参名})`（`Writers/CommandWriter.cs` 的 `AppendProperty`） | 用户实现 |
| 手工催 `CanExecuteChanged` | `IVeloxCommand.Notify()`（`Src/Core/VeloxDev.Core/Interfaces/MVVM/IVeloxCommand.cs` 的 `Notify`） | 用户调用 |
| 观察被吞掉的 handler 异常 | `VeloxCommand.HandlerException`（静态 `Action<Exception>?`，声明在 `CommandPipeline{TParam,TResult}.HandlerException`、`VeloxCommand` 继承得到；事件槽在 `CommandDiagnostics.HandlerException`） | 用户订阅 |
| 等「这一次执行真的结束」 | `VeloxCommandExtensions.ExecuteAndWaitAsync`（`MVVM/VeloxCommandExtensions.cs`）→ `IVeloxCommandCompletion` | 用户调用 |
| 读忙碌 / 排队状态 | `VeloxCommandExtensions.{IsBusy,ActiveCount,PendingCount}` → `IVeloxCommandStatus` | 用户调用 |
| 让事件自己编组回 UI 线程 | `CommandPipeline.EventContext`（`SynchronizationContext?`，**默认 `null` = 不编组**） | 用户设置 |
| ValueTask 命令体 | `CreateTaskOnlyWithValueTaskParameter` / `...CancellationToken`，**只在非 `netstandard2.0` 且非 `netframework` 的档（`netcoreapp3.0` 及以上）上有**（`#if !NETSTANDARD2_0 && !NETFRAMEWORK`） | 用户调用 |
| 「类算不算 MVVM 目标」 | `Base/Analizer.cs` 的 `TriggerAttributes` | 生成器作者 |
| setter 写哪套通知方法 | `MVVMWriter.DetectSetterMode` | 生成器作者 |

---

## 二、官方做法 vs 看着能编译、但错的捷径

### 1. `[VeloxCommand]` 的方法签名决定你能不能打断它

| 写法 | 生成器选的构造 | `_isCtsNeeded` | `Interrupt`/`Clear` 能打断吗 |
|---|---|---|---|
| `public Task FooAsync(object? p)` | `CreateTaskOnlyWithParameter`（`CommandWriter.ConstructionPrefix` 的 `UntypedParameterOnlyFactory`） | false | **不能** —— 只有 `Canceled` 事件，task 继续跑 |
| `public Task FooAsync(CancellationToken ct)` | `CreateTaskOnlyWithCancellationToken`（`UntypedTokenOnlyFactory`） | **true** | 能 |
| `public ValueTask FooAsync(object? p)` 等 | 按形参走对应的 `.AsTask()` thunk（`CommandWriter.BuildSpec` 强类型 / 非强类型两段）—— 四种形态与 `Task` 那四种一一对称 | `(CancellationToken)` / `(object?, CancellationToken)` 两种为 **true**，其余 false | 带 token 的两种**能** |
| `public Task FooAsync(string s, CancellationToken ct)` | `CreateTypedWithParameter<string>`（`TypedMainCtor`） | **true** | 能 |
| `public Task FooAsync(string s)`（具体类型，无 token） | `CreateTypedTaskOnlyWithParameter<string>`（`TypedParameterOnlyFactory`），属性类型 `IVeloxCommand<string, object?>` | false | **不能** |
| `public Task FooAsync(MoveArgs a, CancellationToken ct)` | `CreateTypedWithParameter<MoveArgs>`（`TypedMainCtor`），属性类型 `IVeloxCommand<MoveArgs, object?>` | **true** | 能 |
| `public Task FooAsync(A a, B b, CancellationToken ct)`（多形参） | `new VeloxCommand<A, B, object?>(…)`（`TypedResultMainCtor`），属性类型 `IVeloxCommand<A, B, object?>` | **true** | 能 |
| `public Task<R> FooAsync(R seed, CancellationToken ct)`（带返回值） | `new VeloxCommand<R, R>(…)`（`TypedResultMainCtor`）；无 token 走 `VeloxCommand<…>.CreateTaskOnlyWithResult`（`TypedResultParameterOnlyFactory`） | 带 token true；无 token 的强类型结果形态目前也走公开构造，`_isCtsNeeded: true`（见 architecture §五·1） | 带 token 能 |
| `public Task FooAsync<T>(T x) where T : class` | `IVeloxCommand<T, object?> GetFooCommand<T>()`，`ConcurrentDictionary` 按全部类型参数缓存（`CommandWriter.AppendTypeParameterAccessor`） | false | **不能** |

**强类型不是「编译期保证」**：`IVeloxCommand<TParam,TResult>` 派生自非强类型接口，`c.Execute(42)` 仍然编译通过、只在运行期 `Failed`。它给的是类型信息与强类型校验钩子。**强类型入口不装箱**（管道已泛型化为 `CommandPipeline<TParam,TResult>`）—— `CanExecute(T)`、`Execute(T)`、`ExecuteAsync(T)`、`ExecuteAsync(T, ct)`、`Execute(T, out TR)`、强类型事件投递。兜底面（`ICommand`/`IVeloxCommand*`/`e.Parameter`/`Completion.Result`）按契约仍是 `object?`，仍然装箱；绑定过来的值本来就已装箱；省下的只对代码调用点有效。**情形 2 的访问器不可绑定**，每个封闭 `T` 独立持有队列/锁/并发上限。

**返回值的四条注意**：

1. **校验器形参名必须跟源方法一致** —— `HandleNote(NotePayload note)` 生成 `CanExecuteHandleNoteCommand(NotePayload note)`；写别的名字报 **CS8826**（警告，不报错但挂着）。零形参与仅 token 的方法只能叫 `parameter`。
2. **参数类型必须可见** —— 生成的命令属性一律 `public`，强类型属性把参数类型带进签名，参数类型不可见就是 **CS0053**。
3. **`ExecuteAndWaitAsync` 不抛、只报 `CommandCompletion` 结局；`ExecuteAsync(p, ct)` / `GetResultOrThrow` 抛**。按调用点想要哪种反应来选。
4. **同步 `Execute(p, out r)` 会阻塞**（含排队与等锁），且不能从命令体内部对自己调用。

**强转是运行期的**：`FooCommand.Execute(42)` 不会编译报错，而是变成一次 `Failed` 执行（`InvalidCastException`）。多形参由元数族直接支持（最多 15 个前导形参，调用点 `cmd.ExecuteAsync(a, b, ct)`）；参数需要复用或更重的语义时仍可走 DTO：`Task FooAsync(MoveArgs args, CancellationToken ct)`。

**错的捷径**：写 `Task FooAsync(object? p)` 然后指望「取消」生效 —— 编译过、跑得动、`Canceled` 事件照发，但底层工作**不会停**。判定点在 `VeloxCommand.CreateTaskOnlyWithParameter`（传 `isCtsNeeded: false`）。

**官方做法**：要可取消就把参数写成 `CancellationToken`，并在方法体里 `ct.ThrowIfCancellationRequested()`。

### 2. 「`PropertyChanged` 事件是谁发的」

**生成器优先复用基类/框架提供的通知基础设施，没有就自举**：补 `PropertyChanged`/`PropertyChanging` 事件、`INotifyPropertyChanged`/`INotifyPropertyChanging` 接口与两个虚方法（`MVVMWriter.ConfigurePropertyNotificationInfrastructure` 决策，`GenerateBaseInterfaces` 接口、`GenerateBody` 事件与虚方法落笔）。**继承不继承基类都能编译**。想复用现成实现就继承本仓库的基类：`Examples/MVVM/WPF/Demo/ObservableViewModelBase.cs`（Avalonia 孪生 `Examples/MVVM/Avalonia/Demo/ViewModels/ObservableViewModelBase.cs`）。

**错的捷径**：以为「不继承基类就一定编译不过」而手写一套 `OnPropertyChanged` 桩 —— 生成器本就会自举，多写一份反而可能与自举产物撞签名。

**并发写**：生成属性的 setter 是「比较 → 赋值 → 通知」且不加锁，跨线程并发写会出现重复或乱序通知；属性与集合按 UI 线程归属使用，跨线程更新由调用方编组。

**线程安全 opt-in 用 `volatile` 字段**：`[VeloxProperty] private volatile int _x;`（或 partial 属性复用 `volatile` backing 字段）会让生成器为类发一个共享私有锁字段并把整个 setter（比较/钩子/赋值/通知）包进 `lock`；getter 直接读 volatile 字段。未标 `volatile` 的属性保持无锁热路径。

### 3. 「用 `[VeloxProperty]` 的字段初始化器订阅集合」

`_items = []` 直接写字段，绕过 setter，**setter 里的订阅不跑**。补洞的是 getter 侧每次访问都调的 `EnsureSubscribed`（`Analizer.GenerateGetter`）—— 这是官方设计。反直觉结论：

> **集合属性只要从未被 getter 读过，就一直是未订阅状态。** `[VeloxProperty]` 的集合属性若没有绑定到 UI（getter 从不执行），`OnItemAddedTo{名}` 永远不触发。要强制订阅，得自己读一次属性。

### 4. 「我给 `VeloxCommand` 加了个方法，绑定里用不到」

生成的命令属性声明类型是 **`IVeloxCommand`**（非强类型，`CommandWriter.AppendProperty`）或 **`IVeloxCommand<P, R>`**（强类型），不是 `VeloxCommand` / `VeloxCommand<P,R>`。`VeloxCommand` 上的任何**不在接口里**的成员在 XAML/绑定侧不可见。加成员的正确顺序是**先加接口**（`Src/Core/VeloxDev.Core/Interfaces/MVVM/IVeloxCommand.cs`），再加实现。

### 5. 「`canValidate: true` 就够了」——不够，不写实现直接编译不过

生成器只在一处**声明** `private partial bool CanExecute{名}Command({P} {源形参名});`（`CommandWriter.AppendProperty`）并把它作为 `canExecute` 传进构造。这个声明带 `private` 且返回类型非 `void` ⇒ C# 要求它**必须有实现部分**，不写就是 **CS8795 编译失败**。

**「空钩子 → `CanExecute` 恒真」这条路径不存在** —— 它连编译都过不去。仓库内的写法见 `Examples/MVVM/WPF/Demo/MainWindowViewModel.cs` 的 `CanExecuteMinusCommand`。

顺带：`canValidate: false` 时传的是按形参个数生成的恒真谓词（`CommandWriter.BuildSpec` 的 `alwaysTruePredicate`，单参 `_ => true`、多参 `(_, _) => true`），**不是 `null`** —— `CanExecuteCore` 里的 `?? true` 只对 `canExecute == null` 的手写 `new VeloxCommand(...)` 生效。

---

## 三、新增一个 X 的步骤清单

### 3a. 加一个 `[VeloxProperty]` 属性（最常见）

1. 类必须是 **`partial`**。基类不是必需的：基类链没有通知基础设施时生成器会自举事件/接口/虚方法（§二·2）；想复用就继承带 `OnPropertyChanging` / `OnPropertyChanged` / `PropertyChanged` 的基类。
2. 字段版：`[VeloxProperty] private string _name = string.Empty;`；属性版：`[VeloxProperty] public partial string Name { get; set; }`。
   **两半可以同时写**：`[VeloxProperty] private string _name = "默认值";` + `[VeloxProperty] public partial string Name { get; protected set; }` ⇒ 默认值取字段、访问器取属性、字段不重复声明。属性路**只按约定名**（`_camelCase(属性名)`）找字段，找到可访问的就复用 —— **字段标不标 `[VeloxProperty]` 都算**。名字不合约定（`m_id` 之类）不会被复用，会另声明一个 `_name`，与手写的 `m_id` 并存，互不干扰。
   名称检查是**功能性**的：`name` → `Name` 良构、不报警；只有推不出合法标识符（`_`、`_1x`）才报 `VELOX_MVVM_PROP002`。冲突（类型不一致 / 两字段撞同一属性名 / 同名非字段成员 / 字段是 `readonly`·`const`·`static` 却要支撑可写属性）报 `VELOX_MVVM_PROP001` 并**不生成**。
   **属性必须写 `partial`**，不写 `partial` 就报 `VELOX_MVVM_PROP003`（Warning）—— 属性体已经写死，生成器只能新增代码、改不进已有访问器，没有补救手段。例外：属性另有 `[ObservableProperty]` / `[Reactive]` 这类竞争生成器特性时是**合法让渡**，静默跳过不报。索引器同理报 PROP003。
3. 集合类型（实现 `INotifyCollectionChanged`）在未被 sealed 省略时生成完整成员：getter 发 `EnsureSubscribed(...)`，`GenerateCollectionMembers` 发 handler、枚举器与项级 partial 钩子；有 setter 时额外生成 setter 前后的 `Unsubscribe`/`EnsureSubscribed` 与替换钩子。sealed 且无基类观察、无用户钩子、无槽位生命周期时 tracker 自动省略（见 architecture §六）。
4. 需要集合项级反应就实现 `partial void OnItemAddedTo{名}(IEnumerable<T> items)` 等四个（签名里的元素类型由生成器从类型的泛型 `IEnumerable<T>` 推出，`Analizer.GetCollectionItemTypeName`）。
5. 构建，产物 `<类>_<命名空间>_MVVM.g.cs`（全局命名空间段为 `Global`）。

### 3b. 加一个 `[VeloxCommand]`

1. 方法可以是实例或 `static`：`CommandWriter.ReadCommandConfig` 取 `symbol.GetMembers().OfType<IMethodSymbol>()` 不按 `IsStatic` 过滤，生成的方法组不需要实例目标。
2. 选签名（见 §二·1）：要可取消就让前导形参后跟一个 `CancellationToken`（单独作为形参也行），并检查返回 `Task` / `Task<T>` / `ValueTask` / `ValueTask<T>` / `void`（`void` 不能带 token）。
3. 命名：默认 `Auto` → `方法名.Replace("Async","")`（全局替换，`Base/AIContextNaming.cs` 的 `CommandBaseName`）。要精确定名就传 `name:`。
4. 并发上限用 `semaphore:`（`Math.Max(1, ...)` 夹，`CommandWriter.ReadCommandConfig` 调 `BuildSpec` 时已夹）。
5. 需要参数校验用 `canValidate: true` + **必须**实现 `CanExecute{名}Command`（`private partial bool`，`CommandWriter.AppendProperty`）—— 不实现就 CS8795。
6. 产物 `<类>_<命名空间>_Commands.g.cs`。

### 3c. 加一个新框架的 setter 模式（例：Fody / 自家基类）

`MVVMWriter.DetectSetterMode` 返回 `SetterMode` 枚举（`Analizer.SetterMode`），结果塞进每个 `MVVMPropertyFactory.FrameworkSetterMode`（在 `MVVMWriter.ReadMVVMConfig` / `ReadAutoProperties` 装配）。加一家 = 加一个枚举值 + 在 `DetectSetterMode` 里加一段探测 + 在 `MVVMPropertyFactory.GetSetterBodyLines` 里处理该模式生成什么 setter。**探测顺序有先手**：CommunityToolkit → Prism → ReactiveUI → Caliburn，靠前命中就返回；Prism 一段同时匹配 `Prism.Mvvm.BindableBase` 与任何带非静态 `SetProperty(ref T, T, string)` 的 `INotifyPropertyChanged` 基类。插在中间会改掉后面几家的行为。

---

## 四、联动清单（改这里 = 必须同步改那几处）

### 加一个生命周期事件

| # | 位置 | 漏了的后果 |
|---|---|---|
| 1 | `CommandEventType.cs` 的 `CommandEventType` | 没有值可用 |
| 2 | `CommandPipeline{TParam,TResult}.cs` 的 `event CommandEventHandler?`（另有强类型那些显式实现） | 无处发 |
| 3 | `Src/Core/VeloxDev.Core/Interfaces/MVVM/IVeloxCommand.cs` 的事件声明 | **绑定侧永远看不到** —— 生成的属性类型是 `IVeloxCommand`（`CommandWriter.AppendProperty`） |
| 4 | 实际的 `RaiseCommandEvent(...)` / `RaisePreTerminalEvent(...)` / `EnqueueLaneEvent(...)` 调用点（`ExecuteCore`、`CompleteAccept`、`ExecuteCoreAsync`、`AfterBody`、`OnExecutionCompleted`、`InterruptAsync`、`ClearAsync`、`StartPending` 等） | 事件声明了但永不触发 |

注意**同一个 `CommandEventType` 有多个发射点**：`Canceled` 有**多处** —— `CompleteAccept` 的被锁挡下分支、`AfterBody` 的命令体取消路径、`InterruptAsync`、`ClearAsync` 的排队项、`ClearAsync` 的在跑项；`Dequeued` 也有多处 —— `ClearAsync` 排队项入 lane 与 `StartPending` 正常出队。加事件时要决定**所有**语义上该发的点，漏一个就是「某些路径上不发」。

**但 `Canceled` 的多处发射点不等于一次执行会发多条**：命令体侧用 `TryClaimTerminal(Canceled)` + `RaiseCanceled` 内联投递；`Interrupt`/`Clear` 在 `_stateLock` 内用 `TryClaimExternalCancel` 抢占终态、登记 `ExecutionEventLane` 并把取消事件入 lane，释放锁后才 `Cts.Cancel()`。加新终态发射点必须经对应 CAS 抢占，并走 `RaisePreTerminalEvent` 或 lane 保持同一次执行严格有序。

**发事件点必须落在锁外**，持锁发事件会重新引入死锁（见 [architecture.md](architecture.md) §三）。照 `TryStartPendingAsync` 的写法：锁内只收集，`Release()` 之后才发。

### 加一个 `NotifyCollectionChangedAction` 分支

生成器里有**三处** `switch (e.Action)` 模板：

- `Analizer.GenerateCollectionMembers` 里 `CollectionItemTypeName` 为空、用 `IEnumerable` 的那份模板；
- 同方法里有元素类型、用 `IEnumerable<T>` 的两份 `collectionBody` 变体：`exactBody`（sealed、无基类观察、无槽位生命周期）与 `originalBody`（其余路径）。

四个 `partial void` 声明在两类模板里各写了一遍。**加一个分支必须改三处 switch 与两组声明**—— 只改一处不会报错，而是**某一类集合属性默默少一个回调**。

### 加一个触发整个生成管线的特性

`Base/Analizer.cs` 的 `TriggerAttributes` 是硬编码清单（其中包含 `VeloxPropertyAttribute` 与 `VeloxCommandAttribute`）。不进去 ⇒ `Filters.Targets` 从不命中 ⇒ 走这条管线的生成器全程不跑。

**同一张表被六个 `Targets` 生成器共用**：`MVVM.cs`、`Command.cs`、`Workflow.cs`、`Tickable.cs`、`AopProxy.cs`、`AopSurface.cs` 都调用 `Analizer.Filters.Targets(context)`，各自再靠 `CanWrite()` 过滤（`MVVMWriter.CanWrite` 含 `IsWorkflowComponent`，这些生成器对同一个类**都可能**产出）。加一个特性进清单会**同时**喂给这些 writer。`Theme.cs`、`AIContextTree.cs`、`VeloxJson.cs`、`LanguageVersionCheck.cs` 不走这张表。

### 改 `_stateLock` 的持锁范围

见 [architecture.md](architecture.md) §三。规则：**任何用户回调都不许在锁内**。新增一个 `XxxAsync` 控制方法时，照 `InterruptAsync` 与 `ClearAsync`（`CommandPipeline{TParam,TResult}.cs`）的写法：锁内只改状态、摘列表、登记 lane 并入队事件副本 → 出锁后才 `Cancel` 事件或等待 lane 投递 → 归还借用锁。

### 与别的模块的联动

- **生成器版本**：本项目 `Src/Generators/VeloxDev.Core.Generator/` 的改动要落进各处的 `PackageReference` 才在默认 Release 生效（Debug 走 `ProjectReference`；`VeloxDevLocalCore=true` 时 Release 也换项目引用；analyzer 不随它传递）—— 那属于 Generator 模块，清单见 `memory/modules/VeloxDev.Core.Generator/extension.md` §四。
- **Workflow 槽位**：`MVVMWriter.GenerateBody` 会为 `UseWorkflowSlotLifecycle` 的属性发 `CreateSlotComponent<T>` / `OnSlotComponentAdded` / `OnSlotComponentRemoved`，其中引用 `SlotDefaultViewModel` 与 `CreateSlotCommand` —— **这条契约的归口在 WorkflowSystem**，见 `memory/modules/WorkflowSystem/`。MVVM 侧只知道「有这么三个方法要被生成」。

---

## 五、常见误判

- **`[VeloxCommand]` 标在 `static` 方法上**：生成器不过滤 `IsStatic`（`ReadCommandConfig` 取 `GetMembers().OfType<IMethodSymbol>()`），生成的是 `command: {方法名}` 方法组赋值，静态方法组赋给委托合法；校验器仍按类上的 partial 方法生成。
- **`canValidate: false` 传给构造的谓词不是 `null`**：恒真谓词按元数生成；`CanExecuteCore` 的 `?? true` 只服务手写构造。
