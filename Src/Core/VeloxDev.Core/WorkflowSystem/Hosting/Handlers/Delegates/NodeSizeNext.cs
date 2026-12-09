using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Continues a node signal carrying a size.</summary>
public delegate void NodeSizeNext(INodeComponent node, Size size);
