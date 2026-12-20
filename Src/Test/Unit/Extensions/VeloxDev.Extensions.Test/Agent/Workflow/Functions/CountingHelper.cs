using Microsoft.Extensions.AI;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Tools;
using VeloxDev.AI.Workflow;
using VeloxDev.WorkflowSystem;


namespace VeloxDev.Extensions.Test.Agent.Workflow.Functions;

internal sealed class CountingHelper : TreeHelper<TreeDefaultViewModel>
{
    public int DirtyMarks { get; private set; }

    public override void MarkDirty()
    {
        DirtyMarks++;
        base.MarkDirty();
    }
}
