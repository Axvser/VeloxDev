using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VeloxDev.Extensions.DependencyInjection;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Telemetry.Test;

[TestClass]
[DoNotParallelize]
public sealed class TelemetryDependencyInjectionTests
{
    [TestCleanup]
    public void Cleanup()
    {
        if (WorkflowServices.Detach() is IDisposable disposable)
            disposable.Dispose();
    }

    [TestMethod]
    public void AddVeloxTelemetry_AttachesWhenTheRunIsCreated()
    {
        var services = new ServiceCollection();
        services.AddVeloxTelemetry(options => options.ExportEnabled = false);
        services.AddVeloxDev();

        using var provider = services.BuildServiceProvider();
        provider.UseVeloxDev();

        using var run = WorkflowApp.CreateRun();
        Assert.IsNotNull(run.Context.Observer);
        Assert.IsNotNull(run.Context.ErrorSink);
    }
}
