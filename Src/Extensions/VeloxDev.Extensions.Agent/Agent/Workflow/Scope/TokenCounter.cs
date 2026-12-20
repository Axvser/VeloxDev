using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Compaction;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Sessions;
using Microsoft.Extensions.AI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Skills;
using VeloxDev.AI.SubAgents;
using VeloxDev.AI.Tools;
using VeloxDev.AI.Workflow.Functions;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.AI.Workflow;

internal sealed class TokenCounter
{
    private long _input;
    private long _output;
    private long _total;

    public long Input => Interlocked.Read(ref _input);
    public long Output => Interlocked.Read(ref _output);
    public long Total => Interlocked.Read(ref _total);

    public void Add(UsageDetails usage)
    {
        if (usage is null) return;
        Interlocked.Add(ref _input, usage.InputTokenCount ?? 0);
        Interlocked.Add(ref _output, usage.OutputTokenCount ?? 0);
        Interlocked.Add(ref _total, usage.TotalTokenCount
            ?? ((usage.InputTokenCount ?? 0) + (usage.OutputTokenCount ?? 0)));
    }

    public void Reset()
    {
        Interlocked.Exchange(ref _input, 0);
        Interlocked.Exchange(ref _output, 0);
        Interlocked.Exchange(ref _total, 0);
    }
}
