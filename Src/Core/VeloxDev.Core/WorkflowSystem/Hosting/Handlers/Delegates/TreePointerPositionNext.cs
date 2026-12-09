using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Continues a tree signal carrying a pointer position.</summary>
public delegate void TreePointerPositionNext(
    ITreeComponent tree, double horizontal, double vertical);
