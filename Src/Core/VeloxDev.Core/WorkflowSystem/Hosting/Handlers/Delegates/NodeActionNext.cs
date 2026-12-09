using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Continues a node signal with no payload.</summary>
public delegate void NodeActionNext(INodeComponent node);
