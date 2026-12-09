using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Continues a tree signal carrying an anchor.</summary>
public delegate void TreeAnchorNext(ITreeComponent tree, Anchor anchor);
