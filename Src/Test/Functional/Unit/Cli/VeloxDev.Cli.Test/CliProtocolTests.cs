using VeloxDev.Cli.Protocol;
using VeloxDev.Testing;

namespace VeloxDev.Cli.Test;

[TestClass]
public class CliProtocolTests
{
    [TestMethod]
    public void RejectsAPluginThatTargetsANewerProtocol()
    {
        var exception = Assert.ThrowsExactly<InvalidOperationException>(() =>
            CliPluginHost.BuildDescriptors([typeof(FutureProtocolPlugin)], CliHostCapabilities.None, []));

        StringAssert.Contains(exception.Message, "protocol");
    }

    [TestMethod]
    public void RejectsAPluginWhoseRequiredCapabilityIsMissing()
    {
        var exception = Assert.ThrowsExactly<InvalidOperationException>(() =>
            CliPluginHost.BuildDescriptors([typeof(NeedsExecutionPlugin)], CliHostCapabilities.None, []));

        StringAssert.Contains(exception.Message, "Execution");

        var descriptors = CliPluginHost.BuildDescriptors(
            [typeof(NeedsExecutionPlugin)], CliHostCapabilities.Execution, []);
        Assert.AreEqual(CliHostCapabilities.Execution, descriptors.Single().Requires);
    }

    [TestMethod]
    public void OrdersDependenciesBeforeDependents()
    {
        var descriptors = CliPluginHost.BuildDescriptors(
            [typeof(OrderBPlugin), typeof(OrderAPlugin)], CliHostCapabilities.None, []);
        var ordered = CliPluginHost.OrderDescriptors(descriptors);

        CollectionAssert.AreEqual(
            new[] { "order-a", "order-b" },
            ordered.Select(descriptor => descriptor.Name).ToArray());
    }

    [TestMethod]
    public void RejectsAMissingDependency()
    {
        var descriptors = CliPluginHost.BuildDescriptors(
            [typeof(MissingDependencyPlugin)], CliHostCapabilities.None, []);

        var exception = Assert.ThrowsExactly<InvalidOperationException>(() =>
            CliPluginHost.OrderDescriptors(descriptors));
        StringAssert.Contains(exception.Message, "not loaded");
    }

    [TestMethod]
    public void RejectsADependencyCycle()
    {
        var descriptors = CliPluginHost.BuildDescriptors(
            [typeof(CycleAPlugin), typeof(CycleBPlugin)], CliHostCapabilities.None, []);

        var exception = Assert.ThrowsExactly<InvalidOperationException>(() =>
            CliPluginHost.OrderDescriptors(descriptors));
        StringAssert.Contains(exception.Message, "cycle");
    }

    [TestMethod]
    public void RejectsDuplicatePluginNames()
    {
        var exception = Assert.ThrowsExactly<InvalidOperationException>(() =>
            CliPluginHost.BuildDescriptors(
                [typeof(DuplicateOnePlugin), typeof(DuplicateTwoPlugin)], CliHostCapabilities.None, []));

        StringAssert.Contains(exception.Message, "unique");
    }

    [TestMethod]
    public void AsyncPluginUsesTheAsyncLifecycleOnly()
    {
        AsyncPlugin.Initialized = 0;
        AsyncPlugin.Disposed = 0;

        using var host = CliPluginHost.CreateForTypes(
            [typeof(AsyncPlugin)], "workflow.vxwf", workspace: null, executionEnabled: false,
            CliHostCapabilities.None, taskContext: null);

        Assert.AreEqual(1, AsyncPlugin.Initialized);
        Assert.AreEqual(0, AsyncPlugin.Disposed);
        Assert.IsTrue(host.Plugins.Single().Initialized);
    }

