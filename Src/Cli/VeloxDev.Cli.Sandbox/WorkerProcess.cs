using System.Diagnostics;

namespace VeloxDev.Cli.Sandbox;

/// <summary>A worker process plus the backend-specific resource owner.</summary>
internal sealed class WorkerSandboxProcess : IWorkerSandboxProcess
{
    private readonly Func<ValueTask>? _cleanup;

    public WorkerSandboxProcess(
        Process process,
        SandboxKind kind,
        int controlPort,
        string description,
        Func<ValueTask>? cleanup = null)
    {
        Process = process;
        Kind = kind;
        ControlPort = controlPort;
        Description = description;
        _cleanup = cleanup;
    }

    public Process Process { get; }

    public SandboxKind Kind { get; }

    public int ControlPort { get; }

    public string Description { get; }

    public async ValueTask DisposeAsync()
    {
        // Kill the tree first: a cgroup cannot be removed or a container avoided until its processes are gone.
        try
        {
            if (!Process.HasExited)
            {
                Process.Kill(entireProcessTree: true);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await Process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { /* process tree kill is best effort */ }
            }
        }
        catch { /* already gone */ }

        if (_cleanup is not null)
        {
            try { await _cleanup().ConfigureAwait(false); }
            catch { /* best effort */ }
        }

        Process.Dispose();
    }
}

internal static class WorkerProcessStarter
{
    public static Process Start(WorkerStartRequest request, IReadOnlyList<string>? arguments = null)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = request.ExecutablePath,
            WorkingDirectory = request.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        foreach (var argument in arguments ?? request.Arguments)
            startInfo.ArgumentList.Add(argument);

        foreach (var pair in request.Environment)
        {
            if (pair.Value is null) continue;
            startInfo.Environment[pair.Key] = pair.Value;
        }

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        process.Start();
        return process;
    }
}
