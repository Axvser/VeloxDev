using VeloxDev.Cli.Protocol;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Cli.Test.Plugin;

/// <summary>Counts how often the CLI located it, so a test can tell a real helper from the default no-op.</summary>
public sealed class LocatorHelper : NodeHelper<LocatorNodeViewModel>
{
    private static int calls;

    public static int Calls => Volatile.Read(ref calls);

    public static void Reset() => Volatile.Write(ref calls, 0);

    public override Task<object?> ReceiveAsync(ITaskContext context, CancellationToken ct)
    {
        Interlocked.Increment(ref calls);
        return Task.FromResult<object?>(new Dictionary<string, object?>
        {
            ["source"] = "locator",
            ["calls"] = Calls,
        });
    }
}

/// <summary>A helper locator that only knows the one node type this fixture uses.</summary>
public sealed class LocatorPluginHelperLocator : IHelperLocator
{
    private static int treeHelpersCreated;

    /// <summary>How many virtualizing tree helpers this locator handed out (the TickManager path).</summary>
    public static int TreeHelpersCreated => Volatile.Read(ref treeHelpersCreated);

    internal static void Reset() => Volatile.Write(ref treeHelpersCreated, 0);

    // 只替换默认树的 helper；Demo 树有自己的 helper，不该在这里被顶掉。
    /// <inheritdoc />
    public ITreeHelper? LocateTree(ITreeComponent tree)
    {
        if (tree is not TreeDefaultViewModel) return null;
        Interlocked.Increment(ref treeHelpersCreated);
        return new TreeHelper<TreeDefaultViewModel>(200);
    }

    public INodeHelper? LocateNode(INodeComponent node)
        => node is LocatorNodeViewModel ? new LocatorHelper() : null;

    public ISlotHelper? LocateSlot(ISlotComponent slot) => null;

    public ILinkHelper? LocateLink(ILinkComponent link) => null;
}

/// <summary>Registers the locator through the CLI plugin contract.</summary>
public sealed class LocatorPlugin : ICliPlugin
{
    private static int initialized;
    private static int disposed;
    private static WeakReference? lastInstance;

    /// <summary>Creates a plugin instance and records it weakly for the hot-reload tests.</summary>
    public LocatorPlugin() => Volatile.Write(ref lastInstance, new WeakReference(this));

    public static int Initialized => Volatile.Read(ref initialized);
    public static int Disposed => Volatile.Read(ref disposed);

    /// <summary>The most recently created plugin instance, held weakly so tracking never keeps it alive.</summary>
    public static WeakReference? LastInstance => Volatile.Read(ref lastInstance);

    public string Name => "TestLocator";

    public void Configure(ICliServiceRegistry services)
        => services.Add(CliServiceScope.Application, typeof(IHelperLocator), new LocatorPluginHelperLocator());

    public void Initialize(ICliHostContext host)
    {
        if (host is null) throw new ArgumentNullException(nameof(host));
        Interlocked.Increment(ref initialized);
    }

    public void Dispose() => Interlocked.Increment(ref disposed);

    public static void Reset()
    {
        Volatile.Write(ref initialized, 0);
        Volatile.Write(ref disposed, 0);
        Volatile.Write(ref lastInstance, null);
        LocatorHelper.Reset();
        LocatorPluginHelperLocator.Reset();
        LocatorNodeViewModel.ResetMarkCalls();
    }
}

/// <summary>
/// The non-generic builder attribute leaves the generated helper as <c>ContainerNodeHelper</c>; only a
/// locator registered before deserialization can replace it with <see cref="LocatorHelper"/>.
/// </summary>
[WorkflowBuilder.Node]
[DefaultSize(120, 60)]
public partial class LocatorNodeViewModel
{
    private static int markCalls;

    public static int MarkCalls => Volatile.Read(ref markCalls);

    public static void ResetMarkCalls() => Volatile.Write(ref markCalls, 0);

    public LocatorNodeViewModel() => InitializeWorkflow();

    [VeloxCommand]
    private Task Mark(object? parameter, CancellationToken ct)
    {
        Interlocked.Increment(ref markCalls);
        return Task.CompletedTask;
    }
}
