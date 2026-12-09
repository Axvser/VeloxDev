using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>
/// The default slot helper when no explicit <c>[WorkflowBuilder.Slot&lt;THelper&gt;]</c> is supplied.
/// </summary>
public class ContainerSlotHelper : ContainerSlotHelper<ISlotComponent>
{
}
