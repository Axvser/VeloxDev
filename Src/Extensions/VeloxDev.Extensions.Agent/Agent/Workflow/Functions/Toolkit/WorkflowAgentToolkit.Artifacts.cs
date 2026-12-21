using Microsoft.Extensions.AI;
using System;
using System.ComponentModel;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI.Workflow;
using VeloxDev.Serialization;

namespace VeloxDev.AI.Workflow.Functions;

public sealed partial class WorkflowAgentToolkit : IDisposable
{
    // ────────────────────────── Artifacts ──────────────────────────

    [Description("Writes a text artifact through the host-configured artifact sink. The path is relative to the host boundary; overwrite=false refuses to replace an existing file. Returns the written location and byte count.")]
    private async Task<string> SaveArtifact(
        [Description("Relative artifact path, e.g. 'reports/report.csv'.")] string path,
        [Description("UTF-8 text content of the artifact.")] string content,
        [Description("Replace an existing artifact. Default false.")] bool overwrite = false,
        CancellationToken cancellationToken = default)
    {
        if (_scope.EffectiveArtifactSink is not { } sink)
            return Error("Artifact output is not configured by the host.");

        try
        {
            var location = await sink.WriteAsync(path, content ?? string.Empty, overwrite, cancellationToken)
                .ConfigureAwait(false);
            return new VeloxJsonObject
            {
                ["status"] = "ok",
                ["path"] = location,
                ["bytes"] = Encoding.UTF8.GetByteCount(content ?? string.Empty),
                ["overwritten"] = overwrite,
            }.ToJson();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Error($"Artifact could not be saved: {ex.Message}");
        }
    }
}
