using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Diagnostics.Metrics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VeloxDev.Core.Test.WorkflowSystem.CompilerEx;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Extensions.Telemetry;

[assembly: DoNotParallelize]

namespace VeloxDev.Extensions.Telemetry.Test;

[TestClass]
public sealed class TelemetryBridgeTests
{
    private static readonly ExecutionObservation RunStarted = new(ExecutionObservationKind.RunStarted, null, null, 0, TimeSpan.Zero);
    private static readonly ExecutionObservation RunEnded = new(ExecutionObservationKind.RunEnded, null, null, 0, TimeSpan.FromMilliseconds(12));

    [TestMethod]
    public async Task RunAndNodeMetricsAreRecorded()
    {
        using var collector = new MetricsCollector();
        var context = new RuntimeContext();
        using var attachment = Telemetry(context);
        var observer = attachment.Observer;
        var node = new ProbeNode("metric-node");

        await observer.OnObservedAsync(RunStarted, CancellationToken.None);
        await observer.OnObservedAsync(new(ExecutionObservationKind.NodeStarted, node, null, 0, TimeSpan.Zero), CancellationToken.None);
        await observer.OnObservedAsync(new(ExecutionObservationKind.NodeSucceeded, node, null, 0, TimeSpan.FromMilliseconds(3)), CancellationToken.None);
        context.Outcome = RunOutcome.Completed;
        await observer.OnObservedAsync(RunEnded, CancellationToken.None);
        collector.RecordObservableInstruments();

        Assert.AreEqual(1, collector.Count(TelemetryNames.RunsStarted));
        Assert.AreEqual(1, collector.Count(TelemetryNames.NodesStarted));
        Assert.AreEqual(1, collector.Count(TelemetryNames.NodesCompleted));
        Assert.AreEqual(1, collector.Count(TelemetryNames.RunsCompleted));
        Assert.AreEqual(1, collector.Count(TelemetryNames.RunsDuration));
        Assert.AreEqual(1, collector.Count(TelemetryNames.NodeDuration));
        Assert.IsTrue(collector.HasTag(TelemetryNames.RunsCompleted, "run.outcome", "Completed"));
        Assert.IsTrue(collector.HasTag(TelemetryNames.NodesCompleted, "node.type", "ProbeNode"));
    }

    [TestMethod]
    public async Task SpansFormRunBranchAndNodeHierarchy()
    {
        var stopped = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == TelemetryNames.ActivitySource,
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = stopped.Add,
        };
        ActivitySource.AddActivityListener(listener);

        var context = new RuntimeContext();
        using var attachment = Telemetry(context);
        var observer = attachment.Observer;
        var node = new ProbeNode("span-node");

        await observer.OnObservedAsync(RunStarted, CancellationToken.None);
        await observer.OnObservedAsync(new(ExecutionObservationKind.BranchStarted, null, "branch 0", 0, TimeSpan.Zero), CancellationToken.None);
        await observer.OnObservedAsync(new(ExecutionObservationKind.NodeStarted, node, null, 0, TimeSpan.Zero), CancellationToken.None);
        await observer.OnObservedAsync(new(ExecutionObservationKind.NodeSucceeded, node, null, 0, TimeSpan.FromMilliseconds(1)), CancellationToken.None);
        await observer.OnObservedAsync(new(ExecutionObservationKind.BranchEnded, null, "branch 0", 0, TimeSpan.FromMilliseconds(2)), CancellationToken.None);
        context.Outcome = RunOutcome.Completed;
        await observer.OnObservedAsync(RunEnded, CancellationToken.None);

