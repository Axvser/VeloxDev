using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using VeloxDev.Core.Test.WorkflowSystem.CompilerEx;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Extensions.DependencyInjection;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;

var noBrowser = args.Contains("--no-browser", StringComparer.OrdinalIgnoreCase);
var once = args.Contains("--once", StringComparer.OrdinalIgnoreCase);
var appWindow = args.Contains("--app-window", StringComparer.OrdinalIgnoreCase);
var site = new SiteEventQueue(new Uri("http://127.0.0.1:5174/api/events"));
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) => { eventArgs.Cancel = true; stop.Cancel(); };
using var siteHost = await SiteHost.StartAsync(stop, openBrowser: !noBrowser, appWindow);
if (siteHost.OwnsProcess)
    _ = MonitorSiteAsync(siteHost, stop);

var services = new ServiceCollection();
services.AddSingleton(site);
services.AddVeloxDev(workflow =>
{
    workflow.RuntimeServices.AddSingleton<IExecutionCheckpointStore>(
        new ChaosCheckpointStore(
            new FileCheckpointStore(Path.Combine(Path.GetTempPath(), "veloxdev-chaos", "run.checkpoint")),
            site));
    workflow.RuntimeServices.AddSingleton<INodeRetryPolicy>(new ChaosRetryPolicy());
    workflow.RuntimeServices.AddSingleton<IExecutionCompensation>(new TraceCompensation(site));
    workflow.RuntimeServices.AddSingleton(new RuntimeOptions
    {
        MaxParallelBranches = 4,
        RunTimeout = TimeSpan.FromSeconds(30),
        NodeTimeout = TimeSpan.FromSeconds(2),
    });
});
services.AddScoped<SiteConfigurator>();
services.AddScoped<IRuntimeContextConfigurator>(sp => sp.GetRequiredService<SiteConfigurator>());

using var provider = services.BuildServiceProvider();

using var tree = new TreeDefaultViewModel();
tree.Services(provider);
var runNumber = 0;
var graph = BuildGraph(tree, site, () => Volatile.Read(ref runNumber));
var compiler = new CompilerViewModel();
var graphs = await compiler.CompileAsync(graph.Root, CompileRole.Root, stop.Token);
Console.WriteLine($"compiled {graphs.Count} graph(s), {graph.Nodes.Count} nodes");
site.Publish(new
{
    kind = "graph",
    nodes = graph.Nodes.Select(n => new { id = n.Name, label = n.Name }).ToArray(),
    edges = graph.Edges.Select(e => new { from = e.From, to = e.To }).ToArray(),
});

try
{
    var completed = 0;
    while (!stop.IsCancellationRequested)
    {
        Volatile.Write(ref runNumber, completed);
        using var run = WorkflowRunContext.Create(tree);
        Console.WriteLine($"run {completed + 1}: {run.Context.RunId ?? "(new)"}");
        try
        {
            await new RuntimeEngine().RunAsync(graphs[0], run.Context, stop.Token);
            Console.WriteLine($"run {completed + 1}: {run.Context.Outcome}, {run.Context.Result}, logs={run.Context.Logs.Count}");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            break;
        }

        completed++;
        if (once && completed >= 3) break;
        await Task.Delay(TimeSpan.FromSeconds(2), stop.Token);
    }
}
catch (OperationCanceledException) when (stop.IsCancellationRequested)
{
    // The owned site exited or Ctrl+C cancelled the demo.
}

await site.FlushAsync();
await Task.Delay(150);
site.Dispose();
Console.WriteLine("chaos observatory stopped");

static async Task MonitorSiteAsync(SiteHost site, CancellationTokenSource stop)
{
    while (!stop.IsCancellationRequested)
    {
        if (site.Process?.HasExited == true)
        {
            Console.WriteLine("observatory site exited; stopping workflow");
            stop.Cancel();
            return;
        }
        await Task.Delay(500);
    }
}

