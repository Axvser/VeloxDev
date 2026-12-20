using Microsoft.Extensions.AI;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Workflow;
using VeloxDev.Serialization;
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Sessions;
using VeloxDev.AI.Tools;
using VeloxDev.AI.Skills;
using VeloxDev.AI.SubAgents;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.AI.Workflow.Functions;

/// <summary>Keeps every failure the run records, and passes it on to the host's own sink when there is one.</summary>
internal sealed class RecordingErrorSink(CompiledRun run, IExecutionErrorSink? downstream) : IExecutionErrorSink
{
    public async Task OnErrorAsync(ExecutionError error, CancellationToken cancellationToken)
    {
        run.AddFailure(error);
        if (downstream is not null) await downstream.OnErrorAsync(error, cancellationToken);
    }
}
