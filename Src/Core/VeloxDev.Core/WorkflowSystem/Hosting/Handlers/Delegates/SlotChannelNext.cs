using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Continues a slot signal carrying a channel.</summary>
public delegate void SlotChannelNext(ISlotComponent slot, SlotChannel channel);
