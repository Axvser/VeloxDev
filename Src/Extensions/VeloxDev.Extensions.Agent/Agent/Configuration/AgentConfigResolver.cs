using VeloxDev.WorkflowSystem;

namespace VeloxDev.AI.Configuration;

internal static class AgentConfigResolver
{
    public static AgentConfigViewModel Resolve(ITreeComponent tree)
    {
        var provided = AgentServiceLookup.Get<AgentConfigViewModel>(tree);
        var config = provided ?? new AgentConfigViewModel();
        var store = AgentServiceLookup.Get<IAgentConfigStore>(tree);
        if (store is null && AgentServiceLookup.For(tree) is not null)
            store = new FileAgentConfigStore();
        if (store is not null)
        {
            config.AttachStore(store);
            config.EnsureLoaded(store);
        }
        return config;
    }
}
