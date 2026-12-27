using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using VeloxDev.Core.Test.MVVM;
using VeloxDev.Generators;

namespace VeloxDev.Core.Test.TimeLine;

[TestClass]
public class TickWriterTests
{
    [TestMethod]
    public void EmitsExplicitInterfaceImplementationsAndExitHook()
    {
        var (diagnostics, generated) = GeneratorProbe.Run(new Tickable(), """
            using VeloxDev.TimeLine;
            namespace Probe;
            [Tickable("probe", fps: 30, Order = 7)]
            public partial class OrderedProbe
            {
            }
            """, "ProbeOrder");

        Assert.IsEmpty(diagnostics, GeneratorProbe.Describe(diagnostics));
        StringAssert.Contains(generated, "public void InitializeTickable()");
        StringAssert.Contains(generated, "public void CloseTickable()");
        StringAssert.Contains(generated, "global::VeloxDev.TimeLine.ITickableOrder");
        StringAssert.Contains(generated, "global::VeloxDev.TimeLine.ITickableOrder.Order => 7;");
        StringAssert.Contains(generated, "global::VeloxDev.TimeLine.ITickableLifecycle");
        StringAssert.Contains(generated, "void global::VeloxDev.TimeLine.ITickable.InvokeAwake()");
        StringAssert.Contains(generated, "void global::VeloxDev.TimeLine.ITickable.InvokeStart()");
        StringAssert.Contains(generated, "void global::VeloxDev.TimeLine.ITickable.InvokeUpdate(global::VeloxDev.TimeLine.FrameEventArgs e)");
        StringAssert.Contains(generated, "void global::VeloxDev.TimeLine.ITickable.InvokeLateUpdate(global::VeloxDev.TimeLine.FrameEventArgs e)");
        StringAssert.Contains(generated, "void global::VeloxDev.TimeLine.ITickable.InvokeFixedUpdate(global::VeloxDev.TimeLine.FrameEventArgs e)");
        StringAssert.Contains(generated, "void global::VeloxDev.TimeLine.ITickable.InvokeFixedBatch(global::VeloxDev.TimeLine.FixedBatchEventArgs e)");
        StringAssert.Contains(generated, "void global::VeloxDev.TimeLine.ITickableLifecycle.InvokeExit()");
        StringAssert.Contains(generated, "partial void FixedUpdate(global::VeloxDev.TimeLine.FrameEventArgs e);");
        StringAssert.Contains(generated, "partial void FixedBatch(global::VeloxDev.TimeLine.FixedBatchEventArgs e);");
        StringAssert.Contains(generated, "partial void Exit();");
        StringAssert.Contains(
            generated,
            "TickManager.SetFixedUpdateMode(global::VeloxDev.TimeLine.TickFixedMode.Step, \"probe\");");
        Assert.IsFalse(generated.Contains("public void Invoke", StringComparison.Ordinal),
            "generated Invoke* members must be explicit interface implementations, not public members");
        Assert.IsFalse(generated.Contains("ITickableFixedBatch", StringComparison.Ordinal),
            "the batch hook belongs to ITickable; no separate batch interface is generated");
        Assert.IsFalse(generated.Contains("OnEnable", StringComparison.Ordinal));
        Assert.IsFalse(generated.Contains("OnDisable", StringComparison.Ordinal));
        Assert.IsFalse(generated.Contains("OnDestroy", StringComparison.Ordinal));
        StringAssert.Contains(
            generated,
            "TickManager.RegisterGeneratedBehaviour(this, \"probe\", global::VeloxDev.TimeLine.TickThreadMode.Owner, global::System.Threading.SynchronizationContext.Current);");
        StringAssert.Contains(generated, "TickManager.UnregisterGeneratedBehaviour(this, \"probe\");");
    }