static Graph BuildGraph(TreeDefaultViewModel tree, SiteEventQueue site, Func<int> runNumber)
{
    var random = new Random(20261205);
    var nodes = new List<ProbeNode>();
    var edges = new List<(string From, string To)>();
    var root = Add(new ProbeNode("root"));
    var intake = Add(new ProbeNode("intake"));
    var router = Add(new ChaosRouter("router"));
    var left = Enumerable.Range(0, 45).Select(i => Add(new ProbeNode($"left-{i:00}"))).ToArray();
    var right = Enumerable.Range(0, 45).Select(i => i == 5
        ? Add(new ChaosRedirectNode("right-05"))
        : Add(new ProbeNode($"right-{i:00}"))).ToArray();
    var join = Add(new ProbeNode("join"));
    var post = Add(new ProbeNode("post"));
    var fanA = Add(new ProbeNode("fan-a"));
    var fanB = Add(new ProbeNode("fan-b"));
    var tail = Enumerable.Range(0, 30).Select(i => Add(new ProbeNode($"tail-{i:00}"))).ToArray();
    var terminal = Add(new ProbeNode("terminal"));

    ((ChaosRouter)router).SetRoutes(new Dictionary<object, IReadOnlyList<INodeComponent>>
    {
        ["left"] = new[] { left[0] },
        ["right"] = new[] { right[0] },
    });
    ((ChaosRedirectNode)right[5]).RedirectTarget = right[4];

    var chaosNodes = new HashSet<string>
    {
        "left-07", "left-19", "left-31", "right-09", "right-21", "right-38",
        "post", "tail-04", "tail-12", "tail-22",
    };
    var seenFailures = new ConcurrentDictionary<string, int>();
    foreach (var node in nodes)
    {
        node.AsyncHandler = async (context, ct) =>
        {
            var currentRun = runNumber();
            var delay = currentRun == 1 && node.Name == "tail-00" ? 3000 : random.Next(2, 12);
            await Task.Delay(delay, ct);
            var attempt = seenFailures.GetValueOrDefault(node.Name);
            if (currentRun == 1 && node.Name == "tail-29" && attempt < 3)
            {
                seenFailures[node.Name] = attempt + 1;
                throw new InvalidOperationException("deterministic terminal failure");
            }
            if (chaosNodes.Contains(node.Name) && random.NextDouble() < 0.10 && attempt < 1)
            {
                seenFailures[node.Name] = attempt + 1;
                throw new InvalidOperationException($"chaos at {node.Name}");
            }
            // 汇合点把整个到达集合继续往下游带，单输入则透传值。
            return context.Input.IsSingle ? context.Input.Value : context.Input;
        };
    }

    Wire(root, intake);
    Wire(intake, router);
    Wire(router, left[0]);
    Wire(router, right[0]);
    Chain(left, left[0], join);
    Chain(right, right[0], join);
    Wire(join, post);
    Wire(post, fanA);
    Wire(post, fanB);
    Wire(fanA, tail[0]);
    Wire(fanB, tail[0]);
    for (var i = 1; i < tail.Length; i++) Wire(tail[i - 1], tail[i]);
    Wire(tail[^1], terminal);

    return new Graph(root, nodes, edges);

    ProbeNode Add(ProbeNode node)
    {
        node.Parent = tree;
        nodes.Add(node);
        return node;
    }

    void Wire(ProbeNodeBase from, ProbeNodeBase to)
    {
        from.Output.Targets.Add(to.Input);
        to.Input.Sources.Add(from.Output);
        edges.Add((from.ToString() ?? "", to.ToString() ?? ""));
    }

    void Chain(IReadOnlyList<ProbeNode> chain, ProbeNode first, ProbeNode last)
    {
        for (var i = 1; i < chain.Count; i++) Wire(chain[i - 1], chain[i]);
        Wire(chain[^1], last);
        _ = first;
    }
}

sealed record Graph(ProbeNode Root, IReadOnlyList<ProbeNode> Nodes, IReadOnlyList<(string From, string To)> Edges);

sealed class ChaosRouter(string name) : ProbeNode(name)
{
    private IReadOnlyDictionary<object, IReadOnlyList<INodeComponent>> routeTable =
        new Dictionary<object, IReadOnlyList<INodeComponent>>();

    public void SetRoutes(IReadOnlyDictionary<object, IReadOnlyList<INodeComponent>> routes) => routeTable = routes;

    public override async Task<EngineSignalResult> HandleEngineSignalAsync(
        EngineSignalContext context, CancellationToken ct)
    {
        switch (context.Signal)
        {
            case ProvideRouterContextSignal:
                var table = new RouteTable();
                foreach (var entry in routeTable) table[entry.Key] = entry.Value;
                return EngineSignalResult.Ok(table);

            case CompileResolveRouteKeySignal:
            case RuntimeResolveRouteKeySignal:
                return EngineSignalResult.Ok(Random.Shared.Next(2) == 0 ? "left" : "right");

            default:
                return await base.HandleEngineSignalAsync(context, ct).ConfigureAwait(false);
        }
    }
}

sealed class ChaosRedirectNode(string name) : ProbeNode(name)
{
    public INodeComponent? RedirectTarget { get; set; }

    public override Task<EngineSignalResult> HandleEngineSignalAsync(
        EngineSignalContext context, CancellationToken ct)
        => context.Signal is ResolveRedirectSignal
            ? Task.FromResult(EngineSignalResult.Ok(RedirectTarget))
            : base.HandleEngineSignalAsync(context, ct);
}

sealed class ChaosRetryPolicy : INodeRetryPolicy
{
    public Task<TimeSpan?> NextRetryAsync(NodeFailure failure, CancellationToken cancellationToken)
        => Task.FromResult<TimeSpan?>(failure.RetryNumber <= 2 ? TimeSpan.FromMilliseconds(30 * failure.RetryNumber) : null);
}

