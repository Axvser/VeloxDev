using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Continues a link signal carrying a curve.</summary>
public delegate void LinkCurveNext(ILinkComponent link, LinkCurve? curve, object? visual);
