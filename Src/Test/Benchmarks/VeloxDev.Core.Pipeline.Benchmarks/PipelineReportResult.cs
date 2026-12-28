namespace VeloxDev.Core.Pipeline.Benchmarks;

/// <summary>Rendered report text and the two artifact paths written for a benchmark run.</summary>
internal sealed record PipelineReportResult(string Markdown, string MarkdownPath, string JsonPath);
