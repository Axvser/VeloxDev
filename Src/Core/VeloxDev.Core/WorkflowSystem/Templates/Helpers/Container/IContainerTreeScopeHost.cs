using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


internal interface IContainerTreeScopeHost
{
    bool IsAttached { get; }
}
