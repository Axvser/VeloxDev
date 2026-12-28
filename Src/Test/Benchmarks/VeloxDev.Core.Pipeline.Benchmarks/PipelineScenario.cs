namespace VeloxDev.Core.Pipeline.Benchmarks;

/// <summary>One synchronous Core pipeline operation, with a reset that runs before each measured batch.</summary>
internal sealed class PipelineScenario
{
    internal PipelineScenario(
        string name,
        string description,
        int operationsPerIteration,
        Action reset,
        Action<int> step)
    {
        Name = name;
        Description = description;
        OperationsPerIteration = operationsPerIteration;
        Reset = reset;
        Step = step;
    }

    internal string Name { get; }

    internal string Description { get; }

    internal int OperationsPerIteration { get; }

    internal Action Reset { get; }

    internal Action<int> Step { get; }
}
