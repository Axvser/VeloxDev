using System;
using System.IO;

namespace VeloxDev.AI.Configuration;

/// <summary>
/// Default Agent configuration store: reads and writes <c>./veloxdev/workflow/config.agent.json</c>
/// under the application base directory unless an explicit path is supplied.
/// </summary>
public sealed class FileAgentConfigStore : IAgentConfigStore
{
    /// <summary>The default path relative to <see cref="AppContext.BaseDirectory"/>.</summary>
    public const string RelativePath = "veloxdev/workflow/config.agent.json";

    /// <summary>The resolved JSON file path.</summary>
    public string FilePath { get; }

    /// <summary>Creates the default store, or one bound to a specific file path.</summary>
    public FileAgentConfigStore(string? path = null)
    {
        FilePath = string.IsNullOrWhiteSpace(path)
            ? System.IO.Path.Combine(AppContext.BaseDirectory, "veloxdev", "workflow", "config.agent.json")
            : System.IO.Path.GetFullPath(path!);
    }

    /// <inheritdoc />
    public AgentConfigViewModel? Load()
        => File.Exists(FilePath) ? AgentConfigCodec.Deserialize(File.ReadAllText(FilePath)) : null;

    /// <inheritdoc />
    public void Save(AgentConfigViewModel config)
    {
        if (config is null) throw new ArgumentNullException(nameof(config));
        var directory = System.IO.Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var json = AgentConfigCodec.Serialize(config);
        var temporary = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temporary, json);
        if (File.Exists(FilePath)) File.Delete(FilePath);
        File.Move(temporary, FilePath);
    }
}
