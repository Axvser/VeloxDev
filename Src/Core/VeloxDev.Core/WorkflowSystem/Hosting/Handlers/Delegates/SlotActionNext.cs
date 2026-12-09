using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Continues a slot signal with no payload.</summary>
public delegate void SlotActionNext(ISlotComponent slot);
