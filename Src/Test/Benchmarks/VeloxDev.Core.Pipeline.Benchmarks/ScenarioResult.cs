namespace VeloxDev.Core.Pipeline.Benchmarks;

/// <summary>Measured cost of one scenario, normalized per operation.</summary>
internal sealed record ScenarioResult(
    string Name,
    string Description,
    int OperationsPerIteration,
    int MeasuredIterations,
    double NanosecondsPerOp,
    double BytesPerOp,
    double Gen0PerKiloOp,
    double Gen1PerKiloOp,
    double Gen2PerKiloOp,
    double TotalMilliseconds);
