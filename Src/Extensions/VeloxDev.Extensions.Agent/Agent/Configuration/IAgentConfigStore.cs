namespace VeloxDev.AI.Configuration;

/// <summary>
/// Storage strategy for the whole Agent configuration. Register your own implementation in the tree's
/// graph scope to replace the default JSON file store; the Agent pipeline loads through this service when
/// the Agent is loaded and saves through it whenever the config VM changes.
/// </summary>
public interface IAgentConfigStore
{
    /// <summary>Loads the persisted configuration, or <see langword="null"/> when none exists yet.</summary>
    AgentConfigViewModel? Load();

    /// <summary>Persists the complete current configuration.</summary>
    void Save(AgentConfigViewModel config);
}
