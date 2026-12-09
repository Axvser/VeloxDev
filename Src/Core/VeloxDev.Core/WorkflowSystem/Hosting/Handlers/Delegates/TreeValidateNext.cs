using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Continues a connection validation down the scope handler chain.</summary>
public delegate bool TreeValidateNext(
    ITreeComponent tree, ISlotComponent sender, ISlotComponent receiver);
