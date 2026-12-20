using Microsoft.Extensions.AI;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Tools;
using VeloxDev.Serialization;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.AI;

public static class AgentObjectToolkitExtensions
{
    /// <summary>
    /// Creates an <see cref="AgentObjectToolkit"/> that wraps this object as a set of MAF <see cref="AITool"/> instances.
    /// </summary>
    public static AgentObjectToolkit AsAgentToolkit(
        this object target,
        AgentLanguages language = AgentLanguages.English,
        ISet<string>? rejectedProperties = null)
        => new(target, language, rejectedProperties);

    /// <summary>
    /// Convenience: creates the toolkit and returns all tools ready for use.
    /// </summary>
    public static IList<AITool> AsAgentTools(
        this object target,
        AgentLanguages language = AgentLanguages.English,
        ISet<string>? rejectedProperties = null)
        => new AgentObjectToolkit(target, language, rejectedProperties).CreateTools();
}
