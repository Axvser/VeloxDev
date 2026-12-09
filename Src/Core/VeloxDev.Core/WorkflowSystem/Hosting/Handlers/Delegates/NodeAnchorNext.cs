using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Continues a node signal carrying an anchor.</summary>
public delegate void NodeAnchorNext(INodeComponent node, Anchor anchor);
