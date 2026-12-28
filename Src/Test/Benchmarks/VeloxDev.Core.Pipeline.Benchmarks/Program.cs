using System.Globalization;
using VeloxDev.Core.Pipeline.Benchmarks;

var filter = string.Empty;
var tag = "latest";
var warmups = 2;
var iterations = 5;
for (var index = 0; index < args.Length; index++)
{
    switch (args[index])
    {
        case "--filter" when index + 1 < args.Length:
            filter = args[++index];
            break;
        case "--tag" when index + 1 < args.Length:
            tag = args[++index];
            break;
        case "--warmup" when index + 1 < args.Length:
            warmups = Math.Max(0, int.Parse(args[++index], CultureInfo.InvariantCulture));
            break;
        case "--iterations" when index + 1 < args.Length:
            iterations = Math.Max(1, int.Parse(args[++index], CultureInfo.InvariantCulture));
            break;
        case "--list":
            foreach (var item in PipelineBenchmark.Scenarios)
            {
                Console.WriteLine($"{item.Name}: {item.Description}");
            }
            return 0;
        default:
            Console.Error.WriteLine($"Unknown argument: {args[index]}");
            return 2;
    }
}

var selected = PipelineBenchmark.Scenarios
    .Where(scenario => string.IsNullOrEmpty(filter)
        || scenario.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
        || scenario.Description.Contains(filter, StringComparison.OrdinalIgnoreCase))
    .ToArray();
if (selected.Length == 0)
{
    Console.Error.WriteLine($"No scenario matches '{filter}'.");
    return 2;
}

var results = new List<ScenarioResult>(selected.Length);
foreach (var scenario in selected)
{
    Console.WriteLine($"running {scenario.Name} ...");
    results.Add(PipelineBenchmark.Measure(scenario, warmups, iterations));
}

var report = PipelineReport.Write(results, tag);
Console.WriteLine();
Console.WriteLine(report.Markdown);
Console.WriteLine($"report: {report.MarkdownPath}");
Console.WriteLine($"raw:    {report.JsonPath}");
return 0;
