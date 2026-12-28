using VeloxDev.AI;
using VeloxDev.AI.Configuration;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Workflow;

namespace VeloxDev.Extensions.Test.Agent;

/// <summary>Test conveniences for mutating the scope's configuration VM without the removed fluent setters.</summary>
internal static class TestAgentConfigExtensions
{
    public static WorkflowAgentScope ConfigurePermissions(this WorkflowAgentScope scope, AgentPermissions permissions)
    {
        scope.Config.Permissions = permissions;
        return scope;
    }

    public static WorkflowAgentScope ConfigurePermissionRule(
        this WorkflowAgentScope scope, PermissionDecision decision, string pattern)
    {
        scope.Config.PermissionRules.Add(new AgentPermissionRule(decision, pattern));
        return scope;
    }

    public static WorkflowAgentScope ConfigurePromptLanguage(this WorkflowAgentScope scope, AgentLanguages language)
    {
        scope.Config.PromptLanguage = language;
        return scope;
    }

    public static WorkflowAgentScope ConfigureOutputLanguage(this WorkflowAgentScope scope, AgentLanguages language)
    {
        scope.Config.OutputLanguage = language;
        return scope;
    }

    public static WorkflowAgentScope ConfigureMaxToolCalls(this WorkflowAgentScope scope, int? maxCalls)
    {
        scope.Config.MaxToolCalls = maxCalls;
        return scope;
    }

    public static WorkflowAgentScope ConfigureMaxToolIterationsPerRequest(this WorkflowAgentScope scope, int maxIterations)
    {
        scope.Config.MaxToolIterationsPerRequest = maxIterations;
        return scope;
    }

    public static WorkflowAgentScope ConfigureMaxReadToolCalls(this WorkflowAgentScope scope, int? maxCalls)
    {
        scope.Config.MaxReadToolCalls = maxCalls;
        return scope;
    }

    public static WorkflowAgentScope ConfigureMaxWriteToolCalls(this WorkflowAgentScope scope, int? maxCalls)
    {
        scope.Config.MaxWriteToolCalls = maxCalls;
        return scope;
    }

    public static WorkflowAgentScope ConfigureMaxToolResultChars(this WorkflowAgentScope scope, int maxChars)
    {
        scope.Config.MaxToolResultChars = maxChars;
        return scope;
    }

    public static WorkflowAgentScope ConfigureMaxTokens(this WorkflowAgentScope scope, int? maxTokens)
    {
        scope.Config.MaxTokens = maxTokens;
        return scope;
    }

    public static WorkflowAgentScope ConfigureAllowNodeExecution(this WorkflowAgentScope scope, bool enabled = false)
    {
        scope.Config.AllowNodeExecution = enabled;
        return scope;
    }

    public static WorkflowAgentScope ConfigureAllowedGenericCommands(this WorkflowAgentScope scope, params string[] commandNames)
    {
        scope.Config.SetAllowedGenericCommands(commandNames);
        return scope;
    }

    public static WorkflowAgentScope ConfigureToolEnabled(this WorkflowAgentScope scope, string toolName, bool enabled = true)
    {
        scope.Config.SetToolEnabled(toolName, enabled);
        return scope;
    }
}

internal sealed class InMemoryAgentConfigStore : IAgentConfigStore
{
    public AgentConfigViewModel? Value { get; set; }
    public int LoadCount { get; private set; }
    public int SaveCount { get; private set; }

    public AgentConfigViewModel? Load()
    {
        LoadCount++;
        return Value;
    }

    public void Save(AgentConfigViewModel config)
    {
        SaveCount++;
        Value = config;
    }
}
