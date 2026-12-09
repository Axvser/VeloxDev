using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Continues a node signal carrying an offset.</summary>
public delegate void NodeOffsetNext(INodeComponent node, Offset offset);
