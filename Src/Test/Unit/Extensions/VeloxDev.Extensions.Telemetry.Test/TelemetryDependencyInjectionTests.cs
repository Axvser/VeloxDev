using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VeloxDev.Extensions.DependencyInjection;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Telemetry.Test;

[TestClass]
[DoNotParallelize]
public sealed class TelemetryDependencyInjectionTests
{
    [TestMethod]
    public void AddVeloxTelemetry_AttachesWhenTheRunIsCreated()
    {
        var services = new ServiceCollection();
        services.AddVeloxTelemetry(options => options.ExportEnabled = false);
        services.AddVeloxDev();

        using var provider = services.BuildServiceProvider();
        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);

        using var run = WorkflowRunContext.Create(tree);
        Assert.IsNotNull(run.Context.Observer);
        Assert.IsNotNull(run.Context.ErrorSink);
    }
}
