using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Demo.ViewModels;
using Demo.ViewModels.Workflow.Helper;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Test.Examples;

/// <summary>
/// The demo's Python node writes <c>LastStatus</c> / <c>LastRun</c> / <c>LastOutput</c>, which are bound to the UI.
/// The engine may drive the node body on a pool continuation, so the helper must run the whole body on the context
/// it was installed on rather than only moving individual property writes.
/// </summary>
[TestClass]
public sealed class PythonHelperUiDispatchTests
{
    [TestMethod]
    public async Task APoolDrivenBody_RunsOnTheContextTheNodeWasInstalledOn()
    {
        var context = new RecordingSynchronizationContext();
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(context);
            context.Run();
        }) { IsBackground = true };
        thread.Start();

        var node = new PythonScriptNodeViewModel
        {
            Title = "Probe",
            Script = "noop",
            PythonExecutable = "python3.11",   // the stub ignores it; this skips the interpreter probe
        };
        var helper = new RecordingPythonHelper();

        var installed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        context.Post(_ =>
        {
            helper.Install(node);
            installed.SetResult();
        }, null);
        await installed.Task;

        // The pool thread is the engine's continuation, not the UI: the helper has to move the body back.
        var result = await Task.Run(() => helper.ReceiveAsync(new RuntimeContext(), CancellationToken.None));

        Assert.IsTrue(helper.RanOnHost, "the node body ran off the context the node was installed on");
        Assert.AreEqual("Completed", node.LastStatus);
        Assert.IsNotNull(result);

        context.Complete();
        thread.Join(TimeSpan.FromSeconds(5));
    }

    /// <summary>
    /// The node's default executable is bare <c>python</c>, which may be a WindowsApps alias that cannot start.
    /// The helper must find one that answers, and the real process path must still come back through the context.
    /// </summary>
    [TestMethod]
    public async Task TheRealHelper_FindsAnInterpreterThatStarts_AndFinishes()
    {
        if (!PythonAvailable()) Assert.Inconclusive("No working Python interpreter on this machine.");

        var context = new RecordingSynchronizationContext();
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(context);
            context.Run();
        }) { IsBackground = true };
        thread.Start();

        var node = new PythonScriptNodeViewModel
        {
            Title = "Probe",
            Script = "import json, sys\njson.dump({'ok': True}, open(sys.argv[2], 'w'))\n",
        };
        var helper = new PythonHelper();

        var installed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        context.Post(_ =>
        {
            helper.Install(node);
            installed.SetResult();
        }, null);
        await installed.Task;

        var runtime = new RuntimeContext
        {
            Input = NodeInput.Single(new InputArrival(value: new Dictionary<string, object?>())),
        };
        var result = await Task.Run(() => helper.ReceiveAsync(runtime, CancellationToken.None));

        Assert.AreEqual("Completed", node.LastStatus);
        StringAssert.Contains(node.LastOutput, "ok");
        Assert.IsNotNull(result);

        context.Complete();
        thread.Join(TimeSpan.FromSeconds(5));
    }

    private static bool PythonAvailable()
    {
        foreach (var executable in new[] { "python3.11", "python3", "python" })
        {
            try
            {
                using var probe = Process.Start(new ProcessStartInfo(executable, "--version")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                });
                if (probe is not null && probe.WaitForExit(5000) && probe.ExitCode == 0) return true;
            }
            catch
            {
                // Try the next candidate.
            }
        }

        return false;
    }

    private sealed class RecordingPythonHelper : PythonHelper
    {
        public bool RanOnHost { get; private set; }

        protected override Task<string> InvokePythonAsync(
            string script, object? payload, string pythonExe, CancellationToken ct)
        {
            RanOnHost = SynchronizationContext.Current is RecordingSynchronizationContext;
            return Task.FromResult("""{"ok":true}""");
        }
    }

    private sealed class RecordingSynchronizationContext : SynchronizationContext
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();

        public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));

        public override void Send(SendOrPostCallback d, object? state)
            => throw new InvalidOperationException("blocking Send is not used by the demo");

        public void Run()
        {
            foreach (var (callback, state) in _queue.GetConsumingEnumerable())
                callback(state);
        }

        public void Complete() => _queue.CompleteAdding();
    }
}
