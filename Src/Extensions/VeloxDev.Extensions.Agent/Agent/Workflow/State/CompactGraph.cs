using System;
using System.Collections.Generic;
using System.Globalization;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.AI.Workflow;

internal sealed class CompactGraph
{
    internal List<CompactNode> Nodes { get; } = [];
    internal List<CompactLink> Links { get; } = [];
}
