using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Continues a tree signal with no payload.</summary>
public delegate void TreeActionNext(ITreeComponent tree);
