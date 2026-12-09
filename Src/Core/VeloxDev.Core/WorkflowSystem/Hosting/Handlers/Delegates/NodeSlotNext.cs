using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Continues a node signal carrying a slot.</summary>
public delegate void NodeSlotNext(INodeComponent node, ISlotComponent slot);
