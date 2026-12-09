using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Continues a tree link-creation signal down the scope handler chain.</summary>
public delegate ILinkComponent TreeCreateLinkNext(
    ITreeComponent tree, ISlotComponent sender, ISlotComponent receiver);