    [TestMethod]
    public void EmitsBatchFixedModeBeforeRegistration()
    {
        var (diagnostics, generated) = GeneratorProbe.Run(new Tickable(), """
            using VeloxDev.TimeLine;
            namespace Probe;
            [Tickable("probe", FixedMode = TickFixedMode.Batch)]
            public partial class BatchProbe
            {
            }
            """, "ProbeBatchMode");

        Assert.IsEmpty(diagnostics, GeneratorProbe.Describe(diagnostics));
        StringAssert.Contains(
            generated,
            "TickManager.SetFixedUpdateMode(global::VeloxDev.TimeLine.TickFixedMode.Batch, \"probe\");");
        var modeIndex = generated.IndexOf("SetFixedUpdateMode", StringComparison.Ordinal);
        var registerIndex = generated.IndexOf("RegisterGeneratedBehaviour(", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, modeIndex);
        Assert.IsGreaterThan(modeIndex, registerIndex,
            "the fixed mode must be set before the behaviour is registered");
        StringAssert.Contains(generated, "partial void FixedBatch(global::VeloxDev.TimeLine.FixedBatchEventArgs e);");
    }

    [TestMethod]
    public void UnknownFixedModeValueFallsBackToStep()
    {
        var (diagnostics, generated) = GeneratorProbe.Run(new Tickable(), """
            using VeloxDev.TimeLine;
            namespace Probe;
            [Tickable("probe", FixedMode = (TickFixedMode)99)]
            public partial class UnknownFixedModeProbe
            {
            }
            """, "ProbeUnknownFixedMode");

        Assert.IsEmpty(diagnostics, GeneratorProbe.Describe(diagnostics));
        StringAssert.Contains(
            generated,
            "TickManager.SetFixedUpdateMode(global::VeloxDev.TimeLine.TickFixedMode.Step, \"probe\");");
    }

    [TestMethod]
    public void DefaultsOrderToZeroAndKeepsConstructorArguments()
    {
        var (diagnostics, generated) = GeneratorProbe.Run(new Tickable(), """
            using VeloxDev.TimeLine;
            namespace Probe;
            [Tickable("probe", 25, Weak = true)]
            public partial class DefaultProbe
            {
            }
            """, "ProbeDefault");

        Assert.IsEmpty(diagnostics, GeneratorProbe.Describe(diagnostics));
        StringAssert.Contains(generated, "global::VeloxDev.TimeLine.ITickableOrder.Order => 0;");
        StringAssert.Contains(generated, "TickManager.SetTargetFPS(25, \"probe\");");
        StringAssert.Contains(
            generated,
            "TickManager.RegisterGeneratedBehaviourWeak(this, \"probe\", global::VeloxDev.TimeLine.TickThreadMode.Owner, global::System.Threading.SynchronizationContext.Current);");
    }

    [TestMethod]
    public void DefaultsThreadModeToOwnerAndPassesCurrentContext()
    {
        var (diagnostics, generated) = GeneratorProbe.Run(new Tickable(), """
            using VeloxDev.TimeLine;
            namespace Probe;
            [Tickable("probe")]
            public partial class OwnerProbe
            {
            }
            """, "ProbeOwner");

        Assert.IsEmpty(diagnostics, GeneratorProbe.Describe(diagnostics));
        StringAssert.Contains(
            generated,
            "TickManager.RegisterGeneratedBehaviour(this, \"probe\", global::VeloxDev.TimeLine.TickThreadMode.Owner, global::System.Threading.SynchronizationContext.Current);");
    }

    [TestMethod]
    public void EmitsExplicitBackgroundThreadModeWithOrderFpsAndWeak()
    {
        var (diagnostics, generated) = GeneratorProbe.Run(new Tickable(), """
            using VeloxDev.TimeLine;
            namespace Probe;
            [Tickable("probe", fps: 20, Weak = true, Order = 3, ThreadMode = TickThreadMode.Background)]
            public partial class BackgroundProbe
            {
            }
            """, "ProbeBackground");

        Assert.IsEmpty(diagnostics, GeneratorProbe.Describe(diagnostics));
        StringAssert.Contains(generated, "global::VeloxDev.TimeLine.ITickableOrder.Order => 3;");
        StringAssert.Contains(generated, "TickManager.SetTargetFPS(20, \"probe\");");
        StringAssert.Contains(
            generated,
            "TickManager.RegisterGeneratedBehaviourWeak(this, \"probe\", global::VeloxDev.TimeLine.TickThreadMode.Background, global::System.Threading.SynchronizationContext.Current);");
    }

