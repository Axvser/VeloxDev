using System.Collections.Specialized;
using System.Runtime.CompilerServices;
using Easel;
using Easel.Visuals;
using VeloxDev.WorkflowSystem.ViewHosting;
using VisualPanel = Easel.Visuals.Controls.Panel;

namespace VeloxDev.WorkflowSystem.AttachedBehaviors;


/// <summary>Identifies the visual Canvas whose pooled views changed.</summary>
public sealed class ViewPoolChangedEventArgs(VisualElement host) : EventArgs
{
    /// <summary>The Canvas that owns the pool.</summary>
    public VisualElement Host { get; } = host;
}
