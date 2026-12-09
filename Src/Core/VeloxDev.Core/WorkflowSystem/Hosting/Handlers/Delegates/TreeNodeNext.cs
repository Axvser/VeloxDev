using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Continues a tree signal carrying a node.</summary>
public delegate void TreeNodeNext(ITreeComponent tree, INodeComponent node);
