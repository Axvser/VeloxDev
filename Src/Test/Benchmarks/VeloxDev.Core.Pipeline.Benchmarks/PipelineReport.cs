using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace VeloxDev.Core.Pipeline.Benchmarks;

/// <summary>Writes the console/Markdown table and the raw JSON beside the benchmark assembly.</summary>
internal static class PipelineReport
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    internal static PipelineReportResult Write(IReadOnlyList<ScenarioResult> results, string tag)
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "benchmark-output");
        Directory.CreateDirectory(directory);
        var safeTag = string.Concat(tag.Select(character => char.IsLetterOrDigit(character) || character is '-' or '_' ? character : '_'));
        if (string.IsNullOrEmpty(safeTag)) safeTag = "latest";
        var markdownPath = Path.Combine(directory, $"pipeline-{safeTag}.md");
        var jsonPath = Path.Combine(directory, $"pipeline-{safeTag}.json");

        var markdown = BuildMarkdown(results, tag);
        File.WriteAllText(markdownPath, markdown, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.WriteAllText(jsonPath, JsonSerializer.Serialize(new
        {
            tag,
            timestamp = DateTimeOffset.Now,
            runtime = RuntimeInformation.FrameworkDescription,
            os = RuntimeInformation.OSDescription,
            processArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
            processorCount = Environment.ProcessorCount,
            serverGc = System.Runtime.GCSettings.IsServerGC,
            results,
        }, JsonOptions), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return new PipelineReportResult(markdown, markdownPath, jsonPath);
    }

    private static string BuildMarkdown(IReadOnlyList<ScenarioResult> results, string tag)
    {
        var builder = new StringBuilder();
        builder.AppendLine("# VeloxDev Core pipeline benchmarks");
        builder.AppendLine();
        builder.AppendLine($"- Tag: `{tag}`");
        builder.AppendLine($"- Runtime: {RuntimeInformation.FrameworkDescription}");
        builder.AppendLine($"- OS: {RuntimeInformation.OSDescription}");
        builder.AppendLine($"- CPU: {Environment.ProcessorCount} logical processors");
        builder.AppendLine($"- GC: {(System.Runtime.GCSettings.IsServerGC ? "server" : "workstation")}");
        builder.AppendLine();
        builder.AppendLine("| Scenario | Ops/iter | Iters | Time ns/op | Alloc B/op | Gen0 /1k | Gen1 /1k | Gen2 /1k | Total ms |");
        builder.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |");
        foreach (var result in results)
        {
            builder.Append("| ")
                .Append(result.Name).Append(" | ")
                .Append(result.OperationsPerIteration).Append(" | ")
                .Append(result.MeasuredIterations).Append(" | ")
                .Append(Format(result.NanosecondsPerOp, "N1")).Append(" | ")
                .Append(Format(result.BytesPerOp, "N1")).Append(" | ")
                .Append(Format(result.Gen0PerKiloOp, "N3")).Append(" | ")
                .Append(Format(result.Gen1PerKiloOp, "N3")).Append(" | ")
                .Append(Format(result.Gen2PerKiloOp, "N3")).Append(" | ")
                .Append(Format(result.TotalMilliseconds, "N2")).AppendLine(" |");
        }

        builder.AppendLine();
        builder.AppendLine("## Scenarios");
        builder.AppendLine();
        foreach (var result in results)
        {
            builder.Append("- `").Append(result.Name).Append("`: ").AppendLine(result.Description);
        }

        return builder.ToString();
    }

    private static string Format(double value, string format)
        => value.ToString(format, CultureInfo.InvariantCulture);
}
