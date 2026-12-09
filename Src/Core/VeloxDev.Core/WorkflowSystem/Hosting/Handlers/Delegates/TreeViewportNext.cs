using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Continues a tree signal carrying a viewport.</summary>
public delegate void TreeViewportNext(ITreeComponent tree, Viewport viewport);
