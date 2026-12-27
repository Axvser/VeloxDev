using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System;
using System.Globalization;
using System.Linq;

namespace VeloxDev.Generators.Writers
{
    public class TickWriter : WriterBase
    {
        private const string ThreadModeOwner = "global::VeloxDev.TimeLine.TickThreadMode.Owner";
        private const string ThreadModeBackground = "global::VeloxDev.TimeLine.TickThreadMode.Background";
        private const long ThreadModeOwnerValue = 0;
        private const long ThreadModeBackgroundValue = 1;
        private const string FixedModeStep = "global::VeloxDev.TimeLine.TickFixedMode.Step";
        private const string FixedModeBatch = "global::VeloxDev.TimeLine.TickFixedMode.Batch";
        private const long FixedModeStepValue = 0;
        private const long FixedModeBatchValue = 1;
        // 与 TickManager 的 GENERATED_ONLY_DIAGNOSTIC_ID 保持一致。
        private const string GeneratedOnlyDiagnosticId = "VELOXTICK001";

        private bool IsTickable { get; set; } = false;
        private string Channel { get; set; } = "default";
        private int TargetFPS { get; set; } = -1;
        private bool IsWeak { get; set; } = false;
        private int Order { get; set; } = 0;
        private string ThreadMode { get; set; } = ThreadModeOwner;
        private string FixedMode { get; set; } = FixedModeStep;

        /// <inheritdoc />
        public override void Initialize(ClassDeclarationSyntax classDeclaration, INamedTypeSymbol namedTypeSymbol)
        {
            base.Initialize(classDeclaration, namedTypeSymbol);
            ReadTickableConfig(namedTypeSymbol);
        }

        private void ReadTickableConfig(INamedTypeSymbol symbol)
        {
            var attributeData = symbol.GetAttributes()
                .FirstOrDefault(ad =>
                    ad.AttributeClass?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) ==
                    NAMESPACE_VELOX_TIMELINE + ".TickableAttribute" &&
                    ad.ApplicationSyntaxReference?.GetSyntax() is AttributeSyntax attrSyntax &&
                    attrSyntax.Parent?.Parent is ClassDeclarationSyntax
                );
            IsTickable = attributeData != null;

            if (IsTickable && attributeData != null)
            {
                // 读构造位置参数：(string channel, int fps)
                var ctorArgs = attributeData.ConstructorArguments;
                if (ctorArgs.Length >= 1 && ctorArgs[0].Value is string ctorChannel && !string.IsNullOrEmpty(ctorChannel))
                    Channel = ctorChannel;
                if (ctorArgs.Length >= 2 && ctorArgs[1].Value is int ctorFps)
                    TargetFPS = ctorFps;

                // 命名参数覆盖位置参数
                foreach (var named in attributeData.NamedArguments)
                {
                    switch (named.Key)
                    {
                        case "Channel":
                            if (named.Value.Value is string channelValue && !string.IsNullOrEmpty(channelValue))
                                Channel = channelValue;
                            break;
                        case "TargetFPS":
                            if (named.Value.Value is int fpsValue)
                                TargetFPS = fpsValue;
                            break;
                        case "Weak":
                            if (named.Value.Value is bool weakValue)
                                IsWeak = weakValue;
                            break;
                        case "Order":
                            if (named.Value.Value is int orderValue)
                                Order = orderValue;
                            break;
                        case "ThreadMode":
                            ThreadMode = ParseThreadMode(named.Value);
                            break;
                        case "FixedMode":
                            FixedMode = ParseFixedMode(named.Value);
                            break;
                    }
                }
            }
        }

        // 枚举实参的 TypedConstant.Value 通常是基础整数；也接受枚举名字符串。未知值回落 Owner。
        private static string ParseThreadMode(TypedConstant value)
        {
            var raw = value.Value;
            if (raw is not null && raw is not string)
            {
                try
                {
                    var numeric = Convert.ToInt64(raw, CultureInfo.InvariantCulture);
                    if (numeric == ThreadModeBackgroundValue)
                        return ThreadModeBackground;
                    if (numeric == ThreadModeOwnerValue)
                        return ThreadModeOwner;
                }
                catch (Exception)
                {
                    return ThreadModeOwner;
                }

                return ThreadModeOwner;
            }

            if (raw is string text)
            {
                if (string.Equals(text, "Background", StringComparison.Ordinal) ||
                    text.EndsWith(".Background", StringComparison.Ordinal))
                {
                    return ThreadModeBackground;
                }

                return ThreadModeOwner;
            }

            return ThreadModeOwner;
        }

