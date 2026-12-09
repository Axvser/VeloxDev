using System;
using System.IO;
using System.Text;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;


/// <summary>An <see cref="ILogWriter"/> over a delegate — the one-liner form for tests and hosts that already have a sink.</summary>
/// <param name="write">Called once per line, on the thread driving the run.</param>
public sealed class DelegateLogWriter(Action<string> write) : ILogWriter
{
    private readonly Action<string> _write = write ?? throw new ArgumentNullException(nameof(write));

    /// <inheritdoc />
    public void Write(string line) => _write(line);
}