sealed class ChaosCheckpointStore(FileCheckpointStore inner, SiteEventQueue queue) : IExecutionCheckpointStore
{
    private int saves;

    public async Task SaveAsync(ExecutionCheckpoint checkpoint, CancellationToken ct)
    {
        var n = Interlocked.Increment(ref saves);
        if (n % 7 == 0)
        {
            queue.Publish(new { kind = "checkpoint", ok = false, attempt = checkpoint.Attempt });
            throw new IOException("chaos checkpoint failure");
        }
        await inner.SaveAsync(checkpoint, ct);
        queue.Publish(new { kind = "checkpoint", ok = true, attempt = checkpoint.Attempt });
    }

    public Task<ExecutionCheckpoint?> LoadAsync(CancellationToken ct) => inner.LoadAsync(ct);
}

sealed class TraceCompensation(SiteEventQueue queue) : IExecutionCompensation
{
    public Task CompensateAsync(NodeCompensation compensation, CancellationToken cancellationToken)
    {
        queue.Publish(new
        {
            kind = "compensation",
            node = compensation.Node.ToString(),
            order = compensation.Order,
            output = compensation.Output,
        });
        return Task.CompletedTask;
    }
}

sealed class SiteConfigurator(SiteEventQueue queue) : IRuntimeContextConfigurator
{
    public void Configure(RuntimeContext context)
    {
        var bridge = new SiteBridge(context, queue);
        context.Observer = bridge;
        context.ErrorSink = bridge;
    }
}

sealed class SiteBridge(RuntimeContext context, SiteEventQueue queue) : IExecutionObserver, IExecutionErrorSink
{
    public Task OnObservedAsync(ExecutionObservation observation, CancellationToken cancellationToken)
    {
        queue.Publish(new
        {
            kind = observation.Kind.ToString(),
            runId = context.RunId,
            node = observation.Node?.ToString(),
            attempt = observation.Attempt,
            detail = observation.Detail,
            outcome = observation.Kind is ExecutionObservationKind.RunEnded ? context.Outcome.ToString() : null,
            elapsedMs = observation.Elapsed.TotalMilliseconds,
            at = DateTimeOffset.UtcNow,
        });
        return Task.CompletedTask;
    }

    public Task OnErrorAsync(ExecutionError error, CancellationToken cancellationToken)
    {
        queue.Publish(new
        {
            kind = "error",
            runId = context.RunId,
            node = error.Node?.ToString(),
            phase = error.Phase.ToString(),
            attempt = error.Attempt,
            order = error.Order,
            message = error.Message,
            errorType = error.Error?.GetType().Name,
            at = DateTimeOffset.UtcNow,
        });
        return Task.CompletedTask;
    }
}

sealed class SiteEventQueue : IDisposable
{
    private readonly Channel<object> events = Channel.CreateBounded<object>(new BoundedChannelOptions(4096)
    {
        FullMode = BoundedChannelFullMode.DropOldest,
        SingleReader = true,
        SingleWriter = false,
    });
    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(2) };
    private readonly Uri endpoint;
    private readonly CancellationTokenSource stop = new();
    private readonly Task pump;

    public SiteEventQueue(Uri endpoint)
    {
        this.endpoint = endpoint;
        pump = Task.Run(PumpAsync);
    }

    public void Publish(object value) => events.Writer.TryWrite(value);

    public async Task FlushAsync() => await Task.Delay(100);

    private async Task PumpAsync()
    {
        await foreach (var value in events.Reader.ReadAllAsync(stop.Token))
        {
            try
            {
                using var response = await http.PostAsJsonAsync(endpoint, value, stop.Token);
            }
            catch
            {
                // The workflow keeps running when the dashboard is absent.
            }
        }
    }

    public void Dispose()
    {
        events.Writer.TryComplete();
        stop.Cancel();
        try { pump.GetAwaiter().GetResult(); } catch { }
        http.Dispose();
        stop.Dispose();
    }
}

sealed class SiteHost : IDisposable
{
    public Process? Process { get; private set; }
    public bool OwnsProcess => Process is not null;
    public AppBrowser? Browser { get; private set; }

