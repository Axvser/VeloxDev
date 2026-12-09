using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Continues a link hit-test signal.</summary>
public delegate bool LinkHitNext(ILinkComponent link, double x, double y, double radius);
