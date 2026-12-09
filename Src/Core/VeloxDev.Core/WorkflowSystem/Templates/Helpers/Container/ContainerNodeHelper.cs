using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>
/// The default node helper when no explicit <c>[WorkflowBuilder.Node&lt;THelper&gt;]</c> is supplied. It forwards
/// execution and layout signals to the handlers registered in the tree's graph scope.
/// </summary>
public class ContainerNodeHelper : ContainerNodeHelper<INodeComponent>
{
}
