using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VeloxDev.Extensions.DependencyInjection;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.DependencyInjection.Test;

[TestClass]
[DoNotParallelize]
public sealed class HostedWorkflowRootTests
{
    [TestCleanup]
    public void Cleanup()
    {
        if (WorkflowServices.Detach() is IDisposable disposable)
            disposable.Dispose();
        WorkflowScopeDiagnostics.Reset();
    }

    [TestMethod]
    public async Task AddVeloxDev_StartsAndStopsTheRoot()
    {
        WorkflowServices.Detach();

        var services = new ServiceCollection();
        services.AddVeloxDev(_ => { });
        using var provider = services.BuildServiceProvider();

        var hosted = provider.GetServices<IHostedService>().ToArray();
        Assert.IsTrue(hosted.Length > 0);

        await hosted[0].StartAsync(CancellationToken.None);
        Assert.IsNotNull(WorkflowServices.Root);

        await hosted[0].StopAsync(CancellationToken.None);
        Assert.IsNull(WorkflowServices.Root);
    }

    [TestMethod]
    public async Task UseVeloxDevAfterStart_DoesNotReplaceTheHostedRoot()
    {
        WorkflowServices.Detach();

        var services = new ServiceCollection();
        services.AddVeloxDev(_ => { });
        using var provider = services.BuildServiceProvider();

        var hosted = provider.GetServices<IHostedService>().ToArray();
        await hosted[0].StartAsync(CancellationToken.None);
        var root = WorkflowServices.Root;

        provider.UseVeloxDev();
        Assert.AreSame(root, WorkflowServices.Root);

        await hosted[0].StopAsync(CancellationToken.None);
        Assert.IsNull(WorkflowServices.Root);
    }

    [TestMethod]
    public async Task ExistingRoot_IsNotReplacedByTheHostedService()
    {
        WorkflowServices.Detach();

        var services = new ServiceCollection();
        services.AddVeloxDev(_ => { });
        using var provider = services.BuildServiceProvider();
        provider.UseVeloxDev();
        var root = WorkflowServices.Root;

        var hosted = provider.GetServices<IHostedService>().ToArray();
        await hosted[0].StartAsync(CancellationToken.None);

        Assert.AreSame(root, WorkflowServices.Root);
    }

    [TestMethod]
    public async Task HostedService_AttachesTheRegisteredRoot()
    {
        WorkflowServices.Detach();

        var services = new ServiceCollection();
        services.AddVeloxDev(_ => { });
        using var provider = services.BuildServiceProvider();

        var hosted = provider.GetServices<IHostedService>().ToArray();
        await hosted[0].StartAsync(CancellationToken.None);

        Assert.AreSame(provider.GetRequiredService<IWorkflowServiceRoot>(), WorkflowServices.Root);
    }

    [TestMethod]
    public void UseVeloxDev_AttachesTheRegisteredRoot()
    {
        WorkflowServices.Detach();

        var services = new ServiceCollection();
        services.AddVeloxDev(_ => { });
        using var provider = services.BuildServiceProvider();

        provider.UseVeloxDev();

        Assert.AreSame(provider.GetRequiredService<IWorkflowServiceRoot>(), WorkflowServices.Root);
    }
}
