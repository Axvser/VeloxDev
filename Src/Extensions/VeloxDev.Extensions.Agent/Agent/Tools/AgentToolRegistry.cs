using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.AI;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Workflow.Functions;

namespace VeloxDev.AI.Tools;

/// <summary>The single immutable catalog of tools a scope can offer a model.</summary>
public sealed class AgentToolRegistry
{
    private readonly Dictionary<string, AgentToolRegistration> _byName;

    /// <summary>All registrations in insertion order.</summary>
    public IReadOnlyList<AgentToolRegistration> Entries { get; }

    /// <summary>Validates and freezes a set of registrations.</summary>
    /// <param name="registrations">The registrations to include.</param>
    /// <exception cref="AgentToolRegistrationException">A name is invalid or claimed more than once.</exception>
    public AgentToolRegistry(IEnumerable<AgentToolRegistration> registrations)
    {
        if (registrations is null) throw new ArgumentNullException(nameof(registrations));

        var entries = new List<AgentToolRegistration>();
        var byName = new Dictionary<string, AgentToolRegistration>(StringComparer.OrdinalIgnoreCase);
        var claims = new Dictionary<string, List<AgentToolDescriptor>>(StringComparer.OrdinalIgnoreCase);

        foreach (var registration in registrations)
        {
            if (registration is null) throw new ArgumentNullException(nameof(registrations));
            var descriptor = registration.Descriptor;

            if (!AgentToolNameEncoding.IsValidCanonicalName(descriptor.Name))
                throw new AgentToolRegistrationException(
                    $"Tool name '{descriptor.Name}' is not a valid canonical name (allowed: [A-Za-z0-9_-], 1..{AgentToolNameEncoding.MaxNameLength} characters).",
                    descriptor.Name, [descriptor]);

            var isMcpServer = descriptor.Source.Kind == AgentToolSourceKind.McpServer;
            if (!isMcpServer && descriptor.Name.StartsWith(AgentToolNameEncoding.McpPrefix, StringComparison.OrdinalIgnoreCase))
                throw new AgentToolRegistrationException(
                    $"Tool name '{descriptor.Name}' uses the reserved MCP prefix '{AgentToolNameEncoding.McpPrefix}'.",
                    descriptor.Name, [descriptor]);
            if (isMcpServer && (!descriptor.Name.StartsWith(AgentToolNameEncoding.McpPrefix, StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrEmpty(descriptor.RawName)))
                throw new AgentToolRegistrationException(
                    $"MCP server tool '{descriptor.Name}' must use the '{AgentToolNameEncoding.McpPrefix}' namespace and carry its raw name.",
                    descriptor.Name, [descriptor]);

            if (!string.Equals(descriptor.Name, registration.Function.Name, StringComparison.Ordinal))
                throw new AgentToolRegistrationException(
                    $"Descriptor name '{descriptor.Name}' does not match the AIFunction name '{registration.Function.Name}'.",
                    descriptor.Name, [descriptor]);

            if (byName.TryGetValue(descriptor.Name, out var existing))
            {
                if (!claims.TryGetValue(descriptor.Name, out var list))
                {
                    list = [existing.Descriptor];
                    claims[descriptor.Name] = list;
                }
                list.Add(descriptor);
                var sources = string.Join(", ", list.Select(d => $"{d.Source.Key}:{d.Name}"));
                throw new AgentToolRegistrationException(
                    $"Duplicate tool name '{descriptor.Name}' from {sources}.", descriptor.Name, list.ToArray());
            }

            byName[descriptor.Name] = registration;
            entries.Add(registration);
        }

        _byName = byName;
        Entries = entries;
    }

    /// <summary>Looks up a tool by canonical name.</summary>
    /// <param name="canonicalName">The canonical tool name.</param>
    /// <param name="registration">The registration when found.</param>
    /// <returns><see langword="true"/> when the name exists.</returns>
    public bool TryGet(string canonicalName, out AgentToolRegistration registration)
    {
        if (canonicalName is null)
        {
            registration = null!;
            return false;
        }
        return _byName.TryGetValue(canonicalName, out registration!);
    }

    /// <summary>Gets a tool by canonical name.</summary>
    /// <param name="canonicalName">The canonical tool name.</param>
    /// <returns>The registration.</returns>
    /// <exception cref="KeyNotFoundException">No tool has that name.</exception>
    public AgentToolRegistration Get(string canonicalName)
        => _byName.TryGetValue(canonicalName, out var registration)
            ? registration
            : throw new KeyNotFoundException($"No tool named '{canonicalName}' is registered.");

    internal IReadOnlyList<AITool> SelectTools(
        WorkflowToolCategory categories,
        Func<string, bool> isToolEnabled,
        ToolPipeline pipeline,
        AgentPipeline? agentPipeline)
    {
        var selected = new List<AITool>();
        foreach (var entry in Entries)
        {
            var descriptor = entry.Descriptor;
            if (descriptor.RequiredPermissions == AgentPermissions.None)
                continue;
            if (!descriptor.IgnoreCategoryFilter && descriptor.WorkflowCategory is { } category
                && (categories & category) != category)
                continue;
            if (!descriptor.IgnoreToolSwitch && !isToolEnabled(descriptor.Name))
                continue;

            selected.Add(new TrackedAIFunction(entry.Function, pipeline, agentPipeline, descriptor));
        }
        return selected;
    }
}
