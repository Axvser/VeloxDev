using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Continues a tree signal carrying an action pair.</summary>
public delegate void TreeActionPairNext(ITreeComponent tree, IActionPair actionPair);
