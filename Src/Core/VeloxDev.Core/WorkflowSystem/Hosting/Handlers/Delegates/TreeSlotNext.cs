using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Continues a tree signal carrying a slot.</summary>
public delegate void TreeSlotNext(ITreeComponent tree, ISlotComponent slot);
