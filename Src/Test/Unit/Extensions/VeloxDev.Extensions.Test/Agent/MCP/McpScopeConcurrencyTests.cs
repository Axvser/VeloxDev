using Microsoft.Extensions.AI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Workflow;

namespace VeloxDev.Extensions.Test.Agent.MCP;

/// <summary>
/// The two places where an asynchronous MCP update can outlive the state it was meant to describe: two
/// loads racing for one server name, and a switch whose UI mirror cannot be posted.
/// </summary>
[TestClass]
public class McpScopeConcurrencyTests
{
    private static McpServerConfiguration Config(string name, string argument) => new()
    {
        Name = name,
        RunMode = McpServerRunMode.Npx,
        Package = "fake-server",
        Arguments = [argument],
    };

    /// <summary>
    /// Two loads of the same server name both connect before either inserts. Only one host can own the
    /// name; the other connection would be dropped with its client and child process still alive.
    /// </summary>
    [TestMethod]
    public async Task TwoConcurrentLoadsOfOneName_ReleaseTheLosingConnectionOnce()
    {
        var connector = new HeldConnector();
        await using var scope = new McpScope { ConnectOverride = connector.ConnectAsync };
        // 两个并发 AddAsync 会同时写状态列表；显式装一个串行 UI 上下文，与真实宿主把状态更新封送到
        // UI 线程的行为一致，避免测试撞上 ObservableCollection 的无锁并发写。
        scope.SetSynchronizationContext(new SerializingContext());

        var first = Task.Run(() => scope.AddAsync(Config("duplicate", "held")));
        var second = Task.Run(() => scope.AddAsync(Config("duplicate", "held")));

        Assert.IsTrue(connector.WaitUntilAttempts(2),
            "both loads must be inside the connector before either inserts");
        connector.Release();

        await Task.WhenAll(first, second);

        Assert.AreEqual(1, connector.Clients.Count(c => c.Disposals == 0),
            "the connection that lost the name must be released exactly once");
    }

    /// <summary>
    /// A shutdown dispatcher makes the posted status mirror throw. The switch must still take effect and
    /// advance the version — otherwise a prompt provider keeps serving the tools the host just disabled.
    /// </summary>
    [TestMethod]
    public void DisablingAServerOnAShutdownDispatcher_AdvancesVersionAndDropsTheTool()
    {
        var scope = new McpScope();
        scope.SeedLoadedTools("seeded", [AIFunctionFactory.Create(() => "ok", "seeded_tool")]);
        scope.SetSynchronizationContext(new ThrowingContext());

        var before = scope.Version;
        Assert.IsTrue(scope.SetServerEnabled("seeded", false), "the switch itself must not throw");

        Assert.AreNotEqual(before, scope.Version, "a cache keyed on the version must see the switch");
        Assert.IsFalse(new McpAgentContextProvider(scope).BuildContext()
            .Tools!.OfType<AIFunction>().Any(t => t.Name == "seeded_tool"));
    }

    // 调度器已关闭的上下文：每次投递都抛。
    private sealed class ThrowingContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
            => throw new InvalidOperationException("the dispatcher is shut down");
    }

    // 串行执行投递的上下文：模拟 UI 线程，支持并发调用来回投递而不竞争状态集合。
    private sealed class SerializingContext : SynchronizationContext
    {
        private readonly object _gate = new();

        public override void Post(SendOrPostCallback d, object? state)
        {
            lock (_gate)
            {
                var previous = Current;
                SetSynchronizationContext(this);
                try { d(state); }
                finally { SetSynchronizationContext(previous); }
            }
        }
    }

    // 记录自己被释放了多少次。
    private sealed class RecordingClient : IAsyncDisposable
    {
        private int _disposals;

        internal int Disposals => Volatile.Read(ref _disposals);

        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref _disposals);
            return ValueTask.CompletedTask;
        }
    }

    // 每次连接都挂起到 Release，好让两个加载故意重叠。
    private sealed class HeldConnector
    {
        private readonly object _sync = new();
        private readonly List<RecordingClient> _clients = [];
        private readonly TaskCompletionSource<object?> _release =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim _twoAttempts = new(false);
        private int _attempts;

        internal IReadOnlyList<RecordingClient> Clients { get { lock (_sync) return [.. _clients]; } }

        internal bool WaitUntilAttempts(int count)
            => _twoAttempts.Wait(TimeSpan.FromSeconds(10)) && Volatile.Read(ref _attempts) >= count;

        internal void Release() => _release.TrySetResult(null);

        internal async Task<McpConnection> ConnectAsync(
            McpServerConfiguration config, string mcpRoot, CancellationToken ct)
        {
            if (Interlocked.Increment(ref _attempts) >= 2) _twoAttempts.Set();
            await _release.Task.WaitAsync(ct).ConfigureAwait(false);

            var client = new RecordingClient();
            lock (_sync) _clients.Add(client);

            var tools = new[] { (AIFunction)AIFunctionFactory.Create((string? path) => path ?? "ok", "read_file") };
            return new McpConnection(client, tools);
        }
    }
}