    public static async Task<SiteHost> StartAsync(CancellationTokenSource stop, bool openBrowser, bool appWindow = false)
    {
        var host = new SiteHost();
        using var probe = new HttpClient { Timeout = TimeSpan.FromMilliseconds(500) };
        if (await IsUpAsync(probe))
        {
            Console.WriteLine("observed site already running: http://127.0.0.1:5174/");
            if (openBrowser) host.Browser = AppBrowser.Open("http://127.0.0.1:5174/", appWindow);
            return host;
        }

        var siteDir = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "site");
        siteDir = Path.GetFullPath(siteDir);
        if (!Directory.Exists(siteDir))
        {
            Console.WriteLine($"site directory not found: {siteDir}");
            return host;
        }
        var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? "cmd.exe" : "npm")
        {
            WorkingDirectory = siteDir,
            Arguments = OperatingSystem.IsWindows() ? "/c npm run dev" : "run dev",
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        host.Process = Process.Start(start)!;
        Console.WriteLine($"starting site: {siteDir}");
        for (var i = 0; i < 60; i++)
        {
            if (host.Process.HasExited) break;
            if (await IsUpAsync(probe))
            {
                Console.WriteLine("site ready: http://127.0.0.1:5174/");
                if (openBrowser) host.Browser = AppBrowser.Open("http://127.0.0.1:5174/", appWindow);
                return host;
            }
            await Task.Delay(250);
        }
        Console.WriteLine("site did not become ready; continuing without dashboard");
        host.Process.Kill(entireProcessTree: true);
        host.Process = null;
        stop.Cancel();
        return host;
    }

    private static async Task<bool> IsUpAsync(HttpClient client)
    {
        try { return (await client.GetAsync("http://127.0.0.1:5174/")).IsSuccessStatusCode; }
        catch { return false; }
    }

    public void Dispose()
    {
        Browser?.Dispose();
        Browser = null;
        if (Process is { HasExited: false })
        {
            try { Process.Kill(entireProcessTree: true); } catch { }
            Process.WaitForExit(2000);
        }
        Process?.Dispose();
        Process = null;
    }
}

sealed class AppBrowser : IDisposable
{
    private readonly Process? process;
    private readonly string? profile;

    private AppBrowser(Process? process, string? profile)
    {
        this.process = process;
        this.profile = profile;
    }

    public static AppBrowser Open(string url, bool appWindow)
    {
        var executable = appWindow ? FindAppBrowser() : null;
        if (executable is not null)
        {
            var profile = CreateProfile();
            if (profile is not null)
            {
                try
                {
                    var process = Process.Start(new ProcessStartInfo(executable)
                    {
                        Arguments = $"--app={url} --user-data-dir=\"{profile}\" --no-first-run --no-default-browser-check",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                    });
                    if (process is not null)
                    {
                        if (process.WaitForExit(700))
                        {
                            Console.WriteLine("app-mode browser exited immediately; falling back to default browser");
                            try { process.Dispose(); } catch { }
                            try { Directory.Delete(profile, true); } catch { }
                        }
                        else
                        {
                            Console.WriteLine($"browser app-mode: pid={process.Id}, profile={profile}");
                            return new AppBrowser(process, profile);
                        }
                    }
                }
                catch (Exception error)
                {
                    Console.WriteLine($"app-mode browser failed: {error.GetType().Name}: {error.Message}");
                    try { Directory.Delete(profile, true); } catch { }
                }
            }
        }

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            Console.WriteLine("browser fallback: default browser (cannot be closed by this demo)");
        }
        catch
        {
            Console.WriteLine("no browser available");
        }
        return new AppBrowser(null, null);
    }

    private static string? CreateProfile()
    {
        var roots = new[]
        {
            Path.Combine(Path.GetTempPath(), "veloxdev-chaos"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VeloxDev", "ChaosObservatory"),
            Path.Combine(AppContext.BaseDirectory, ".chaos-browser"),
        };
        foreach (var root in roots)
        {
            var candidate = Path.Combine(root, "browser-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(candidate);
                return candidate;
            }
            catch
            {
                // Try the next writable local location.
            }
        }
        return null;
    }

    private static string? FindAppBrowser()
    {
        var roots = new[]
        {
            @"C:\Program Files (x86)",
            @"C:\Program Files",
            Environment.GetEnvironmentVariable("ProgramFiles(x86)"),
            Environment.GetEnvironmentVariable("ProgramFiles"),
            Environment.GetEnvironmentVariable("LocalAppData"),
        };
        var relative = new[]
        {
            @"Microsoft\Edge\Application\msedge.exe",
            @"Google\Chrome\Application\chrome.exe",
        };
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            foreach (var tail in relative)
            {
                var candidate = Path.Combine(root, tail);
                if (File.Exists(candidate)) return candidate;
            }
        }
        return null;
    }

    public void Dispose()
    {
        if (process is { HasExited: false })
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            try { process.WaitForExit(3000); } catch { }
        }
        process?.Dispose();
        if (profile is not null)
        {
            for (var attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    Directory.Delete(profile, true);
                    var parent = Path.GetDirectoryName(profile);
                    if (parent is not null && Directory.Exists(parent) &&
                        Directory.GetFileSystemEntries(parent).Length == 0)
                        Directory.Delete(parent, false);
                    break;
                }
                catch { Thread.Sleep(200); }
            }
        }
    }
}