        // 固定步模式：读取方式与 ThreadMode 一致，未知值回落 Step。
        private static string ParseFixedMode(TypedConstant value)
        {
            var raw = value.Value;
            if (raw is not null && raw is not string)
            {
                try
                {
                    var numeric = Convert.ToInt64(raw, CultureInfo.InvariantCulture);
                    if (numeric == FixedModeBatchValue)
                        return FixedModeBatch;
                    if (numeric == FixedModeStepValue)
                        return FixedModeStep;
                }
                catch (Exception)
                {
                    return FixedModeStep;
                }

                return FixedModeStep;
            }

            if (raw is string text)
            {
                if (string.Equals(text, "Batch", StringComparison.Ordinal) ||
                    text.EndsWith(".Batch", StringComparison.Ordinal))
                {
                    return FixedModeBatch;
                }

                return FixedModeStep;
            }

            return FixedModeStep;
        }

        /// <inheritdoc />
        public override bool CanWrite() => IsTickable;

        /// <inheritdoc />
        public override string GetFileName()
        {
            if (Syntax == null || Symbol == null)
            {
                return string.Empty;
            }

            return $"{Syntax.Identifier.Text}_{NamespaceFileSegment()}_Tick.g.cs";
        }

        /// <inheritdoc />
        public override string[] GenerateBaseInterfaces()
        {
            return IsTickable
                ?
                [
                    "global::VeloxDev.TimeLine.ITickable",
                    "global::VeloxDev.TimeLine.ITickableOrder",
                    "global::VeloxDev.TimeLine.ITickableLifecycle"
                ]
                : [];
        }

        /// <inheritdoc />
        public override string GenerateBody()
        {
            if (Syntax == null || Symbol == null || !IsTickable)
            {
                return string.Empty;
            }

            var fixedModeLine = $"{NAMESPACE_VELOX_TIMELINE}.TickManager.SetFixedUpdateMode({FixedMode}, \"{Channel}\");\n                    ";
            var setFpsLine = TargetFPS >= 1
                ? $"{NAMESPACE_VELOX_TIMELINE}.TickManager.SetTargetFPS({TargetFPS}, \"{Channel}\");\n                    "
                : string.Empty;
            var registerMethod = IsWeak ? "RegisterGeneratedBehaviourWeak" : "RegisterGeneratedBehaviour";

            return $$"""
                #pragma warning disable {{GeneratedOnlyDiagnosticId}}
                public void InitializeTickable()
                {
                    {{fixedModeLine}}{{setFpsLine}}{{NAMESPACE_VELOX_TIMELINE}}.TickManager.{{registerMethod}}(this, "{{Channel}}", {{ThreadMode}}, global::System.Threading.SynchronizationContext.Current);
                }

                public void CloseTickable()
                {
                    {{NAMESPACE_VELOX_TIMELINE}}.TickManager.UnregisterGeneratedBehaviour(this, "{{Channel}}");
                }

                #pragma warning restore {{GeneratedOnlyDiagnosticId}}

                int {{NAMESPACE_VELOX_TIMELINE}}.ITickableOrder.Order => {{Order}};

                void {{NAMESPACE_VELOX_TIMELINE}}.ITickable.InvokeAwake()
                {
                    Awake();
                }

                void {{NAMESPACE_VELOX_TIMELINE}}.ITickable.InvokeStart()
                {
                    Start();
                }

                void {{NAMESPACE_VELOX_TIMELINE}}.ITickable.InvokeUpdate({{NAMESPACE_VELOX_TIMELINE}}.FrameEventArgs e)
                {
                    Update(e);
                }

                void {{NAMESPACE_VELOX_TIMELINE}}.ITickable.InvokeLateUpdate({{NAMESPACE_VELOX_TIMELINE}}.FrameEventArgs e)
                {
                    LateUpdate(e);
                }

                void {{NAMESPACE_VELOX_TIMELINE}}.ITickable.InvokeFixedUpdate({{NAMESPACE_VELOX_TIMELINE}}.FrameEventArgs e)
                {
                    FixedUpdate(e);
                }

                void {{NAMESPACE_VELOX_TIMELINE}}.ITickable.InvokeFixedBatch({{NAMESPACE_VELOX_TIMELINE}}.FixedBatchEventArgs e)
                {
                    FixedBatch(e);
                }

                void {{NAMESPACE_VELOX_TIMELINE}}.ITickableLifecycle.InvokeExit()
                {
                    Exit();
                }

                partial void Awake();
                partial void Start();
                partial void Update({{NAMESPACE_VELOX_TIMELINE}}.FrameEventArgs e);
                partial void LateUpdate({{NAMESPACE_VELOX_TIMELINE}}.FrameEventArgs e);
                partial void FixedUpdate({{NAMESPACE_VELOX_TIMELINE}}.FrameEventArgs e);
                partial void FixedBatch({{NAMESPACE_VELOX_TIMELINE}}.FixedBatchEventArgs e);
                partial void Exit();
            """;
        }

        /// <inheritdoc />
        public override string[] GenerateBaseTypes() => [];
    }
}