    [TestMethod]
    public void AsyncDisposeRunsWhenTheHostIsDisposed()
    {
        AsyncPlugin.Initialized = 0;
        AsyncPlugin.Disposed = 0;

        var host = CliPluginHost.CreateForTypes(
            [typeof(AsyncPlugin)], "workflow.vxwf", workspace: null, executionEnabled: false,
            CliHostCapabilities.None, taskContext: null);
        host.Dispose();

        Assert.AreEqual(1, AsyncPlugin.Disposed);
    }

    [TestMethod]
    public void HostContextCarriesCapabilitiesTaskStateAndStoppingToken()
    {
        var stateRoot = Path.Combine(TestPaths.Temp, $"veloxdev-protocol-{Guid.NewGuid():N}");
        try
        {
            var task = new FakeTaskContext(stateRoot, "task-42");
            var host = CliPluginHost.CreateForTypes(
                [typeof(ContextPlugin)], "workflow.vxwf", workspace: "workspace", executionEnabled: true,
                CliHostCapabilities.TaskMode | CliHostCapabilities.Execution, task);

            Assert.AreEqual(
                CliHostCapabilities.TaskMode | CliHostCapabilities.Execution,
                ContextPlugin.Capabilities);
            Assert.AreEqual("task-42", ContextPlugin.TaskId);
            Assert.AreEqual(Path.Combine(stateRoot, "context"), ContextPlugin.StateDirectory);
            Assert.IsTrue(Directory.Exists(ContextPlugin.StateDirectory));
            Assert.IsTrue(ContextPlugin.StoppingCanBeCanceled);
            Assert.IsNotNull(ContextPlugin.Logger);
            Assert.AreEqual(1, host.Plugins.Single().Diagnostics.Count);
            Assert.AreEqual("test.code", host.Plugins.Single().Diagnostics[0].Code);

            host.Dispose();
            Assert.IsTrue(ContextPlugin.Stopping.IsCancellationRequested);
        }
        finally
        {
            try
            {
                if (Directory.Exists(stateRoot)) Directory.Delete(stateRoot, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [TestMethod]
    public void AddManyRegistersACompleteCollection()
    {
        ManyPlugin.Resolved = -1;

        using var host = CliPluginHost.CreateForTypes(
            [typeof(ManyPlugin)], "workflow.vxwf", workspace: null, executionEnabled: false,
            CliHostCapabilities.None, taskContext: null);

        Assert.AreEqual(2, ManyPlugin.Resolved);
        Assert.AreEqual(2, host.Plugins.Single().Services.Count);
    }

    [TestMethod]
    public void AddRejectsASecondRegistration()
    {
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            CliPluginHost.CreateForTypes(
                [typeof(DuplicateRegistrationPlugin)], "workflow.vxwf", workspace: null,
                executionEnabled: false, CliHostCapabilities.None, taskContext: null));
    }

    public sealed class FakeTaskContext(string stateRoot, string taskId) : ICliTaskContext
    {
        public string TaskId { get; } = taskId;
        public string TaskDirectory { get; } = stateRoot;
        public string SourceDirectory { get; } = Path.Combine(stateRoot, "source");
        public string RuntimeDirectory { get; } = Path.Combine(stateRoot, "runtime");
        public string RunsDirectory { get; } = Path.Combine(stateRoot, "runs");
        public string CheckpointsDirectory { get; } = Path.Combine(stateRoot, "checkpoints");
        public string StateDirectory { get; } = stateRoot;
        public string? Description { get; } = "test task";
    }

    [CliPlugin("future", ProtocolVersion = CliProtocol.Version + 1)]
    public sealed class FutureProtocolPlugin : NoopPlugin
    {
    }

    [CliPlugin("needs-execution", Requires = CliHostCapabilities.Execution)]
    public sealed class NeedsExecutionPlugin : NoopPlugin
    {
    }

    [CliPlugin("order-a", Order = 2)]
    public sealed class OrderAPlugin : NoopPlugin
    {
    }

    [CliPlugin("order-b", Order = 1, DependsOn = new string[] { "order-a" })]
    public sealed class OrderBPlugin : NoopPlugin
    {
    }

    [CliPlugin("missing", DependsOn = new string[] { "does-not-exist" })]
    public sealed class MissingDependencyPlugin : NoopPlugin
    {
    }

    [CliPlugin("cycle-a", DependsOn = new string[] { "cycle-b" })]
    public sealed class CycleAPlugin : NoopPlugin
    {
    }

    [CliPlugin("cycle-b", DependsOn = new string[] { "cycle-a" })]
    public sealed class CycleBPlugin : NoopPlugin
    {
    }

    [CliPlugin("duplicate")]
    public sealed class DuplicateOnePlugin : NoopPlugin
    {
    }

    [CliPlugin("duplicate")]
    public sealed class DuplicateTwoPlugin : NoopPlugin
    {
    }

    [CliPlugin("async")]
    public sealed class AsyncPlugin : NoopPlugin, IAsyncCliPlugin
    {
        public static int Initialized;
        public static int Disposed;

        public override void Initialize(ICliHostContext host)
            => throw new InvalidOperationException("the synchronous Initialize must not run for IAsyncCliPlugin");

        public override void Dispose()
            => throw new InvalidOperationException("the synchronous Dispose must not run for IAsyncCliPlugin");

        public Task InitializeAsync(ICliHostContext host, CancellationToken cancellationToken)
        {
            Initialized++;
            return Task.CompletedTask;
        }

        public Task DisposeAsync()
        {
            Disposed++;
            return Task.CompletedTask;
        }
    }

    [CliPlugin("context")]
    public sealed class ContextPlugin : NoopPlugin
    {
        public override string Name => "context";

        public static CliHostCapabilities Capabilities;
        public static string? TaskId;
        public static string? StateDirectory;
        public static bool StoppingCanBeCanceled;
        public static CancellationToken Stopping;
        public static ICliLogger? Logger;

        public override void Initialize(ICliHostContext host)
        {
            Capabilities = host.Capabilities;
            TaskId = host.Task?.TaskId;
            StateDirectory = host.StateDirectory;
            StoppingCanBeCanceled = host.Stopping.CanBeCanceled;
            Stopping = host.Stopping;
            Logger = host.Logger;
            host.Report(new CliDiagnostic("test.code", CliDiagnosticSeverity.Warning, "hello"));
        }
    }

    public interface IThing
    {
    }

    public sealed class ThingOne : IThing
    {
    }

    public sealed class ThingTwo : IThing
    {
    }

    [CliPlugin("many")]
    public sealed class ManyPlugin : NoopPlugin
    {
        public static int Resolved = -1;

        public override void Configure(ICliServiceRegistry services)
        {
            services.AddMany(CliServiceScope.Application, typeof(IThing), new ThingOne());
            services.AddMany(CliServiceScope.Application, typeof(IThing), new ThingTwo());
        }

        public override void Initialize(ICliHostContext host)
        {
            var things = host.GetService(typeof(IEnumerable<IThing>)) as IEnumerable<IThing>;
            Resolved = things?.Count() ?? -1;
        }
    }

    public interface IDuplicate
    {
    }

    public sealed class DuplicateService : IDuplicate
    {
    }

    [CliPlugin("duplicate-registration")]
    public sealed class DuplicateRegistrationPlugin : NoopPlugin
    {
        public override void Configure(ICliServiceRegistry services)
        {
            services.Add(CliServiceScope.Application, typeof(IDuplicate), new DuplicateService());
            services.Add(CliServiceScope.Application, typeof(IDuplicate), new DuplicateService());
        }
    }

    public abstract class NoopPlugin : ICliPlugin
    {
        public virtual string Name => GetType().Name;

        public virtual void Configure(ICliServiceRegistry services)
        {
        }

        public virtual void Initialize(ICliHostContext host)
        {
        }

        public virtual void Dispose()
        {
        }
    }
}
