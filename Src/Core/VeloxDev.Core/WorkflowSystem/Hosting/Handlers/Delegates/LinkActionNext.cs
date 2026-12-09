using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Continues a link signal with no payload.</summary>
public delegate void LinkActionNext(ILinkComponent link);