    [TestMethod]
    public void UnknownThreadModeValueFallsBackToOwner()
    {
        var (diagnostics, generated) = GeneratorProbe.Run(new Tickable(), """
            using VeloxDev.TimeLine;
            namespace Probe;
            [Tickable("probe", ThreadMode = (TickThreadMode)99)]
            public partial class UnknownModeProbe
            {
            }
            """, "ProbeUnknownMode");

        Assert.IsEmpty(diagnostics, GeneratorProbe.Describe(diagnostics));
        StringAssert.Contains(
            generated,
            "TickManager.RegisterGeneratedBehaviour(this, \"probe\", global::VeloxDev.TimeLine.TickThreadMode.Owner, global::System.Threading.SynchronizationContext.Current);");
    }

    [TestMethod]
    public void GeneratedOutputCompilesAgainstTheClosedRegistrationSurface()
    {
        const string source = """
            using VeloxDev.TimeLine;
            namespace Probe;
            [Tickable("probe", fps: 30, Weak = true, Order = 2, ThreadMode = TickThreadMode.Background, FixedMode = TickFixedMode.Batch)]
            public partial class CompiledProbe
            {
                partial void Awake() { }
                partial void Start() { }
                partial void Update(FrameEventArgs e) { }
                partial void LateUpdate(FrameEventArgs e) { }
                partial void FixedUpdate(FrameEventArgs e) { }
                partial void FixedBatch(FixedBatchEventArgs e) { }
                partial void Exit() { }
            }
            """;

        var (diagnostics, generated) = GeneratorProbe.Run(new Tickable(), source, "ProbeCompile");
        Assert.IsEmpty(diagnostics, GeneratorProbe.Describe(diagnostics));

        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
        var compilation = GeneratorProbe.Build(source, "ProbeCompile", parseOptions: parseOptions)
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText(generated, parseOptions));
        var errors = compilation.GetDiagnostics()
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .ToArray();
        Assert.IsEmpty(errors, string.Join(" | ", errors.Select(error => error.ToString())));
    }

    [TestMethod]
    public void GeneratedOnlyRegistrationEntriesAreExperimentalAndManualEntriesAreNotPublic()
    {
        var methods = typeof(VeloxDev.TimeLine.TickManager)
            .GetMethods(BindingFlags.Public | BindingFlags.Static);

        foreach (var name in new[]
                 {
                     "RegisterGeneratedBehaviour", "RegisterGeneratedBehaviourWeak", "UnregisterGeneratedBehaviour"
                 })
        {
            var method = methods.SingleOrDefault(candidate => candidate.Name == name);
            Assert.IsNotNull(method, $"{name} must be the public generated-only entry");
            var experimental = method!.GetCustomAttribute<ExperimentalAttribute>();
            Assert.IsNotNull(experimental, $"{name} must be gated by ExperimentalAttribute so hand calls fail to compile");
            Assert.AreEqual("VELOXTICK001", experimental!.DiagnosticId);
            var browsable = method.GetCustomAttribute<EditorBrowsableAttribute>();
            Assert.IsNotNull(browsable);
            Assert.AreEqual(EditorBrowsableState.Never, browsable!.State);
        }

        foreach (var name in new[] { "RegisterBehaviour", "RegisterBehaviourWeak", "UnregisterBehaviour" })
        {
            Assert.IsNull(
                methods.SingleOrDefault(candidate => candidate.Name == name),
                $"{name} must not be a public TickManager API; hand registration uses generated entries only");
        }
    }

    [TestMethod]
    public void ManualRegistrationEntryIsInaccessibleToExternalCallers()
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
        const string internalCall = """
            using VeloxDev.TimeLine;
            public static class HandCaller
            {
                public static void Call(ITickable behavior)
                    => TickManager.RegisterBehaviour(behavior, "c");
            }
            """;
        var diagnostics = GeneratorProbe.Build(internalCall, "HandCaller", parseOptions: parseOptions)
            .GetDiagnostics();
        var inaccessibleErrors = diagnostics
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .ToArray();
        Assert.IsTrue(
            inaccessibleErrors.Any(diagnostic => diagnostic.Id is "CS0122" or "CS0117"),
            "hand-written registration must be inaccessible outside the assembly and its test friend; got: " +
            string.Join(" | ", diagnostics.Select(diagnostic => diagnostic.ToString())));
    }
}
