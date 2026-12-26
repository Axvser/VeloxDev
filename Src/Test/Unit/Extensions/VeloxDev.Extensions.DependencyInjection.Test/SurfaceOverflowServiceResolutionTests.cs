using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VeloxDev.Extensions.DependencyInjection;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.DependencyInjection.Test;

[TestClass]
[DoNotParallelize]
public sealed class SurfaceOverflowServiceResolutionTests
{
    [TestCleanup]
    public void Cleanup() => WorkflowScopeDiagnostics.Reset();

    [TestMethod]
    public void GraphScope_SuppliesOverflowDetectorAndHandler()
    {
        var detector = new StubDetector();
        var handler = new StubHandler();
        using var provider = Build(configuration =>
        {
            configuration.GraphServices.AddSingleton<ISurfaceOverflowRegionDetector>(detector);
            configuration.GraphServices.AddSingleton<ISurfaceOverflowHandler>(handler);
        });
        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);

        var input = WorkflowInput.For(tree);
        Assert.AreSame(detector, input.OverflowRegionDetector);
        Assert.AreSame(handler, input.OverflowHandler);
    }

    [TestMethod]
    public void ExplicitOverflowPolicies_WinOverGraphScope()
    {
        var detector = new StubDetector();
        var handler = new StubHandler();
        using var provider = Build(configuration =>
        {
            configuration.GraphServices.AddSingleton<ISurfaceOverflowRegionDetector>(detector);
            configuration.GraphServices.AddSingleton<ISurfaceOverflowHandler>(handler);
        });
        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);

        var explicitDetector = new StubDetector();
        var explicitHandler = new StubHandler();
        var input = WorkflowInput.For(tree);
        input.OverflowRegionDetector = explicitDetector;
        input.OverflowHandler = explicitHandler;

        Assert.AreSame(explicitDetector, input.OverflowRegionDetector);
        Assert.AreSame(explicitHandler, input.OverflowHandler);
    }

    [TestMethod]
    public void RebindingTree_ReResolvesOverflowPolicies()
    {
        var firstDetector = new StubDetector();
        var secondDetector = new StubDetector();
        using var firstProvider = Build(configuration =>
            configuration.GraphServices.AddSingleton<ISurfaceOverflowRegionDetector>(firstDetector));
        using var secondProvider = Build(configuration =>
            configuration.GraphServices.AddSingleton<ISurfaceOverflowRegionDetector>(secondDetector));
        using var tree = new TreeDefaultViewModel();

        tree.Services(firstProvider);
        var input = WorkflowInput.For(tree);
        Assert.AreSame(firstDetector, input.OverflowRegionDetector);

        tree.Services(secondProvider);
        Assert.AreSame(secondDetector, input.OverflowRegionDetector);
    }

    private static ServiceProvider Build(Action<WorkflowServiceConfiguration> configure)
    {
        var services = new ServiceCollection();
        services.AddVeloxDev(configure);
        return services.BuildServiceProvider();
    }
}