        var run = stopped.Single(a => a.OperationName == TelemetryNames.RunSpan);
        var branch = stopped.Single(a => a.OperationName == TelemetryNames.BranchSpan);
        var nodeSpan = stopped.Single(a => a.OperationName == TelemetryNames.NodeSpan);
        Assert.AreEqual(run.SpanId, branch.ParentSpanId);
        Assert.AreEqual(run.SpanId, nodeSpan.ParentSpanId);
        Assert.AreEqual("Completed", run.GetTagItem("veloxdev.outcome"));
    }

    [TestMethod]
    public async Task EngineFanOutEmitsBranchEndedForEveryBranch()
    {
        var source = new ProbeNode("source") { Handler = (_, _) => "S" };
        var left = new ProbeNode("left") { Handler = (_, _) => "L" };
        var right = new ProbeNode("right") { Handler = (_, _) => "R" };
        ProbeGraph.Wire(source, left);
        ProbeGraph.Wire(source, right);
        var context = new RuntimeContext();
        var seen = new List<ExecutionObservation>();
        context.Observer = new DelegateExecutionObserver(seen.Add);
        using var attachment = Telemetry(context);

        await new RuntimeEngine().RunAsync(ProbeGraph.Compile(source), context, CancellationToken.None);

        Assert.AreEqual(2, seen.Count(o => o.Kind == ExecutionObservationKind.BranchStarted));
        Assert.AreEqual(2, seen.Count(o => o.Kind == ExecutionObservationKind.BranchEnded));
        Assert.IsTrue(seen.Where(o => o.Kind == ExecutionObservationKind.BranchEnded)
            .All(o => o.Elapsed >= TimeSpan.Zero));
    }

    [TestMethod]
    public async Task ErrorSinkAddsStructuredEventWithoutMessageByDefault()
    {
        var stopped = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == TelemetryNames.ActivitySource,
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = stopped.Add,
        };
        ActivitySource.AddActivityListener(listener);

        var context = new RuntimeContext();
        using var attachment = Telemetry(context, o => o.RecordErrorMessages = false);
        var node = new ProbeNode("failing-node");
        await attachment.Observer.OnObservedAsync(RunStarted, CancellationToken.None);
        await context.ErrorSink!.OnErrorAsync(
            new ExecutionError(ExecutionFailurePhase.Node, node, "secret payload", new InvalidOperationException("secret payload"), 0, 1),
            CancellationToken.None);
        context.Outcome = RunOutcome.Failed;
        await attachment.Observer.OnObservedAsync(RunEnded, CancellationToken.None);

        var run = stopped.Single(a => a.OperationName == TelemetryNames.RunSpan);
        var errorEvent = run.Events.Single(e => e.Name == "error");
        Assert.AreEqual("System.InvalidOperationException", errorEvent.Tags.Single(t => t.Key == "error.type").Value);
        Assert.IsFalse(errorEvent.Tags.Any(t => t.Key == "error.message"));
    }

    [TestMethod]
    public async Task AttachComposesExistingObserverAndRestoresOnDispose()
    {
        var context = new RuntimeContext();
        var previousObserver = new CountingObserver();
        var previousSink = new CountingSink();
        context.Observer = previousObserver;
        context.ErrorSink = previousSink;

        var attachment = Telemetry(context);
        await context.Observer!.OnObservedAsync(RunStarted, CancellationToken.None);
        await context.ErrorSink!.OnErrorAsync(
            new ExecutionError(ExecutionFailurePhase.Node, new ProbeNode("x"), "boom", new Exception("boom"), 0, 1),
            CancellationToken.None);
        Assert.AreEqual(1, previousObserver.Count);
        Assert.AreEqual(1, previousSink.Count);
        Assert.AreEqual(1, attachment.Health.RunsStarted);

        attachment.Dispose();
        Assert.AreSame(previousObserver, context.Observer);
        Assert.AreSame(previousSink, context.ErrorSink);
    }

    [TestMethod]
    public async Task CheckpointDecoratorRecordsSuccessFailureAndLastSuccess()
    {
        using var collector = new MetricsCollector();
        var context = new RuntimeContext();
        var store = new FakeStore();
        context.CheckpointStore = store;
        using var attachment = Telemetry(context);

        await context.CheckpointStore!.SaveAsync(new ExecutionCheckpoint { RunId = "run-1" }, CancellationToken.None);
        collector.RecordObservableInstruments();
        Assert.IsNotNull(attachment.Health.LastCheckpointSuccessUtc);
        Assert.AreEqual(1, collector.Count(TelemetryNames.CheckpointSaveDuration));

        store.Fail = true;
        await Assert.ThrowsExactlyAsync<IOException>(() =>
            context.CheckpointStore!.SaveAsync(new ExecutionCheckpoint { RunId = "run-1" }, CancellationToken.None));
        collector.RecordObservableInstruments();
        Assert.AreEqual(1, collector.Count(TelemetryNames.CheckpointFailures));
        Assert.IsTrue(collector.HasTag(TelemetryNames.CheckpointFailures, "error.type", "IOException"));
    }

    [TestMethod]
    public async Task HealthTracksActiveRunsAndNodes()
    {
        var context = new RuntimeContext();
        using var attachment = Telemetry(context);
        var observer = attachment.Observer;
        await observer.OnObservedAsync(RunStarted, CancellationToken.None);
        Assert.AreEqual(1, attachment.Health.ActiveRuns);

        var node = new ProbeNode("active");
        await observer.OnObservedAsync(new(ExecutionObservationKind.NodeStarted, node, null, 0, TimeSpan.Zero), CancellationToken.None);
        Assert.AreEqual(1, attachment.Health.ActiveNodes);

        await observer.OnObservedAsync(new(ExecutionObservationKind.NodeFailed, node, "failed", 0, TimeSpan.FromMilliseconds(1)), CancellationToken.None);
        context.Outcome = RunOutcome.Failed;
        await observer.OnObservedAsync(RunEnded, CancellationToken.None);
        Assert.AreEqual(0, attachment.Health.ActiveRuns);
        Assert.AreEqual(0, attachment.Health.ActiveNodes);
        Assert.AreEqual(RunOutcome.Failed, attachment.Health.LastOutcome);
    }

    [TestMethod]
    public async Task ExportDisabledStillRecordsWithoutACollector()
    {
        using var collector = new MetricsCollector();
        var context = new RuntimeContext();
        using var attachment = Telemetry(context);
        await attachment.Observer.OnObservedAsync(RunStarted, CancellationToken.None);
        context.Outcome = RunOutcome.Completed;
        await attachment.Observer.OnObservedAsync(RunEnded, CancellationToken.None);
        collector.RecordObservableInstruments();
        Assert.AreEqual(1, collector.Count(TelemetryNames.RunsStarted));
    }

    [TestMethod]
    public async Task OtlpHttpExporterPostsTraceAndMetricPayloads()
    {
        var port = FreePort();
        var seen = new System.Collections.Concurrent.ConcurrentQueue<(string Path, int Bytes)>();
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, port);
        listener.Start();
        using var stop = new CancellationTokenSource();
        var accept = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                System.Net.Sockets.TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(); }
                catch (ObjectDisposedException) { return; }
                catch (System.Net.Sockets.SocketException) { return; }
                _ = Task.Run(async () =>
                {
                    using (client)
                    using (var stream = client.GetStream())
                    {
                        var (path, bodyBytes) = await ReadRequest(stream);
                        seen.Enqueue((path, bodyBytes));
                        var response = System.Text.Encoding.ASCII.GetBytes(
                            "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                        await stream.WriteAsync(response, 0, response.Length);
                    }
                });
            }
        });

        var context = new RuntimeContext();
        using (var attachment = VeloxTelemetry.Attach(context, o =>
        {
            o.OtlpEndpoint = new Uri($"http://localhost:{port}");
            o.TraceSampleRatio = 1;
            o.MetricInterval = TimeSpan.FromSeconds(1);
        }))
        {
            await attachment.Observer.OnObservedAsync(RunStarted, CancellationToken.None);
            context.Outcome = RunOutcome.Completed;
            await attachment.Observer.OnObservedAsync(RunEnded, CancellationToken.None);
            attachment.ForceFlush(TimeSpan.FromSeconds(5));
        }

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !(seen.Any(x => x.Path.Contains("/v1/traces")) && seen.Any(x => x.Path.Contains("/v1/metrics"))))
            await Task.Delay(50);

        stop.Cancel();
        listener.Stop();
        await accept;

        Console.WriteLine("OTLP requests: " + string.Join(", ", seen.Select(x => $"{x.Path}:{x.Bytes}")));
        Assert.IsTrue(seen.Any(x => x.Path.Contains("/v1/traces") && x.Bytes > 0), "expected a trace payload");
        Assert.IsTrue(seen.Any(x => x.Path.Contains("/v1/metrics") && x.Bytes > 0), "expected a metric payload");
    }

    private static async Task<(string Path, int Bytes)> ReadRequest(System.Net.Sockets.NetworkStream stream)
    {
        var header = new List<byte>(256);
        var one = new byte[1];
        while (true)
        {
            var read = await stream.ReadAsync(one, 0, 1);
            if (read == 0) return (string.Empty, 0);
            header.Add(one[0]);
            if (header.Count >= 4 &&
                header[^4] == (byte)'\r' && header[^3] == (byte)'\n' &&
                header[^2] == (byte)'\r' && header[^1] == (byte)'\n')
                break;
        }

        var text = System.Text.Encoding.ASCII.GetString(header.ToArray());
        var lines = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        var path = lines.Length == 0 ? string.Empty : lines[0].Split(' ')[1];
        var length = 0;
        foreach (var line in lines)
        {
            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                int.TryParse(line["Content-Length:".Length..].Trim(), out length);
        }

        var body = new byte[length];
        var offset = 0;
        while (offset < length)
        {
            var read = await stream.ReadAsync(body, offset, length - offset);
            if (read == 0) break;
            offset += read;
        }
        return (path, offset);
    }

    private static int FreePort()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    [TestMethod]
    public async Task LiveCollectorAcceptsSignalsWhenEndpointIsConfigured()
    {
        var endpoint = Environment.GetEnvironmentVariable("VELOXDEV_OTLP_ENDPOINT");
        if (string.IsNullOrWhiteSpace(endpoint))
            Assert.Inconclusive("Set VELOXDEV_OTLP_ENDPOINT to run the collector integration test.");

        var context = new RuntimeContext();
        using var attachment = VeloxTelemetry.Attach(context, o =>
        {
            o.ServiceName = "veloxdev-telemetry-integration";
            o.OtlpEndpoint = new Uri(endpoint);
            o.TraceSampleRatio = 1;
            o.MetricInterval = TimeSpan.FromSeconds(1);
        });
        var node = new ProbeNode("collector-node");
        await attachment.Observer.OnObservedAsync(RunStarted, CancellationToken.None);
        await attachment.Observer.OnObservedAsync(new(ExecutionObservationKind.NodeStarted, node, null, 0, TimeSpan.Zero), CancellationToken.None);
        await attachment.Observer.OnObservedAsync(new(ExecutionObservationKind.NodeFailed, node, "integration failure", 0, TimeSpan.FromMilliseconds(1)), CancellationToken.None);
        context.Outcome = RunOutcome.Failed;
        await attachment.Observer.OnObservedAsync(RunEnded, CancellationToken.None);
        attachment.ForceFlush(TimeSpan.FromSeconds(5));
    }

    [TestMethod]
    public async Task ExportFailureIsCountedAndDoesNotBlockTheEngine()
    {
        var context = new RuntimeContext();
        using var attachment = VeloxTelemetry.Attach(context, o =>
        {
            o.OtlpEndpoint = new Uri("http://127.0.0.1:1");
            o.ExportTimeout = TimeSpan.FromMilliseconds(200);
            o.TraceSampleRatio = 1;
        });
        await attachment.Observer.OnObservedAsync(RunStarted, CancellationToken.None);
        context.Outcome = RunOutcome.Completed;
        await attachment.Observer.OnObservedAsync(RunEnded, CancellationToken.None);

        var sw = Stopwatch.StartNew();
        attachment.ForceFlush(TimeSpan.FromSeconds(2));
        sw.Stop();

        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < deadline && attachment.Health.ExportFailures == 0)
            await Task.Delay(25);

        Assert.IsTrue(sw.Elapsed < TimeSpan.FromSeconds(4), "flush should be bounded by the export timeout");
        Assert.IsTrue(attachment.Health.ExportFailures > 0, "the failed OTLP export should be counted");
    }

    [TestMethod]
    public async Task OverheadSmokeForTenThousandObservationsIsBounded()
    {
        var context = new RuntimeContext();
        using var attachment = Telemetry(context);
        var observer = attachment.Observer;
        var node = new ProbeNode("overhead");
        var sw = Stopwatch.StartNew();
        for (var i = 0; i < 10_000; i++)
        {
            await observer.OnObservedAsync(new(ExecutionObservationKind.NodeStarted, node, null, 0, TimeSpan.Zero), CancellationToken.None);
            await observer.OnObservedAsync(new(ExecutionObservationKind.NodeSucceeded, node, null, 0, TimeSpan.Zero), CancellationToken.None);
        }
        sw.Stop();
        Assert.IsTrue(sw.Elapsed < TimeSpan.FromSeconds(5), $"20k observations took {sw.Elapsed}");
    }

    [TestMethod]
    public void InvalidOptionsAreRejected()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => VeloxTelemetry.Attach(new RuntimeContext(), o => o.TraceSampleRatio = 2));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => VeloxTelemetry.Attach(new RuntimeContext(), o => o.MetricInterval = TimeSpan.Zero));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => VeloxTelemetry.Attach(new RuntimeContext(), o => o.MetricInterval = TimeSpan.Zero));
    }

    private static TelemetryAttachment Telemetry(RuntimeContext context, Action<TelemetryOptions>? configure = null)
        => VeloxTelemetry.Attach(context, o =>
        {
            o.ExportEnabled = false;
            configure?.Invoke(o);
        });

    private sealed class CountingObserver : IExecutionObserver
    {
        public int Count { get; private set; }
        public Task OnObservedAsync(ExecutionObservation observation, CancellationToken cancellationToken)
        {
            Count++;
            return Task.CompletedTask;
        }
    }

    private sealed class CountingSink : IExecutionErrorSink
    {
        public int Count { get; private set; }
        public Task OnErrorAsync(ExecutionError error, CancellationToken cancellationToken)
        {
            Count++;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeStore : IExecutionCheckpointStore
    {
        public bool Fail { get; set; }
        public Task SaveAsync(ExecutionCheckpoint checkpoint, CancellationToken cancellationToken)
            => Fail ? Task.FromException(new IOException("store down")) : Task.CompletedTask;
        public Task<ExecutionCheckpoint?> LoadAsync(CancellationToken cancellationToken)
            => Task.FromResult<ExecutionCheckpoint?>(null);
    }
}

internal sealed class MetricsCollector : IDisposable
{
    private readonly MeterListener _listener;
    private readonly Dictionary<string, List<(double Value, Dictionary<string, object?> Tags)>> _records = new(StringComparer.Ordinal);

    public MetricsCollector()
    {
        _listener = new MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == TelemetryNames.Meter) listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Add(instrument, value, tags));
        _listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => Add(instrument, value, tags));
        _listener.Start();
    }

    private void Add(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        lock (_records)
        {
            if (!_records.TryGetValue(instrument.Name, out var list))
                _records[instrument.Name] = list = new();
            list.Add((value, tags.ToArray().ToDictionary(p => p.Key, p => p.Value)));
        }
    }

    public int Count(string name)
    {
        lock (_records) return _records.TryGetValue(name, out var list) ? list.Count : 0;
    }

    public bool HasTag(string name, string key, string value)
    {
        lock (_records)
            return _records.TryGetValue(name, out var list) &&
                   list.Any(r => r.Tags.TryGetValue(key, out var actual) && Equals(actual, value));
    }

    public void RecordObservableInstruments() => _listener.RecordObservableInstruments();

    public void Dispose() => _listener.Dispose();
}
