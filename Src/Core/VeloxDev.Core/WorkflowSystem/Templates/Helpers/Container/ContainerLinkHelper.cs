using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>
/// The default link helper when no explicit <c>[WorkflowBuilder.Link&lt;THelper&gt;]</c> is supplied.
/// </summary>
public class ContainerLinkHelper : ContainerLinkHelper<ILinkComponent>
{
}
