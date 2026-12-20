using System;
using System.Collections.Generic;
using System.Globalization;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.AI.Workflow;

internal readonly struct CompactLink(string id, string? sender, string? receiver)
{
    internal string Id { get; } = id;
    internal string? Sender { get; } = sender;
    internal string? Receiver { get; } = receiver;
}
