using System;

namespace VeloxDev.Cli.Protocol;

/// <summary>The facts and services the CLI exposes to a plugin after its service root is attached.</summary>
public interface ICliHostContext
{
    /// <summary>The archive currently loaded, as an absolute path.</summary>
    string ArchivePath { get; }

    /// <summary>The optional path sandbox, or <see langword="null"/> when the process was started without one.</summary>
    string? Workspace { get; }

    /// <summary>Whether the process exposes node execution tools.</summary>
    bool ExecutionEnabled { get; }

    /// <summary>Resolves a service from the attached workflow root, or returns <see langword="null"/>.</summary>
    /// <param name="serviceType">The service contract type.</param>
    /// <exception cref="ArgumentNullException"><paramref name="serviceType"/> is <see langword="null"/>.</exception>
    object? GetService(Type serviceType);

    /// <summary>Writes one diagnostic line to the CLI log.</summary>
    /// <param name="message">The line. Do not pass secrets: the CLI log is not filtered.</param>
    void Log(string message);
}
