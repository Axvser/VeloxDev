using Microsoft.CodeAnalysis;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace VeloxDev.Generators.Writers
{
    public class WorkflowWriter : WriterBase
    {
        /// <summary>Fully qualified name of <c>ObservableCollection&lt;T&gt;</c> emitted into generated sources.</summary>
        public const string ObservableCollectionFullName = "global::System.Collections.ObjectModel.ObservableCollection";
        /// <summary>Fully qualified name of <c>Dictionary&lt;TKey, TValue&gt;</c> emitted into generated sources.</summary>
        public const string DictionaryFullName = "global::System.Collections.Generic.Dictionary";
        /// <summary>Fully qualified name of <c>object</c> emitted into generated sources.</summary>
        public const string ObjectFullName = "global::System.Object";
        /// <summary>Fully qualified name of <c>Task</c> emitted into generated sources.</summary>
        public const string TaskFullName = "global::System.Threading.Tasks.Task";
        /// <summary>Fully qualified name of <c>CancellationToken</c> emitted into generated sources.</summary>
        public const string CancellationTokenFullName = "global::System.Threading.CancellationToken";
        private WorkflowAttributeModel? _workflowModel;
        private bool _isBaseClassWorkflowGenerated;
        private bool _hasNodeDefaultsWithoutAttribute;
        private bool _hasEntryPointWithoutAttribute;

        /// <inheritdoc />
        public override void Initialize(Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax classDeclaration, INamedTypeSymbol namedTypeSymbol)
        {
            base.Initialize(classDeclaration, namedTypeSymbol);

            _workflowModel = GetWorkflowAttributeModel(namedTypeSymbol);
            _isBaseClassWorkflowGenerated = _workflowModel != null && CheckBaseClassForWorkflowInfrastructure(namedTypeSymbol.BaseType, _workflowModel.WorkflowType);
            _hasNodeDefaultsWithoutAttribute = _workflowModel == null
                && IsNodeDefaultOnlySubclass(namedTypeSymbol);
            _hasEntryPointWithoutAttribute = _workflowModel == null
                && !_hasNodeDefaultsWithoutAttribute
                && ImplementsCompileEntryPoint(namedTypeSymbol)
                && InheritsGeneratedWorkflowBase(namedTypeSymbol);
        }

        /// <inheritdoc />
        public override bool CanWrite()
        {
            return Symbol != null && (_workflowModel != null || _hasNodeDefaultsWithoutAttribute || _hasEntryPointWithoutAttribute);
        }

        /// <summary>
        /// True when the class has no [WorkflowBuilder.*] attribute but declares its own
        /// [DefaultAnchor]/[DefaultSize] AND inherits from an already-generated workflow base.
        /// Such a class must still get an InitializeWorkflowCore override so its node-layout
        /// defaults are applied instead of silently dropped.
        /// </summary>
        private bool IsNodeDefaultOnlySubclass(INamedTypeSymbol symbol)
        {
            // 无 [WorkflowBuilder.*] 特性（调用方保证），但存在节点布局默认值。
            if (GetDefaultAnchor(symbol) == null && GetDefaultSize(symbol) == null)
                return false; // no node-layout default to apply

            // 必须继承生成的 Node 类工作流基类。沿基链走，在任意层级找 [WorkflowBuilder.Node] 特性。
            var current = symbol.BaseType;
            while (current != null && current.SpecialType != SpecialType.System_Object)
            {
                if (current.GetAttributes().Any(IsWorkflowViewModelAttribute)
                    && CreateWorkflowAttributeModel(current.GetAttributes().First(IsWorkflowViewModelAttribute), current)?.WorkflowType == 2)
                    return true;
                current = current.BaseType;
            }
            return false;
        }

        /// <inheritdoc />
        public override string GetFileName()
        {
            return Symbol?.Name + ".g.cs";
        }

        /// <inheritdoc />
        public override string[] GenerateBaseTypes()
        {
            return [];
        }

        /// <inheritdoc />
        public override string[] GenerateBaseInterfaces()
        {
            var model = _workflowModel;
            if (model == null) return Array.Empty<string>();

            // 基类已经生成过时，基础设施接口由基类带着，派生只补端口这一个 —— 派生重新实现它，
            // 于是读的是派生自己的槽属性。
            if (_isBaseClassWorkflowGenerated)
            {
                return Array.Empty<string>();
            }

            var interfaces = new List<string> { GetWorkflowInterfaceName(model.WorkflowType) };
            interfaces.Add($"{NAMESPACE_VELOX_WORKFLOW}.IWorkflowBindingHost");
            if (!HasIdentifiableInfrastructure(model.TargetClassSymbol))
            {
                interfaces.Add($"{NAMESPACE_VELOX_IWORKFLOW}.IRuntimeIdentifiable");
            }

            // 节点是引擎信号的组件端；派生节点从基类继承接口，只写 override。
            if (model.WorkflowType == 2)
            {
                interfaces.Add($"{NAMESPACE_VELOX_IWORKFLOW}.IEngineSignalHandler");
            }

            return [.. interfaces];
        }

        private WorkflowAttributeModel? GetWorkflowAttributeModel(INamedTypeSymbol symbol)
        {
            var workflowAttribute = symbol.GetAttributes().FirstOrDefault(IsWorkflowViewModelAttribute);
            return workflowAttribute == null ? null : CreateWorkflowAttributeModel(workflowAttribute, symbol);
        }

        private bool CheckBaseClassForWorkflowInfrastructure(INamedTypeSymbol? symbol, int workflowType)
        {
            if (symbol == null || symbol.SpecialType == SpecialType.System_Object)
            {
                return false;
            }

            if (HasWorkflowInfrastructure(symbol, workflowType))
            {
                return true;
            }

            return CheckBaseClassForWorkflowInfrastructure(symbol.BaseType, workflowType);
        }

        private bool HasWorkflowInfrastructure(INamedTypeSymbol symbol, int workflowType)
        {
            return symbol.GetAttributes()
                .Where(IsWorkflowViewModelAttribute)
                .Select(attribute => CreateWorkflowAttributeModel(attribute, symbol))
                .Any(model => model?.WorkflowType == workflowType);
        }

        private bool IsWorkflowViewModelAttribute(AttributeData attribute)
        {
            var attributeClass = attribute.AttributeClass;
            if (attributeClass == null) return false;

            var fullName = attributeClass.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            return fullName.Contains("WorkflowBuilder.TreeAttribute") ||
                   fullName.Contains("WorkflowBuilder.NodeAttribute") ||
                   fullName.Contains("WorkflowBuilder.SlotAttribute") ||
                   fullName.Contains("WorkflowBuilder.LinkAttribute");
        }

        private WorkflowAttributeModel? CreateWorkflowAttributeModel(AttributeData attribute, INamedTypeSymbol targetClass)
        {
            var attributeClass = attribute.AttributeClass;
            if (attributeClass == null) return null;

            var fullName = attributeClass.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

            if (fullName.Contains("WorkflowBuilder.TreeAttribute"))
            {
                return CreateTreeModel(attribute, targetClass);
            }
            else if (fullName.Contains("WorkflowBuilder.NodeAttribute"))
            {
                return CreateNodeModel(attribute, targetClass);
            }
            else if (fullName.Contains("WorkflowBuilder.SlotAttribute"))
            {
                return CreateSlotModel(attribute, targetClass);
            }
            else if (fullName.Contains("WorkflowBuilder.LinkAttribute"))
            {
                return CreateLinkModel(attribute, targetClass);
            }

            return null;
        }

        private TreeAttributeModel CreateTreeModel(AttributeData attribute, INamedTypeSymbol targetClass)
        {
            var model = new TreeAttributeModel
            {
                AttributeData = attribute,
                TargetClassSymbol = targetClass,
                AttributeSymbol = attribute.AttributeClass
            };

            if (attribute.AttributeClass is INamedTypeSymbol namedType && namedType.TypeArguments.Length > 0)
            {
                model.HelperType = namedType.TypeArguments[0];
            }
            else
            {
                model.HelperType = GetDefaultHelperType("Tree") ?? throw new InvalidOperationException("Cannot resolve default Tree helper type.");
            }

            var virtualLinkType = GetConstructorArgumentAsType(attribute, "virtualLinkType", 0);
            model.VirtualLinkType = virtualLinkType ?? GetConcreteDefaultVirtualLinkType() ?? throw new InvalidOperationException("Cannot resolve default VirtualLink type.");

            var virtualSlotType = GetConstructorArgumentAsType(attribute, "virtualSlotType", 1);
            model.VirtualSlotType = virtualSlotType ?? GetConcreteDefaultVirtualSlotType() ?? throw new InvalidOperationException("Cannot resolve default VirtualSlot type.");

            return model;
        }

        private NodeAttributeModel CreateNodeModel(AttributeData attribute, INamedTypeSymbol targetClass)
        {
            var model = new NodeAttributeModel
            {
                AttributeData = attribute,
                TargetClassSymbol = targetClass,
                AttributeSymbol = attribute.AttributeClass
            };

            if (attribute.AttributeClass is INamedTypeSymbol namedType && namedType.TypeArguments.Length > 0)
            {
                model.HelperType = namedType.TypeArguments[0];
            }
            else
            {
                model.HelperType = GetDefaultHelperType("Node") ?? throw new InvalidOperationException("Cannot resolve default Node helper type.");
            }

            model.Semaphore = GetConstructorArgumentAsInt(attribute, "workSemaphore", 0) ?? 1;

            return model;
        }

        private SlotAttributeModel CreateSlotModel(AttributeData attribute, INamedTypeSymbol targetClass)
        {
            var model = new SlotAttributeModel
            {
                AttributeData = attribute,
                TargetClassSymbol = targetClass,
                AttributeSymbol = attribute.AttributeClass
            };

            if (attribute.AttributeClass is INamedTypeSymbol namedType && namedType.TypeArguments.Length > 0)
            {
                model.HelperType = namedType.TypeArguments[0];
            }
            else
            {
                model.HelperType = GetDefaultHelperType("Slot") ?? throw new InvalidOperationException("Cannot resolve default Slot helper type.");
            }

            return model;
        }

        private LinkAttributeModel CreateLinkModel(AttributeData attribute, INamedTypeSymbol targetClass)
        {
            var model = new LinkAttributeModel
            {
                AttributeData = attribute,
                TargetClassSymbol = targetClass,
                AttributeSymbol = attribute.AttributeClass
            };

            if (attribute.AttributeClass is INamedTypeSymbol namedType && namedType.TypeArguments.Length > 0)
            {
                model.HelperType = namedType.TypeArguments[0];
            }
            else
            {
                model.HelperType = GetDefaultHelperType("Link") ?? throw new InvalidOperationException("Cannot resolve default Link helper type.");
            }

            var slotType = GetConstructorArgumentAsType(attribute, "slotType", 0);
            model.SlotType = slotType ?? GetConcreteDefaultSlotType() ?? throw new InvalidOperationException("Cannot resolve default Slot type.");

            return model;
        }

        private INamedTypeSymbol? GetConstructorArgumentAsType(AttributeData attribute, string parameterName, int position)
        {
            foreach (var namedArg in attribute.NamedArguments)
            {
                if (namedArg.Key == parameterName &&
                    namedArg.Value.Kind == TypedConstantKind.Type &&
                    namedArg.Value.Value is INamedTypeSymbol typeSymbol)
                {
                    return typeSymbol;
                }
            }

            if (position < attribute.ConstructorArguments.Length)
            {
                var arg = attribute.ConstructorArguments[position];
                if (arg.Kind == TypedConstantKind.Type && arg.Value is INamedTypeSymbol typeSymbol)
                {
                    return typeSymbol;
                }
            }

            return null;
        }

        private int? GetConstructorArgumentAsInt(AttributeData attribute, string parameterName, int position)
        {
            foreach (var namedArg in attribute.NamedArguments)
            {
                if (namedArg.Key == parameterName &&
                    namedArg.Value.Kind == TypedConstantKind.Primitive &&
                    namedArg.Value.Value is int intValue)
                {
                    return intValue;
                }
            }

            if (position < attribute.ConstructorArguments.Length)
            {
                var arg = attribute.ConstructorArguments[position];
                if (arg.Kind == TypedConstantKind.Primitive && arg.Value is int intValue)
                {
                    return intValue;
                }
            }

            return null;
        }

        private ITypeSymbol? GetDefaultHelperType(string workflowType)
        {
            var containerHelper = workflowType switch
            {
                "Tree" => "VeloxDev.WorkflowSystem.ContainerTreeHelper",
                "Node" => "VeloxDev.WorkflowSystem.ContainerNodeHelper",
                "Slot" => "VeloxDev.WorkflowSystem.ContainerSlotHelper",
                "Link" => "VeloxDev.WorkflowSystem.ContainerLinkHelper",
                _ => null,
            };
            if (containerHelper is not null &&
                GetTypeSymbolFromReferencedAssemblies(containerHelper) is { } containerType)
            {
                return containerType;
            }

            var defaultHelperName = $"WorkflowHelper.ViewModel.{workflowType}";
            return GetTypeSymbolFromReferencedAssemblies(defaultHelperName) ??
                   GetTypeSymbolFromReferencedAssemblies($"VeloxDev.WorkflowSystem.{workflowType}Helper");
        }

        private INamedTypeSymbol? GetConcreteDefaultVirtualLinkType()
        {
            return GetTypeSymbolFromReferencedAssemblies("VeloxDev.WorkflowSystem.LinkDefaultViewModel")
                   ?? GetTypeSymbolFromReferencedAssemblies("VeloxDev.WorkflowSystem.LinkDefaultViewModel");
        }

        private INamedTypeSymbol? GetConcreteDefaultVirtualSlotType()
        {
            return GetTypeSymbolFromReferencedAssemblies("VeloxDev.WorkflowSystem.SlotDefaultViewModel")
                   ?? GetTypeSymbolFromReferencedAssemblies("VeloxDev.WorkflowSystem.SlotDefaultViewModel");
        }

        private INamedTypeSymbol? GetConcreteDefaultSlotType()
        {
            return GetTypeSymbolFromReferencedAssemblies("VeloxDev.WorkflowSystem.SlotDefaultViewModel")
                   ?? GetTypeSymbolFromReferencedAssemblies("VeloxDev.WorkflowSystem.SlotDefaultViewModel");
        }

        private INamedTypeSymbol? GetTypeSymbolFromReferencedAssemblies(string fullyQualifiedName)
        {
            if (Symbol == null) return null;

            var containingAssembly = Symbol.ContainingAssembly;
            if (containingAssembly == null) return null;

            var typeSymbol = containingAssembly.GetTypeByMetadataName(fullyQualifiedName);
            if (typeSymbol != null) return typeSymbol;

            foreach (var reference in containingAssembly.Modules.SelectMany(m => m.ReferencedAssemblySymbols))
            {
                typeSymbol = reference.GetTypeByMetadataName(fullyQualifiedName);
                if (typeSymbol != null) return typeSymbol;
            }

            return null;
        }

        private string GetWorkflowInterfaceName(int workflowType)
        {
            return workflowType switch
            {
                1 => $"{NAMESPACE_VELOX_IWORKFLOW}.ITreeComponent",
                2 => $"{NAMESPACE_VELOX_IWORKFLOW}.INodeComponent",
                3 => $"{NAMESPACE_VELOX_IWORKFLOW}.ISlotComponent",
                4 => $"{NAMESPACE_VELOX_IWORKFLOW}.ILinkComponent",
                _ => throw new ArgumentException($"Unknown workflow type: {workflowType}")
            };
        }

        // ICompileEntryPoint 与登记表的完全限定名，写进生成源码。
        private const string CompileEntryPointInterface = "global::VeloxDev.WorkflowSystem.ICompileEntryPoint";
        private const string CompileEntryPointRegistryType = "global::VeloxDev.WorkflowSystem.CompileEntryPointRegistry";

        // 类或基链实现 ICompileEntryPoint 时返回登记语句，否则返回空。
        private static string GenerateCompileEntryPointRegistration(INamedTypeSymbol? symbol)
            => ImplementsCompileEntryPoint(symbol) ? $"{CompileEntryPointRegistryType}.Register(this);" : string.Empty;

        // AllInterfaces 覆盖类自身与基链。
        private static bool ImplementsCompileEntryPoint(INamedTypeSymbol? symbol)
            => symbol is not null && symbol.AllInterfaces.Any(@interface =>
                @interface.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) == CompileEntryPointInterface);

        // 无特性子类要靠基类生成的 InitializeWorkflowCore 才能登记。
        private bool InheritsGeneratedWorkflowBase(INamedTypeSymbol symbol)
        {
            var current = symbol.BaseType;
            while (current != null && current.SpecialType != SpecialType.System_Object)
            {
                if (current.GetAttributes().Any(IsWorkflowViewModelAttribute)) return true;
                current = current.BaseType;
            }
            return false;
        }

        // 基链里是否有节点基类；无特性子类只有在节点基类下才继承并覆盖 IEngineSignalHandler。
        private static bool InheritsNodeWorkflowBase(INamedTypeSymbol symbol)
        {
            var current = symbol.BaseType;
            while (current != null && current.SpecialType != SpecialType.System_Object)
            {
                if (current.GetAttributes().Any(attribute =>
                        attribute.AttributeClass?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
                            .Contains("WorkflowBuilder.NodeAttribute") == true))
                {
                    return true;
                }

                current = current.BaseType;
            }

            return false;
        }

        private string GetWorkflowHelperInterfaceName(int workflowType)
        {
            return workflowType switch
            {
                1 => $"{NAMESPACE_VELOX_IWORKFLOW}.ITreeHelper",
                2 => $"{NAMESPACE_VELOX_IWORKFLOW}.INodeHelper",
                3 => $"{NAMESPACE_VELOX_IWORKFLOW}.ISlotHelper",
                4 => $"{NAMESPACE_VELOX_IWORKFLOW}.ILinkHelper",
                _ => throw new ArgumentException($"Unknown workflow type: {workflowType}")
            };
        }

        /// <inheritdoc />
        public override string GenerateBody()
        {
            var model = _workflowModel;
            if (model == null)
            {
                // 只覆盖节点布局默认值、不带 [WorkflowBuilder.*] 的子类：生成 InitializeWorkflowCore 覆盖，在继承的基实现之上应用 [DefaultAnchor]/[DefaultSize]。
                if (_hasNodeDefaultsWithoutAttribute)
                {
                    var defaultsSb = new StringBuilder();
                    GenerateNodeDefaultsOnlyOverrideBody(defaultsSb);
                    defaultsSb.AppendLine(SignalHandlerWriter.Generate(isDerived: true));
                    return defaultsSb.ToString();
                }
                if (_hasEntryPointWithoutAttribute)
                {
                    var entrySb = new StringBuilder();
                    entrySb.AppendLine($$"""
                        protected override void InitializeWorkflowCore()
                        {
                            base.InitializeWorkflowCore();
                            {{GenerateCompileEntryPointRegistration(Symbol)}}
                        }
                        """);
                    if (InheritsNodeWorkflowBase(Symbol!))
                    {
                        entrySb.AppendLine(SignalHandlerWriter.Generate(isDerived: true));
                    }
                    return entrySb.ToString();
                }
                return string.Empty;
            }

            var sb = new StringBuilder();

            if (_isBaseClassWorkflowGenerated)
            {
                GenerateHelperOverrideBody(sb, model);
                // 基类已经有整套基础设施，派生只补 Helper —— 但端口要自己说：基类那份读的是基类的槽属性，
                // 派生若声明了自己的槽，继承来的实现看不见它们。
                if (model.WorkflowType == 2)
                {
                    sb.AppendLine(SignalHandlerWriter.Generate(isDerived: true));
                }
                return sb.ToString();
            }

            switch (model.WorkflowType)
            {
                case 1: // Tree
                    GenerateTreeBody(sb, (TreeAttributeModel)model);
                    break;
                case 2: // Node
                    GenerateNodeBody(sb, (NodeAttributeModel)model);
                    break;
                case 3: // Slot
                    GenerateSlotBody(sb, (SlotAttributeModel)model);
                    break;
                case 4: // Link
                    GenerateLinkBody(sb, (LinkAttributeModel)model);
                    break;
            }

            if (model.WorkflowType == 2)
            {
                sb.AppendLine(SignalHandlerWriter.Generate(isDerived: false));
            }

            return sb.ToString();
        }

        private void GenerateHelperOverrideBody(StringBuilder sb, WorkflowAttributeModel model)
        {
            sb.AppendLine($$"""
                    protected override void EnsureComponentHelper()
                    {
                        if (Helper is not {{model.HelperType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}})
                        {
                            Helper = new {{model.HelperType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}}();
                        }
                    }
                """);

            var entryRegistration = GenerateCompileEntryPointRegistration(model.TargetClassSymbol);

            // 节点子类用自身的插槽/枚举器扩展一次性初始化核心，并可选地加上自己的 DefaultAnchor/DefaultSize；
            // 入口点登记一并写进同一个覆盖，避免派生入口只在基类实例上生效。
            if (model.WorkflowType == 2)
            {
                var members = GetNodeInitMembers(model.TargetClassSymbol);
                var defaults = GenerateNodeDefaultAssignments(model.TargetClassSymbol);
                if (members.Count > 0 || !string.IsNullOrWhiteSpace(defaults) || !string.IsNullOrWhiteSpace(entryRegistration))
                {
                    var initBody = GenerateInitializeWorkflowBody(model.TargetClassSymbol, isOverride: false);
                    sb.AppendLine($$"""
                        protected override void InitializeWorkflowCore()
                        {
                            base.InitializeWorkflowCore();
                            {{initBody}}
                            {{defaults}}
                            {{entryRegistration}}
                        }
                        """);
                }
            }
            else if (!string.IsNullOrWhiteSpace(entryRegistration))
            {
                sb.AppendLine($$"""
                    protected override void InitializeWorkflowCore()
                    {
                        base.InitializeWorkflowCore();
                        {{entryRegistration}}
                    }
                    """);
            }
        }

        /// <summary>
        /// 节点把自己的端口说出来 —— 生成器知道这些名字，所以由它写，平台适配器就不必按名反射去读。
        /// </summary>
        /// <remarks>
        /// 约定：普通槽 <c>InputSlot</c> / <c>OutputSlot</c>，枚举器 <c>InputSlots</c> / <c>OutputSlots</c>，
        /// 标题取提升后名为 <c>Title</c> 或 <c>Name</c> 的字符串成员。名不在此列、或要把某个口的角色换过来，
        /// 都由宿主自己的声明覆盖（适配器优先看声明）。
        /// </remarks>
        private string GenerateHelperProperty(WorkflowAttributeModel model)
        {
            var helperInterface = GetWorkflowHelperInterfaceName(model.WorkflowType);
            var helperType = model.HelperType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

            return $$"""
                private {{helperInterface}} workflowHelper = new {{helperType}}();
                private {{NAMESPACE_VELOX_WORKFLOW}}.IGraphBinding? __workflowBinding;
                private readonly {{NAMESPACE_VELOX_WORKFLOW}}.GraphBinding __fallbackBinding = new();
                private bool __bindingCreated;
                public event global::System.EventHandler<global::VeloxDev.WorkflowSystem.GraphBindingResolvedEventArgs>? BindingResolved;
                public {{NAMESPACE_VELOX_WORKFLOW}}.IGraphBinding Binding
                {
                    get
                    {
                        if (__workflowBinding is not null) return __workflowBinding;

                        var located = {{NAMESPACE_VELOX_WORKFLOW}}.WorkflowBindingResolver.Resolve(this) as {{NAMESPACE_VELOX_WORKFLOW}}.IGraphBinding;
                        var result = located ?? __fallbackBinding;
                        if (!__bindingCreated)
                        {
                            __bindingCreated = true;
                            OnBindingCreated(result);
                        }

                        if (located is not null)
                        {
                            __workflowBinding = located;
                            BindingResolved?.Invoke(this, new global::VeloxDev.WorkflowSystem.GraphBindingResolvedEventArgs(located));
                            return located;
                        }

                        BindingResolved?.Invoke(this, new global::VeloxDev.WorkflowSystem.GraphBindingResolvedEventArgs(__fallbackBinding));
                        return __fallbackBinding;
                    }
                }
                partial void OnBindingCreated({{NAMESPACE_VELOX_WORKFLOW}}.IGraphBinding binding);
                partial void OnGraphBindingChanged(
                    {{NAMESPACE_VELOX_WORKFLOW}}.IGraphBinding binding,
                    {{NAMESPACE_VELOX_IWORKFLOW}}.IGraphServiceHost? host,
                    int generation);
                public virtual {{helperInterface}} Helper
                {
                    get => workflowHelper;
                    protected set
                    {
                        if (global::System.Object.ReferenceEquals(workflowHelper, value)) return;
                        OnPropertyChanging(nameof(Helper));
                        workflowHelper = value;
                        OnPropertyChanged(nameof(Helper));
                    }
                }
                """;
        }

        private string GenerateWorkflowLifecycleBody(WorkflowAttributeModel model, string initializeCoreBody)
        {
            var helperInterface = GetWorkflowHelperInterfaceName(model.WorkflowType);
            var helperType = model.HelperType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var componentType = GetWorkflowInterfaceName(model.WorkflowType);
            var coreBody = string.IsNullOrWhiteSpace(initializeCoreBody)
                ? string.Empty
                : initializeCoreBody;
            var entryRegistration = GenerateCompileEntryPointRegistration(model.TargetClassSymbol);
            var unregisterBody = GenerateSlotEnumeratorUnregisterBody(model);
            var reinstallBody = GenerateSlotEnumeratorReinstallBody(model);

            return $$"""
                private bool __veloxWorkflowInitializationStarted;
                private bool __veloxWorkflowHelperInstalled;
                private bool __veloxWorkflowCoreInitialized;

                protected virtual void EnsureComponentHelper()
                {
                    if (Helper is not {{helperType}})
                    {
                        Helper = new {{helperType}}();
                    }
                }
                protected virtual void InitializeWorkflowCore()
                {
                    {{coreBody}}
                }
                public virtual {{helperInterface}} GetHelper() => Helper;
                public virtual void InitializeWorkflow()
                {
                    if (!__veloxWorkflowInitializationStarted)
                    {
                        __veloxWorkflowInitializationStarted = true;
                        EnsureComponentHelper();
                    }
                    if (!__veloxWorkflowHelperInstalled)
                    {
                        Helper.Install(({{componentType}})this);
                        __veloxWorkflowHelperInstalled = true;
                    }
                    if (!__veloxWorkflowCoreInitialized)
                    {
                        __veloxWorkflowCoreInitialized = true;
                        InitializeWorkflowCore();
                    }
                    {{entryRegistration}}
                    if (this is {{NAMESPACE_VELOX_IWORKFLOW}}.IGraphServiceHost graphHost)
                    {
                        var host = graphHost as {{NAMESPACE_VELOX_IWORKFLOW}}.IGraphServiceHost;
                        if (Binding is {{NAMESPACE_VELOX_WORKFLOW}}.IGraphBindingControl control)
                            control.SetGraphHost(host);
                        OnGraphBindingChanged(Binding, host, Binding.Generation);
                        if (this is {{NAMESPACE_VELOX_IWORKFLOW}}.ITreeComponent tree &&
                            tree.VirtualLink is {{NAMESPACE_VELOX_WORKFLOW}}.IWorkflowBindingHost linkBinding)
                        {
                            if (linkBinding.Binding is {{NAMESPACE_VELOX_WORKFLOW}}.IGraphBindingControl linkControl)
                                linkControl.SetGraphHost(host);
                        }
                    }
                }
                public virtual void SetHelper({{helperInterface}} helper)
                {
                    if (global::System.Object.ReferenceEquals(Helper, helper)) return;
                    __veloxWorkflowInitializationStarted = true;
                    {{unregisterBody}}
                    if (__veloxWorkflowHelperInstalled)
                    {
                        Helper.Uninstall(({{componentType}})this);
                    }
                    Helper = helper;
                    helper.Install(({{componentType}})this);
                    __veloxWorkflowHelperInstalled = true;
                    {{reinstallBody}}
                }
                """;
        }

        // 换 helper 前先从旧 helper 摘掉生成的枚举器；旧 helper 不是注册表时什么都不做。
        private string GenerateSlotEnumeratorUnregisterBody(WorkflowAttributeModel model)
        {
            if (model.WorkflowType != 2) return string.Empty;

            var sb = new StringBuilder();
            var wroteHeader = false;
            foreach (var m in GetNodeInitMembers(model.TargetClassSymbol))
            {
                if (!m.IsSlotEnumerator) continue;
                if (!wroteHeader)
                {
                    sb.AppendLine("if (Helper is global::VeloxDev.WorkflowSystem.IConditionalSlotRegistry previousRegistry)");
                    sb.AppendLine("{");
                    wroteHeader = true;
                }
                sb.AppendLine($"    if ({m.FieldName} is not null) previousRegistry.Unregister({m.FieldName});");
            }
            if (!wroteHeader) return string.Empty;

            sb.AppendLine("}");
            return sb.ToString().TrimEnd();
        }

        // 新 helper 装好后把生成的枚举器重新挂上去。
        private string GenerateSlotEnumeratorReinstallBody(WorkflowAttributeModel model)
        {
            if (model.WorkflowType != 2) return string.Empty;

            var sb = new StringBuilder();
            foreach (var m in GetNodeInitMembers(model.TargetClassSymbol))
            {
                if (!m.IsSlotEnumerator) continue;
                sb.AppendLine($"if ({m.FieldName} is not null) {m.FieldName}.Install(this, \"{m.PropertyName}\");");
            }
            return sb.ToString().TrimEnd();
        }

        private void GenerateTreeBody(StringBuilder sb, TreeAttributeModel model)
        {
            sb.AppendLine($$"""
         {{GenerateHelperProperty(model)}}
         {{GenerateIdentifiableMember()}}

         private {{NAMESPACE_VELOX_IWORKFLOW}}.ILinkComponent virtualLink = new {{model.VirtualLinkType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}}() { Sender = new {{model.VirtualSlotType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}}(), Receiver = new {{model.VirtualSlotType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}}() };
         private {{NAMESPACE_VELOX_WORKFLOW}}.CanvasLayout layout = new();
         private {{ObservableCollectionFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.INodeComponent> nodes = [];
         private {{ObservableCollectionFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ILinkComponent> links = [];
         private {{DictionaryFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent, {{DictionaryFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent, {{NAMESPACE_VELOX_IWORKFLOW}}.ILinkComponent>> linksMap = [];

         protected virtual {{TaskFullName}} CreateNode({{ObjectFullName}}? parameter, {{CancellationTokenFullName}} ct)
         {
             if (parameter is not {{NAMESPACE_VELOX_IWORKFLOW}}.INodeComponent node) return {{TaskFullName}}.CompletedTask;
             Helper.CreateNode(node);
             return {{TaskFullName}}.CompletedTask;
         }
         protected virtual {{TaskFullName}} SetPointer({{ObjectFullName}}? parameter, {{CancellationTokenFullName}} ct)
         {
             if (parameter is not {{NAMESPACE_VELOX_WORKFLOW}}.Anchor anchor) return {{TaskFullName}}.CompletedTask;
             Helper.SetPointer(anchor);
             return {{TaskFullName}}.CompletedTask;
         }
         protected virtual {{TaskFullName}} ResetVirtualLink({{ObjectFullName}}? parameter, {{CancellationTokenFullName}} ct)
         {
             Helper.ResetVirtualLink();
             return {{TaskFullName}}.CompletedTask;
         }
         protected virtual {{TaskFullName}} SendConnection({{ObjectFullName}}? parameter, {{CancellationTokenFullName}} ct)
         {
             if (parameter is not {{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent slot) return {{TaskFullName}}.CompletedTask;
             Helper.SendConnection(slot);
             return {{TaskFullName}}.CompletedTask;
         }
         protected virtual {{TaskFullName}} ReceiveConnection({{ObjectFullName}}? parameter, {{CancellationTokenFullName}} ct)
         {
             if (parameter is not {{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent slot) return {{TaskFullName}}.CompletedTask;
             Helper.ReceiveConnection(slot);
             return {{TaskFullName}}.CompletedTask;
         }
         protected virtual {{TaskFullName}} Submit({{ObjectFullName}}? parameter, {{CancellationTokenFullName}} ct)
         {
             if (parameter is not {{NAMESPACE_VELOX_IWORKFLOW}}.IActionPair actionPair) return {{TaskFullName}}.CompletedTask;
             Helper.Submit(actionPair);
             return {{TaskFullName}}.CompletedTask;
         }
         protected virtual {{TaskFullName}} Redo({{ObjectFullName}}? parameter, {{CancellationTokenFullName}} ct)
         {
             Helper.Redo();
             return {{TaskFullName}}.CompletedTask;
         }
         protected virtual {{TaskFullName}} Undo({{ObjectFullName}}? parameter, {{CancellationTokenFullName}} ct)
         {
             Helper.Undo();
             return {{TaskFullName}}.CompletedTask;
         }
         protected virtual async {{TaskFullName}} Close({{ObjectFullName}}? parameter, {{CancellationTokenFullName}} ct)
         {
             await Helper.CloseAsync();
         }

         {{GenerateWorkflowLifecycleBody(model, string.Empty)}}

        public {{NAMESPACE_VELOX_WORKFLOW}}.CanvasLayout Layout
        {
            get => layout;
            set
            {
               if({{ObjectFullName}}.Equals(layout,value)) return;
               var old = layout;
               OnPropertyChanging(nameof(Layout));
               OnLayoutChanging(old,value);
               layout = value;
               OnLayoutChanged(old,value);
               OnPropertyChanged(nameof(Layout));
            }
        }
        partial void OnLayoutChanging({{NAMESPACE_VELOX_WORKFLOW}}.CanvasLayout oldValue,{{NAMESPACE_VELOX_WORKFLOW}}.CanvasLayout newValue);
        partial void OnLayoutChanged({{NAMESPACE_VELOX_WORKFLOW}}.CanvasLayout oldValue,{{NAMESPACE_VELOX_WORKFLOW}}.CanvasLayout newValue);
        public {{NAMESPACE_VELOX_IWORKFLOW}}.ILinkComponent VirtualLink
        {
            get => virtualLink;
            set
            {
               if({{ObjectFullName}}.Equals(virtualLink,value)) return;
               var old = virtualLink;
               OnPropertyChanging(nameof(VirtualLink));
               OnVirtualLinkChanging(old,value);
               virtualLink = value;
               OnVirtualLinkChanged(old,value);
               OnPropertyChanged(nameof(VirtualLink));
            }
        }
        partial void OnVirtualLinkChanging({{NAMESPACE_VELOX_IWORKFLOW}}.ILinkComponent oldValue,{{NAMESPACE_VELOX_IWORKFLOW}}.ILinkComponent newValue);
        partial void OnVirtualLinkChanged({{NAMESPACE_VELOX_IWORKFLOW}}.ILinkComponent oldValue,{{NAMESPACE_VELOX_IWORKFLOW}}.ILinkComponent newValue);
        public {{ObservableCollectionFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.INodeComponent> Nodes
        {
            get => nodes;
            set
            {
               if({{ObjectFullName}}.Equals(nodes,value)) return;
               var old = nodes;
               OnPropertyChanging(nameof(Nodes));
               OnNodesChanging(old,value);
               nodes = value;
               OnNodesChanged(old,value);
               OnPropertyChanged(nameof(Nodes));
            }
        }
        partial void OnNodesChanging({{ObservableCollectionFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.INodeComponent> oldValue,{{ObservableCollectionFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.INodeComponent> newValue);
        partial void OnNodesChanged({{ObservableCollectionFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.INodeComponent> oldValue,{{ObservableCollectionFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.INodeComponent> newValue);
        public {{ObservableCollectionFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ILinkComponent> Links
        {
            get => links;
            set
            {
               if({{ObjectFullName}}.Equals(links,value)) return;
               var old = links;
               OnPropertyChanging(nameof(Links));
               OnLinksChanging(old,value);
               links = value;
               OnLinksChanged(old,value);
               OnPropertyChanged(nameof(Links));
            }
        }
        partial void OnLinksChanging({{ObservableCollectionFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ILinkComponent> oldValue,{{ObservableCollectionFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ILinkComponent> newValue);
        partial void OnLinksChanged({{ObservableCollectionFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ILinkComponent> oldValue,{{ObservableCollectionFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ILinkComponent> newValue);
        public {{DictionaryFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent, {{DictionaryFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent, {{NAMESPACE_VELOX_IWORKFLOW}}.ILinkComponent>> LinksMap
        {
            get => linksMap;
            set
            {
               if({{ObjectFullName}}.Equals(linksMap,value)) return;
               var old = linksMap;
               OnPropertyChanging(nameof(LinksMap));
               OnLinksMapChanging(old,value);
               linksMap = value;
               OnLinksMapChanged(old,value);
               OnPropertyChanged(nameof(LinksMap));
            }
        }
        partial void OnLinksMapChanging({{DictionaryFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent, {{DictionaryFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent, {{NAMESPACE_VELOX_IWORKFLOW}}.ILinkComponent>> oldValue,{{DictionaryFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent, {{DictionaryFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent, {{NAMESPACE_VELOX_IWORKFLOW}}.ILinkComponent>> newValue);
        partial void OnLinksMapChanged({{DictionaryFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent, {{DictionaryFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent, {{NAMESPACE_VELOX_IWORKFLOW}}.ILinkComponent>> oldValue,{{DictionaryFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent, {{DictionaryFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent, {{NAMESPACE_VELOX_IWORKFLOW}}.ILinkComponent>> newValue);

        private {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand? _buffer_CreateNodeCommand = null;
        public {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand CreateNodeCommand
        {
           get
           {
              _buffer_CreateNodeCommand ??= new {{NAMESPACE_VELOX_MVVM}}.VeloxCommand(
                  command: CreateNode,
                  canExecute: _ => true);
              return _buffer_CreateNodeCommand;
           }
        }
        private {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand? _buffer_SetPointerCommand = null;
        public {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand SetPointerCommand
        {
           get
           {
              _buffer_SetPointerCommand ??= new {{NAMESPACE_VELOX_MVVM}}.VeloxCommand(
                  command: SetPointer,
                  canExecute: _ => true);
              return _buffer_SetPointerCommand;
           }
        }
        private {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand? _buffer_ResetVirtualLinkCommand = null;
        public {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand ResetVirtualLinkCommand
        {
           get
           {
              _buffer_ResetVirtualLinkCommand ??= new {{NAMESPACE_VELOX_MVVM}}.VeloxCommand(
                  command: ResetVirtualLink,
                  canExecute: _ => true);
              return _buffer_ResetVirtualLinkCommand;
           }
        }
        private {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand? _buffer_SendConnectionCommand = null;
        public {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand SendConnectionCommand
        {
           get
           {
              _buffer_SendConnectionCommand ??= new {{NAMESPACE_VELOX_MVVM}}.VeloxCommand(
                  command: SendConnection,
                  canExecute: _ => true);
              return _buffer_SendConnectionCommand;
           }
        }
        private {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand? _buffer_ReceiveConnectionCommand = null;
        public {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand ReceiveConnectionCommand
        {
           get
           {
              _buffer_ReceiveConnectionCommand ??= new {{NAMESPACE_VELOX_MVVM}}.VeloxCommand(
                  command: ReceiveConnection,
                  canExecute: _ => true);
              return _buffer_ReceiveConnectionCommand;
           }
        }
        private {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand? _buffer_SubmitCommand = null;
        public {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand SubmitCommand
        {
           get
           {
              _buffer_SubmitCommand ??= new {{NAMESPACE_VELOX_MVVM}}.VeloxCommand(
                  command: Submit,
                  canExecute: _ => true);
              return _buffer_SubmitCommand;
           }
        }
        private {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand? _buffer_RedoCommand = null;
        public {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand RedoCommand
        {
           get
           {
              _buffer_RedoCommand ??= new {{NAMESPACE_VELOX_MVVM}}.VeloxCommand(
                  command: Redo,
                  canExecute: _ => true);
              return _buffer_RedoCommand;
           }
        }
        private {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand? _buffer_UndoCommand = null;
        public {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand UndoCommand
        {
           get
           {
              _buffer_UndoCommand ??= new {{NAMESPACE_VELOX_MVVM}}.VeloxCommand(
                  command: Undo,
                  canExecute: _ => true);
              return _buffer_UndoCommand;
           }
        }
        private {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand? _buffer_CloseCommand = null;
        public {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand CloseCommand
        {
           get
           {
              _buffer_CloseCommand ??= new {{NAMESPACE_VELOX_MVVM}}.VeloxCommand(
                  command: Close,
                  canExecute: _ => true);
              return _buffer_CloseCommand;
           }
        }
    """);
        }
        private void GenerateNodeBody(StringBuilder sb, NodeAttributeModel model)
        {
            sb.AppendLine($$"""
                    {{GenerateHelperProperty(model)}}
                    {{GenerateIdentifiableMember()}}

                    private {{NAMESPACE_VELOX_IWORKFLOW}}.ITreeComponent? parent = null;
                    private {{NAMESPACE_VELOX_WORKFLOW}}.Anchor anchor = {{GenerateNodeAnchorInitializer(model.TargetClassSymbol)}};
                    private {{NAMESPACE_VELOX_WORKFLOW}}.Size size = {{GenerateNodeSizeInitializer(model.TargetClassSymbol)}};
                    private {{ObservableCollectionFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent> slots = [];

                    // Workspace zoom: when the parent layout's Scale changes, re-raise Anchor/Size so
                    // views re-read the collapsed values (Anchor/Size getters divide by Layout.Scale).
                    private readonly {{NAMESPACE_VELOX_WORKFLOW}}.WorkflowNodeScaleTracker _scaleTracker = new();
                    private void OnScaleDirty()
                    {
                        OnPropertyChanged(nameof(Anchor));
                        OnPropertyChanged(nameof(Size));
                    }

                    protected virtual {{TaskFullName}} Move({{ObjectFullName}}? parameter, {{CancellationTokenFullName}} ct)
                    {
                        if (parameter is not {{NAMESPACE_VELOX_WORKFLOW}}.Offset offset) return {{TaskFullName}}.CompletedTask;
                        Helper.Move(offset);
                        return {{TaskFullName}}.CompletedTask;
                    }
                    protected virtual {{TaskFullName}} SetAnchor({{ObjectFullName}}? parameter, {{CancellationTokenFullName}} ct)
                    {
                        if (parameter is not {{NAMESPACE_VELOX_WORKFLOW}}.Anchor anchor) return {{TaskFullName}}.CompletedTask;
                        Helper.SetAnchor(anchor);
                        return {{TaskFullName}}.CompletedTask;
                    }
                    protected virtual {{TaskFullName}} SetSize({{ObjectFullName}}? parameter, {{CancellationTokenFullName}} ct)
                    {
                        if (parameter is not {{NAMESPACE_VELOX_WORKFLOW}}.Size scale) return {{TaskFullName}}.CompletedTask;
                        Helper.SetSize(scale);
                        return {{TaskFullName}}.CompletedTask;
                    }
                    protected virtual {{TaskFullName}} CreateSlot({{ObjectFullName}}? parameter, {{CancellationTokenFullName}} ct)
                    {
                        if (parameter is not {{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent slot) return {{TaskFullName}}.CompletedTask;
                        Helper.CreateSlot(slot);
                        return {{TaskFullName}}.CompletedTask;
                    }
                    protected virtual {{TaskFullName}} Delete({{ObjectFullName}}? parameter, {{CancellationTokenFullName}} ct)
                    {
                        Helper.Delete();
                        return {{TaskFullName}}.CompletedTask;
                    }
                    protected virtual async {{TaskFullName}}<{{ObjectFullName}}?> Receive({{ObjectFullName}}? parameter, {{CancellationTokenFullName}} ct)
                    {
                        var ctx = parameter as {{NAMESPACE_VELOX_WORKFLOW}}.ITaskContext ?? new {{NAMESPACE_VELOX_WORKFLOW}}.TaskContext({{NAMESPACE_VELOX_WORKFLOW}}.NodeInput.Single(new {{NAMESPACE_VELOX_WORKFLOW}}.InputArrival(value: parameter)));
                        return await Helper.ReceiveAsync(ctx, ct);
                    }
                    protected virtual async {{TaskFullName}} Broadcast({{ObjectFullName}}? parameter, {{CancellationTokenFullName}} ct)
                    {
                        await Helper.BroadcastAsync(parameter,ct);
                    }
                    protected virtual async {{TaskFullName}} ReverseBroadcast({{ObjectFullName}}? parameter, {{CancellationTokenFullName}} ct)
                    {
                        await Helper.ReverseBroadcastAsync(parameter,ct);
                    }
                    protected virtual async {{TaskFullName}} Close({{ObjectFullName}}? parameter, {{CancellationTokenFullName}} ct)
                    {
                        await Helper.CloseAsync();
                    }

                    {{GenerateWorkflowLifecycleBody(model, GenerateInitializeWorkflowBody(model.TargetClassSymbol, isOverride: false))}}

                    public {{NAMESPACE_VELOX_IWORKFLOW}}.ITreeComponent Parent
                    {
                        get => parent;
                        set
                        {
                           if({{ObjectFullName}}.Equals(parent,value)) return;
                           var old = parent;
                           OnPropertyChanging(nameof(Parent));
                           OnParentChanging(old,value);
                           parent = value;
                           _scaleTracker.Attach(value, OnScaleDirty);
                           var host = value as {{NAMESPACE_VELOX_IWORKFLOW}}.IGraphServiceHost;
                           if (Binding is {{NAMESPACE_VELOX_WORKFLOW}}.IGraphBindingControl control)
                               control.SetGraphHost(host);
                           OnGraphBindingChanged(Binding, host, Binding.Generation);
                           OnParentChanged(old,value);
                           OnPropertyChanged(nameof(Parent));
                        }
                    }
                    partial void OnParentChanging({{NAMESPACE_VELOX_IWORKFLOW}}.ITreeComponent oldValue,{{NAMESPACE_VELOX_IWORKFLOW}}.ITreeComponent newValue);
                    partial void OnParentChanged({{NAMESPACE_VELOX_IWORKFLOW}}.ITreeComponent oldValue,{{NAMESPACE_VELOX_IWORKFLOW}}.ITreeComponent newValue);
                    public {{NAMESPACE_VELOX_WORKFLOW}}.Anchor Anchor
                    {
                        get => anchor.Collapse(parent?.Layout?.Scale);
                        set
                        {
                           if({{ObjectFullName}}.Equals(anchor,value)) return;
                           var old = anchor;
                           OnPropertyChanging(nameof(Anchor));
                           OnAnchorChanging(old,value);
                           anchor = value;
                           OnAnchorChanged(old,value);
                           OnPropertyChanged(nameof(Anchor));
                        }
                    }
                    partial void OnAnchorChanging({{NAMESPACE_VELOX_WORKFLOW}}.Anchor oldValue,{{NAMESPACE_VELOX_WORKFLOW}}.Anchor newValue);
                    partial void OnAnchorChanged({{NAMESPACE_VELOX_WORKFLOW}}.Anchor oldValue,{{NAMESPACE_VELOX_WORKFLOW}}.Anchor newValue);
                    public {{NAMESPACE_VELOX_WORKFLOW}}.Size Size
                    {
                        get => size.Collapse(parent?.Layout?.Scale);
                        set
                        {
                           if({{ObjectFullName}}.Equals(size,value)) return;
                           var old = size;
                           OnPropertyChanging(nameof(Size));
                           OnSizeChanging(old,value);
                           size = value;
                           OnSizeChanged(old,value);
                           OnPropertyChanged(nameof(Size));
                        }
                    }
                    partial void OnSizeChanging({{NAMESPACE_VELOX_WORKFLOW}}.Size oldValue,{{NAMESPACE_VELOX_WORKFLOW}}.Size newValue);
                    partial void OnSizeChanged({{NAMESPACE_VELOX_WORKFLOW}}.Size oldValue,{{NAMESPACE_VELOX_WORKFLOW}}.Size newValue);
                    public {{ObservableCollectionFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent> Slots
                    {
                        get => slots;
                        set
                        {
                           if({{ObjectFullName}}.Equals(slots,value)) return;
                           var old = slots;
                           OnPropertyChanging(nameof(Slots));
                           OnSlotsChanging(old,value);
                           slots = value;
                           OnSlotsChanged(old,value);
                           OnPropertyChanged(nameof(Slots));
                        }
                    }
                    partial void OnSlotsChanging({{ObservableCollectionFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent> oldValue,{{ObservableCollectionFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent> newValue);
                    partial void OnSlotsChanged({{ObservableCollectionFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent> oldValue,{{ObservableCollectionFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent> newValue);
                    public virtual T CreateSlotComponent<T>() where T : class, {{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent
                    {
                        try
                        {
                            if (global::System.Activator.CreateInstance(typeof(T), true) is T created)
                            {
                                return created;
                            }
                        }
                        catch
                        {
                        }
                        return (T)(object)new {{NAMESPACE_VELOX_WORKFLOW}}.SlotDefaultViewModel();
                    }
                    protected virtual void OnSlotComponentAdded({{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent slot)
                    {
                        CreateSlotCommand.Execute(slot);
                    }
                    protected virtual void OnSlotComponentRemoved({{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent slot)
                    {
                        slot?.DeleteCommand.Execute(null);
                    }
                    private {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand? _buffer_MoveCommand = null;
                    public {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand MoveCommand
                    {
                       get
                       {
                          _buffer_MoveCommand ??= new {{NAMESPACE_VELOX_MVVM}}.VeloxCommand(
                              command: Move,
                              canExecute: _ => true);
                          return _buffer_MoveCommand;
                       }
                    }
                    private {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand? _buffer_SetAnchorCommand = null;
                    public {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand SetAnchorCommand
                    {
                       get
                       {
                          _buffer_SetAnchorCommand ??= new {{NAMESPACE_VELOX_MVVM}}.VeloxCommand(
                              command: SetAnchor,
                              canExecute: _ => true);
                          return _buffer_SetAnchorCommand;
                       }
                    }
                    private {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand? _buffer_SetSizeCommand = null;
                    public {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand SetSizeCommand
                    {
                       get
                       {
                          _buffer_SetSizeCommand ??= new {{NAMESPACE_VELOX_MVVM}}.VeloxCommand(
                              command: SetSize,
                              canExecute: _ => true);
                          return _buffer_SetSizeCommand;
                       }
                    }
                    private {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand? _buffer_CreateSlotCommand = null;
                    public {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand CreateSlotCommand
                    {
                       get
                       {
                          _buffer_CreateSlotCommand ??= new {{NAMESPACE_VELOX_MVVM}}.VeloxCommand(
                              command: CreateSlot,
                              canExecute: _ => true);
                          return _buffer_CreateSlotCommand;
                       }
                    }
                    private {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand? _buffer_DeleteCommand = null;
                    public {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand DeleteCommand
                    {
                       get
                       {
                          _buffer_DeleteCommand ??= new {{NAMESPACE_VELOX_MVVM}}.VeloxCommand(
                              command: Delete,
                              canExecute: _ => true);
                          return _buffer_DeleteCommand;
                       }
                    }
                """);
            sb.AppendLine($$"""
                    private {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand? _buffer_ReceiveCommand = null;
                    public {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand ReceiveCommand
                    {
                       get
                       {
                          _buffer_ReceiveCommand ??= new {{NAMESPACE_VELOX_MVVM}}.VeloxCommand(
                              command: Receive,
                              canExecute: _ => true,
                              semaphore: {{model.Semaphore}});
                          return _buffer_ReceiveCommand;
                       }
                    }
                """);
            sb.AppendLine($$"""
                    private {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand? _buffer_BroadcastCommand = null;
                    public {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand BroadcastCommand
                    {
                       get
                       {
                          _buffer_BroadcastCommand ??= new {{NAMESPACE_VELOX_MVVM}}.VeloxCommand(
                              command: Broadcast,
                              canExecute: _ => true);
                          return _buffer_BroadcastCommand;
                       }
                    }
                    private {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand? _buffer_ReverseBroadcastCommand = null;
                    public {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand ReverseBroadcastCommand
                    {
                       get
                       {
                          _buffer_ReverseBroadcastCommand ??= new {{NAMESPACE_VELOX_MVVM}}.VeloxCommand(
                              command: ReverseBroadcast,
                              canExecute: _ => true);
                          return _buffer_ReverseBroadcastCommand;
                       }
                    }
                    private {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand? _buffer_CloseCommand = null;
                    public {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand CloseCommand
                    {
                       get
                       {
                          _buffer_CloseCommand ??= new {{NAMESPACE_VELOX_MVVM}}.VeloxCommand(
                              command: Close,
                              canExecute: _ => true);
                          return _buffer_CloseCommand;
                       }
                    }
                """);
        }
        private void GenerateSlotBody(StringBuilder sb, SlotAttributeModel model)
        {
            sb.AppendLine($$"""
        {{GenerateHelperProperty(model)}}
        {{GenerateIdentifiableMember()}}

        private {{ObservableCollectionFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent> targets = [];
        private {{ObservableCollectionFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent> sources = [];
        private {{NAMESPACE_VELOX_IWORKFLOW}}.INodeComponent? parent = null;
        private {{NAMESPACE_VELOX_IWORKFLOW}}.SlotChannel channel = {{NAMESPACE_VELOX_IWORKFLOW}}.SlotChannel.MultipleBoth;
        private {{NAMESPACE_VELOX_IWORKFLOW}}.SlotState state = {{NAMESPACE_VELOX_IWORKFLOW}}.SlotState.StandBy;
        // Slot anchor defaults to NaN (no value): links don't render until both anchors are measured by the GUI (written with real coordinates).
        private {{NAMESPACE_VELOX_WORKFLOW}}.Anchor anchor = new(global::System.Double.NaN, global::System.Double.NaN, 0);

        protected virtual {{TaskFullName}} SetChannel({{ObjectFullName}}? parameter, {{CancellationTokenFullName}} ct)
        {
            if (parameter is not {{NAMESPACE_VELOX_IWORKFLOW}}.SlotChannel slotChannel) return {{TaskFullName}}.CompletedTask;
            Helper.SetChannel(slotChannel);
            return {{TaskFullName}}.CompletedTask;
        }
        protected virtual {{TaskFullName}} SendConnection({{ObjectFullName}}? parameter, {{CancellationTokenFullName}} ct)
        {
            Helper.SendConnection();
            return {{TaskFullName}}.CompletedTask;
        }
        protected virtual {{TaskFullName}} ReceiveConnection({{ObjectFullName}}? parameter, {{CancellationTokenFullName}} ct)
        {
            Helper.ReceiveConnection();
            return {{TaskFullName}}.CompletedTask;
        }
        protected virtual {{TaskFullName}} Delete({{ObjectFullName}}? parameter, {{CancellationTokenFullName}} ct)
        {
            Helper.Delete();
            return {{TaskFullName}}.CompletedTask;
        }
        protected virtual async {{TaskFullName}} Close({{ObjectFullName}}? parameter, {{CancellationTokenFullName}} ct)
        {
            await Helper.CloseAsync();
        }

        {{GenerateWorkflowLifecycleBody(model, string.Empty)}}

        public {{ObservableCollectionFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent> Targets
        {
            get => targets;
            set
            {
               if({{ObjectFullName}}.Equals(targets,value)) return;
               var old = targets;
               OnPropertyChanging(nameof(Targets));
               OnTargetsChanging(old,value);
               targets = value;
               OnTargetsChanged(old,value);
               OnPropertyChanged(nameof(Targets));
            }
        }
        partial void OnTargetsChanging({{ObservableCollectionFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent> oldValue,{{ObservableCollectionFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent> newValue);
        partial void OnTargetsChanged({{ObservableCollectionFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent> oldValue,{{ObservableCollectionFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent> newValue);
        public {{ObservableCollectionFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent> Sources
        {
            get => sources;
            set
            {
               if({{ObjectFullName}}.Equals(sources,value)) return;
               var old = sources;
               OnPropertyChanging(nameof(Sources));
               OnSourcesChanging(old,value);
               sources = value;
               OnSourcesChanged(old,value);
               OnPropertyChanged(nameof(Sources));
            }
        }
        partial void OnSourcesChanging({{ObservableCollectionFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent> oldValue,{{ObservableCollectionFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent> newValue);
        partial void OnSourcesChanged({{ObservableCollectionFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent> oldValue,{{ObservableCollectionFullName}}<{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent> newValue);
        public {{NAMESPACE_VELOX_IWORKFLOW}}.INodeComponent Parent
        {
            get => parent;
            set
            {
               if({{ObjectFullName}}.Equals(parent,value)) return;
               var old = parent;
               OnPropertyChanging(nameof(Parent));
               OnParentChanging(old,value);
               parent = value;
               var host = value?.Parent as {{NAMESPACE_VELOX_IWORKFLOW}}.IGraphServiceHost;
               if (Binding is {{NAMESPACE_VELOX_WORKFLOW}}.IGraphBindingControl control)
                   control.SetGraphHost(host);
               OnGraphBindingChanged(Binding, host, Binding.Generation);
               OnParentChanged(old,value);
               OnPropertyChanged(nameof(Parent));
            }
        }
        partial void OnParentChanging({{NAMESPACE_VELOX_IWORKFLOW}}.INodeComponent oldValue,{{NAMESPACE_VELOX_IWORKFLOW}}.INodeComponent newValue);
        partial void OnParentChanged({{NAMESPACE_VELOX_IWORKFLOW}}.INodeComponent oldValue,{{NAMESPACE_VELOX_IWORKFLOW}}.INodeComponent newValue);
        public {{NAMESPACE_VELOX_IWORKFLOW}}.SlotChannel Channel
        {
            get => channel;
            set
            {
               if({{ObjectFullName}}.Equals(channel,value)) return;
               var old = channel;
               OnPropertyChanging(nameof(Channel));
               OnChannelChanging(old,value);
               channel = value;
               OnChannelChanged(old,value);
               OnPropertyChanged(nameof(Channel));
            }
        }
        partial void OnChannelChanging({{NAMESPACE_VELOX_IWORKFLOW}}.SlotChannel oldValue,{{NAMESPACE_VELOX_IWORKFLOW}}.SlotChannel newValue);
        partial void OnChannelChanged({{NAMESPACE_VELOX_IWORKFLOW}}.SlotChannel oldValue,{{NAMESPACE_VELOX_IWORKFLOW}}.SlotChannel newValue);
        public {{NAMESPACE_VELOX_IWORKFLOW}}.SlotState State
        {
            get => state;
            set
            {
               if({{ObjectFullName}}.Equals(state,value)) return;
               var old = state;
               OnPropertyChanging(nameof(State));
               OnStateChanging(old,value);
               state = value;
               OnStateChanged(old,value);
               OnPropertyChanged(nameof(State));
            }
        }
        partial void OnStateChanging({{NAMESPACE_VELOX_IWORKFLOW}}.SlotState oldValue,{{NAMESPACE_VELOX_IWORKFLOW}}.SlotState newValue);
        partial void OnStateChanged({{NAMESPACE_VELOX_IWORKFLOW}}.SlotState oldValue,{{NAMESPACE_VELOX_IWORKFLOW}}.SlotState newValue);
        public {{NAMESPACE_VELOX_WORKFLOW}}.Anchor Anchor
        {
            get => anchor;
            set
            {
               if({{ObjectFullName}}.Equals(anchor,value)) return;
               var old = anchor;
               OnPropertyChanging(nameof(Anchor));
               OnAnchorChanging(old,value);
               anchor = value;
               OnAnchorChanged(old,value);
               OnPropertyChanged(nameof(Anchor));
            }
        }
        partial void OnAnchorChanging({{NAMESPACE_VELOX_WORKFLOW}}.Anchor oldValue,{{NAMESPACE_VELOX_WORKFLOW}}.Anchor newValue);
        partial void OnAnchorChanged({{NAMESPACE_VELOX_WORKFLOW}}.Anchor oldValue,{{NAMESPACE_VELOX_WORKFLOW}}.Anchor newValue);

        private {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand? _buffer_SetChannelCommand = null;
        public {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand SetChannelCommand
        {
           get
           {
              _buffer_SetChannelCommand ??= new {{NAMESPACE_VELOX_MVVM}}.VeloxCommand(
                  command: SetChannel,
                  canExecute: _ => true);
              return _buffer_SetChannelCommand;
           }
        }
        private {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand? _buffer_SendConnectionCommand = null;
        public {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand SendConnectionCommand
        {
           get
           {
              _buffer_SendConnectionCommand ??= new {{NAMESPACE_VELOX_MVVM}}.VeloxCommand(
                  command: SendConnection,
                  canExecute: _ => true);
              return _buffer_SendConnectionCommand;
           }
        }
        private {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand? _buffer_ReceiveConnectionCommand = null;
        public {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand ReceiveConnectionCommand
        {
           get
           {
              _buffer_ReceiveConnectionCommand ??= new {{NAMESPACE_VELOX_MVVM}}.VeloxCommand(
                  command: ReceiveConnection,
                  canExecute: _ => true);
              return _buffer_ReceiveConnectionCommand;
           }
        }
        private {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand? _buffer_DeleteCommand = null;
        public {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand DeleteCommand
        {
           get
           {
              _buffer_DeleteCommand ??= new {{NAMESPACE_VELOX_MVVM}}.VeloxCommand(
                  command: Delete,
                  canExecute: _ => true);
              return _buffer_DeleteCommand;
           }
        }
        private {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand? _buffer_CloseCommand = null;
        public {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand CloseCommand
        {
           get
           {
              _buffer_CloseCommand ??= new {{NAMESPACE_VELOX_MVVM}}.VeloxCommand(
                  command: Close,
                  canExecute: _ => true);
              return _buffer_CloseCommand;
           }
        }
    """);
        }
        private void GenerateLinkBody(StringBuilder sb, LinkAttributeModel model)
        {
            sb.AppendLine($$"""
        {{GenerateHelperProperty(model)}}
        {{GenerateIdentifiableMember()}}

        private {{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent sender = new {{model.SlotType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}}();
        private {{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent receiver = new {{model.SlotType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}}();
        private bool isVisible = false;

        protected virtual {{TaskFullName}} Delete({{ObjectFullName}}? parameter, {{CancellationTokenFullName}} ct)
        {
            Helper.Delete();
            return {{TaskFullName}}.CompletedTask;
        }
        protected virtual async {{TaskFullName}} Close({{ObjectFullName}}? parameter, {{CancellationTokenFullName}} ct)
        {
            await Helper.CloseAsync();
        }

        {{GenerateWorkflowLifecycleBody(model, string.Empty)}}

        private void UpdateBinding()
        {
            var host = (sender?.Parent?.Parent ?? receiver?.Parent?.Parent) as {{NAMESPACE_VELOX_IWORKFLOW}}.IGraphServiceHost;
            if (Binding is {{NAMESPACE_VELOX_WORKFLOW}}.IGraphBindingControl control)
                control.SetGraphHost(host);
            OnGraphBindingChanged(Binding, host, Binding.Generation);
        }

        public {{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent Sender
        {
            get => sender;
            set
            {
               if({{ObjectFullName}}.Equals(sender,value)) return;
               var old = sender;
               OnPropertyChanging(nameof(Sender));
               OnSenderChanging(old,value);
               sender = value;
               UpdateBinding();
               OnSenderChanged(old,value);
               OnPropertyChanged(nameof(Sender));
            }
        }
        partial void OnSenderChanging({{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent oldValue,{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent newValue);
        partial void OnSenderChanged({{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent oldValue,{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent newValue);
        public {{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent Receiver
        {
            get => receiver;
            set
            {
               if({{ObjectFullName}}.Equals(receiver,value)) return;
               var old = receiver;
               OnPropertyChanging(nameof(Receiver));
               OnReceiverChanging(old,value);
               receiver = value;
               UpdateBinding();
               OnReceiverChanged(old,value);
               OnPropertyChanged(nameof(Receiver));
            }
        }
        partial void OnReceiverChanging({{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent oldValue,{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent newValue);
        partial void OnReceiverChanged({{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent oldValue,{{NAMESPACE_VELOX_IWORKFLOW}}.ISlotComponent newValue);
        public bool IsVisible
        {
            get => isVisible;
            set
            {
               if({{ObjectFullName}}.Equals(isVisible,value)) return;
               var old = isVisible;
               OnPropertyChanging(nameof(IsVisible));
               OnIsVisibleChanging(old,value);
               isVisible = value;
               OnIsVisibleChanged(old,value);
               OnPropertyChanged(nameof(IsVisible));
            }
        }
        partial void OnIsVisibleChanging({{ObjectFullName}} oldValue,{{ObjectFullName}} newValue);
        partial void OnIsVisibleChanged({{ObjectFullName}} oldValue,{{ObjectFullName}} newValue);

        private {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand? _buffer_DeleteCommand = null;
        public {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand DeleteCommand
        {
           get
           {
              _buffer_DeleteCommand ??= new {{NAMESPACE_VELOX_MVVM}}.VeloxCommand(
                  command: Delete,
                  canExecute: _ => true);
              return _buffer_DeleteCommand;
           }
        }
        private {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand? _buffer_CloseCommand = null;
        public {{NAMESPACE_VELOX_IMVVM}}.IVeloxCommand CloseCommand
        {
           get
           {
              _buffer_CloseCommand ??= new {{NAMESPACE_VELOX_MVVM}}.VeloxCommand(
                  command: Close,
                  canExecute: _ => true);
              return _buffer_CloseCommand;
           }
        }
    """);
        }

        #region RuntimeId and Node default layout

        /// <summary>
        /// True when the target class (or any base) already exposes a RuntimeId member or implements
        /// IRuntimeIdentifiable — in that case the generator must not emit a duplicate member/interface.
        /// </summary>
        private static bool HasIdentifiableInfrastructure(INamedTypeSymbol symbol)
        {
            if (symbol.GetMembers("RuntimeId").Any()) return true;

            var current = symbol;
            while (current != null && current.SpecialType != SpecialType.System_Object)
            {
                if (current.AllInterfaces.Any(i =>
                    i.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat).EndsWith("IRuntimeIdentifiable")))
                    return true;
                current = current.BaseType;
            }
            return false;
        }

        /// <summary>
        /// Generates the read-only RuntimeId member. The property has a protected setter so the
        /// interface exposes only a getter, and VeloxDev.Extensions.Agent's writable-properties-only serializer
        /// (which keys off the public setter) treats it as a computed property and excludes it.
        /// </summary>
        private string GenerateIdentifiableMember()
        {
            if (Symbol == null || HasIdentifiableInfrastructure(Symbol)) return string.Empty;
            return "public string RuntimeId { get; protected set; } = global::System.Guid.NewGuid().ToString(\"N\");\n";
        }

        /// <summary>
        /// Backing-field initializer for the generated Anchor field, driven by [DefaultAnchor].
        /// Emitted as a field initializer (not in InitializeWorkflowCore) so the default survives
        /// construction paths that never call InitializeWorkflow (e.g. Activator.CreateInstance in
        /// the Agent's CreateNode).
        /// </summary>
        private string GenerateNodeAnchorInitializer(INamedTypeSymbol symbol)
        {
            var a = GetDefaultAnchor(symbol);
            return a == null
                ? "new()"
                : $"new {NAMESPACE_VELOX_WORKFLOW}.Anchor({FormatDouble(a.Value.H)}, {FormatDouble(a.Value.V)}, {a.Value.L})";
        }

        /// <summary>Backing-field initializer for the generated Size field, driven by [DefaultSize].</summary>
        private string GenerateNodeSizeInitializer(INamedTypeSymbol symbol)
        {
            var s = GetDefaultSize(symbol);
            return s == null
                ? "new()"
                : $"new {NAMESPACE_VELOX_WORKFLOW}.Size({FormatDouble(s.Value.W)}, {FormatDouble(s.Value.H)})";
        }

        /// <summary>
        /// Override body for a [WorkflowBuilder.*]-less subclass that only re-declares node-layout
        /// defaults. The base class's backing-field initializers are fixed, so the subclass applies
        /// its own [DefaultAnchor]/[DefaultSize] through the public Anchor/Size properties after
        /// base initialization. Requires a parameterless constructor in the base for InitializeWorkflow.
        /// </summary>
        private void GenerateNodeDefaultsOnlyOverrideBody(StringBuilder sb)
        {
            sb.AppendLine($$"""
                protected override void InitializeWorkflowCore()
                {
                    base.InitializeWorkflowCore();
                    {{GenerateNodeDefaultAssignments(Symbol!)}}
                    {{GenerateCompileEntryPointRegistration(Symbol)}}
                }
                """);
        }

        /// <summary>
        /// Property assignments for a subclass override of InitializeWorkflowCore. The subclass cannot
        /// change the base class's backing-field initializers, so its own DefaultAnchor/DefaultSize are
        /// applied through the public Anchor/Size properties after base initialization.
        /// </summary>
        private static string GenerateNodeDefaultAssignments(INamedTypeSymbol symbol)
        {
            var sb = new StringBuilder();
            var a = GetDefaultAnchor(symbol);
            if (a != null)
                sb.AppendLine($"Anchor = new {NAMESPACE_VELOX_WORKFLOW}.Anchor({FormatDouble(a.Value.H)}, {FormatDouble(a.Value.V)}, {a.Value.L});");
            var s = GetDefaultSize(symbol);
            if (s != null)
                sb.AppendLine($"Size = new {NAMESPACE_VELOX_WORKFLOW}.Size({FormatDouble(s.Value.W)}, {FormatDouble(s.Value.H)});");
            return sb.ToString();
        }

        private static AttributeData? GetNodeMetricsAttribute(INamedTypeSymbol symbol, string attributeName)
        {
            return symbol.GetAttributes().FirstOrDefault(a =>
            {
                var fullName = a.AttributeClass?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                return fullName != null && fullName.EndsWith("." + attributeName, StringComparison.Ordinal);
            });
        }

        private static (double H, double V, int L)? GetDefaultAnchor(INamedTypeSymbol symbol)
        {
            var attr = GetNodeMetricsAttribute(symbol, "DefaultAnchorAttribute");
            if (attr == null) return null;

            double h = 0, v = 0;
            int l = 0;
            var args = attr.ConstructorArguments;
            if (args.Length > 0) h = GetPrimitiveDouble(args[0]);
            if (args.Length > 1) v = GetPrimitiveDouble(args[1]);
            if (args.Length > 2) l = GetPrimitiveInt(args[2]);
            foreach (var na in attr.NamedArguments)
            {
                if (na.Key == "horizontal") h = GetPrimitiveDouble(na.Value);
                else if (na.Key == "vertical") v = GetPrimitiveDouble(na.Value);
                else if (na.Key == "layer") l = GetPrimitiveInt(na.Value);
            }
            return (h, v, l);
        }

        private static (double W, double H)? GetDefaultSize(INamedTypeSymbol symbol)
        {
            var attr = GetNodeMetricsAttribute(symbol, "DefaultSizeAttribute");
            if (attr == null) return null;

            double w = 0, h = 0;
            var args = attr.ConstructorArguments;
            if (args.Length > 0) w = GetPrimitiveDouble(args[0]);
            if (args.Length > 1) h = GetPrimitiveDouble(args[1]);
            foreach (var na in attr.NamedArguments)
            {
                if (na.Key == "width") w = GetPrimitiveDouble(na.Value);
                else if (na.Key == "height") h = GetPrimitiveDouble(na.Value);
            }
            return (w, h);
        }

        private static double GetPrimitiveDouble(TypedConstant arg)
            => arg.Kind == TypedConstantKind.Primitive && arg.Value is double d ? d : 0d;

        private static int GetPrimitiveInt(TypedConstant arg)
            => arg.Kind == TypedConstantKind.Primitive && arg.Value is int i ? i : 0;

        private static string FormatDouble(double value)
            => value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

        #endregion

        #region InitializeWorkflow helper methods

        private static bool IsPartialProperty(IPropertySymbol propertySymbol)
        {
            foreach (var syntaxRef in propertySymbol.DeclaringSyntaxReferences)
            {
                var syntax = syntaxRef.GetSyntax();
                if (syntax is Microsoft.CodeAnalysis.CSharp.Syntax.PropertyDeclarationSyntax propSyntax)
                {
                    return propSyntax.Modifiers.Any(m =>
                        m.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.PartialKeyword));
                }
            }
            return false;
        }

        private bool IsSlotEnumeratorType(ITypeSymbol typeSymbol)
        {
            if (typeSymbol is not INamedTypeSymbol namedType || !namedType.IsGenericType) return false;

            // 1. 精确匹配：SlotEnumerator<TSlot>
            var original = namedType.OriginalDefinition;
            var name = original.Name;
            if (name.Contains('`')) name = name.Substring(0, name.IndexOf('`'));
            if (name == "SlotEnumerator") return true;

            // 2. 直接就是 IConditionalSlotProvider<TSlot> 的任何类型
            if (name == "IConditionalSlotProvider") return true;

            // 3. 实现 IConditionalSlotProvider<TSlot> 的任何具体类型
            return namedType.AllInterfaces.Any(i =>
            {
                if (!i.IsGenericType) return false;
                var iName = i.OriginalDefinition.Name;
                if (iName.Contains('`')) iName = iName.Substring(0, iName.IndexOf('`'));
                return iName == "IConditionalSlotProvider";
            });
        }

        private bool IsWorkflowSlotViewModelType(ITypeSymbol typeSymbol)
        {
            // 1. 直接接口符号比较（接口已可见时有效）。
            INamedTypeSymbol? slotInterface = Symbol != null
                ? GetTypeSymbolFromReferencedAssemblies("VeloxDev.WorkflowSystem.ISlotComponent")
                : null;

            if (slotInterface != null)
            {
                var comparer = SymbolEqualityComparer.Default;
                if (comparer.Equals(typeSymbol, slotInterface)) return true;
                if (typeSymbol.AllInterfaces.Any(i => comparer.Equals(i, slotInterface))) return true;
            }
            else
            {
                if (typeSymbol.AllInterfaces.Any(i =>
                    i.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat).EndsWith("ISlotComponent")))
                    return true;
            }

            // 2. 基于名称的兜底：沿类型层级找 [WorkflowBuilder.SlotAttribute]。这处理用户自定义 SlotViewModel 子类 —— 它们的 ISlotComponent 实现由生成器在同一编译趟注入，扫描时 AllInterfaces 还看不到。
            var current = typeSymbol as INamedTypeSymbol;
            while (current != null && current.SpecialType != SpecialType.System_Object)
            {
                if (current.GetAttributes().Any(a =>
                    a.AttributeClass?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
                     .Contains("WorkflowBuilder.SlotAttribute") == true))
                    return true;
                current = current.BaseType;
            }

            return false;
        }

        private struct NodeInitMember
        {
            public string FieldName;
            public string PropertyName;
            public string FullTypeName;
            public bool IsSlotEnumerator;
            public bool IsConditionalSlotProviderInterface;
            public bool IsWorkflowSlot;
        }

        private static string GetPropertyNameFromFieldName(string fieldName)
        {
            if (fieldName.StartsWith("_"))
                return char.ToUpper(fieldName[1]) + fieldName.Substring(2);
            return char.ToUpper(fieldName[0]) + fieldName.Substring(1);
        }

        private System.Collections.Generic.IReadOnlyList<NodeInitMember> GetNodeInitMembers(INamedTypeSymbol symbol)
        {
            const string veloxPropertyAttrSuffix = "VeloxPropertyAttribute";
            var result = new System.Collections.Generic.List<NodeInitMember>();

            foreach (var member in symbol.GetMembers())
            {
                bool hasVeloxProp = member.GetAttributes().Any(a =>
                    a.AttributeClass?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
                     .EndsWith(veloxPropertyAttrSuffix) == true);
                if (!hasVeloxProp) continue;

                ITypeSymbol? typeSymbol = null;
                string fieldName = string.Empty;

                if (member is IFieldSymbol field)
                {
                    typeSymbol = field.Type;
                    fieldName = field.Name;
                }
                else if (member is IPropertySymbol prop && IsPartialProperty(prop))
                {
                    typeSymbol = prop.Type;
                    fieldName = prop.Name.Length > 0 && char.IsUpper(prop.Name[0])
                        ? "_" + char.ToLower(prop.Name[0]) + prop.Name.Substring(1)
                        : "_" + prop.Name;
                }

                if (typeSymbol == null) continue;

                var isEnumerator = IsSlotEnumeratorType(typeSymbol);
                var isSlot = !isEnumerator && IsWorkflowSlotViewModelType(typeSymbol);

                if (!isEnumerator && !isSlot) continue;

                bool isInterface = false;
                if (isEnumerator && typeSymbol is INamedTypeSymbol nt)
                {
                    var baseName = nt.OriginalDefinition.Name;
                    if (baseName.Contains('`')) baseName = baseName.Substring(0, baseName.IndexOf('`'));
                    isInterface = baseName == "IConditionalSlotProvider";
                }

                var displayFormat = new SymbolDisplayFormat(
                    typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
                    genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
                    miscellaneousOptions: SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

                result.Add(new NodeInitMember
                {
                    FieldName = fieldName,
                    PropertyName = GetPropertyNameFromFieldName(fieldName),
                    FullTypeName = typeSymbol.ToDisplayString(displayFormat),
                    IsSlotEnumerator = isEnumerator,
                    IsConditionalSlotProviderInterface = isInterface,
                    IsWorkflowSlot = isSlot,
                });
            }

            return result;
        }

        private string GenerateInitializeWorkflowBody(INamedTypeSymbol symbol, bool isOverride)
        {
            var members = GetNodeInitMembers(symbol);
            var sb = new StringBuilder();

            if (isOverride)
                sb.AppendLine("base.InitializeWorkflow();");

            foreach (var m in members)
            {
                if (m.IsSlotEnumerator)
                {
                    // 经属性赋值以触发 OnXxxChanging/Changed 通知。若用户在构造函数里预先赋值了枚举器，属性 setter 的相等防护会短路，所以总是安全的。当字段/属性类型是 IConditionalSlotProvider<TSlot> 接口时，退回 SlotEnumerator<TSlot> 作具体默认实现。
                    string concreteType;
                    if (m.IsConditionalSlotProviderInterface)
                    {
                        // 把开头的 namespace + IConditionalSlotProvider 换成 VeloxDev.WorkflowSystem.SlotEnumerator
                        var raw = m.FullTypeName.TrimEnd('?');
                        var lt = raw.IndexOf('<');
                        var slotArg = lt >= 0 ? raw.Substring(lt) : string.Empty;
                        concreteType = "global::VeloxDev.WorkflowSystem.SlotEnumerator" + slotArg;
                    }
                    else
                    {
                        concreteType = m.FullTypeName.TrimEnd('?');
                    }
                    sb.AppendLine($"if ({m.FieldName} is null) {m.PropertyName} = new {concreteType}();");
                    sb.AppendLine($"{m.FieldName}.Install(this, \"{m.PropertyName}\");");
                }
                else if (m.IsWorkflowSlot)
                {
                    // 经属性赋值以触发 OnXxxChanging/Changed 通知。父级赋值与 Slots 注册仍直接用背后的字段，因为此刻 node.Parent == null —— 绝不能走 CreateSlotCommand/OnSlotComponentAdded（它们要求节点已在树上）。
                    var nonNullableType = m.FullTypeName.TrimEnd('?');
                    sb.AppendLine($"if ({m.FieldName} is null) {m.PropertyName} = CreateSlotComponent<{nonNullableType}>();");
                    sb.AppendLine($"{m.FieldName}.Parent = this;");
                    sb.AppendLine($"if (!Slots.Contains({m.FieldName})) Slots.Add({m.FieldName});");
                }
            }

            return sb.ToString().TrimEnd();
        }

        #endregion

        #region Internal model definitions

        private abstract class WorkflowAttributeModel
        {
            public INamedTypeSymbol? AttributeSymbol { get; set; }
            public INamedTypeSymbol TargetClassSymbol { get; set; } = null!;
            public ITypeSymbol HelperType { get; set; } = null!;
            public AttributeData AttributeData { get; set; } = null!;
            public abstract int WorkflowType { get; }
        }

        private class TreeAttributeModel : WorkflowAttributeModel
        {
            public INamedTypeSymbol VirtualLinkType { get; set; } = null!;
            public INamedTypeSymbol VirtualSlotType { get; set; } = null!;
            public override int WorkflowType => 1;
        }

        private class NodeAttributeModel : WorkflowAttributeModel
        {
            public int Semaphore { get; set; } = 1;
            public override int WorkflowType => 2;
        }

        private class SlotAttributeModel : WorkflowAttributeModel
        {
            public override int WorkflowType => 3;
        }

        private class LinkAttributeModel : WorkflowAttributeModel
        {
            public INamedTypeSymbol SlotType { get; set; } = null!;
            public override int WorkflowType => 4;
        }

        #endregion
    }
}
