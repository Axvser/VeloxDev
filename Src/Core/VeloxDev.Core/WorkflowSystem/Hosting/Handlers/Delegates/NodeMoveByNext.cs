using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Continues a node signal carrying a view-space delta.</summary>
public delegate void NodeMoveByNext(
    INodeComponent node, double horizontal, double vertical);
