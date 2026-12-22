namespace VeloxDev.WorkflowSystem;

/// <summary>Attributes that tell the source generator which helper a workflow component uses.</summary>
public sealed class WorkflowBuilder
{
    /// <summary>[ Generator ] Template Code For Workflow Tree Component using the container-aware default helper.</summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class TreeAttribute : Attribute
    {
    }

    /// <summary>[ Generator ] Template Code For Workflow Node Component using the container-aware default helper.</summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class NodeAttribute : Attribute
    {
    }

    /// <summary>[ Generator ] Template Code For Workflow Slot Component using the container-aware default helper.</summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class SlotAttribute : Attribute
    {
    }

    /// <summary>[ Generator ] Template Code For Workflow Link Component using the container-aware default helper.</summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class LinkAttribute : Attribute
    {
    }

    /// <summary>
    /// [ Generator ] Template Code For Workflow Tree Component
    /// </summary>
    /// <typeparam name="T"> The Type Of Helper </typeparam>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class TreeAttribute<T> : Attribute
        where T : ITreeHelper, new()
    {
    }

    /// <summary>
    /// [ Generator ] Template Code For Workflow Node Component
    /// </summary>
    /// <typeparam name="T"> The Type Of Helper </typeparam>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class NodeAttribute<T> : Attribute
        where T : INodeHelper, new()
    {
    }

    /// <summary>
    /// [ Generator ] Template Code For Workflow Slot Component
    /// </summary>
    /// <typeparam name="T"> The Type Of Helper </typeparam>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class SlotAttribute<T> : Attribute
        where T : ISlotHelper, new();

    /// <summary>
    /// [ Generator ] Template Code For Workflow Link Component
    /// </summary>
    /// <typeparam name="T"> The Type Of Helper </typeparam>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class LinkAttribute<T> : Attribute
        where T : ILinkHelper, new()
    {
    }
}
