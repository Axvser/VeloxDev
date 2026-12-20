using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Demo.ViewModels;
using Newtonsoft.Json.Linq;
using VeloxDev.AI;
using VeloxDev.AI.Workflow;
using VeloxDev.AI.Workflow.Functions;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Test.Agent.Workflow.Functions;

/// <summary>An enum nothing annotates — it is reachable only through the member that declares it.</summary>
public enum ReachableGrade
{
    /// <summary>The lower grade.</summary>
    Low,

    /// <summary>The higher grade.</summary>
    High,
}
