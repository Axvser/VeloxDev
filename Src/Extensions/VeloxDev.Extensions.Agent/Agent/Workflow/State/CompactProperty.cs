using System;
using System.Collections.Generic;
using System.Globalization;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.AI.Workflow;

internal readonly struct CompactProperty(string name, CompactValue value)
{
    internal string Name { get; } = name;
    internal CompactValue Value { get; } = value;
}
