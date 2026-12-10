using System;
using System.Threading;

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

    /// <summary>The host capabilities the plugin can rely on.</summary>
    CliHostCapabilities Capabilities { get; }

    /// <summary>The task context when <see cref="CliHostCapabilities.TaskMode"/> is set; otherwise <see langword="null"/>.</summary>
    ICliTaskContext? Task { get; }

    /// <summary>
    /// A writable directory reserved for this plugin, or <see langword="null"/> when the host has no per-plugin
    /// state root. The directory exists when the value is not <see langword="null"/>.
    /// </summary>
    string? StateDirectory { get; }

    /// <summary>Cancelled when the host starts disposing.</summary>
    CancellationToken Stopping { get; }

    /// <summary>The host's structured logger, already tagged with this plugin's name.</summary>
    ICliLogger Logger { get; }

    /// <summary>Resolves a service from the attached workflow root, or returns <see langword="null"/>.</summary>
    /// <param name="serviceType">The service contract type.</param>
    /// <exception cref="ArgumentNullException"><paramref name="serviceType"/> is <see langword="null"/>.</exception>
    object? GetService(Type serviceType);

    /// <summary>Writes one diagnostic line to the CLI log.</summary>
    /// <param name="message">The line. Do not pass secrets: the CLI log is not filtered.</param>
    void Log(string message);

    /// <summary>Records a diagnostic the host surfaces in its own diagnostics response.</summary>
    /// <param name="diagnostic">The diagnostic; it is also written to the log at its severity.</param>
    /// <exception cref="ArgumentNullException"><paramref name="diagnostic"/> is <see langword="null"/>.</exception>
    void Report(CliDiagnostic diagnostic);
}
