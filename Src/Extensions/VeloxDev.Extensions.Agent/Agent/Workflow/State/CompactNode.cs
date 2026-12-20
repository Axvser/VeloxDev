using System;
using System.Collections.Generic;
using System.Globalization;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.AI.Workflow;

internal sealed class CompactNode
{
    internal string Id = string.Empty;
    internal string Type = string.Empty;
    internal CompactValue Title = CompactValue.Null;
    internal double X;
    internal double Y;
    internal double W;
    internal double H;
    internal int Layer;
    internal List<string> SlotIds { get; } = [];
    internal List<CompactProperty> Props { get; } = [];
}
